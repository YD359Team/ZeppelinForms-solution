using Xunit;
using ZeppelinForms.Drawing;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Headless;
using ZeppelinForms.Skia;
using ZF_SharedLib;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class ShowcaseNavigationTests
{
    [Fact]
    public void TheFirstFrameQueuesTheGalleryWithoutReplacingAnExplicitPage()
    {
        var platform = new HeadlessPlatform();
        var form = new ExampleMainForm(showStartup: true);
        var window = platform.CreateWindow(form);
        try
        {
            form.UpdateLayout();
            FormRenderer.Render(form, new HeadlessGraphics());
            Assert.IsType<DrawingCanvas>(form.Content);
            platform.PumpAll();
            Assert.IsType<SplitView>(form.Content);
        }
        finally { window.Close(); }

        var direct = new ExampleMainForm(showStartup: true);
        var directWindow = platform.CreateWindow(direct);
        try
        {
            direct.UpdateLayout();
            FormRenderer.Render(direct, new HeadlessGraphics());
            Assert.True(direct.ShowPage("Drawing canvas"));
            var menu = Assert.IsType<SplitView>(direct.Content);
            platform.PumpAll();
            Assert.Same(menu, direct.Content);
            Assert.Single(Canvases(menu.Content));
        }
        finally { directWindow.Close(); }
    }

    [Fact]
    public void DrawingCanvasPresentsFramesAfterLeavingAndReenteringThePage()
    {
        var form = new ExampleMainForm();
        var window = new HeadlessPlatform().CreateWindow(form);
        using var bitmap = new SkiaSharp.SKBitmap(1200, 800);
        using var surface = new SkiaSharp.SKCanvas(bitmap);
        var graphics = new SkiaGraphics(surface);
        try
        {
            var menu = Assert.IsType<SplitView>(form.Content);
            void Open(string page)
            {
                Assert.True(form.ShowPage(page));
                form.UpdateLayout();
                form.Clock.Advance(TimeSpan.FromSeconds(1));
                FormRenderer.Render(form, graphics);
            }

            Open("Drawing canvas");
            var canvas = Assert.Single(Canvases(menu.Content));
            Assert.True(canvas.ActualSize.Width > 0);
            var profiler = Assert.IsType<ZeppelinForms.Diagnostics.FrameProfiler>(canvas.Profiler);
            long count = profiler.FrameCount;
            Assert.True(count > 0);
            Open("Buttons");
            Assert.Empty(Canvases(menu.Content));
            Open("Drawing canvas");
            Assert.Same(canvas, Assert.Single(Canvases(menu.Content)));
            Assert.True(profiler.FrameCount > count);
        }
        finally { window.Close(); }
    }

    private static IEnumerable<DrawingCanvas> Canvases(UIElement? element)
    {
        if (element is DrawingCanvas canvas) yield return canvas;
        if (element is WrapControl wrapper)
            foreach (var item in Canvases(wrapper.Child)) yield return item;
        if (element is PanelControl panel)
            foreach (var child in panel.Children)
                foreach (var item in Canvases(child)) yield return item;
    }
}
