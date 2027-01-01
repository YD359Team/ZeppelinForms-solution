namespace ZeppelinForms.Forms.Controls.Base;

/// <summary>Only layout starts loads. Reading ItemsSource directly can inspect
/// a cached row or its placeholder without scheduling work outside the viewport.</summary>
internal sealed class AsyncPagedItems : PagedItems
{
    private readonly Func<int, int, CancellationToken, Task<IReadOnlyList<object>>> _load;
    private readonly Func<int, Exception?, object> _placeholder;
    private readonly Action _changed;
    private readonly Dictionary<int, Page> _pages = [];
    private readonly LinkedList<int> _cold = new();
    private Form? _owner;
    private int _first = -1;
    private int _last = -1;

    private sealed class Page
    {
        public CancellationTokenSource? Pending { get; set; }
        public object[]? Rows { get; set; }
        public Exception? Error { get; set; }
        public LinkedListNode<int>? Cold { get; set; }
    }

    internal AsyncPagedItems(int count,
        Func<int, int, CancellationToken, Task<IReadOnlyList<object>>> loadPage,
        Func<int, Exception?, object> placeholder, int pageSize, int cachedPages, Action changed)
        : base(count, pageSize, cachedPages)
    {
        ArgumentNullException.ThrowIfNull(loadPage);
        ArgumentNullException.ThrowIfNull(placeholder);
        _load = loadPage;
        _placeholder = placeholder;
        _changed = changed;
    }

    protected override object Read(int index, int start)
    {
        _pages.TryGetValue(start, out var page);
        return page?.Rows is { } rows ? rows[index - start] : _placeholder(index, page?.Error);
    }

    internal bool IsLoaded(int index) =>
        _pages.TryGetValue(index - index % PageSize, out var page) && page.Rows is not null;

    internal void RetryFailedPages()
    {
        if (_owner is not { } owner || _first < 0 || _last < _first) return;
        int start = _first * PageSize;
        int end = (int)Math.Min(Count, ((long)_last + 1) * PageSize);
        SetRange(start, end - start, owner, retry: true);
    }

    internal void SetRange(int first, int count, Form owner, bool retry = false)
    {
        if (_owner != owner)
        {
            Detach();
            _owner = owner;
            owner.Closed += Closed;
        }

        int from = first / PageSize;
        int to = count > 0 ? (first + count - 1) / PageSize : from - 1;
        if (!retry && _first == from && _last == to) return;

        int previous = _first;
        int end = _last;
        _first = from;
        _last = to;
        for (int i = previous; i >= 0 && i <= end; i++)
        {
            if (i >= from && i <= to) continue;
            int start = i * PageSize;
            if (!_pages.TryGetValue(start, out var page)) continue;
            if (page.Rows is null)
            {
                _pages.Remove(start);
                Cancel(page);
            }
            else page.Cold = _cold.AddFirst(start);
        }

        for (int i = from; i <= to; i++)
        {
            int start = i * PageSize;
            if (retry && _pages.TryGetValue(start, out var failed) && failed.Error is not null)
                _pages.Remove(start);
            if (_pages.TryGetValue(start, out var page))
            {
                if (page.Cold is not null) _cold.Remove(page.Cold);
                page.Cold = null;
                continue;
            }

            var request = new CancellationTokenSource();
            _pages.Add(start, new Page { Pending = request });
            // Wait until layout finishes. The first measure can predict more
            // rows than arrange needs, and a loader may complete synchronously.
            var token = request.Token;
            owner.BeginInvoke(() =>
            {
                if (!token.IsCancellationRequested)
                    _ = FetchAsync(new WeakReference<AsyncPagedItems>(this), _load, start,
                        Math.Min(PageSize, Count - start), token);
            });
        }

        // Pin the viewport even if it is larger than the requested cache.
        // Evicting a visible page would restart it on every completion.
        while (_pages.Count > Capacity && _cold.Last is { } last)
        {
            _pages.Remove(last.Value);
            _cold.RemoveLast();
        }
    }

    private static async Task FetchAsync(WeakReference<AsyncPagedItems> source,
        Func<int, int, CancellationToken, Task<IReadOnlyList<object>>> load,
        int start, int count, CancellationToken token)
    {
        object[]? result = null;
        Exception? error = null;
        try
        {
            var rows = await load(start, count, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            result = Snapshot(rows, start, count);
        }
        catch (Exception failure)
        {
            error = failure;
        }

        if (token.IsCancellationRequested || !source.TryGetTarget(out var target)) return;
        target._owner?.BeginInvoke(() => target.Complete(start, result, error, token));
    }

    private void Complete(int start, object[]? result, Exception? error, CancellationToken token)
    {
        // A refresh can replace a request at the same offset between dispatch
        // and delivery. A loader is also free to finish after cancellation.
        if (token.IsCancellationRequested || !_pages.TryGetValue(start, out var page) ||
            page.Pending is not { } pending || pending.Token != token) return;
        pending.Dispose();
        page.Pending = null;
        page.Rows = result;
        page.Error = error;
        _changed();
    }

    private static void Cancel(Page page)
    {
        if (page.Pending is not { } pending) return;
        page.Pending = null;
        try { pending.Cancel(); }
        finally { pending.Dispose(); }
    }

    internal override void Invalidate()
    {
        _first = _last = -1;
        _cold.Clear();
        var previous = _pages.Values.ToArray();
        _pages.Clear();
        foreach (var page in previous) Cancel(page);
    }

    private void Closed(object? sender, EventArgs e)
    {
        Detach();
        _changed();
    }

    internal void Detach()
    {
        if (_owner is not null) _owner.Closed -= Closed;
        _owner = null;
        Invalidate();
    }
}
