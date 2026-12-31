using CoreFoundation;
using Foundation;
using ZeppelinForms;
using ZeppelinForms.Apple;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Headless;
#if IOS
using UIKit;
#else
using AppKit;
using CoreGraphics;
#endif

namespace AppleDemo;

internal static class Program
{
    private static void Main(string[] args)
    {
#if IOS
        UIApplication.Main(args, null, typeof(AppDelegate));
#else
        NSApplication.Init();
        var app = NSApplication.SharedApplication;
        var controller = new AppDelegate();
        app.Delegate = controller;
        app.Run();
        GC.KeepAlive(controller);
#endif
    }
}

internal sealed class Demo
{
#if IOS
    internal ApplePlatform Platform { get; } = new();
#else
    internal ApplePlatform Platform { get; } = ApplePlatform.CreateDesktop();
#endif

    internal void Start()
    {
        var button = new Button { Text = "Click or tap", Docking = Dock.Fill };
        int clicks = 0;
        button.Click += (_, _) => button.Text = $"Clicks: {++clicks}";
        var editor = new TextBox { Docking = Dock.Top, Watermark = "Type here" };
        var form = new Form
        {
            Title = "ZeppelinForms",
            FocusOnShow = false,
            Content = new DockPanel { Docking = Dock.Fill, Children = { editor, button } },
        };
        var app = new App(Platform) { MainForm = form };

        if (Environment.GetEnvironmentVariable("ZF_APPLE_SMOKE") == "1")
        {
            bool scheduled = false;
            bool resumed = false;
            int closed = 0;
            form.Closed += (_, _) => closed++;
            // The host subscribes before the sample. Wait for an actual paint
            // with a laid-out form, then exercise the host outside the drawing callback.
            Platform.View.PaintSurface += (_, frame) =>
            {
                if (scheduled || frame.Info.Width <= 0 || frame.Info.Height <= 0 ||
                    form.ClientSize.Width <= 0 || form.ClientSize.Height <= 0) return;

                scheduled = true;
                DispatchQueue.MainQueue.DispatchAsync(() =>
                {
                    if (!resumed)
                    {
                        CheckActivation(form, button, () => clicks);
                        resumed = true;
                        scheduled = false;
                        Platform.SetVisible(true);
                        return;
                    }

                    if (!form.IsActive)
                        throw new InvalidOperationException("The restored form is inactive.");

                    CheckKeyboard(editor, button);
#if !IOS
                    var original = Platform.GetNativeWindow(form);
                    var second = new Form { Title = "Second" };
                    var secondary = Platform.CreateWindow(second);
                    secondary.Show();
                    var other = Platform.GetNativeWindow(second);
                    if (original is null || other is null || other == original ||
                        other.Title != "Second" || !other.IsVisible || Platform.View.Window != original)
                        throw new InvalidOperationException("The forms did not get independent windows.");
                    other.Close();
                    secondary.Close();
                    if (closed != 0 || Platform.GetNativeWindow(second) is not null ||
                        Platform.GetNativeWindow(form) != original)
                        throw new InvalidOperationException("Closing a secondary window affected the wrong form.");
#endif
                    Platform.Exit();
                    Platform.Exit();
                    if (closed != 1 || Form.OpenForms.Contains(form))
                        throw new InvalidOperationException("The form did not close exactly once.");

                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "zf-apple-ok"), "ZF_APPLE_OK");
                });
            };
        }
        app.Run();
    }

    private void CheckKeyboard(TextBox editor, Button button)
    {
        if (!editor.Focus()) throw new InvalidOperationException("The text box did not take focus.");
#if IOS
        if (!Platform.View.MultipleTouchEnabled)
            throw new InvalidOperationException("The view does not accept simultaneous contacts.");
        var keyboard = (IUIKeyInput)Platform.View;
        if (!Platform.View.IsFirstResponder || keyboard.HasText)
            throw new InvalidOperationException("The empty field did not acquire the iOS keyboard.");
        keyboard.InsertText("Я🚀");
        keyboard.DeleteBackward();
#else
        if (!Platform.View.TrackingAreas().Any())
            throw new InvalidOperationException("No tracking area was installed for hover.");
        if (!Platform.View.Window!.MakeFirstResponder(Platform.View))
            throw new InvalidOperationException("The canvas did not take keyboard focus.");
        SendKey("Я", 6);
        SendKey("🚀", 0);
        SendKey("\b", 51);
#endif
        if (editor.Text != "Я") throw new InvalidOperationException("Backspace split a character.");
        Platform.SetActive(false);
#if IOS
        keyboard.InsertText("x");
#else
        SendKey("x", 7);
#endif
        Platform.SetActive(true);
        if (editor.Text != "Я") throw new InvalidOperationException("An inactive view accepted input.");
#if IOS
        keyboard.InsertText("!");
        if (!keyboard.HasText) throw new InvalidOperationException("The keyboard did not resume.");
#else
        SendKey("\uF702", 123);
        SendKey("\uF703", 124);
        SendKey("!", 18);
#endif
        if (editor.Text != "Я!") throw new InvalidOperationException("Text input failed after activation.");
        Platform.SetVisible(false);
#if IOS
        if (Platform.View.IsFirstResponder)
            throw new InvalidOperationException("The hidden form retained keyboard focus.");
        keyboard.DeleteBackward();
#else
        SendKey("x", 7);
#endif
        Platform.SetVisible(true);
#if IOS
        if (!Platform.View.IsFirstResponder)
            throw new InvalidOperationException("The restored field did not recover its keyboard.");
#endif
        if (editor.Text != "Я!")
            throw new InvalidOperationException("Hiding the view changed text or lost focus.");
        button.Focus();
#if IOS
        if (Platform.View.IsFirstResponder) throw new InvalidOperationException("The keyboard stayed open.");
#endif
    }

