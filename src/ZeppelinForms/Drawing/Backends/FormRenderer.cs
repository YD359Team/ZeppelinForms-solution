using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Theming;

namespace ZeppelinForms.Drawing;

/// <summary>
/// A whole form drawn through the abstract <see cref="Graphics"/>: its background,
/// the theme's ripple, the content, the overlays and the inspector — the frame every
/// platform draws, whatever backend draws it.
/// </summary>
/// <remarks>Until 0.18 this lived in Skia's renderer, and a backend other than Skia
/// would have had to repeat it; now <c>SkiaRenderer.Render</c> only wraps a canvas into
/// a <see cref="Graphics"/> and calls this.</remarks>
public static class FormRenderer
{
    /// <param name="g">In device pixels, as <see cref="IRenderSurface.BeginFrame"/> gives it.</param>
    /// <param name="scale">Device pixels per logical unit.</param>
    /// <param name="clip">The area to redraw in logical units; null — all of the form.</param>
    /// <param name="clearBackground">Clear the whole canvas before drawing.
    /// false is needed where several forms share one surface: a dialog has no right
    /// to erase what the owner window drew under it.</param>
    /// <param name="origin">The form's offset on the surface in logical units.
    /// Zero by default — the form takes the whole surface.</param>
    public static void Render(
        Form form,
        Graphics g,
        float scale = 1f,
        Rectangle? clip = null,
        bool clearBackground = true,
        Point origin = default)
    {
        // the single point all platforms draw through — this is where the deferred
        // layout is completed. Drawing with stale geometry is not allowed, and there
        // is no point for every backend to know about the deferral
        var profiler = form.Profiler;
        var sample = profiler is null ? default : ZeppelinForms.Diagnostics.FrameProfiler.Begin();
        form.EnsureLayout();
        long layoutEnd = profiler is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();

        g.Save();

        try
        {
            g.Scale(scale, scale);
            g.Translate(origin.X, origin.Y);

            if (clip is { } dirty)
                g.ClipRect(dirty);

            var formRect = new Rectangle(Point.Empty, form.ClientSize);

            // the form's background — the theme's unless it has one of its own. It was a
            // fixed white: panels draw no background, and a dark theme showed white
            // between the cards of every page
            Color back = form.EffectiveBackground;

            if (clearBackground)
            {
                g.Clear(back);   // Clear respects the clip
            }
            else
            {
                // the form doesn't draw beyond its area and must not show through:
                // the canvas belongs to someone else, clearing it is not allowed,
                // so we paint exactly what we occupy
                g.ClipRect(formRect);
                g.FillRectangle(formRect, back);
            }

            var (rippleActive, rippleOrigin, rippleRadius, rippleColor) = form.ThemeRipple;

            if (rippleActive)
            {
                // the old background stays outside the circle, the new one inside;
                // the content is drawn on top already with the new theme
                g.Save();
                g.ClipCircle(rippleOrigin, rippleRadius);
                g.FillRectangle(formRect, rippleColor);
                g.Restore();
            }

            if (form.Content is not null)
                ElementTreeRenderer.Draw(form.Content, g, clip);

            // Keep the inspected element's tint and label below the inspector cards.
            if (form.IsInspectorEnabled)
                DrawInspector(form, g);

            foreach (var overlay in form.Overlays)
                ElementTreeRenderer.Draw(overlay, g, clip);
        }
        finally
        {
            g.Restore();
        }

        // every element is where this frame drew it: the native controls follow their
        // hosts now, so that a scrolled list and the player in it move together
        form.PlaceNativeControls();

        // and the endless animations know whether they are in view: a scroll brings a
        // spinner back without a layout pass, and its frames must come back with it
        form.ReviewFrames();
        if (profiler is not null) sample.Complete(profiler, layoutEnd);
    }

