using System.Collections;

namespace ZeppelinForms.Forms.Controls.Base;

/// <summary>A read-only list for a fixed snapshot. Only pages touched by the
/// viewport occupy space. Access and loading both belong to the UI thread.</summary>
internal abstract class PagedItems : IList<object>
{
    protected PagedItems(int count, int pageSize, int cachedPages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cachedPages);
        Count = count;
        PageSize = pageSize;
        Capacity = cachedPages;
    }

    protected int PageSize { get; }
    protected int Capacity { get; }
    public int Count { get; }
    public bool IsReadOnly => true;

    public object this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return Read(index, index - index % PageSize);
        }
        set => throw new NotSupportedException();
    }

    protected abstract object Read(int index, int start);
    internal abstract void Invalidate();

    protected static object[] Snapshot(IReadOnlyList<object> rows, int start, int length)
    {
        if (rows is null || rows.Count != length)
            throw new InvalidOperationException($"Expected {length} rows starting at {start}.");

        // A provider may reuse its buffer. Retain only the requested rows.
        var copy = new object[length];
        for (int i = 0; i < length; i++) copy[i] = rows[i];
        return copy;
    }

    public int IndexOf(object item)
    {
        for (int i = 0; i < Count; i++)
            if (Equals(this[i], item)) return i;
        return -1;
    }

    public bool Contains(object item) => IndexOf(item) >= 0;

    public void CopyTo(object[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < Count) throw new ArgumentException("Insufficient space.", nameof(array));
        for (int i = 0; i < Count; i++) array[arrayIndex + i] = this[i];
    }

    public IEnumerator<object> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public void Add(object item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object item) => throw new NotSupportedException();
    public bool Remove(object item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}

internal sealed class LocalPagedItems : PagedItems
{
    private readonly Func<int, int, IReadOnlyList<object>> _load;
    private readonly Dictionary<int, LinkedListNode<Page>> _pages = [];
    private readonly LinkedList<Page> _recent = new();

    private sealed record Page(int Start, object[] Items);

    internal LocalPagedItems(int count, Func<int, int, IReadOnlyList<object>> loadPage, int pageSize, int cachedPages)
        : base(count, pageSize, cachedPages)
    {
        ArgumentNullException.ThrowIfNull(loadPage);
        _load = loadPage;
    }

    protected override object Read(int index, int start)
    {
        if (!_pages.TryGetValue(start, out var entry))
        {
            int length = Math.Min(PageSize, Count - start);
            var copy = Snapshot(_load(start, length), start, length);
            if (_pages.Count == Capacity)
            {
                _pages.Remove(_recent.Last!.Value.Start);
                _recent.RemoveLast();
            }

            entry = _recent.AddFirst(new Page(start, copy));
            _pages.Add(start, entry);
        }
        else if (entry != _recent.First)
        {
            _recent.Remove(entry);
            _recent.AddFirst(entry);
        }

        return entry.Value.Items[index - start];
    }

    internal override void Invalidate()
    {
        _pages.Clear();
        _recent.Clear();
    }
}
