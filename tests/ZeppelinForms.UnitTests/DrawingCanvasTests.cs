using System.Diagnostics;
using Xunit;
using ZeppelinForms.Diagnostics;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class DrawingCanvasTests
{
    private static Form Host(DrawingCanvas canvas)
    {
        var form = new Form { Size = new Size(320, 180), Content = canvas };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();
        FormRenderer.Render(form, new HeadlessGraphics());
        form.TakeDirtyRegion();
        return form;
    }

    [Fact]
    public void StaticLayerReplaysPixelsAndRecoversAfterAnInterruptedCapture()
    {
        var canvas = new DrawingCanvas();
        Form form = Host(canvas);
        using var bitmap = new SkiaSharp.SKBitmap(320, 180);
        using var surface = new SkiaSharp.SKCanvas(bitmap);
        var graphics = new ZeppelinForms.Skia.SkiaGraphics(surface);
        int backgrounds = 0, foregrounds = 0;
        try
        {
            canvas.PaintStatic += (_, e) =>
            {
                if (++backgrounds == 1) throw new InvalidOperationException();
                e.Graphics.FillRectangle(e.Bounds, Colors.White);
            };
            canvas.Paint += (_, _) => foregrounds++;
            Assert.Throws<InvalidOperationException>(() => canvas.Draw(graphics));
            canvas.Draw(graphics);
            surface.Clear(SkiaSharp.SKColors.Black);
            canvas.RequestRedraw();
            canvas.Draw(graphics);
            Assert.Equal(SkiaSharp.SKColors.White, bitmap.GetPixel(10, 10));
            Assert.Equal(2, backgrounds);
            Assert.Equal(2, foregrounds);
            canvas.InvalidateStaticLayer();
            canvas.Draw(graphics);
            Assert.Equal(3, backgrounds);
            canvas.Draw(new HeadlessGraphics());
            canvas.Draw(new HeadlessGraphics());
            Assert.Equal(5, backgrounds);
        }
        finally { canvas.InvalidateStaticLayer(); form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void PanelRestoresClipAfterHistoryWrapAndReset()
    {
        var profiler = new FrameProfiler();
        var canvas = new DrawingCanvas();
        Form form = Host(canvas);
        try
        {
            var recorder = new Recorder();
            for (int i = 0; i < 250; i++) profiler.Record(i * Stopwatch.Frequency / 60);
            profiler.DrawPanel(recorder, canvas.ContentBounds, canvas.EffectiveFont);
            Assert.Equal(canvas.ContentBounds, recorder.Clip);
            Assert.Equal(0, recorder.Depth);
            Assert.Equal(250L, profiler.FrameCount);
            profiler.Reset();
            profiler.DrawPanel(recorder, canvas.ContentBounds, canvas.EffectiveFont);
            Assert.Equal(0, recorder.Depth);
            Assert.Equal(0L, profiler.FrameCount);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void LocalDamageIsClippedToTheContentAndDoesNotStartATimer()
    {
        var canvas = new DrawingCanvas { Padding = new Thickness(5) };
        Form form = Host(canvas);
        try
        {
            Assert.False(form.PlatformWindow!.Frames.IsRunning);
            var bounds = canvas.ContentBounds;
            Point origin = canvas.GetAbsolutePosition();
            canvas.RequestRedraw(new Rectangle(bounds.X - 5, bounds.Y - 5, 15, 15));
            Assert.Equal(new Rectangle(origin.X + bounds.X, origin.Y + bounds.Y, 10, 10), form.TakeDirtyRegion());
            canvas.RequestRedraw(new Rectangle(-100, -100, 1, 1));
            Assert.Null(form.TakeDirtyRegion());
            canvas.RequestRedraw();
            Assert.NotNull(form.TakeDirtyRegion());
            Assert.False(form.PlatformWindow.Frames.IsRunning);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ScheduledPaintingSkipsIntermediateTicksAndPausesWhenHidden()
    {
        var canvas = new DrawingCanvas { FramesPerSecond = 30 };
        Form form = Host(canvas);
        try
        {
            var driver = form.PlatformWindow!.Frames;
            Assert.True(driver.IsRunning);
            int paints = 0;
            for (int i = 0; i < 100; i++)
            {
                form.Clock.Advance(TimeSpan.FromMilliseconds(10));
                if (form.TakeDirtyRegion() is not null) paints++;
            }
            Assert.Equal(30, paints);
            canvas.IsVisible = false;
            Assert.False(driver.IsRunning);
            canvas.IsVisible = true;
            form.UpdateLayout();
            form.ReviewFrames();
            Assert.True(driver.IsRunning);
            canvas.FramesPerSecond = 0;
            Assert.False(driver.IsRunning);
            canvas.FramesPerSecond = 60;
            Assert.True(driver.IsRunning);
            form.Content = null;
            Assert.False(driver.IsRunning);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void DrawingStateIsRestoredWhenTheCallbackThrows()
    {
        var canvas = new DrawingCanvas();
        Form form = Host(canvas);
        try
        {
            var recorder = new Recorder();
            canvas.Paint += (_, e) =>
            {
                Assert.Same(recorder, e.Graphics);
                Assert.Equal(canvas.ContentBounds, e.Bounds);
                Assert.Equal(e.Bounds, recorder.Clip);
                throw new InvalidOperationException();
            };
            Assert.Throws<InvalidOperationException>(() => canvas.Draw(recorder));
            Assert.Equal(0, recorder.Depth);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RepaintingTheSecondViewportDoesNotDrawTheFirst()
    {
        var left = new DrawingCanvas();
        var right = new DrawingCanvas();
        var split = new SplitContainer { First = left, Second = right };
        var form = new Form { Size = new Size(800, 360), Content = split };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            var g = new HeadlessGraphics();
            FormRenderer.Render(form, g);
            form.TakeDirtyRegion();
            int leftPaints = 0, rightPaints = 0;
            left.Paint += (_, _) => leftPaints++;
            right.Paint += (_, _) => rightPaints++;
            right.RequestRedraw(right.ContentBounds);
            Rectangle? region = form.TakeDirtyRegion();
            Assert.NotNull(region);
            FormRenderer.Render(form, g, clip: region);
            Assert.Equal(0, leftPaints);
            Assert.Equal(1, rightPaints);
            FormRenderer.Render(form, g);
            Assert.Equal(1, leftPaints);
            Assert.Equal(2, rightPaints);
        }
        finally { window.Close(); }
    }

    private sealed class Recorder : HeadlessGraphics
    {
        public int Depth { get; private set; }
        public Rectangle Clip { get; private set; }
        public override void Save() => Depth++;
        public override void Restore() => Depth--;
        public override void ClipRect(Rectangle bounds) => Clip = bounds;
    }

    [Fact]
    public void FormAndCanvasMeasureOnlyCompletedDrawsWhileEnabled()
    {
        var canvas = new DrawingCanvas();
        Form form = Host(canvas);
        try
        {
            var outer = form.Profiler = new FrameProfiler();
            var inner = canvas.Profiler = new FrameProfiler();
            byte[]? buffer = null;
            canvas.Paint += (_, _) => buffer = new byte[512];
            FormRenderer.Render(form, new HeadlessGraphics());
            Assert.NotNull(buffer);
            Assert.Equal(1L, inner.FrameCount);
            Assert.Equal(1L, outer.FrameCount);
            Assert.True(inner.LastAllocatedBytes >= 512);
            Assert.True(outer.LastAllocatedBytes >= inner.LastAllocatedBytes);
            Assert.Equal(TimeSpan.Zero, inner.LastLayoutTime);
            canvas.Profiler = null;
            FormRenderer.Render(form, new HeadlessGraphics());
            Assert.Equal(1L, inner.FrameCount);
            Assert.Equal(2L, outer.FrameCount);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void FrameRateCountsIntervalsAndCanBeReset()
    {
        var profiler = new FrameProfiler();
        for (int i = 0; i <= 30; i++) profiler.Record(i * Stopwatch.Frequency / 60);
        Assert.Equal(60d, profiler.FramesPerSecond, 3);
        profiler.Reset();
        Assert.Equal(0L, profiler.FrameCount);
        Assert.Equal(0d, profiler.FramesPerSecond);
    }
}
