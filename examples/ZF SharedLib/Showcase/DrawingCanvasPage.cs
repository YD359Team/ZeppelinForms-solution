using System.Diagnostics;
using ZeppelinForms;
using ZeppelinForms.Diagnostics;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;

namespace ZF_SharedLib.Showcase;

internal static class DrawingCanvasPage
{
    internal static UIElement Create()
    {
        var profiler = new FrameProfiler();
        var canvas = new DrawingCanvas { Size = new(float.NaN, 280), Profiler = profiler };
        var texture = new WritableBitmap(2, 2);
        texture.UpdatePixels([38, 108, 166, 255, 91, 196, 198, 255,
            91, 196, 198, 255, 38, 108, 166, 255]);
        var clock = new Stopwatch();
        var points = new Point[161];
        double offset = 0;
        var panel = new CheckBox { Text = "Profiler", IsChecked = true };
        panel.CheckedChanged += (_, _) => canvas.RequestRedraw();

        canvas.PaintStatic += (_, e) =>
        {
            var box = e.Bounds;
            var grid = App.Theme.Colors.Text.WithA(28);
            for (float x = box.X; x < box.Right; x += 24)
                e.Graphics.DrawLine(new Point(x, box.Y), new Point(x, box.Bottom), grid, 1);
            for (float y = box.Y; y < box.Bottom; y += 24)
                e.Graphics.DrawLine(new Point(box.X, y), new Point(box.Right, y), grid, 1);
        };

        canvas.Paint += (_, e) =>
        {
            var box = e.Bounds;
            var colors = App.Theme.Colors;
            float phase = (float)(offset + clock.Elapsed.TotalSeconds * 2);
            for (int i = 0; i < points.Length; i++)
            {
                float t = (float)i / (points.Length - 1);
                points[i] = new Point(box.X + t * box.Width,
                    box.Center.Y + box.Height * 0.28f * MathF.Sin(t * 4 * MathF.PI + phase));
            }
            float x0 = box.Right - 78, y0 = box.Y + 12;
            ReadOnlySpan<Point> mesh = [new(x0, y0), new(x0 + 60, y0 + 8),
                new(x0 + 52, y0 + 54), new(x0 + 5, y0 + 46)];
            ReadOnlySpan<Point> uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
            ReadOnlySpan<ushort> faces = [0, 1, 2, 0, 2, 3];
            e.Graphics.DrawTexturedTriangles16(mesh, uv, faces, texture.Image);
            e.Graphics.DrawWireframe(mesh, faces, colors.Text, 1);
            e.Graphics.DrawPolyline(points, colors.Accent, 2);
            e.Graphics.DrawPoints(points, colors.Accent, 4);
            if (panel.IsChecked)
                profiler.DrawPanel(e.Graphics, new Rectangle(box.X, box.Y, Math.Min(box.Width, 420), 106), canvas.EffectiveFont);
        };

        Button Rate(string label, int fps)
        {
            var button = new Button { Text = label };
            button.Click += (_, _) =>
            {
                if (fps == 0) clock.Stop();
                else clock.Start();
                canvas.FramesPerSecond = fps;
                profiler.Reset();
                canvas.RequestRedraw();
            };
            return button;
        }

        var step = new Button { Text = "Step" };
        step.Click += (_, _) =>
        {
            clock.Stop();
            canvas.FramesPerSecond = 0;
            offset += Math.PI / 8;
            canvas.RequestRedraw();
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10,
            CrossAxisAlignment = CrossAxisAlignment.Stretch,
            Children = { canvas, Demo.Row(step, Rate("15 fps", 15), Rate("30 fps", 30), Rate("60 fps", 60), Rate("Pause", 0), panel) },
        };
        return Demo.Page("Drawing canvas", "Draw local geometry and measure completed paints.",
            Demo.Section("Waveform", content,
                "Step advances the wave once. The grid is cached. Cyan shows CPU time, green shows allocations and orange marks collections. The guide is 16.7 ms."));
    }
}
