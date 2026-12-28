using Xunit;
using ZeppelinForms.Android;
using ZeppelinForms.Animation;
using ZeppelinForms.Forms;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

// Pausing a host enumerates Form.OpenForms, shared with the other window tests.
[Collection("Platform")]
public sealed class ActivityLifetimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyExplicitExitFinishesTheActivityEvenWhenClosingADialogCallsExit(bool explicitExit)
    {
        var platform = new HeadlessPlatform();
        List<IPlatformWindow> layers = [];
        List<string> calls = [];
        var lifetime = new ActivityLifetime(layers, () => calls.Add("detach"));

        IPlatformWindow Add(string name)
        {
            var form = new Form();
            var window = platform.CreateWindow(form);
            layers.Add(window);
            form.Closed += (_, _) =>
            {
                layers.Remove(window);
                calls.Add(name);
            };
            return window;
        }

        void Finish() => calls.Add("finish");

        Add("main");
        var sibling = Add("sibling");
        var dialog = new Form();
        var top = platform.CreateWindow(dialog);
        layers.Add(top);
        dialog.Closed += (_, _) =>
        {
            layers.Remove(top);
            calls.Add("dialog");
            lifetime.End(Finish);
            sibling.Close();
        };

        if (explicitExit) lifetime.End(Finish);
        else lifetime.End();
        lifetime.End();

        Assert.Empty(layers);
        List<string> expected = ["detach", "dialog", "sibling", "main"];
        if (explicitExit) expected.Add("finish");
        Assert.Equal(expected, calls);
    }

    [Fact]
    public void PausingAndResumingOneHostLeavesTheOtherHostsFramesAlone()
    {
        var first = new HeadlessPlatform();
        var second = new HeadlessPlatform();
        var a = new Lifecycle();
        var b = new Lifecycle();
        App.AttachLifecycle(first, a);
        App.AttachLifecycle(second, b);

        var main = new Form();
        var other = new Form();
        var one = (HeadlessWindow)first.CreateWindow(main);
        var two = (HeadlessWindow)second.CreateWindow(other);
        try
        {
            main.AddAnimation(new AnimationProbe());
            other.AddAnimation(new AnimationProbe());
            Assert.True(one.Frames.IsRunning);
            Assert.True(two.Frames.IsRunning);

            a.Pause();
            Assert.False(one.Frames.IsRunning);
            Assert.True(two.Frames.IsRunning);

            b.Pause();
            a.Resume();
            Assert.True(one.Frames.IsRunning);
            Assert.False(two.Frames.IsRunning);
        }
        finally
        {
            one.Close();
            two.Close();
        }
    }

    private sealed class Lifecycle : IAppLifecycle
    {
        public event EventHandler? Paused;
        public event EventHandler? Resumed;
        public event EventHandler? Saving { add { } remove { } }

        public void Pause() => Paused?.Invoke(this, EventArgs.Empty);
        public void Resume() => Resumed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class AnimationProbe : IAnimation
    {
        public object Target => this;
        public string Key => "probe";
        public bool Advance(TimeSpan elapsed) => true;
        public void Cancel(bool applyFinalValue) { }
    }
}
