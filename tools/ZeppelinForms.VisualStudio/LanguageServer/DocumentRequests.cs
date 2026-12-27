using System.Collections.Concurrent;

namespace ZeppelinForms.VisualStudio.LanguageServer;

/// <summary>Completion and hover share one server document. Keep the snapshot
/// in place through its response, without blocking requests for other files.</summary>
internal sealed class DocumentRequests(Func<Task> initialize)
{
    private sealed class Document
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int Version;
        internal string? Text;
    }

    private readonly ConcurrentDictionary<string, Document> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _startup = new(1, 1);
    private volatile bool _ready;

    private async Task EnsureReadyAsync(CancellationToken token)
    {
        if (_ready) return;

        await _startup.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_ready) return;
            await initialize().ConfigureAwait(false);
            _ready = true;
        }
        finally
        {
            _startup.Release();
        }
    }

    internal async Task<T> RequestAsync<T>(string path, string text, Func<int, Task> publish,
        Func<CancellationToken, Task<T>> request, CancellationToken token)
    {
        await EnsureReadyAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Document document = _documents.GetOrAdd(path, static _ => new Document());
        await document.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // The server has this version only after didOpen or didChange succeeds.
            if (!string.Equals(document.Text, text, StringComparison.Ordinal))
            {
                int version = document.Version + 1;
                await publish(version).ConfigureAwait(false);
                document.Version = version;
                document.Text = text;
            }

            token.ThrowIfCancellationRequested();
            return await request(token).ConfigureAwait(false);
        }
        finally
        {
            document.Gate.Release();
        }
    }
}
