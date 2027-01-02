using System.Diagnostics;
using ZeppelinForms;
using ZeppelinForms.Diagnostics;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;

namespace ZF_SharedLib.Showcase;

internal static class DrawingCanvasPage
{
    private sealed class WaveCanvas : DrawingCanvas
    {
        private Point? _last;
        private Camera2D _beforeDrag;
        public Camera2D Camera { get; private set; }
        public Rectangle Viewport { get; set; }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (!IsEnabled || e.Button != MouseButton.Left || _last.HasValue) return;
            _last = e.Location;
            _beforeDrag = Camera;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseMoveEventArgs e)
        {
            if (_last is not { } last) return;
            Camera = Camera.Pan(e.Location.X - last.X, e.Location.Y - last.Y);
            _last = e.Location;
            RequestRedraw();
            e.Handled = true;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (!_last.HasValue || e.Button != MouseButton.Left) return;
            _last = null;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        protected override void OnPointerCanceled(PointerCancelEventArgs e)
        {
            if (!_last.HasValue) return;
            _last = null;
            Camera = _beforeDrag;
            RequestRedraw();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!IsEnabled || _last.HasValue || Viewport.Width <= 0 || Viewport.Height <= 0) return;
            Point origin = GetAbsolutePosition();
            Point cursor = new(e.Location.X - origin.X, e.Location.Y - origin.Y);
            float zoom = Math.Clamp(Camera.Zoom * MathF.Pow(1.2f, e.Delta / 120f), 0.25f, 16f);
            Camera = Camera.ZoomAt(cursor, zoom, Viewport);
            RequestRedraw();
            e.Handled = true;
        }

        public void ResetView()
        {
            Camera = default;
            RequestRedraw();
        }
    }

    internal static UIElement Create()
    {
        var profiler = new FrameProfiler();
        var canvas = new WaveCanvas { Size = new(float.NaN, 280), Profiler = profiler };
        var texture = new Image(2, 2, [38, 108, 166, 255, 91, 196, 198, 255,
            91, 196, 198, 255, 38, 108, 166, 255]);
        var clock = new Stopwatch();
        var points = new Point[161];
        var mesh = new Point[4];
        Point[] uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        ushort[] faces = [0, 1, 2, 0, 2, 3];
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
            // AOT browser builds may report only the callback, without source lines.
            string stage = "geometry";
            try
            {
                canvas.Viewport = box;
                var colors = App.Theme.Colors;
                float phase = (float)(offset + clock.Elapsed.TotalSeconds * 2);
                for (int i = 0; i < points.Length; i++)
                {
                    float t = (float)i / (points.Length - 1);
                    points[i] = new Point((t - 0.5f) * box.Width,
                        box.Height * 0.28f * MathF.Sin(t * 4 * MathF.PI + phase));
                }
                float x0 = box.Width / 2 - 78, y0 = 12 - box.Height / 2;
                mesh[0] = new Point(x0, y0);
                mesh[1] = new Point(x0 + 60, y0 + 8);
                mesh[2] = new Point(x0 + 52, y0 + 54);
                mesh[3] = new Point(x0 + 5, y0 + 46);
                stage = "viewport";
                using (e.Graphics.PushViewport(box, canvas.Camera))
                {
                    stage = "texture";
                    e.Graphics.DrawTexturedTriangles16(mesh, uv, faces, texture);
                    stage = "wireframe";
                    e.Graphics.DrawWireframe(mesh, faces, colors.Text, 1);
                    stage = "wave";
                    e.Graphics.DrawPolyline(points, colors.Accent, 2);
                    stage = "markers";
                    e.Graphics.DrawPoints(points, colors.Accent, 4);
                    stage = "restore viewport";
                }
                stage = "profiler";
                if (panel.IsChecked)
                    profiler.DrawPanel(e.Graphics, new Rectangle(box.X, box.Y, Math.Min(box.Width, 420), 106), canvas.EffectiveFont);
            }
            catch (ArgumentOutOfRangeException error)
            {
                throw new InvalidOperationException(
                    $"Drawing canvas failed during {stage} ({box.Width}x{box.Height}, parameter {error.ParamName}).", error);
            }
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

        var reset = new Button { Text = "Reset view" };
        reset.Click += (_, _) => canvas.ResetView();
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
            Children = { canvas, Demo.Row(step, Rate("15 fps", 15), Rate("30 fps", 30), Rate("60 fps", 60), Rate("Pause", 0), reset, panel) },
        };
        return Demo.Page("Drawing canvas", "Draw local geometry and measure completed paints.",
            Demo.Section("Waveform", content,
                "Drag to pan and scroll to zoom around the pointer. Step advances the wave once. The grid is cached. Cyan shows CPU time, green shows allocations and orange marks collections. The guide is 16.7 ms."));
    }
}
