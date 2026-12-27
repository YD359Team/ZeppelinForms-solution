using Xunit;
using ZeppelinForms.VisualStudio.LanguageServer;

namespace ZeppelinForms.UnitTests;

public sealed class DocumentRequestTests
{
    [Fact]
    public async Task HoverKeepsItsSnapshotUntilTheReplyWhileOtherFilesCanComplete()
    {
        var token = TestContext.Current.CancellationToken;
        int starts = 0;
        var requests = new DocumentRequests(() =>
        {
            starts++;
            return Task.CompletedTask;
        });
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var versions = new List<int>();
        Task Publish(int version)
        {
            versions.Add(version);
            return Task.CompletedTask;
        }

        Task<string> hover = requests.RequestAsync("view.zfml", "first", Publish, _ => reply.Task, token);
        Task<string> completion = requests.RequestAsync("VIEW.zfml", "next", Publish, _ => Task.FromResult("next"), token);
        Task<string> other = requests.RequestAsync("other.zfml", "other", _ => Task.CompletedTask,
            _ => Task.FromResult("other"), token);

        Assert.True(other.IsCompletedSuccessfully);
        Assert.Equal("other", await other);
        Assert.False(completion.IsCompleted);
        Assert.Equal(new[] { 1 }, versions);
        reply.SetResult("first");
        Assert.Equal("first", await hover);
        Assert.Equal("next", await completion);
        await requests.RequestAsync("view.zfml", "next", Publish, _ => Task.FromResult("again"), token);
        Assert.Equal(new[] { 1, 2 }, versions);
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task CancelledWaitersDoNotPublishAndFailedChangesCanBeRetried()
    {
        var token = TestContext.Current.CancellationToken;
        var requests = new DocumentRequests(() => Task.CompletedTask);
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> first = requests.RequestAsync("app.zss", "a", _ => Task.CompletedTask, _ => reply.Task, token);
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<bool> waiting = requests.RequestAsync("app.zss", "b", _ => throw new InvalidOperationException(),
            _ => Task.FromResult(true), cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        reply.SetResult(true);
        await first;

        await Assert.ThrowsAsync<IOException>(() => requests.RequestAsync("app.zss", "b",
            _ => Task.FromException(new IOException()), _ => Task.FromResult(false), token));

        int published = 0;
        await requests.RequestAsync("app.zss", "b", version =>
        {
            published = version;
            return Task.CompletedTask;
        }, _ => Task.FromResult(true), token);
        Assert.Equal(2, published);
    }
}
