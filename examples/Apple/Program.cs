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

internal sealed partial class Demo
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
        var panel = new DockPanel { Docking = Dock.Fill };
        var form = new Form
        {
            Title = "ZeppelinForms",
            FocusOnShow = false,
            Content = panel,
        };
#if !IOS
        form.AllowDrop = true;
        editor.AllowDrop = true;
        editor.DragOver += (_, e) => e.Effect = ZeppelinForms.Input.DragDrop.DragDropEffect.Copy;
        editor.Drop += (_, e) => editor.Text = e.Data.HasFiles ? string.Join(", ", e.Data.Files) : e.Data.Text ?? "";
        var open = new Button { Docking = Dock.Bottom, Text = "Open dialog" };
        open.Click += async (_, _) =>
        {
            var accept = new Button { Text = "Apply", Docking = Dock.Bottom };
            var field = new TextBox { Text = editor.Text, Docking = Dock.Top };
            var dialog = new Form
            {
                Title = "Edit text",
                Size = new(360, 120),
                CanResize = false,
                CanMinimize = false,
                Content = new DockPanel { Docking = Dock.Fill, Children = { field, accept } },
            };
            accept.Click += (_, _) => dialog.Accept(field.Text);
            var result = await dialog.ShowDialogAsync<string>(form);
            if (!form.Visible) return;
            if (result.TryGetValue(out var text)) editor.Text = text;
            editor.Focus();
        };
        // Dock the button before the fill child so it gets its own row.
        panel.Children.Add(open);
#endif
        panel.Children.Add(editor);
        panel.Children.Add(button);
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
#if IOS
                DispatchQueue.MainQueue.DispatchAsync(() =>
#else
                DispatchQueue.MainQueue.DispatchAsync(async () =>
#endif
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
                    try
                    {
                        await CheckDesktopAsync(form, editor);
                    }
                    catch (Exception error)
                    {
                        // An async exception crossing the AppKit callback can lose
                        // its managed stack trace in a native crash report.
                        Console.Error.WriteLine(error);
                        Environment.Exit(1);
                        return;
                    }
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
    private async Task CheckDesktopAsync(Form form, TextBox editor)
    {
        var original = Platform.GetNativeWindow(form) ?? throw new InvalidOperationException("Missing main window.");
        CheckDesktopInput(form);
        var second = new Form { Title = "Second" };
        int requests = 0, closed = 0;
        second.Closing += (_, e) => e.Cancel = ++requests == 1;
        second.Closed += (_, _) => closed++;
        second.Show(form);
        var other = Platform.GetNativeWindow(second);
        if (other is null || other == original || other.ParentWindow != original ||
            other.Title != "Second" || !other.IsVisible || Platform.View.Window != original)
            throw new InvalidOperationException("The forms did not get independent owned windows.");

        second.Title = "Updated";
        second.Opacity = 0.75f;
        second.Size = new(420, 260);
        if (other.Title != "Updated" || (double)other.AlphaValue != 0.75 ||
            other.ContentView?.Bounds.Width != 420 || other.ContentView?.Bounds.Height != 260)
            throw new InvalidOperationException("The desktop properties were not applied.");

        second.Hide();
        if (other.IsVisible || second.Visible || !Form.OpenForms.Contains(second) || closed != 0)
            throw new InvalidOperationException("Hiding the form destroyed it or left it visible.");
        second.Show();
        if (!other.IsVisible || other.ParentWindow != original || Platform.GetNativeWindow(second) != other)
            throw new InvalidOperationException("Showing the form lost its window or owner.");

        other.PerformClose(null);
        if (requests != 1 || closed != 0 || !other.IsVisible)
            throw new InvalidOperationException("A cancelled native close destroyed the form.");
        other.PerformClose(null);
        second.Close();
        if (requests != 2 || closed != 1 || Platform.GetNativeWindow(second) is not null ||
            Platform.GetNativeWindow(form) != original || form.OwnedForms.Count != 0)
            throw new InvalidOperationException("Closing a secondary window affected the wrong form.");

        editor.Focus();
        var before = editor.Text;
        var dialog = new Form { Title = "Modal" };
        var result = dialog.ShowDialogAsync<int>(form);
        var modal = Platform.GetNativeWindow(dialog);
        if (modal is null || modal.ParentWindow != original || form.IsActive)
            throw new InvalidOperationException("The dialog did not take ownership of input.");
        SendKey("x", 7);
        original.PerformClose(null);
        if (editor.Text != before || !original.IsVisible || result.IsCompleted)
            throw new InvalidOperationException("A modal owner accepted keyboard input or closed.");
        dialog.Accept(42);
        var answer = await result;
        if (!answer.IsAccepted || answer.Value != 42 || original.FirstResponder != Platform.View ||
            Platform.GetNativeWindow(dialog) is not null || form.OwnedForms.Count != 0)
            throw new InvalidOperationException("The dialog result or first responder was lost.");

        var cancel = new Form { Title = "Cancel" };
        var pending = cancel.ShowDialogAsync<int>(form);
        var native = Platform.GetNativeWindow(cancel) ?? throw new InvalidOperationException("Missing cancel dialog.");
        native.PerformClose(null);
        if ((await pending).IsAccepted || Platform.GetNativeWindow(cancel) is not null)
            throw new InvalidOperationException("Native close did not cancel the dialog.");
        var first = new Form { Title = "First" };
        var firstResult = first.ShowDialogAsync<int>(form);
        var sibling = new Form { Title = "Sibling" };
        var siblingResult = sibling.ShowDialogAsync<int>(form);
        first.Cancel();
        if ((await firstResult).IsAccepted || form.IsActive || siblingResult.IsCompleted)
            throw new InvalidOperationException("Closing a sibling released a modal owner.");

        var nested = new Form { Title = "Nested" };
        var nestedResult = nested.ShowDialogAsync<int>(sibling);
        var parent = Platform.GetNativeWindow(sibling) ?? throw new InvalidOperationException("Missing sibling.");
        var leaf = Platform.GetNativeWindow(nested) ?? throw new InvalidOperationException("Missing nested dialog.");
        original.MakeKeyAndOrderFront(null);
        original.PerformClose(null);
        parent.PerformClose(null);
        if (!original.IsVisible || !parent.IsVisible || leaf.ParentWindow != parent ||
            form.IsActive || sibling.IsActive || siblingResult.IsCompleted || nestedResult.IsCompleted)
            throw new InvalidOperationException("An ancestor accepted input during a nested dialog.");
        leaf.PerformClose(null);
        if ((await nestedResult).IsAccepted || parent.FirstResponder != parent.ContentView ||
            Platform.GetNativeWindow(nested) is not null)
            throw new InvalidOperationException("The nested dialog did not return focus to its parent.");
        sibling.Accept(17);
        var final = await siblingResult;
        if (!final.IsAccepted || final.Value != 17 || original.FirstResponder != Platform.View ||
            form.OwnedForms.Count != 0 || Platform.GetNativeWindow(sibling) is not null)
            throw new InvalidOperationException("The last dialog did not release its owner.");
        Console.WriteLine("ZF_MACOS_OWNERS_DIALOGS_OK");
    }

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
