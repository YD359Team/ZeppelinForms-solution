using System.Runtime.CompilerServices;
using ZeppelinForms.Data;
using ZeppelinForms.Forms.Controls.Base;

namespace ZeppelinForms.Forms.Controls.DataGrid;

/// <summary>The display order and stable keys of a grid snapshot. All lookups run on the UI thread.</summary>
public interface IPagedGridIndex
{
    /// <summary>Number of rows in the current snapshot.</summary>
    int Count { get; }

    /// <summary>Get the unique key of a display row without materializing the record.</summary>
    long GetRowKey(int row);

    /// <summary>Find a key in display order, or return -1 for a removed record.</summary>
    int IndexOfKey(long key);

    /// <summary>Order the snapshot by the given grid column. -1 restores source order.</summary>
    void ApplySort(int columnIndex, bool descending);
}

/// <summary>A grid index with synchronous access to local records.</summary>
public interface IPagedGridSource : IPagedGridIndex
{
    /// <summary>Return exactly count records in display order, starting at the zero-based index.</summary>
    IReadOnlyList<object> LoadPage(int start, int count);
}

public partial class DataGridView
{
    private IPagedGridIndex? _pagedSource;
    private PagedItems? _pagedRows;
    private Func<int, PagedItems>? _createPages;

    internal event EventHandler? PagesChanged;
    internal bool IsPaged => _pagedSource is not null;
    internal (int First, int Last) AccessibleRows
    {
        get
        {
            if (!IsPaged) return (0, RowCount - 1);

            // A bridge can query the tree after arrangement but before the first paint.
            EnsureLayout();
            return (_visibleFirst, _visibleLast);
        }
    }

    /// <summary>Number of display rows, including rows outside the page cache.</summary>
    public int RowCount => _pagedRows?.Count ?? Items.Count;

    /// <summary>Replace all rows with a paged source. Pass null to return to an empty writable Items collection.</summary>
    /// <remarks>Persist edits in the column setter or CellValueChanged handler. After external
    /// changes call Refresh to discard cached pages and restore selection by key.</remarks>
    public void SetPagedSource(IPagedGridSource? source, int pageSize = 128, int cachedPages = 8) =>
        BindPages(source, source is null ? null :
            count => new LocalPagedItems(count, source.LoadPage, pageSize, cachedPages), pageSize, cachedPages);

    /// <summary>Load visible pages asynchronously. The placeholder must work with every column.
    /// Its second argument is null while loading and contains the exception on failure.</summary>
    /// <remarks>Capture the current sort order before awaiting. Use SetPagedSource(null)
    /// to cancel pending work and return to writable items.</remarks>
    public void SetAsyncPagedSource(IPagedGridIndex source,
        Func<int, int, CancellationToken, Task<IReadOnlyList<object>>> loadPage,
        Func<int, Exception?, object> placeholder, int pageSize = 128, int cachedPages = 8)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(loadPage);
        ArgumentNullException.ThrowIfNull(placeholder);
        BindPages(source, count => new AsyncPagedItems(count, loadPage, placeholder,
            pageSize, cachedPages, PageReady), pageSize, cachedPages);
    }

    /// <summary>Retry failed visible pages without reloading successful or pending pages.</summary>
    public void RetryFailedPages()
    {
        if (_pagedRows is not AsyncPagedItems pages) return;
        EnsureLayout();
        pages.RetryFailedPages();
        Invalidate();
    }

    /// <summary>Whether this display row has a record available synchronously.</summary>
    public bool IsRowLoaded(int row) => row >= 0 && row < RowCount &&
        (_pagedRows is not AsyncPagedItems pages || pages.IsLoaded(row));

    private void PageReady()
    {
        Invalidate();
        PagesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void BindPages(IPagedGridIndex? source, Func<int, PagedItems>? createPages,
        int pageSize, int cachedPages)
    {
        if (source is null && !IsPaged) return;
        if (!AcceptsDataSource)
            throw new InvalidOperationException("This grid builds its own rows.");

        PagedItems? pages = null;
        if (source is not null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cachedPages);
            source.ApplySort(SortColumnIndex, SortDescending);
            pages = createPages!(source.Count);
        }

        CancelEdit();
        ClearSelection();
        _pagedRowKeys.TrimExcess();
        SetLeadRow(-1);
        if (DataSource is not null) DataSource = null;
        if (Items.Count > 0) Items.Clear();

        if (_pagedRows is AsyncPagedItems previous) previous.Detach();
        _order = null;
        _pagedSource = source;
        _pagedRows = pages;
        _createPages = createPages;
        ((ItemCollection)Items).IsBound = source is not null;
        _scrollY = 0;
        _visibleFirst = 0;
        _visibleLast = -1;
        PagesChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    private sealed record PageKey(long Id);

    private object SelectionRecord(int row) =>
        _pagedSource is { } source ? new PageKey(source.GetRowKey(row)) : RowItem(row);

    // Ordinary records retain reference identity even when they override Equals.
    private sealed class RecordComparer : IEqualityComparer<object>
    {
        internal static readonly RecordComparer Instance = new();

        public new bool Equals(object? x, object? y) =>
            ReferenceEquals(x, y) || (x is PageKey a && y is PageKey b && a == b);

        public int GetHashCode(object obj) =>
            obj is PageKey key ? key.GetHashCode() : RuntimeHelpers.GetHashCode(obj);
    }
}
