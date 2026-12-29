using ZeppelinForms.Animation;
using ZeppelinForms.Diagnostics;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Forms.Controls;

/// <summary>Custom drawing in control-local coordinates. The clip covers the
/// content inside the padding. The graphics object belongs to this paint only.</summary>
public sealed class CanvasPaintEventArgs : EventArgs
{
    internal CanvasPaintEventArgs(Graphics graphics, Rectangle bounds)
    {
        Graphics = graphics;
        Bounds = bounds;
    }

    public Graphics Graphics { get; }
    public Rectangle Bounds { get; }
}

/// <summary>An interactive drawing area. Request a repaint when data changes
/// or set FramesPerSecond to schedule visual updates on the form clock.</summary>
public class DrawingCanvas : InteractiveControl
{
    private const string FrameKey = "DrawingCanvas.Repaint";
    private Form? _host;
    private int _rate;

    public DrawingCanvas()
    {
        SetControlDefault(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        SetControlDefault(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }

    public event EventHandler<CanvasPaintEventArgs>? Paint;

    private LayerCapture? _backgroundLayer;
    private object? _captureOwner;
    private object? _theme;
    private Rectangle _layerBounds;
    private int _revision;
    private EventHandler<CanvasPaintEventArgs>? _paintStatic;

    /// <summary>Draw a background below Paint. The result is reused until
    /// invalidated, resized, detached or drawn on a different backend.</summary>
    public event EventHandler<CanvasPaintEventArgs>? PaintStatic
    {
        add { _paintStatic += value; InvalidateStaticLayer(); }
        remove { _paintStatic -= value; InvalidateStaticLayer(); }
    }

    /// <summary>Discard the cached background and request a repaint.</summary>
    public void InvalidateStaticLayer()
    {
        ReleaseLayer();
        RequestRedraw();
    }

    private void ReleaseLayer()
    {
        _revision++;
        _backgroundLayer?.Dispose();
        _backgroundLayer = null;
        _captureOwner = null;
        _theme = null;
    }

    private void DrawStatic(Graphics g, Rectangle bounds)
    {
        if (_paintStatic is not { } paint) return;
        if (_backgroundLayer is not null &&
            (_layerBounds != bounds || !ReferenceEquals(_captureOwner, g.CaptureOwner) ||
             !ReferenceEquals(_theme, App.Theme)))
            ReleaseLayer();

        if (_backgroundLayer is null && g.SupportsLayerCapture)
        {
            int revision = _revision;
            Rectangle area = new(bounds.X, bounds.Y, MathF.Ceiling(bounds.Width), MathF.Ceiling(bounds.Height));
            g.BeginCapture(area);
            bool complete = false;
            LayerCapture? result;
            try
            {
                paint(this, new CanvasPaintEventArgs(g, bounds));
                complete = true;
            }
            finally
            {
                result = g.EndCapture();
                if (!complete) result?.Dispose();
            }
            if (_revision != revision)
            {
                result?.Dispose();
                return;
            }
            _backgroundLayer = result;
            _layerBounds = bounds;
            _captureOwner = g.CaptureOwner;
            _theme = App.Theme;
        }

        if (_backgroundLayer is { } layer)
            g.DrawCapture(layer, layer.Bounds);
        else
        {
            g.Save();
            try { paint(this, new CanvasPaintEventArgs(g, bounds)); }
            finally { g.Restore(); }
        }
    }

    /// <summary>Zero uses on-demand painting. Positive values request up to
    /// this many repaints per second, limited by the host clock. Other window
    /// repaints can also draw the canvas.</summary>
    public int FramesPerSecond
    {
        get => _rate;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_rate == value) return;
            _rate = value;
            UpdateClock();
        }
    }

    /// <summary>Optional timing of this canvas's drawing callback.</summary>
    public FrameProfiler? Profiler { get; set; }

    /// <summary>Request a visual update without repeating layout.</summary>
    public void RequestRedraw() => InvalidateVisual();

    /// <summary>Invalidate a local rectangle without a layout pass. If a
    /// transform or effect can move its pixels, repaint the whole form.</summary>
    public void RequestRedraw(Rectangle region)
    {
        if (FindOwner() is not { } form) return;
        Rectangle clipped = ContentBounds.Intersect(region);
        if (!(clipped.Width > 0 && clipped.Height > 0)) return;

        for (UIElement? node = this; node is not null; node = node.Parent)
        {
            if (node.HasComplexTransform || node.TranslateX != 0 || node.TranslateY != 0 ||
                node is WrapControl { TransformsChild: true } || node.EffectsOrNull is { IsEmpty: false })
            {
                form.InvalidateVisual();
                return;
            }
        }

        Point origin = GetAbsolutePosition();
        form.InvalidateRect(clipped.Offset(origin.X, origin.Y));
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        _host = FindOwner();
        UpdateClock();
    }

    protected override void OnDetached()
    {
        if (_host?.IsAnimating(this, FrameKey) == true) _host.RemoveAnimation(this, FrameKey);
        ReleaseLayer();
        _host = null;
        base.OnDetached();
    }

    private void UpdateClock()
    {
        if (_host is null) return;
        if (_rate == 0)
        {
            if (_host.IsAnimating(this, FrameKey)) _host.RemoveAnimation(this, FrameKey);
            return;
        }
        // FrameClock invalidates the target after a due tick and suspends
        // endless animations when their target scrolls out of sight.
        _host.AddAnimation(new FrameAnimation(this, FrameKey, static _ => true) { RequestedRate = _rate });
    }

    protected override Size MeasureOverride(Size availableSize) =>
        ResolveSize(new Size(320 + Padding.Horizontal, 180 + Padding.Vertical), availableSize);

    protected override void DrawContent(Graphics g)
    {
        Rectangle bounds = ContentBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        FrameProfiler? profiler = Profiler;
        var sample = profiler is null ? default : FrameProfiler.Begin();
        g.Save();
        try
        {
            g.ClipRect(bounds);
            DrawStatic(g, bounds);
            Paint?.Invoke(this, new CanvasPaintEventArgs(g, bounds));
        }
        finally
        {
            g.Restore();
        }
        if (profiler is not null) sample.Complete(profiler);
    }
}
