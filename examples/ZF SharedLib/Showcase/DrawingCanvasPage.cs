using System.Diagnostics;
using ZeppelinForms;
using ZeppelinForms.Diagnostics;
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
        var clock = new Stopwatch();
        var points = new Point[161];
        double offset = 0;
        string status = "Ready";
        long lastUpdate = -1;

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
            e.Graphics.DrawPolyline(points, colors.Accent, 2);
            e.Graphics.DrawPoints(points, colors.Accent, 4);
            long now = Environment.TickCount64;
            if (lastUpdate < 0 || now - lastUpdate >= 500)
            {
                lastUpdate = now;
                status = $"{profiler.FramesPerSecond:F1} fps   {profiler.LastRenderTime.TotalMilliseconds:F3} ms   {profiler.LastAllocatedBytes} B";
            }
            e.Graphics.DrawText(status, new Point(box.X + 8, box.Y + 8), colors.Text, canvas.EffectiveFont);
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
                lastUpdate = -1;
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
            lastUpdate = -1;
            canvas.RequestRedraw();
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 10,
            CrossAxisAlignment = CrossAxisAlignment.Stretch,
            Children = { canvas, Demo.Row(step, Rate("15 fps", 15), Rate("30 fps", 30), Rate("60 fps", 60), Rate("Pause", 0)) },
        };
        return Demo.Page("Drawing canvas", "Draw local geometry and measure completed paints.",
            Demo.Section("Waveform", content,
                "Step advances the wave once. The counters show observed paint rate, drawing time and managed bytes on the drawing thread."));
    }
}