    private static void DrawInspector(Form form, Graphics g)
    {
        UIElement? target = form.InspectedElement;
        if (target is null) return;

        ThemeColors colors = App.Theme.Colors;

        Point absolute = target.GetAbsolutePosition();
        var bounds = new Rectangle(absolute, target.ActualSize);

        // the box model as browsers' tools show it: the margin outside the element,
        // the padding inside its border, the content left clear — the spacing that
        // puts an element where it is shows at a glance
        Thickness margin = target.Margin;
        Thickness padding = target.Padding;

        var outer = new Rectangle(
            new Point(bounds.X - margin.Left, bounds.Y - margin.Top),
            new Size(bounds.Width + margin.Horizontal, bounds.Height + margin.Vertical));

        Color marginTint = colors.Warning.WithA(70);
        Color paddingTint = colors.Success.WithA(70);
        Color contentTint = colors.Accent.WithA(40);

        Band(g, outer, bounds, marginTint);

        var content = new Rectangle(
            new Point(bounds.X + padding.Left, bounds.Y + padding.Top),
            new Size(Math.Max(0, bounds.Width - padding.Horizontal), Math.Max(0, bounds.Height - padding.Vertical)));

        Band(g, bounds, content, paddingTint);
        g.FillRectangle(content, contentTint);
        g.DrawRectangle(bounds, colors.Accent, 1.5f);

        // a chip with the type, the name and the size, in the theme's accent
        string name = string.IsNullOrEmpty(target.Name) ? string.Empty : $" #{target.Name}";
        Font font = Font.Default.WithSize(Math.Max(10f, Font.Default.Size - 2f));
        string dimensions = $"  {bounds.Width:0} × {bounds.Height:0}";
        Size area = form.InspectorLabelArea;
        float room = area.Width - 14f;
        if (room <= 0) return;
        float remaining = room - TextMeasurer.Current.MeasureText(dimensions, font).Width;
        string caption = target.GetType().Name + name;
        string info = remaining >= 44f
            ? TextWrapper.Ellipsize(caption, remaining, font, atWord: false) + dimensions
            : TextWrapper.Ellipsize(caption, room, font, atWord: false);
        Size text = TextMeasurer.Current.MeasureText(info, font);

        float width = Math.Min(text.Width + 14f, area.Width);
        float height = text.Height + 6f;
        if (width <= 0 || height > area.Height) return;
        float y = bounds.Y >= height + 4f ? bounds.Y - height - 4f : bounds.Bottom + 4f;
        // A full-height element has no room above or below. Put its label
        // inside the upper edge, clear of the audit card at the bottom.
        if (y + height > area.Height) y = Math.Max(4f, bounds.Y + 4f);
        var chip = new Rectangle(
            new Point(Math.Clamp(bounds.X, 0, area.Width - width),
                Math.Clamp(y, 0, area.Height - height)),
            new Size(width, height));

        g.FillRoundRectangle(chip, new CornerRadius(4f), colors.Accent);
        g.Save();
        // Keep glyph overhangs inside the inset even when a backend rounds
        // text metrics differently from its rasterizer.
        g.ClipRect(new Rectangle(chip.X + 6, chip.Y, Math.Max(0, chip.Width - 12), chip.Height));
        g.DrawText(info, chip, colors.TextOnAccent, font, HorizontalContentAlignment.Center, VerticalContentAlignment.Center);
        g.Restore();
    }

    /// <summary>Fill the band between two rectangles, the inner inside the outer.</summary>
    private static void Band(Graphics g, Rectangle outer, Rectangle inner, Color color)
    {
        if (outer == inner) return;

        g.FillRectangle(new Rectangle(outer.Position, new Size(outer.Width, Math.Max(0, inner.Y - outer.Y))), color);
        g.FillRectangle(new Rectangle(new Point(outer.X, inner.Bottom), new Size(outer.Width, Math.Max(0, outer.Bottom - inner.Bottom))), color);
        g.FillRectangle(new Rectangle(new Point(outer.X, inner.Y), new Size(Math.Max(0, inner.X - outer.X), inner.Height)), color);
        g.FillRectangle(new Rectangle(new Point(inner.Right, inner.Y), new Size(Math.Max(0, outer.Right - inner.Right), inner.Height)), color);
    }
}