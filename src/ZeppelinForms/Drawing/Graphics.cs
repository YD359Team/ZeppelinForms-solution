using System;
using System.Buffers;
using System.Numerics;
using System.Collections.Generic;
using System.Text;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Drawing.Helpers;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Drawing;

public abstract class Graphics
{
    /// <summary>Decorations and an outline for the text drawn now — DrawText and
    /// DrawRuns apply them. The tree renderer sets them for each element from its
    /// text properties and puts the outer ones back after it, so a control draws
    /// its captions as usual and they come out decorated.</summary>
    public TextEffects TextEffects { get; set; }

    /// <summary>The direction of the paragraphs of the text drawn now: the element's
    /// flow direction, set by the tree renderer as it sets <see cref="TextEffects"/>.
    /// A backend that orders text by the Unicode Bidirectional Algorithm takes it as
    /// the paragraph level; Hebrew and Arabic run right to left in either.</summary>
    public FlowDirection TextDirection { get; set; }

    /// <summary>Replace everything inside the current clip with a color — its alpha
    /// included, not blended over what was there.</summary>
    /// <remarks>A backend without a clear of its own fills a rectangle far larger than
    /// any canvas: the same for an opaque color, which is what a form's background is.</remarks>
    public virtual void Clear(Color color) =>
        FillRectangle(new Rectangle(-1e6f, -1e6f, 2e6f, 2e6f), color);

    public abstract void DrawImage(
        Rectangle rect, Image image,
        ImageFlip flip = ImageFlip.None,
        ImageLayout layout = ImageLayout.Stretch);

    public abstract void DrawRectangle(Rectangle rect, Color color, float width);
    public abstract void FillRectangle(Rectangle rect, Color color);

    public abstract void DrawText(string text, Point position, Color color, Font font);

    /// <summary>A line of text in a rectangle, placed by the font's measures: its line
    /// box — the ascent over the descent — goes to the top, the middle or the bottom,
    /// so every text of one font in one rectangle stands on one baseline.</summary>
    /// <remarks>
    /// Until 0.15 the glyphs actually drawn were centered, their ink: "OK" and "Apply"
    /// in two equal buttons stood on different baselines, the descenders of the second
    /// pushing its letters up. What doesn't fit across is cut off at the rectangle.
    /// </remarks>
    public abstract void DrawText(
        string text, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
        VerticalContentAlignment vAlign = VerticalContentAlignment.Center);

    /// <summary>A symbol — an arrow, a day's number in its circle, a percentage in its
    /// ring — centered by its own ink rather than by the font's line: it stands alone
    /// in its shape, with no neighbour to share a baseline with, and must look centered
    /// in it.</summary>
    /// <remarks>A backend without glyph bounds places it as text.</remarks>
    public virtual void DrawSymbol(
        string text, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
        VerticalContentAlignment vAlign = VerticalContentAlignment.Center) =>
        DrawText(text, rect, color, font, hAlign, vAlign);


    /// <summary>A line of text placed by the font's metrics rather than by the ink
    /// of its glyphs: where the text is edited or changes, it stays on one baseline.</summary>
    /// <remarks>
    /// <para>
    /// <see cref="DrawText(string, Rectangle, Color, Font, HorizontalContentAlignment, VerticalContentAlignment)"/>
    /// used to center the glyphs actually drawn, which suits a caption that never changes.
    /// In a field that is typed into it moved the line at every letter: "a" sits
    /// lower than "Ag", and the text jumped as it was typed. Here the line's place
    /// comes from the font alone — the ascent and descent every text of it shares,
    /// as <see cref="DrawRuns"/> lays its runs out. What doesn't fit across is cut
    /// off at the rectangle, as DrawText cuts it.
    /// </para>
    /// <para>
    /// Since 0.15 DrawText places by the font too, and the two put a line on the same
    /// baseline; this one stays for the clipping across only, which keeps the
    /// descenders of a line taller than its rectangle.
    /// </para>
    /// </remarks>
    public virtual void DrawTextLine(
        string text, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign = HorizontalContentAlignment.Left,
        VerticalContentAlignment vAlign = VerticalContentAlignment.Center)
    {
        if (string.IsNullOrEmpty(text)) return;

        // across only: a line taller than the rectangle keeps its descenders
        bool clip = rect.Width < float.MaxValue / 2f;

        if (clip)
        {
            Save();
            ClipRect(new Rectangle(new Point(rect.X, rect.Y - rect.Height), new Size(rect.Width, rect.Height * 3f)));
        }

        DrawRuns([new TextRun(text)], rect, font, color, hAlign, vAlign);

        if (clip) Restore();
    }

