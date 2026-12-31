using System.Runtime.CompilerServices;
using SkiaSharp;
using ZeppelinForms.Drawing;
using ZeppelinForms.Skia;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (RuntimeFeature.IsDynamicCodeSupported)
            throw new InvalidOperationException("Run the published native executable.");

        if (args is ["--desktop"])
        {
            DesktopSmoke.Run();
            return;
        }

        var button = new Button { Text = "Library", Docking = Dock.Fill };
        var form = new Form { Size = new Size(800, 600), Content = button };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var platform = new HeadlessPlatform();
        SkiaGraphicsBackend.Instance.Register();
        var window = platform.CreateWindow(form);
        try
        {
            form.UpdateLayout();
            HeadlessInput.Click(form, 100, 100);
            if (clicks != 1) throw new InvalidOperationException("Button click failed.");
            HeadlessInput.PressKey(form, Key.F12);
            form.UpdateLayout();
            HeadlessInput.Click(form, 100, 100);
            form.UpdateLayout();
            var grid = form.Overlays.OfType<PropertyGrid>().Single();
            if (grid.SelectedObject != button || !grid.IsVisible)
                throw new InvalidOperationException("Inspector selection failed.");
            using var surface = SKSurface.Create(new SKImageInfo(800, 600));
            FormRenderer.Render(form, new SkiaGraphics(surface.Canvas));
            using var frame = surface.Snapshot();
            using var png = frame.Encode(SKEncodedImageFormat.Png, 100);
            if (png.Size <= 0) throw new InvalidOperationException("Empty inspector frame.");
            File.WriteAllBytes("inspector.png", png.ToArray());
            HeadlessInput.PressKey(form, Key.F12);
            if (form.IsInspectorEnabled || form.InspectedElement is not null)
                throw new InvalidOperationException("Inspector did not close.");
        }
        finally { window.Close(); }
        Console.WriteLine("NativeAOT controls, inspector and Skia rendering passed.");
    }
}
