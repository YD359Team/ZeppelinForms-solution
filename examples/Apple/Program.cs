using CoreFoundation;
using Foundation;
using ZeppelinForms;
using ZeppelinForms.Apple;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Enums;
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
    internal ApplePlatform Platform { get; } = new();

    internal void Start()
    {
        var button = new Button { Text = "Click or tap", Docking = Dock.Fill };
        int clicks = 0;
        button.Click += (_, _) => button.Text = $"Clicks: {++clicks}";
        var form = new Form { Title = "ZeppelinForms", Content = button };
        var app = new App(Platform) { MainForm = form };

        if (Environment.GetEnvironmentVariable("ZF_APPLE_SMOKE") == "1")
        {
            bool scheduled = false;
            int closed = 0;
            form.Closed += (_, _) => closed++;
            // The host subscribes before the sample. Wait for an actual paint
            // with a laid-out form, then close outside the drawing callback.
            Platform.View.PaintSurface += (_, frame) =>
            {
                if (scheduled || frame.Info.Width <= 0 || frame.Info.Height <= 0 ||
                    form.ClientSize.Width <= 0 || form.ClientSize.Height <= 0) return;

                scheduled = true;
                DispatchQueue.MainQueue.DispatchAsync(() =>
                {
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
        Window.MakeKeyAndVisible();
        _demo.Start();
    }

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
    private NSWindow? _window;

    public override void DidFinishLaunching(NSNotification notification)
    {
        _demo = new Demo();
        _window = new NSWindow(new CGRect(100, 100, 640, 400),
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Resizable,
            NSBackingStore.Buffered, false)
        {
            Title = "ZeppelinForms",
            ContentView = _demo.Platform.View,
        };
        _window.WillClose += (_, _) => _demo.Platform.Exit();
        _window.Center();
        _window.MakeKeyAndOrderFront(null);
        _demo.Start();
    }

    public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;
}
#endif
