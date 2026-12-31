using ZeppelinForms;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;
#if ZF_WIN32
using DesktopPlatform = ZeppelinForms.Windows.WindowsPlatform;
#else
using DesktopPlatform = ZeppelinForms.Linux.X11Platform;
#endif

internal static class DesktopSmoke
{
    internal static void Run()
    {
        var platform = new DesktopPlatform();
        var form = new Form { Title = "NativeAOT", Size = new Size(480, 320) };
        int shown = 0, closed = 0;
        form.Shown += (_, _) =>
        {
            shown++;
#if ZF_WIN32
            // Register, revoke and register again. Closing revokes the final target.
            form.AllowDrop = true;
            form.AllowDrop = false;
            form.AllowDrop = true;
#endif
        };
        form.Closed += (_, _) => closed++;
        var probe = new PaintProbe(form) { Docking = Dock.Fill };
        form.Content = probe;
        new App(platform) { MainForm = form }.Run();
        if (shown != 1 || !probe.Painted || closed != 1 || Form.OpenForms.Contains(form))
            throw new InvalidOperationException($"Window lifecycle failed. Shown={shown}, painted={probe.Painted}, closed={closed}");
        Console.WriteLine($"NativeAOT {platform.GetType().Name} window painted and closed.");
    }

    private sealed class PaintProbe(Form form) : DecoratedControl
    {
        internal bool Painted { get; private set; }

        protected override Size MeasureOverride(Size availableSize) => new Size(120, 60);

        protected override void DrawContent(Graphics g)
        {
            if (ActualSize.Width <= 0 || ActualSize.Height <= 0) return;
            g.FillRectangle(ContentBounds, Colors.Red);
            if (Painted) return;
            Painted = true;
            // Close after the native paint callback has returned and the event loop dispatches.
            form.BeginInvoke(form.Close);
        }
    }
}
