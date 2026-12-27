using System.Diagnostics;
using System.IO.Pipes;

namespace ZeppelinForms.VisualStudio;

/// <summary>Wait for the preview host on .NET Framework, where Process has
/// no WaitForExitAsync. The caller owns the pipe and process on every path.</summary>
internal static class PreviewStartup
{
    internal static async Task WaitAsync(NamedPipeServerStream pipe, Process process,
        TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnExit(object? sender, EventArgs args) => exited.TrySetResult(true);

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        process.Exited += OnExit;
        try
        {
            process.EnableRaisingEvents = true;
            if (process.HasExited) exited.TrySetResult(true);

            Task connected = pipe.WaitForConnectionAsync(lifetime.Token);
            Task deadline = Task.Delay(timeout, lifetime.Token);
            Task finished = await Task.WhenAny(exited.Task, connected, deadline).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (finished == exited.Task)
                throw new InvalidOperationException(
                    $"The previewer's host exited with code {process.ExitCode} before connecting. See the ZeppelinForms output pane.");
            if (finished == deadline)
                throw new TimeoutException("The previewer's host did not connect in time.");

            // Observe a failed pipe operation before handing the stream to the reader.
            await connected.ConfigureAwait(false);
        }
        finally
        {
            process.Exited -= OnExit;
            lifetime.Cancel();
        }
    }
}