    public abstract void FillEllipse(Rectangle rect, Color color);
    public abstract void DrawEllipse(Rectangle rect, Color color, float width);
    public abstract void DrawLine(Point from, Point to, Color color, float width);

    /// <summary>Draws independent segments from consecutive pairs of endpoints.
    /// An empty span draws nothing. Unlike DrawPolyline, pairs are never joined.</summary>
    /// <exception cref="ArgumentException">An endpoint has no partner.</exception>
    public virtual void DrawLines(ReadOnlySpan<Point> points, Color color, float width)
    {
        if ((points.Length & 1) != 0)
            throw new ArgumentException("Each line needs two endpoints.", nameof(points));

        for (int i = 0; i < points.Length; i += 2)
            DrawLine(points[i], points[i + 1], color, width);
    }

    /// <summary>Draws round markers centered on the supplied points.
    /// A nonpositive diameter draws nothing.</summary>
    public virtual void DrawPoints(ReadOnlySpan<Point> points, Color color, float diameter)
    {
        if (!(diameter > 0)) return;

        float radius = diameter / 2;
        foreach (Point point in points)
            FillEllipse(new Rectangle(point.X - radius, point.Y - radius, diameter, diameter), color);
    }

    /// <summary>Fills rectangles in order, preserving overlap for translucent colors.</summary>
    public virtual void FillRectangles(ReadOnlySpan<Rectangle> rectangles, Color color)
    {
        foreach (Rectangle rect in rectangles)
            FillRectangle(rect, color);
    }

