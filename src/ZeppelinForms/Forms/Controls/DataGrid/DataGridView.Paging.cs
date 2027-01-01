using System.Runtime.CompilerServices;
using ZeppelinForms.Data;
using ZeppelinForms.Forms.Controls.Base;

namespace ZeppelinForms.Forms.Controls.DataGrid;

/// <summary>A synchronous grid snapshot with a stable key per row. All calls run on the UI thread.</summary>
public interface IPagedGridSource
{
    /// <summary>Number of rows in the current snapshot.</summary>
    int Count { get; }

    /// <summary>Return exactly count records in display order, starting at the zero-based index.</summary>
    IReadOnlyList<object> LoadPage(int start, int count);

    /// <summary>Get the unique key of a display row without materializing the record.</summary>
    long GetRowKey(int row);

    /// <summary>Find a key in display order, or return -1 for a removed record.</summary>
    int IndexOfKey(long key);

    /// <summary>Order the snapshot by the given grid column. -1 restores source order.</summary>
    void ApplySort(int columnIndex, bool descending);
}

public partial class DataGridView
{
    private IPagedGridSource? _pagedSource;
    private LocalPagedItems? _pagedRows;
    private int _pageSize;
    private int _cachedPages;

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
    public void SetPagedSource(IPagedGridSource? source, int pageSize = 128, int cachedPages = 8)
    {
        if (source is null && !IsPaged) return;
        if (!AcceptsDataSource)
            throw new InvalidOperationException("This grid builds its own rows.");

        LocalPagedItems? pages = null;
        if (source is not null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cachedPages);
            source.ApplySort(SortColumnIndex, SortDescending);
            pages = new LocalPagedItems(source.Count, source.LoadPage, pageSize, cachedPages);
        }

        CancelEdit();
        ClearSelection();
        SetLeadRow(-1);
        if (DataSource is not null) DataSource = null;
        if (Items.Count > 0) Items.Clear();

        _order = null;
        _pagedSource = source;
        _pagedRows = pages;
        _pageSize = pageSize;
        _cachedPages = cachedPages;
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
