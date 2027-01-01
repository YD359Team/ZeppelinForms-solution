using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class FormOwnerTests
{
    private static Form CreateMain()
    {
        var platform = new HeadlessPlatform();
        var main = new Form { Size = new Size(400, 300) };

        platform.CreateWindow(main);
        main.Show();

        return main;
    }

    [Fact]
    public void ShowWithOwnerCreatesTheWindowAndLinksBoth()
    {
        Form main = CreateMain();
        var palette = new Form { Size = new Size(200, 300) };

        palette.Show(main);

        Assert.NotNull(palette.PlatformWindow);
        Assert.Same(main, palette.Owner);
        Assert.Equal([palette], main.OwnedForms);
    }

    [Fact]
    public void ClosingTheOwnerClosesWhatItOwns()
    {
        Form main = CreateMain();
        var palette = new Form { Size = new Size(200, 300) };
        bool paletteClosed = false;

        palette.Closed += (_, _) => paletteClosed = true;
        palette.Show(main);

        main.Close();

        Assert.True(paletteClosed);
        Assert.Empty(main.OwnedForms);
    }

    [Fact]
    public void ClosedFormLeavesItsOwner()
    {
        Form main = CreateMain();
        var palette = new Form { Size = new Size(200, 300) };

        palette.Show(main);
        palette.Close();

        Assert.Null(palette.Owner);
        Assert.Empty(main.OwnedForms);
    }

    [Fact]
    public void FormCanOwnNeitherItselfNorItsOwner()
    {
        Form main = CreateMain();
        var palette = new Form { Size = new Size(200, 300) };

        palette.Show(main);

        Assert.Throws<ArgumentException>(() => main.Show(main));
        Assert.Throws<ArgumentException>(() => main.Show(palette));
    }

    [Fact]
    public async Task DialogBelongsToItsOwnerWhileOpen()
    {
        Form main = CreateMain();
        var dialog = new Form { Size = new Size(200, 120) };

        Task<DialogResult<object>> shown = dialog.ShowDialogAsync<object>(main);

        Assert.Same(main, dialog.Owner);

        dialog.Cancel();
        await shown;

        Assert.Null(dialog.Owner);
    }

    [Fact]
    public async Task ADialogEnablesItsOwnerBeforeItsWindowGoes()
    {
        Form main = CreateMain();
        var ownerWindow = (HeadlessWindow)main.PlatformWindow!;
        var dialog = new Form { Size = new Size(200, 120) };

        bool? enabledAtClose = null;
        dialog.Closed += (_, _) => enabledAtClose = ownerWindow.IsEnabled;

        Task<DialogResult<object>> shown = dialog.ShowDialogAsync<object>(main);
        Assert.False(ownerWindow.IsEnabled);

        // Windows gives the activation to the next window that can take it as a window
        // is destroyed: a disabled owner can't, and another application's window came up
        dialog.Accept();
        await shown;

        Assert.True(enabledAtClose);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyTheLastDialogReleasesItsOwner(bool closeFirst)
    {
        Form main = CreateMain();
        var window = (HeadlessWindow)main.PlatformWindow!;
        var first = new Form();
        var second = new Form();
        try
        {
            var a = first.ShowDialogAsync<int>(main);
            var b = second.ShowDialogAsync<int>(main);
            var closing = closeFirst ? first : second;
            bool? enabledAtClose = null;
            closing.Closed += (_, _) => enabledAtClose = window.IsEnabled;
            closing.Cancel();
            Assert.False((await (closeFirst ? a : b)).IsAccepted);
            Assert.False(enabledAtClose);
            Assert.False(window.IsEnabled);
            var remaining = closeFirst ? second : first;
            Assert.Same(remaining, Assert.Single(main.OwnedForms));
            remaining.Accept(17);
            Assert.Equal(17, (await (closeFirst ? b : a)).Value);
            Assert.True(window.IsEnabled);
        }
        finally { main.Close(); }
    }

    [Fact]
    public async Task InvalidDialogOwnersAndRepeatedShowsLeaveTheOriginalResultIntact()
    {
        Form main = CreateMain();
        var dialog = new Form();
        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() => main.ShowDialogAsync<int>(main));
            var result = dialog.ShowDialogAsync<int>(main);
            await Assert.ThrowsAsync<ArgumentException>(() => main.ShowDialogAsync<int>(dialog));
            await Assert.ThrowsAsync<InvalidOperationException>(() => dialog.ShowDialogAsync<int>(main));
            Assert.Same(dialog, Assert.Single(main.OwnedForms));
            dialog.Accept(42);
            Assert.Equal(42, (await result).Value);
        }
        finally { main.Close(); }
    }

    [Fact]
    public async Task ADialogKeptOpenKeepsItsOwnerDisabled()
    {
        Form main = CreateMain();
        var ownerWindow = (HeadlessWindow)main.PlatformWindow!;
        var dialog = new Form { Size = new Size(200, 120) };

        dialog.Closing += (_, e) => e.Cancel = true;

        _ = dialog.ShowDialogAsync<object>(main);
        dialog.Accept();

        Assert.False(ownerWindow.IsEnabled);
    }
}