    /// <summary>Draw the three edges of each triangle in a projected mesh.
    /// Indices are unsigned 16-bit vertex offsets. Shared edges are drawn
    /// once per face, in input order.</summary>
    /// <exception cref="ArgumentException">An incomplete face or an invalid vertex index.</exception>
    public void DrawWireframe(ReadOnlySpan<Point> vertices, ReadOnlySpan<ushort> indices, Color color, float width)
    {
        if (indices.IsEmpty) return;
        ValidateTriangles(vertices, indices);

        // 64 faces fill three Skia batches. DrawLines also keeps the backend's
        // transform, line cap and clipping rules for a single segment.
        Span<Point> edges = stackalloc Point[384];
        int count = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            Point a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
            edges[count++] = a;
            edges[count++] = b;
            edges[count++] = b;
            edges[count++] = c;
            edges[count++] = c;
            edges[count++] = a;
            if (count != edges.Length) continue;
            DrawLines(edges, color, width);
            count = 0;
        }
        if (count > 0) DrawLines(edges[..count], color, width);
    }

    /// <summary>Maps an image onto indexed triangles. Each vertex has one normalized
    /// texture coordinate, with (0, 0) at the top left and (1, 1) at the bottom right.
    /// Coordinates interpolate linearly in screen space and clamp at the image edges.</summary>
    /// <exception cref="ArgumentException">Invalid indices or mismatched coordinate count.</exception>
    /// <exception cref="NotSupportedException">The renderer does not support textured meshes.</exception>
    public virtual void DrawTexturedTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<int> indices, Image image)
    {
        ValidateTexturedTriangles(vertices, textureCoordinates, indices, image);
        if (!indices.IsEmpty) throw new NotSupportedException("This renderer does not support textured triangles.");
    }

    /// <summary>Draw textured triangles from the same 16-bit faces as DrawWireframe.
    /// Custom renderers can use their 32-bit implementation as a fallback.</summary>
    public virtual void DrawTexturedTriangles16(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<ushort> indices, Image image)
    {
        ValidateTexturedTriangles(vertices, textureCoordinates, indices, image);
        if (indices.IsEmpty) return;
        int[] expanded = ArrayPool<int>.Shared.Rent(indices.Length);
        try
        {
            for (int i = 0; i < indices.Length; i++) expanded[i] = indices[i];
            DrawTexturedTriangles(vertices, textureCoordinates, expanded.AsSpan(0, indices.Length), image);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(expanded);
        }
    }

    private static void ValidateTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<ushort> indices)
    {
        if (indices.Length % 3 != 0)
            throw new ArgumentException("Each triangle needs three indices.", nameof(indices));

        foreach (ushort index in indices)
            if (index >= vertices.Length)
                throw new ArgumentException("An index is outside the vertex span.", nameof(indices));
    }

    internal static void ValidateTexturedTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<ushort> indices, Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (textureCoordinates.Length != vertices.Length)
            throw new ArgumentException("Each vertex needs one texture coordinate.", nameof(textureCoordinates));
        ValidateTriangles(vertices, indices);
    }

    internal static void ValidateTexturedTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<int> indices, Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (textureCoordinates.Length != vertices.Length)
            throw new ArgumentException("Each vertex needs one texture coordinate.", nameof(textureCoordinates));
        ValidateTriangles(vertices, indices);
    }

    /// <summary>Draws independent triangles in index order. Each group of three
    /// zero-based indices refers to points in the same vertex span.</summary>
    /// <exception cref="ArgumentException">An incomplete triangle or an invalid vertex index.</exception>
    public virtual void FillTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<int> indices, Color color)
    {
        ValidateTriangles(vertices, indices);

        Span<Point> triangle = stackalloc Point[3];
        for (int i = 0; i < indices.Length; i += 3)
        {
            triangle[0] = vertices[indices[i]];
            triangle[1] = vertices[indices[i + 1]];
            triangle[2] = vertices[indices[i + 2]];
            FillPolygon(triangle, color);
        }
    }

    internal static void ValidateTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<int> indices)
    {
        if (indices.Length % 3 != 0)
            throw new ArgumentException("Each triangle needs three indices.", nameof(indices));

        // Validate the entire mesh before drawing, even when the last face is invalid.
        foreach (int index in indices)
            if ((uint)index >= (uint)vertices.Length)
                throw new ArgumentException("An index is outside the vertex span.", nameof(indices));
    }

    public abstract void DrawPolyline(ReadOnlySpan<Point> points, Color color, float width);

    /// <summary>A cubic Bézier curve from <paramref name="start"/> to <paramref name="end"/>,
    /// pulled toward the two control points — as WinForms' <c>Graphics.DrawBezier</c>.</summary>
    /// <remarks>A backend without curves of its own draws it as a polyline: the curve
    /// is split finely enough that no segment strays from it by more than a quarter
    /// of a unit.</remarks>
    public virtual void DrawBezier(Point start, Point control1, Point control2, Point end, Color color, float width) =>
        DrawBeziers([start, control1, control2, end], color, width);

    /// <summary>A chain of cubic Bézier curves: the start, then three points for each
    /// curve — two control points and its end, which is where the next one starts.
    /// The count must be 1 + 3n, as for WinForms' <c>Graphics.DrawBeziers</c>.</summary>
    /// <remarks>Drawn as one stroke: the joints are joined, not capped twice. An empty
    /// chain draws nothing.</remarks>
    /// <exception cref="ArgumentException">The count of points is not 1 + 3n.</exception>
    public virtual void DrawBeziers(ReadOnlySpan<Point> points, Color color, float width)
    {
        int curves = Bezier.CountCurves(points, nameof(points));
        if (curves == 0) return;

        int length = Bezier.FlattenedLength(points, curves);

        // a frame draws many curves: the buffer is rented, not allocated each time
        Point[] buffer = ArrayPool<Point>.Shared.Rent(length);

        try
        {
            int count = Bezier.Flatten(points, curves, buffer);
            DrawPolyline(buffer.AsSpan(0, count), color, width);
        }
        finally
        {
            ArrayPool<Point>.Shared.Return(buffer);
        }
    }

    public abstract void DrawArc(Rectangle rect, float startAngle, float sweepAngle, Color color, float width);
    public abstract void DrawSvgPath(string pathData, Rectangle rect, Color color, float strokeWidth = 0f);
    public abstract void DrawShadow(Rectangle rect, BoxShadow shadow);
    public abstract void FillRoundRectangle(Rectangle rect, CornerRadius radius, Color color);
    public abstract void DrawRoundRectangle(Rectangle rect, CornerRadius radius, Color color, float width);
    /// <summary>The rectangle with its edges moved to the nearest device pixels, under
    /// the current transform: a frame drawn inside it is as crisp on one side as on the
    /// other, wherever the layout put the element.</summary>
    /// <remarks>
    /// Text and padding make positions fractional — a row 16.8 px high puts every
    /// row below it between pixels — and a 1 px line between two pixels is drawn as
    /// two pale ones: one side of a frame looked thinner than the other. Under a
    /// rotation or a skew there are no pixel edges to snap to, and the rectangle is
    /// returned as it is; so it is by a graphics without pixels.
    /// </remarks>
    public virtual Rectangle AlignToPixels(Rectangle rect) => rect;
    public abstract void FillPie(Rectangle rect, float startAngle, float sweepAngle, Color color);
    public abstract void DrawRuns(
    IReadOnlyList<TextRun> runs, Rectangle rect, Font baseFont, Color baseColor,
    HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
    VerticalContentAlignment vAlign = VerticalContentAlignment.Center);
    /// <summary>A dimmed layer: everything drawn inside loses saturation
    /// and opacity.</summary>
    public abstract void SaveDisabledLayer(float opacity, float desaturation);
    /// <summary>Restrict drawing to a circle. Needed for the ripple effect.</summary>
    public abstract void ClipCircle(Point center, float radius);
    public abstract void Skew(float sx, float sy);

    /// <summary>A layer whose content will be blurred when it is closed.</summary>
    public abstract void SaveBlurLayer(float radius);

    /// <summary>Blur what is already drawn under the given area.</summary>
    public abstract void BlurBackdrop(Rectangle bounds, float radius);

    /// <summary>Overlay noise — the texture of frosted glass.</summary>
    public abstract void FillNoise(Rectangle bounds, float opacity);

    /// <summary>A reflection of the area's content fading downward.</summary>
    public abstract void DrawReflection(Rectangle bounds, float heightRatio, float gap, float startOpacity);

    /// <summary>A gradient fill.</summary>
    public abstract void FillGradient(Rectangle bounds, CornerRadius radius, GradientStop[] stops, float angle);

    /// <summary>A radial gradient fill: the stops go outward from <paramref name="center"/>
    /// and reach their end at <paramref name="gradientRadius"/>; past it the last stop's
    /// color stays. The shape is <paramref name="bounds"/> rounded by <paramref name="radius"/>.</summary>
    /// <remarks>Virtual since 0.20 with a backend of no gradients in mind: rings of the
    /// stops' colors, clipped to the shape. Skia's and the GLES backend's are exact.</remarks>
    public virtual void FillRadialGradient(
        Rectangle bounds, CornerRadius radius, GradientStop[] stops, Point center, float gradientRadius)
    {
        ArgumentNullException.ThrowIfNull(stops);

        if (stops.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        const int Rings = 24;

        Save();
        ClipRoundRect(bounds, radius);

        // from the outside in: each ring covers the previous one's middle
        FillRoundRectangle(bounds, radius, GradientMath.Sample(stops, 1f));

        float r = MathF.Max(0f, gradientRadius);

        for (int i = Rings; i >= 1; i--)
        {
            float ring = r * i / Rings;

            FillEllipse(
                new Rectangle(new Point(center.X - ring, center.Y - ring), new Size(ring * 2f, ring * 2f)),
                GradientMath.Sample(stops, (i - 0.5f) / Rings));
        }

        Restore();
    }

    /// <summary>A sweep — conic — gradient fill: the stops go round
    /// <paramref name="center"/> clockwise, starting at <paramref name="startAngle"/>
    /// degrees, 0 pointing right. The shape is <paramref name="bounds"/> rounded by
    /// <paramref name="radius"/>.</summary>
    /// <remarks>Virtual since 0.20, as <see cref="FillRadialGradient"/> is: by default
    /// wedges of the stops' colors.</remarks>
    public virtual void FillSweepGradient(
        Rectangle bounds, CornerRadius radius, GradientStop[] stops, Point center, float startAngle)
    {
        ArgumentNullException.ThrowIfNull(stops);

        if (stops.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        const int Wedges = 72;

        // a circle round the center that covers the whole shape
        float reach = MathF.Max(
            MathF.Max(Distance(center, bounds.X, bounds.Y), Distance(center, bounds.X + bounds.Width, bounds.Y)),
            MathF.Max(Distance(center, bounds.X, bounds.Y + bounds.Height), Distance(center, bounds.X + bounds.Width, bounds.Y + bounds.Height)));

        var circle = new Rectangle(new Point(center.X - reach, center.Y - reach), new Size(reach * 2f, reach * 2f));

        Save();
        ClipRoundRect(bounds, radius);

        for (int i = 0; i < Wedges; i++)
        {
            // a hair wider than its share: neighbours overlap, no seam shows between them
            FillPie(circle, startAngle + 360f * i / Wedges, 360f / Wedges + 0.5f,
                GradientMath.Sample(stops, (i + 0.5f) / Wedges));
        }

        Restore();

        static float Distance(Point a, float x, float y) => MathF.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y));
    }

    /// <summary>Light along the outline of a rounded rectangle, as a neon tube gives it:
    /// the line <paramref name="width"/> wide, blurred by <paramref name="blur"/> — the
    /// radius as a box shadow's is.</summary>
    /// <remarks>Virtual since 0.20: by default the stroke in a blurred layer, which every
    /// backend has. Skia's blurs the stroke itself.</remarks>
    public virtual void DrawGlow(Rectangle rect, CornerRadius radius, Color color, float width, float blur)
    {
        if (color.A == 0 || width <= 0f) return;

        if (blur <= 0f)
        {
            DrawRoundRectangle(rect, radius, color, width);
            return;
        }

        Save();
        ClipRect(rect.Inflate(MathF.Ceiling(blur * 1.5f + width / 2f + 1f)));
        SaveBlurLayer(blur);
        DrawRoundRectangle(rect, radius, color, width);
        Restore();
        Restore();
    }
    // A cached layer is valid only on a compatible backend. Context-bound
    // renderers keep their own identity, even when their types match.
    internal virtual object CaptureOwner => this;

    /// <summary>Whether this canvas can divert drawing into a separate layer
    /// and hand over its content. Effects built on redrawing must ask:
    /// without support an element drawn into a capture simply disappears.</summary>
    public virtual bool SupportsLayerCapture => false;

    /// <summary>Divert further drawing into a separate layer the size of the given
    /// area. It won't get onto the canvas.</summary>
    public virtual void BeginCapture(Rectangle bounds) { }

    /// <summary>Close the layer and take its content. Draws nothing:
    /// what to do with the snapshot is up to the caller.</summary>
    public virtual LayerCapture? EndCapture() => null;

    /// <summary>Draw a capture. sourceClip — a part of the capture in its own
    /// coordinates; null means "whole".</summary>
    public virtual void DrawCapture(
        LayerCapture capture,
        Rectangle target,
        Rectangle? sourceClip = null,
        ColorChannels channels = ColorChannels.All,
        CaptureBlend blend = CaptureBlend.Normal,
        float opacity = 1f)
    { }
    /// <summary>Fill a closed polygon. The outline closes by itself:
    /// there is no need to repeat the first point at the end.</summary>
    public abstract void FillPolygon(ReadOnlySpan<Point> points, Color color);

    public abstract void ClipRoundRect(Rectangle rect, CornerRadius radius);
    public abstract void Rotate(float degrees);
    /// <summary>Clip in control coordinates before applying the camera.
    /// Dispose the scope to restore the previous clip and transform.</summary>
    public TransformScope PushViewport(Rectangle viewport, Camera2D camera)
    {
        Matrix3x2 matrix = camera.Transform(viewport);
        Save();
        try
        {
            ClipRect(viewport);
            if (!matrix.IsIdentity) ApplyTransform(matrix);
            return new TransformScope(this);
        }
        catch
        {
            Restore();
            throw;
        }
    }

    /// <summary>Save drawing state and apply a local transform. Dispose the
    /// returned scope with using before drawing in the previous coordinates.</summary>
    public TransformScope PushTransform(Matrix3x2 matrix)
    {
        if (!float.IsFinite(matrix.M11) || !float.IsFinite(matrix.M12) ||
            !float.IsFinite(matrix.M21) || !float.IsFinite(matrix.M22) ||
            !float.IsFinite(matrix.M31) || !float.IsFinite(matrix.M32))
            throw new ArgumentException("All matrix components must be finite.", nameof(matrix));

        Save();
        try
        {
            if (!matrix.IsIdentity) ApplyTransform(matrix);
            return new TransformScope(this);
        }
        catch
        {
            Restore();
            throw;
        }
    }

    /// <summary>Map local coordinates into the current drawing space. Backends
    /// with a native matrix stack can concatenate the matrix directly.</summary>
    protected virtual void ApplyTransform(Matrix3x2 matrix)
    {
        Translate(matrix.M31, matrix.M32);
        if (matrix.M12 == 0 && matrix.M21 == 0)
        {
            Scale(matrix.M11, matrix.M22);
            return;
        }

        // Align the longer basis vector by rotation. The other vector's
        // projection becomes a shear, even for reflections and rank-one maps.
        double a = matrix.M11, b = matrix.M12, c = matrix.M21, d = matrix.M22;
        double x2 = a * a + b * b, y2 = c * c + d * d;
        double determinant = a * d - b * c;
        double dot = a * c + b * d;
        if (x2 >= y2)
        {
            double length = Math.Sqrt(x2);
            Rotate((float)(Math.Atan2(b, a) * 180 / Math.PI));
            Scale((float)length, (float)(determinant / length));
            Skew((float)(dot / x2), 0);
        }
        else
        {
            double length = Math.Sqrt(y2);
            Rotate((float)(Math.Atan2(-c, d) * 180 / Math.PI));
            Scale((float)(determinant / length), (float)length);
            Skew(0, (float)(dot / y2));
        }
    }

    public abstract void Save();
    public abstract void ClipRect(Rectangle bounds);
    public abstract void Restore();
    public abstract void Translate(float dx, float dy);
    public abstract void Scale(float sx, float sy);

    /// <summary>Starts a layer with opacity: everything drawn until Restore() blends as a single whole.</summary>
    public abstract void SaveLayer(float opacity);

    /// <summary>Begin a layer that is put over what is drawn under it in a blend mode,
    /// at an opacity, when its <see cref="Restore"/> comes.</summary>
    /// <remarks>A backend without blend modes keeps to the opacity: the element is
    /// drawn as with <see cref="BlendMode.Normal"/>, rather than not at all.</remarks>
    public virtual void SaveLayer(float opacity, BlendMode blendMode) => SaveLayer(opacity);

    /// <summary>Draw a picture over what is drawn under it in a blend mode — as
    /// Avalonia's <c>BitmapBlendingMode</c> does for a bitmap.</summary>
    /// <remarks>A name of its own rather than an overload of DrawImage: two overloads
    /// with optional parameters are ambiguous to callers compiled against either
    /// (RS0026).</remarks>
    public virtual void DrawBlendedImage(
        Rectangle rect, Image image, BlendMode blendMode,
        ImageFlip flip = ImageFlip.None,
        ImageLayout layout = ImageLayout.Stretch)
    {
        if (blendMode == BlendMode.Normal)
        {
            DrawImage(rect, image, flip, layout);
            return;
        }

        // the picture alone in a layer, and the layer put over in the mode: a mode set
        // on the picture's own paint would also blend its transparent margins
        SaveLayer(1f, blendMode);
        DrawImage(rect, image, flip, layout);
        Restore();
    }

}