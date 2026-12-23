namespace ZeppelinForms.LanguageServer;

// Checking cancellation and sending the notification must be atomic with
// respect to closing a file. Otherwise a stale result can follow the clear.
internal sealed class PendingDiagnostics
{
    private readonly Dictionary<string, CancellationTokenSource> _jobs =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Lock _sync = new();

    internal CancellationTokenSource Begin(string path)
    {
        lock (_sync)
        {
            if (_jobs.Remove(path, out var previous)) previous.Cancel();
            return _jobs[path] = new CancellationTokenSource();
        }
    }

    internal void Publish(string path, CancellationTokenSource job, Action send)
    {
        lock (_sync)
            if (_jobs.GetValueOrDefault(path) == job) send();
    }

    internal void Finish(string path, CancellationTokenSource job)
    {
        lock (_sync)
        {
            if (_jobs.GetValueOrDefault(path) == job) _jobs.Remove(path);
        }
        job.Dispose();
    }

    internal void Cancel(string path)
    {
        lock (_sync)
            if (_jobs.Remove(path, out var job)) job.Cancel();
    }

    internal void CancelAll()
    {
        lock (_sync)
        {
            foreach (var job in _jobs.Values) job.Cancel();
            _jobs.Clear();
        }
    }
}
