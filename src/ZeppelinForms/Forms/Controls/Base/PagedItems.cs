using System.Collections;

namespace ZeppelinForms.Forms.Controls.Base;

/// <summary>A read-only list for a fixed snapshot. Only pages touched by the
/// viewport occupy space. Access and loading both belong to the UI thread.</summary>
internal sealed class PagedItems : IList<object>
{
    private readonly Func<int, int, IReadOnlyList<object>> _load;
    private readonly int _pageSize;
    private readonly int _capacity;
    private readonly Dictionary<int, LinkedListNode<Page>> _pages = [];
    private readonly LinkedList<Page> _recent = new();

    private sealed record Page(int Start, object[] Items);

    internal PagedItems(int count, Func<int, int, IReadOnlyList<object>> loadPage, int pageSize, int cachedPages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentNullException.ThrowIfNull(loadPage);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cachedPages);
        Count = count;
        _load = loadPage;
        _pageSize = pageSize;
        _capacity = cachedPages;
    }

    public int Count { get; }
    public bool IsReadOnly => true;

    public object this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            int start = index - index % _pageSize;
            if (!_pages.TryGetValue(start, out var entry))
            {
                int length = Math.Min(_pageSize, Count - start);
                var rows = _load(start, length);
                if (rows is null || rows.Count != length)
                    throw new InvalidOperationException($"Expected {length} rows starting at {start}.");

                // A provider may reuse its buffer. Retain only the requested rows.
                var copy = new object[length];
                for (int i = 0; i < length; i++) copy[i] = rows[i];
                if (_pages.Count == _capacity)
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
        set => throw new NotSupportedException();
    }

    internal void Invalidate()
    {
        _pages.Clear();
        _recent.Clear();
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