#if !IOS
    private void SendKey(string text, ushort code)
    {
        using var down = NSEvent.KeyEvent(NSEventType.KeyDown, CGPoint.Empty, 0, 0,
            IntPtr.Zero, null, text, text, false, code);
        using var up = NSEvent.KeyEvent(NSEventType.KeyUp, CGPoint.Empty, 0, 0,
            IntPtr.Zero, null, text, text, false, code);
        Platform.View.KeyDown(down);
        Platform.View.KeyUp(up);
    }
#endif

    private void CheckActivation(Form form, Button button, Func<int> clicks)
    {
        Platform.SetActive(true);
        int canceled = 0, deactivated = 0;
        button.PointerCanceled += (_, _) => canceled++;
        form.Deactivated += (_, _) => deactivated++;

        float x = form.ClientSize.Width / 2;
        float y = form.ClientSize.Height / 2;
        HeadlessInput.TouchDown(form, 0, x, y);
        Platform.SetActive(false);
        Platform.SetActive(false);
        HeadlessInput.TouchUp(form, 0, x, y);
        if (form.IsActive || canceled != 1 || deactivated != 1 || clicks() != 0)
            throw new InvalidOperationException("Focus loss did not cancel the press exactly once.");

        Platform.SetActive(true);
        HeadlessInput.Tap(form, x, y);
        if (!form.IsActive || clicks() != 1)
            throw new InvalidOperationException("The first tap after reactivation failed.");

        Platform.SetVisible(false);
        if (form.IsActive || deactivated != 2)
            throw new InvalidOperationException("The hidden form stayed active.");
    }
}

#if IOS
[Register("AppDelegate")]
public sealed class AppDelegate : UIApplicationDelegate
{
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIWindowSceneDelegate
{
    private Demo? _demo;
    public override UIWindow? Window { get; set; }

    public override void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        if (scene is not UIWindowScene windowScene) return;
        _demo = new Demo();
        var controller = new UIViewController { View = _demo.Platform.View };
        Window = new UIWindow(windowScene) { RootViewController = controller };
        _demo.Platform.SetActive(scene.ActivationState == UISceneActivationState.ForegroundActive);
        Window.MakeKeyAndVisible();
        _demo.Start();
    }

    public override void DidBecomeActive(UIScene scene) => _demo?.Platform.SetActive(true);
    public override void WillResignActive(UIScene scene) => _demo?.Platform.SetActive(false);
    public override void DidEnterBackground(UIScene scene) => _demo?.Platform.SetVisible(false);
    public override void WillEnterForeground(UIScene scene) => _demo?.Platform.SetVisible(true);

    public override void DidDisconnect(UIScene scene)
    {
        _demo?.Platform.Exit();
        _demo = null;
        Window = null;
    }
}
#else
[Register("AppDelegate")]
public sealed class AppDelegate : NSApplicationDelegate
{
    private Demo? _demo;

    public override void DidFinishLaunching(NSNotification notification)
    {
        _demo = new Demo();
        _demo.Start();
    }

    public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;
}
#endif
