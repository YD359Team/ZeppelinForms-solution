using System.Runtime.CompilerServices;
using SkiaSharp;
using ZeppelinForms.Drawing;
using ZeppelinForms.Skia;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Tree;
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

        var button = new Button { Name = "library", Text = "Library", Docking = Dock.Fill, Padding = new Thickness(8) };
        var form = new Form { Size = new Size(800, 600), Content = new DockPanel { Docking = Dock.Fill, Name = "main", Children = { button } } };
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var platform = new HeadlessPlatform();
        SkiaGraphicsBackend.Instance.Register();
        var window = platform.CreateWindow(form);
        try
        {
            new Smoke.StateProbe().Check();
            Console.WriteLine("NativeAOT component state and compiled two-way ZFML passed.");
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
            var toolbar = form.Overlays.OfType<StackPanel>().Single();
            var toggle = toolbar.Children.OfType<Button>().Single(item => item.Text == "Tree");
            var point = toggle.GetAbsolutePosition();
            HeadlessInput.Click(form, point.X + 10, point.Y + 10);
            form.UpdateLayout();
            var tree = form.Overlays.OfType<TreeView>().Single();
            if (tree.SelectedNode?.Content != button)
                throw new InvalidOperationException("Tree did not reveal the picked element.");
            grid.Filter = "@local";
            form.UpdateLayout();
            if (grid.Children.OfType<StackPanel>().Single().Children.Count == 0)
                throw new InvalidOperationException("Native property source filter returned no rows.");
            Console.WriteLine("NativeAOT inspector tree and property source filter passed.");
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
