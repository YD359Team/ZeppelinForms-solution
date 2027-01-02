using SkiaSharp;
using ZeppelinForms.Diagnostics;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Helpers;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Skia;

public sealed class SkiaGraphics : Graphics
{
    // A cache "our Image -> the SKImage already uploaded into Skia", so that the
    // pixels aren't re-uploaded on every WM_PAINT. ConditionalWeakTable cleans up
    // the entry by itself when the Image is no longer in use.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Image, SKImage> ImageCache = [];

    // ===== Diagnostics =====

    /// <summary>How many brushes were created on this thread. Zero or two —
    /// the pool works; more would mean the brushes are being recreated.</summary>
    [ThreadStatic]
    private static int _paintsCreated;

    internal static int PaintsCreated => _paintsCreated;

    /// <summary>Images in the cache. ConditionalWeakTable gives no Count, so we count
    /// ourselves: entries are added only in GetOrCreate, and the collector removes
    /// them — the value shows how many uploads were made, not how many are alive now.</summary>
    private static int _imagesUploaded;

    internal static int ImagesUploaded => Volatile.Read(ref _imagesUploaded);

    #region Brush pool

    // Brushes are reused instead of being created for every primitive: SKPaint is
    // a wrapper over a native object, and allocating it followed by a Dispose for
    // every fill produced hundreds of kilobytes of garbage per frame.
    //
    // ThreadStatic rather than a shared static: drawing goes from the UI thread,
    // but xunit snapshot tests run in parallel, and a shared brush would become
    // a race. Brushes with shaders and filters don't go into the pool — the
    // reference to an already destroyed shader would have to be reset in them,
    // and they are called rarely, for effects and gradients.

    [ThreadStatic]
    private static SKPaint? _fillPaint;

    [ThreadStatic]
    private static SKPaint? _strokePaint;

    private const string PoolContract =
        "The brush pool has created more than two instances. A brush is being lost " +
        "or reset between frames somewhere — the point of the pool is that there " +
        "are exactly two of them per thread.";

    private static SKPaint FillPaint(Color color)
    {
        SKPaint? paint = _fillPaint;

        // this block used to contain a second, unreachable "paint is null" check
        // nested inside the first one, and the pool contract below sat in it —
        // for the fill brush the check never ran at all
        if (paint is null)
        {
            paint = _fillPaint = new SKPaint();
            _paintsCreated++;

            ZfContract.Require(_paintsCreated <= 2, PoolContract);
        }

        paint.Reset();
        paint.Color = new SKColor(color.R, color.G, color.B, color.A);
        paint.IsAntialias = true;
        paint.Style = SKPaintStyle.Fill;

        return paint;
    }

    private static SKPaint StrokePaint(
        Color color,
        float width,
        SKStrokeCap cap = SKStrokeCap.Butt,
        SKStrokeJoin join = SKStrokeJoin.Miter)
    {
        SKPaint? paint = _strokePaint;

        if (paint is null)
        {
            paint = _strokePaint = new SKPaint();
            _paintsCreated++;

            ZfContract.Require(_paintsCreated <= 2, PoolContract);
        }

        paint.Reset();
        paint.Color = new SKColor(color.R, color.G, color.B, color.A);
        paint.IsAntialias = true;
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = width;
        paint.StrokeCap = cap;
        paint.StrokeJoin = join;

        return paint;
    }

    #endregion

    // The canvas is swapped for the duration of a capture: the element is drawn
    // into an offscreen layer, not to the screen. A stack — because effects nest.
    private SKCanvas _canvas;
    private readonly Stack<CaptureFrame> _captures = new();

    public SkiaGraphics(SKCanvas canvas) => _canvas = canvas;

    /// <summary>The Skia canvas being drawn on now, for a control that draws with Skia
    /// itself — a chart, a PDF page, a map — rather than through <see cref="Graphics"/>.</summary>
    /// <remarks>
    /// <para>
    /// The canvas has the element's place, transform and clip already applied: drawing
    /// at (0, 0) draws at the element's top-left corner, as <see cref="Graphics"/> does.
    /// Whatever is saved on it is restored before the element's drawing returns —
    /// <c>Save</c> and <c>Restore</c> in pairs.
    /// </para>
    /// <para>
    /// Read it where it is drawn on, and don't keep it: while an effect captures the
    /// element, this is the canvas of an offscreen layer, and it changes back after.
    /// Reach it with <c>if (g is SkiaGraphics skia)</c>: the drawing is Skia's on every
    /// platform, but a test may draw through a recording <see cref="Graphics"/>.
    /// </para>
    /// </remarks>
    public SKCanvas Canvas => _canvas;

    // Mutable snapshots belong to the drawing thread. Replacing a snapshot
    // must not dispose an image another window is using on a different thread.
    [ThreadStatic]
    private static System.Runtime.CompilerServices.ConditionalWeakTable<Image, BitmapCache>? _bitmaps;

    private sealed class BitmapCache
    {
        private SKImage? _snapshot;
        private SKSurface? _surface;
        private long _version;

        public SKImage Get(WritableBitmap bitmap)
        {
            if (_snapshot is not null && _version == bitmap.Version) return _snapshot;

            Image image = bitmap.Image;
            PixelPatch patch = bitmap.ChangesSince(_version);
            var info = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            if (_snapshot is null || (patch.Width == image.Width && patch.Height == image.Height))
            {
                SKImage next = SKImage.FromPixelCopy(info, image.Pixels, info.RowBytes)
                    ?? throw new InvalidOperationException("Could not upload the bitmap.");
                _snapshot?.Dispose();
                _surface?.Dispose();
                _surface = null;
                _snapshot = next;
            }
            else
            {
                SKPaint paint = FillPaint(Colors.White);
                paint.IsAntialias = false;
                paint.BlendMode = SKBlendMode.Src;
                using SKImage tile = CopyPatch(image, patch);
                if (_surface is null)
                {
                    _surface = SKSurface.Create(info)
                        ?? throw new InvalidOperationException("Could not create the bitmap surface.");
                    _surface.Canvas.DrawImage(_snapshot, new SKRect(0, 0, image.Width, image.Height),
                        SKSamplingOptions.Default, paint);
                }

                // Release our reference before writing so Skia can reuse the
                // raster storage. Src also replaces pixels that became transparent.
                _snapshot.Dispose();
                _snapshot = null;
                var target = new SKRect(patch.X, patch.Y, patch.X + patch.Width, patch.Y + patch.Height);
                _surface.Canvas.DrawImage(tile, target, SKSamplingOptions.Default, paint);
                _snapshot = _surface.Snapshot() ?? throw new InvalidOperationException("Could not snapshot the bitmap.");
            }

            _version = bitmap.Version;
            Interlocked.Increment(ref _imagesUploaded);
            return _snapshot;
        }

        private static SKImage CopyPatch(Image image, PixelPatch patch)
        {
            var info = new SKImageInfo(patch.Width, patch.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(info.RowBytes * patch.Height);
            try
            {
                for (int row = 0; row < patch.Height; row++)
                    Buffer.BlockCopy(image.Pixels, ((patch.Y + row) * image.Width + patch.X) * 4,
                        buffer, row * info.RowBytes, info.RowBytes);

                return SKImage.FromPixelCopy(info, buffer, info.RowBytes)
                    ?? throw new InvalidOperationException("Could not upload the bitmap patch.");
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private static SKImage GetOrCreate(Image image)
    {
        if (image.SourceBitmap is { } bitmap)
            return (_bitmaps ??= new()).GetValue(image, static _ => new BitmapCache()).Get(bitmap);

        // Two windows may see the same image for the first time concurrently.
        // Publish a single entry even if both threads start a pixel copy.
        return ImageCache.GetValue(image, static source =>
        {
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);

            // FromPixelCopy rather than InstallPixels: pinning the buffer through
            // a GCHandle would be a strong GC root living apart from the table.
            // ConditionalWeakTable doesn't release its values, so such a handle was
            // never freed and the pixel array stayed pinned until the process ended.
            // The copy costs one upload per image and is released by the SKImage
            // finalizer together with the table entry.
            SKImage cached = SKImage.FromPixelCopy(info, source.Pixels, info.RowBytes)
                ?? throw new InvalidOperationException(
                    "Could not upload the image into Skia.");

            Interlocked.Increment(ref _imagesUploaded);
            return cached;
        });
    }

    public override void DrawImage(
        Rectangle rect, Image image,
        ImageFlip flip = ImageFlip.None,
        ImageLayout layout = ImageLayout.Stretch)
    {
        SKImage skImage = GetOrCreate(image);

        _canvas.Save();
        _canvas.ClipRect(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height));

        if (flip != ImageFlip.None)
        {
            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;

            float sx = flip is ImageFlip.Horizontal or ImageFlip.Both ? -1f : 1f;
            float sy = flip is ImageFlip.Vertical or ImageFlip.Both ? -1f : 1f;

            // scale around the area's center, otherwise the picture would move outside
            _canvas.Translate(cx, cy);
            _canvas.Scale(sx, sy);
            _canvas.Translate(-cx, -cy);
        }

        if (layout == ImageLayout.Tile)
        {
            using var shader = SKShader.CreateImage(
                skImage, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);

            using var paint = new SKPaint { Shader = shader };

            _canvas.Save();
            _canvas.Translate(rect.X, rect.Y);   // the tiling starts from the area's corner
            _canvas.DrawRect(new SKRect(0, 0, rect.Width, rect.Height), paint);
            _canvas.Restore();
        }
        else
        {
            SKRect target = layout switch
            {
                ImageLayout.None => new SKRect(rect.X, rect.Y, rect.X + image.Width, rect.Y + image.Height),

                ImageLayout.Center => Centered(rect, image.Width, image.Height),

                ImageLayout.Zoom => Zoomed(rect, image.Width, image.Height),

                _ => new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height),
            };

            _canvas.DrawImage(skImage, target, SKSamplingOptions.Default);
        }

        _canvas.Restore();
    }

    private static SKRect Centered(Rectangle rect, float w, float h)
    {
        float x = rect.X + (rect.Width - w) / 2f;
        float y = rect.Y + (rect.Height - h) / 2f;
        return new SKRect(x, y, x + w, y + h);
    }

    private static SKRect Zoomed(Rectangle rect, float w, float h)
    {
        float scale = Math.Min(rect.Width / w, rect.Height / h);
        return Centered(rect, w * scale, h * scale);
    }

    public override void Clear(Color color) =>
    _canvas.Clear(new SKColor(color.R, color.G, color.B, color.A));

    public override void FillRectangles(ReadOnlySpan<Rectangle> rectangles, Color color)
    {
        if (rectangles.IsEmpty) return;

        SKPaint paint = FillPaint(color);
        foreach (Rectangle rect in rectangles)
            _canvas.DrawRect(new SKRect(rect.X, rect.Y, rect.Right, rect.Bottom), paint);
    }

    public override void FillRectangle(Rectangle rect, Color color)
    {
        SKPaint paint = FillPaint(color);
        _canvas.DrawRect(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), paint);
    }

    public override void DrawRectangle(Rectangle rect, Color color, float width)
    {
        SKPaint paint = StrokePaint(color, width);
        _canvas.DrawRect(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), paint);
    }

    public override void FillEllipse(Rectangle rect, Color color)
    {
        SKPaint paint = FillPaint(color);
        _canvas.DrawOval(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), paint);
    }

    public override void DrawEllipse(Rectangle rect, Color color, float width)
    {
        SKPaint paint = StrokePaint(color, width);
        _canvas.DrawOval(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), paint);
    }

    protected override void ApplyTransform(System.Numerics.Matrix3x2 matrix) =>
        _canvas.Concat(new SKMatrix(
            matrix.M11, matrix.M21, matrix.M31,
            matrix.M12, matrix.M22, matrix.M32,
            0, 0, 1));

    public override void Save() => _canvas.Save();
    public override void ClipRect(Rectangle rect) => _canvas.ClipRect(new SKRect(rect.X, rect.Y, rect.Right, rect.Bottom));
    public override void Restore() => _canvas.Restore();
    public override void Translate(float dx, float dy) => _canvas.Translate(dx, dy);
    public override void Scale(float sx, float sy) => _canvas.Scale(sx, sy);

    public override void SaveLayer(float opacity)
    {
        // SaveLayer copies the brush for itself, so the one reused
        // from the pool is safe here
        SKPaint paint = FillPaint(new Color(
            (byte)Math.Clamp(opacity * 255f, 0, 255), 255, 255, 255));

        _canvas.SaveLayer(paint);
    }

    public override void SaveLayer(float opacity, BlendMode blendMode)
    {
        if (blendMode == BlendMode.Normal)
        {
            SaveLayer(opacity);
            return;
        }

        // the opacity and the mode on one paint: one layer, put over in the mode
        // at that opacity when it is restored
        using var paint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, (byte)Math.Clamp(opacity * 255f, 0, 255)),
            BlendMode = ToSkia(blendMode),
        };

        _canvas.SaveLayer(paint);
    }

    private static SKBlendMode ToSkia(BlendMode mode) => mode switch
    {
        BlendMode.Multiply => SKBlendMode.Multiply,
        BlendMode.Screen => SKBlendMode.Screen,
        BlendMode.Overlay => SKBlendMode.Overlay,
        BlendMode.Darken => SKBlendMode.Darken,
        BlendMode.Lighten => SKBlendMode.Lighten,
        BlendMode.ColorDodge => SKBlendMode.ColorDodge,
        BlendMode.ColorBurn => SKBlendMode.ColorBurn,
        BlendMode.HardLight => SKBlendMode.HardLight,
        BlendMode.SoftLight => SKBlendMode.SoftLight,
        BlendMode.Difference => SKBlendMode.Difference,
        BlendMode.Exclusion => SKBlendMode.Exclusion,
        BlendMode.Plus => SKBlendMode.Plus,
        BlendMode.Hue => SKBlendMode.Hue,
        BlendMode.Saturation => SKBlendMode.Saturation,
        BlendMode.Color => SKBlendMode.Color,
        BlendMode.Luminosity => SKBlendMode.Luminosity,
        BlendMode.Source => SKBlendMode.Src,
        BlendMode.Destination => SKBlendMode.Dst,
        BlendMode.DestinationOver => SKBlendMode.DstOver,
        BlendMode.SourceIn => SKBlendMode.SrcIn,
        BlendMode.DestinationIn => SKBlendMode.DstIn,
        BlendMode.SourceOut => SKBlendMode.SrcOut,
        BlendMode.DestinationOut => SKBlendMode.DstOut,
        BlendMode.SourceAtop => SKBlendMode.SrcATop,
        BlendMode.DestinationAtop => SKBlendMode.DstATop,
        BlendMode.Xor => SKBlendMode.Xor,
        _ => SKBlendMode.SrcOver,
    };

    public override void DrawShadow(Rectangle rect, BoxShadow shadow)
    {
        var color = new SKColor(shadow.Color.R, shadow.Color.G, shadow.Color.B, shadow.Color.A);

        using var paint = new SKPaint
        {
            Color = color,
            IsAntialias = true,
        };

        if (shadow.Blur > 0)
        {
            // sigma ≈ blur/2 — this way the blur radius matches the CSS intuition
            paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadow.Blur / 2f);
        }

        var shadowRect = new SKRect(
            rect.X + shadow.OffsetX - shadow.Spread,
            rect.Y + shadow.OffsetY - shadow.Spread,
            rect.X + rect.Width + shadow.OffsetX + shadow.Spread,
            rect.Y + rect.Height + shadow.OffsetY + shadow.Spread);

        _canvas.DrawRect(shadowRect, paint);

        paint.MaskFilter?.Dispose();
    }

    public override void DrawLine(Point from, Point to, Color color, float width)
    {
        SKPaint paint = StrokePaint(color, width, SKStrokeCap.Round);
        _canvas.DrawLine(from.X, from.Y, to.X, to.Y, paint);
    }

    // DrawPoints consumes the entire array. Keep a bounded scratch buffer
    // and draw any tail separately so old endpoints cannot leak into a frame.
    [ThreadStatic]
    private static SKPoint[]? _linePoints;

    public override void DrawLines(ReadOnlySpan<Point> points, Color color, float width)
    {
        if ((points.Length & 1) != 0)
            throw new ArgumentException("Each line needs two endpoints.", nameof(points));

        if (points.IsEmpty) return;

        SKPaint paint = StrokePaint(color, width, SKStrokeCap.Round);
        int tail = DrawBlocks(points, SKPointMode.Lines, paint);
        for (int i = tail; i < points.Length; i += 2)
            _canvas.DrawLine(points[i].X, points[i].Y, points[i + 1].X, points[i + 1].Y, paint);
    }

    public override void DrawPoints(ReadOnlySpan<Point> points, Color color, float diameter)
    {
        if (points.IsEmpty || !(diameter > 0)) return;

        SKPaint paint = StrokePaint(color, diameter, SKStrokeCap.Round);
        int tail = DrawBlocks(points, SKPointMode.Points, paint);
        for (int i = tail; i < points.Length; i++)
            _canvas.DrawPoint(points[i].X, points[i].Y, paint);
    }

    private int DrawBlocks(ReadOnlySpan<Point> points, SKPointMode mode, SKPaint paint)
    {
        // The browser runs the Skia binding through the interpreter. The 161
        // markers in Showcase failed on the first batch in a published AOT build.
        // Use the same scalar calls as for the final partial batch there.
        if (OperatingSystem.IsBrowser()) return 0;

        const int block = 128;
        int offset = 0;
        while (points.Length - offset >= block)
        {
            SKPoint[] batch = _linePoints ??= new SKPoint[block];
            for (int i = 0; i < block; i++)
                batch[i] = new SKPoint(points[offset + i].X, points[offset + i].Y);

            _canvas.DrawPoints(mode, batch, paint);
            offset += block;
        }
        return offset;
    }

    public override void DrawPolyline(ReadOnlySpan<Point> points, Color color, float width)
    {
        if (points.Length < 2) return;

        // SKPath.MoveTo/LineTo are declared obsolete: path building
        // moved to SKPathBuilder, and SKPath itself became immutable
        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0].X, points[0].Y);

        for (int i = 1; i < points.Length; i++)
            builder.LineTo(points[i].X, points[i].Y);

        using SKPath path = builder.Detach();

        // StrokeJoin.Round — without it the corner of a check mark looks chopped
        SKPaint paint = StrokePaint(color, width, SKStrokeCap.Round, SKStrokeJoin.Round);

        _canvas.DrawPath(path, paint);
    }

    public override void DrawBezier(Point start, Point control1, Point control2, Point end, Color color, float width) =>
    DrawBeziers([start, control1, control2, end], color, width);

    public override void DrawBeziers(ReadOnlySpan<Point> points, Color color, float width)
    {
        // the same check as the base's: the count is the caller's error whatever
        // the backend
        int curves = Bezier.CountCurves(points, nameof(points));
        if (curves == 0) return;

        // the curves stay curves: Skia flattens them itself, by the device scale
        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0].X, points[0].Y);

        for (int i = 0; i < curves; i++)
        {
            Point c1 = points[i * 3 + 1];
            Point c2 = points[i * 3 + 2];
            Point to = points[i * 3 + 3];

            builder.CubicTo(c1.X, c1.Y, c2.X, c2.Y, to.X, to.Y);
        }

        using SKPath path = builder.Detach();

        // as a polyline: one stroke, round joints where the curves meet
        SKPaint paint = StrokePaint(color, width, SKStrokeCap.Round, SKStrokeJoin.Round);

        _canvas.DrawPath(path, paint);
    }

    public override void DrawArc(Rectangle rect, float startAngle, float sweepAngle, Color color, float width)
    {
        SKPaint paint = StrokePaint(color, width, SKStrokeCap.Round);

        var oval = new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);
        _canvas.DrawArc(oval, startAngle, sweepAngle, useCenter: false, paint);
    }

    public override void DrawSvgPath(string pathData, Rectangle rect, Color color, float strokeWidth = 0f)
    {
        using SKPath? path = SKPath.ParseSvgPathData(pathData);
        if (path is null) return;

        SKRect bounds = path.Bounds;

        // a stroke reaches half its width past the path's own bounds, and it is scaled
        // with the path: fitted by the bare bounds, a stroked glyph lost its edges — the
        // top of a message box's question mark and the dot under it were cut off
        if (strokeWidth > 0) bounds.Inflate(strokeWidth / 2f, strokeWidth / 2f);

        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        // fit the path into rect keeping the proportions
        float scale = Math.Min(rect.Width / bounds.Width, rect.Height / bounds.Height);
        float dx = rect.X + (rect.Width - bounds.Width * scale) / 2f - bounds.Left * scale;
        float dy = rect.Y + (rect.Height - bounds.Height * scale) / 2f - bounds.Top * scale;

        SKPaint paint = strokeWidth > 0
            ? StrokePaint(color, strokeWidth, SKStrokeCap.Round, SKStrokeJoin.Round)
            : FillPaint(color);

        _canvas.Save();
        _canvas.Translate(dx, dy);
        _canvas.Scale(scale, scale);
        _canvas.DrawPath(path, paint);
        _canvas.Restore();
    }

    private static SKRoundRect MakeRoundRect(Rectangle rect, CornerRadius radius)
    {
        var skRect = new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);
        var rounded = new SKRoundRect();

        // the corner order in Skia: TL, TR, BR, BL — clockwise from the top left
        rounded.SetRectRadii(skRect,
        [
            new SKPoint(radius.TopLeft, radius.TopLeft),
            new SKPoint(radius.TopRight, radius.TopRight),
            new SKPoint(radius.BottomRight, radius.BottomRight),
            new SKPoint(radius.BottomLeft, radius.BottomLeft),
        ]);

        return rounded;
    }

    public override void FillRoundRectangle(Rectangle rect, CornerRadius radius, Color color)
    {
        if (radius.IsZero) { FillRectangle(rect, color); return; }

        SKPaint paint = FillPaint(color);
        using var rounded = MakeRoundRect(rect, radius);
        _canvas.DrawRoundRect(rounded, paint);
    }

    public override void DrawRoundRectangle(Rectangle rect, CornerRadius radius, Color color, float width)
    {
        if (radius.IsZero) { DrawRectangle(rect, color, width); return; }

        SKPaint paint = StrokePaint(color, width);
        using var rounded = MakeRoundRect(rect, radius);
        _canvas.DrawRoundRect(rounded, paint);
    }

    public override Rectangle AlignToPixels(Rectangle rect)
    {
        SKMatrix m = _canvas.TotalMatrix;

        // only a scale and an offset keep the edges on pixel rows and columns
        if (m.SkewX != 0 || m.SkewY != 0 || m.Persp0 != 0 || m.Persp1 != 0 || m.ScaleX <= 0 || m.ScaleY <= 0)
            return rect;

        float left = MathF.Round(rect.X * m.ScaleX + m.TransX);
        float top = MathF.Round(rect.Y * m.ScaleY + m.TransY);
        float right = MathF.Round(rect.Right * m.ScaleX + m.TransX);
        float bottom = MathF.Round(rect.Bottom * m.ScaleY + m.TransY);

        // a rectangle thinner than a pixel would vanish: it stays where it was
        if (right <= left || bottom <= top) return rect;

        return new Rectangle(
            new Point((left - m.TransX) / m.ScaleX, (top - m.TransY) / m.ScaleY),
            new Size((right - left) / m.ScaleX, (bottom - top) / m.ScaleY));
    }

    public override void ClipRoundRect(Rectangle rect, CornerRadius radius)
    {
        if (radius.IsZero) { ClipRect(rect); return; }

        using var rounded = MakeRoundRect(rect, radius);
        _canvas.ClipRoundRect(rounded, antialias: true);
    }

    public override void Rotate(float degrees) => _canvas.RotateDegrees(degrees);

    /// <summary>The text drawn now is in a right-to-left paragraph: its line is ordered so.</summary>
    private bool IsRightToLeft => TextDirection == ZeppelinForms.Core.Text.FlowDirection.RightToLeft;

    public override void DrawText(string text, Point position, Color color, Font font)
    {
        if (string.IsNullOrEmpty(text)) return;

        CachedLine line = SkiaFontCache.GetLine(text, font, IsRightToLeft);
        using CachedLine? temporary = text.Length > TextLineLayout.MaxCachedLength ? line : null;

        // the outline goes under the glyphs: the fill then covers its inner half
        DrawOutline(line, position.X, position.Y);

        SKPaint paint = FillPaint(color);

        float x = position.X;

        for (int i = 0; i < line.Runs.Length; i++)
        {
            // the blob was already built on the first draw of this line;
            // DrawText(string, ...) would rebuild it every frame
            if (line.GetBlob(i) is { } blob)
                _canvas.DrawText(blob, x, position.Y, paint);

            x += line.Runs[i].Width;
        }

        DrawDecorations(TextEffects.Decorations, position.X, line.Width, position.Y, font, color);
    }

    public override void DrawText(
        string text, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
        VerticalContentAlignment vAlign = VerticalContentAlignment.Center)
    {
        if (string.IsNullOrEmpty(text)) return;

        // the width is computed from the same pieces as the drawing, otherwise
        // the alignment drifts on lines with emoji
        CachedLine line = SkiaFontCache.GetLine(text, font, IsRightToLeft);
        using CachedLine? temporary = text.Length > TextLineLayout.MaxCachedLength ? line : null;
        SKFontMetrics metrics = SkiaFontCache.Get(font).Metrics;

        // the line box of the font, not the ink of these letters: every text of the
        // font in an equal rectangle stands on one baseline. The ascent is negative
        var box = new FontMetrics(-metrics.Ascent, metrics.Descent);

        DrawPlacedLine(line, rect, color, font, hAlign, box.Baseline(rect.Y, rect.Height, vAlign));
    }

    /// <summary>Centered by its ink: an arrow, a number in a circle — alone in its
    /// shape, it must look centered there, whatever the font's line says.</summary>
    public override void DrawSymbol(
        string text, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
        VerticalContentAlignment vAlign = VerticalContentAlignment.Center)
    {
        if (string.IsNullOrEmpty(text)) return;

        CachedLine line = SkiaFontCache.GetLine(text, font, IsRightToLeft);
        using CachedLine? temporary = text.Length > TextLineLayout.MaxCachedLength ? line : null;
        SKRect bounds = line.Bounds;

        float baselineY = vAlign switch
        {
            VerticalContentAlignment.Top => rect.Y - bounds.Top,
            VerticalContentAlignment.Bottom => rect.Y + rect.Height - bounds.Bottom,
            _ => rect.Y + rect.Height / 2f - bounds.MidY,
        };

        DrawPlacedLine(line, rect, color, font, hAlign, baselineY);
    }

    /// <summary>A line on a baseline already chosen, aligned across in the rectangle
    /// and cut off at it when it doesn't fit.</summary>
    private void DrawPlacedLine(
        CachedLine line, Rectangle rect, Color color, Font font,
        HorizontalContentAlignment hAlign, float baselineY)
    {
        float textWidth = line.Width;

        float x = hAlign switch
        {
            HorizontalContentAlignment.Left => rect.X,
            HorizontalContentAlignment.Right => rect.X + rect.Width - textWidth,
            _ => rect.X + (rect.Width - textWidth) / 2f,
        };

        // the rectangle sets not only the alignment but also the bounds:
        // without a clip, a caption that doesn't fit its box is drawn over its
        // neighbours. The clip is set only on overflow — an unconditional one
        // would cost a Save/Restore for every line in the frame
        bool clipped = textWidth > rect.Width;

        if (clipped)
        {
            Save();
            ClipRect(rect);
        }

        float start = x;

        // the outline goes under the glyphs: the fill then covers its inner half
        DrawOutline(line, start, baselineY);

        SKPaint paint = FillPaint(color);

        for (int i = 0; i < line.Runs.Length; i++)
        {
            if (line.GetBlob(i) is { } blob)
                _canvas.DrawText(blob, x, baselineY, paint);

            x += line.Runs[i].Width;
        }

        DrawDecorations(TextEffects.Decorations, start, textWidth, baselineY, font, color);

        if (clipped)
            Restore();
    }

    /// <summary>The current <see cref="Graphics.TextEffects"/> outline of a line: the same
    /// blobs stroked twice as wide as the outline reaches out, before the fill.</summary>
    private void DrawOutline(CachedLine line, float x, float baseline)
    {
        TextEffects effects = TextEffects;

        if (!effects.HasOutline) return;

        // round joins: miters spike out of the sharp corners of letters like A and V
        SKPaint paint = StrokePaint(effects.OutlineColor, effects.OutlineWidth * 2f, join: SKStrokeJoin.Round);

        for (int i = 0; i < line.Runs.Length; i++)
        {
            if (line.GetBlob(i) is { } blob)
                _canvas.DrawText(blob, x, baseline, paint);

            x += line.Runs[i].Width;
        }
    }

    /// <summary>Decoration lines along a piece of text, at the same heights as the
    /// underline and strikethrough of <see cref="TextRun"/>.</summary>
    private void DrawDecorations(TextDecorations decorations, float x, float width, float baseline, Font font, Color textColor)
    {
        if (decorations == TextDecorations.None || width <= 0f) return;

        SKPaint paint = StrokePaint(TextEffects.LineColor(textColor), Math.Max(1f, font.Size / 14f));

        if ((decorations & TextDecorations.Underline) != 0)
        {
            float y = baseline + font.Size * 0.12f;
            _canvas.DrawLine(x, y, x + width, y, paint);
        }

        if ((decorations & TextDecorations.Strikethrough) != 0)
        {
            float y = baseline - font.Size * 0.28f;
            _canvas.DrawLine(x, y, x + width, y, paint);
        }

        if ((decorations & TextDecorations.Overline) != 0)
        {
            // the ascent is negative: up from the baseline to the top of the capitals
            float y = baseline + SkiaFontCache.Get(font).Metrics.Ascent * 0.92f;
            _canvas.DrawLine(x, y, x + width, y, paint);
        }
    }

    public override void FillPie(Rectangle rect, float startAngle, float sweepAngle, Color color)
    {
        SKPaint paint = FillPaint(color);

        var oval = new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);
        _canvas.DrawArc(oval, startAngle, sweepAngle, useCenter: true, paint);
    }

    public override void DrawRuns(
      IReadOnlyList<TextRun> runs, Rectangle rect, Font baseFont, Color baseColor,
      HorizontalContentAlignment hAlign = HorizontalContentAlignment.Center,
      VerticalContentAlignment vAlign = VerticalContentAlignment.Center)
    {
        if (runs.Count == 0) return;

        float totalWidth = 0;
        float maxAscent = 0, maxDescent = 0;

        // the first pass — the extents, to know where to start from
        foreach (TextRun run in runs)
        {
            Font font = run.Font ?? baseFont;

            // Code editors start at the left edge. They only need the font
            // metrics here, particularly for long runs that bypass the cache.
            if (hAlign != HorizontalContentAlignment.Left)
            {
                CachedLine line = SkiaFontCache.GetLine(run.Text, font, run.ResolvedRtl ?? IsRightToLeft);
                using CachedLine? temporary = run.Text.Length > TextLineLayout.MaxCachedLength ? line : null;
                totalWidth += line.Width;
            }

            SKFontMetrics metrics = SkiaFontCache.Get(font).Metrics;
            maxAscent = Math.Max(maxAscent, -metrics.Ascent);
            maxDescent = Math.Max(maxDescent, metrics.Descent);
        }

        float lineHeight = maxAscent + maxDescent;

        float x = hAlign switch
        {
            HorizontalContentAlignment.Left => rect.X,
            HorizontalContentAlignment.Right => rect.X + rect.Width - totalWidth,
            _ => rect.X + (rect.Width - totalWidth) / 2f,
        };

        float top = vAlign switch
        {
            VerticalContentAlignment.Top => rect.Y,
            VerticalContentAlignment.Bottom => rect.Y + rect.Height - lineHeight,
            _ => rect.Y + (rect.Height - lineHeight) / 2f,
        };

        // a shared baseline: runs of different sizes must stand on one line,
        // not each in the middle of its own rectangle
        float baseline = top + maxAscent;

        foreach (TextRun run in runs)
        {
            Font font = run.Font ?? baseFont;
            Color color = run.Color ?? baseColor;

            CachedLine line = SkiaFontCache.GetLine(run.Text, font, run.ResolvedRtl ?? IsRightToLeft);
            using CachedLine? temporary = run.Text.Length > TextLineLayout.MaxCachedLength ? line : null;

            float runStart = x;
            float runWidth = line.Width;

            if (run.Background is Color background)
            {
                SKPaint backgroundPaint = FillPaint(background);

                _canvas.DrawRect(
                    new SKRect(runStart, top, runStart + runWidth, top + lineHeight),
                    backgroundPaint);
            }

            DrawOutline(line, x, baseline);

            // the background is already drawn, the brush can be reconfigured for
            // the text: the calls go one after another, there is no overlap
            SKPaint paint = FillPaint(color);

            for (int i = 0; i < line.Runs.Length; i++)
            {
                if (line.GetBlob(i) is { } blob)
                    _canvas.DrawText(blob, x, baseline, paint);

                x += line.Runs[i].Width;
            }

            // the run's own lines add to the element's: a link in an underlined
            // paragraph is underlined once, a struck run in it — both
            TextDecorations decorations = TextEffects.Decorations;

            if (run.Underline) decorations |= TextDecorations.Underline;
            if (run.Strikethrough) decorations |= TextDecorations.Strikethrough;

            DrawDecorations(decorations, runStart, runWidth, baseline, font, color);
        }
    }

    public override void SaveDisabledLayer(float opacity, float desaturation)
    {
        // a color matrix: each channel is mixed toward the luminance,
        // giving partial desaturation without recomputing pixels by hand
        float s = 1f - Math.Clamp(desaturation, 0f, 1f);

        float rr = 0.213f + 0.787f * s, rg = 0.715f - 0.715f * s, rb = 0.072f - 0.072f * s;
        float gr = 0.213f - 0.213f * s, gg = 0.715f + 0.285f * s, gb = 0.072f - 0.072f * s;
        float br = 0.213f - 0.213f * s, bg = 0.715f - 0.715f * s, bb = 0.072f + 0.928f * s;

        float[] matrix =
        [
            rr, rg, rb, 0, 0,
            gr, gg, gb, 0, 0,
            br, bg, bb, 0, 0,
            0,  0,  0,  Math.Clamp(opacity, 0f, 1f), 0,
        ];

        using var filter = SKColorFilter.CreateColorMatrix(matrix);
        using var paint = new SKPaint { ColorFilter = filter };

        _canvas.SaveLayer(paint);
    }

    public override void ClipCircle(Point center, float radius)
    {
        using var builder = new SKPathBuilder();
        builder.AddCircle(center.X, center.Y, Math.Max(0, radius));

        using SKPath path = builder.Detach();

        _canvas.ClipPath(path, antialias: true);
    }

    public override void SaveBlurLayer(float radius)
    {
        using var filter = SKImageFilter.CreateBlur(radius / 2f, radius / 2f);
        using var paint = new SKPaint { ImageFilter = filter };

        _canvas.SaveLayer(paint);
    }

    /// <summary>A snapshot of what is already drawn under a local rectangle, and the
    /// part of that rectangle it actually covers, in the same local coordinates.</summary>
    /// <remarks>
    /// The area is cut to the visible part of the canvas: beyond the surface's edge
    /// or the current clip there is nothing, or something stale. The part actually
    /// taken is mapped back through the inverse matrix, and the caller draws the
    /// snapshot exactly there. Previously the cut snapshot was drawn back into the
    /// whole rectangle and came out stretched for an element partially outside
    /// the window or a scroll clip.
    /// </remarks>
    private SKImage? SnapshotUnder(SKRect local, out SKRect taken)
    {
        taken = SKRect.Empty;

        // the surface belongs to the caller: it must not be taken into a using,
        // otherwise the next frame would crash
        SKSurface? surface = _canvas.Surface;
        if (surface is null) return null;

        // the area in device pixels: the canvas may be scaled for DPI
        SKMatrix matrix = _canvas.TotalMatrix;
        if (!matrix.TryInvert(out SKMatrix inverse)) return null;

        var subset = SKRectI.Round(matrix.MapRect(local));
        subset.Intersect(_canvas.DeviceClipBounds);

        if (subset.IsEmpty) return null;

        // Snapshot(subset) on the GPU stays a texture and doesn't pull data into
        // the CPU — that is exactly why a sub-area is taken rather than the whole frame
        SKImage? snapshot = surface.Snapshot(subset);
        if (snapshot is null) return null;

        taken = inverse.MapRect(subset);
        return snapshot;
    }

    public override void BlurBackdrop(Rectangle bounds, float radius)
    {
        if (radius <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        var rect = new SKRect(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height);

        using SKImage? snapshot = SnapshotUnder(rect, out SKRect taken);
        if (snapshot is null) return;

        using var filter = SKImageFilter.CreateBlur(radius / 2f, radius / 2f, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };

        _canvas.Save();
        _canvas.ClipRect(rect);

        // the snapshot is drawn back on its own place, but blurred now
        _canvas.DrawImage(snapshot, taken, SKSamplingOptions.Default, paint);

        _canvas.Restore();
    }

    #region Layer capture

    // Captures are raster snapshots independent of the current canvas.
    internal override object CaptureOwner => typeof(SkiaGraphics);

    public override bool SupportsLayerCapture => true;

    public override void BeginCapture(Rectangle bounds)
    {
        int width = (int)MathF.Ceiling(bounds.Width);
        int height = (int)MathF.Ceiling(bounds.Height);

        if (width <= 0 || height <= 0)
        {
            // nothing to capture, but a frame must be pushed onto the stack:
            // EndCapture must find a pair for its Begin
            _captures.Push(new CaptureFrame(null, _canvas, bounds));
            return;
        }

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKSurface? surface = SKSurface.Create(info);

        _captures.Push(new CaptureFrame(surface, _canvas, bounds));

        if (surface is null) return;

        // the element is drawn in its usual coordinates, while the surface starts
        // at zero — move its origin to the area's top-left corner
        surface.Canvas.Translate(-bounds.X, -bounds.Y);

        _canvas = surface.Canvas;
    }

    public override LayerCapture? EndCapture()
    {
        if (_captures.Count == 0)
        {
            ZfContract.Fail("EndCapture without a matching BeginCapture.");
            return null;
        }

        CaptureFrame frame = _captures.Pop();
        _canvas = frame.Previous;

        if (frame.Surface is null) return null;

        SKImage? image = frame.Surface.Snapshot();
        frame.Surface.Dispose();

        return image is null ? null : new SkiaLayerCapture(image, frame.Bounds);
    }

    public override void DrawCapture(
        LayerCapture capture,
        Rectangle target,
        Rectangle? sourceClip = null,
        ColorChannels channels = ColorChannels.All,
        CaptureBlend blend = CaptureBlend.Normal,
        float opacity = 1f)
    {
        if (capture is not SkiaLayerCapture skia) return;
        if (opacity <= 0f || target.Width <= 0 || target.Height <= 0) return;

        // a brush with a filter doesn't go into the pool: the pool holds only plain fills
        using var paint = new SKPaint
        {
            Color = new SKColor(255, 255, 255, (byte)Math.Clamp(opacity * 255f, 0, 255)),
            BlendMode = blend == CaptureBlend.Screen ? SKBlendMode.Screen : SKBlendMode.SrcOver,
        };

        SKColorFilter? filter = ChannelFilter(channels);
        if (filter is not null) paint.ColorFilter = filter;

        if (sourceClip is { } clip)
        {
            // the slice's coordinates are inside the capture, so from its corner
            var source = new SKRect(
                clip.X - skia.Bounds.X,
                clip.Y - skia.Bounds.Y,
                clip.X - skia.Bounds.X + clip.Width,
                clip.Y - skia.Bounds.Y + clip.Height);

            _canvas.DrawImage(
                skia.Image, source,
                new SKRect(target.X, target.Y, target.X + target.Width, target.Y + target.Height),
                SKSamplingOptions.Default, paint);
        }
        else
        {
            _canvas.DrawImage(
                skia.Image,
                new SKRect(target.X, target.Y, target.X + target.Width, target.Y + target.Height),
                SKSamplingOptions.Default, paint);
        }

        filter?.Dispose();
    }

    /// <summary>A matrix that suppresses the unneeded channels. Alpha is not touched,
    /// otherwise transparent places would become visible.</summary>
    private static SKColorFilter? ChannelFilter(ColorChannels channels)
    {
        if (channels == ColorChannels.All) return null;

        float r = channels is ColorChannels.Red or ColorChannels.Magenta or ColorChannels.Yellow ? 1f : 0f;
        float g = channels is ColorChannels.Green or ColorChannels.Cyan or ColorChannels.Yellow ? 1f : 0f;
        float b = channels is ColorChannels.Blue or ColorChannels.Cyan or ColorChannels.Magenta ? 1f : 0f;

        return SKColorFilter.CreateColorMatrix(
        [
            r, 0, 0, 0, 0,
            0, g, 0, 0, 0,
            0, 0, b, 0, 0,
            0, 0, 0, 1, 0,
        ]);
    }

    private sealed class SkiaLayerCapture(SKImage image, Rectangle bounds) : LayerCapture
    {
        public SKImage Image { get; } = image;

        public override Rectangle Bounds { get; } = bounds;

        public override void Dispose() => Image.Dispose();
    }

    #endregion

    public override void Skew(float sx, float sy)
    {
        // SKMatrix.CreateSkew sets the skew relative to the origin;
        // the pivot point is set by the caller through Translate
        _canvas.Concat(SKMatrix.CreateSkew(sx, sy));
    }

    public override void FillNoise(Rectangle bounds, float opacity)
    {
        if (opacity <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        // the shader is shared and lives until the process ends — it must not be taken into a using
        SKShader shader = NoiseShader;

        byte alpha = (byte)Math.Clamp(opacity * 255f, 0, 255);

        using var paint = new SKPaint
        {
            Shader = shader,
            Color = new SKColor(255, 255, 255, alpha),
        };

        _canvas.DrawRect(
            new SKRect(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height),
            paint);
    }

    // the noise is generated once: the procedural texture is the same for all
    // elements, and recreating it every frame is too expensive.
    //
    // Exactly a field, not an expression-bodied property: with the arrow, every
    // access created a new shader, that is, the code did exactly what the line
    // above forbids. A shared instance is safe across threads too —
    // shaders in Skia are immutable.
    private static readonly SKShader NoiseShader =
        SKShader.CreatePerlinNoiseFractalNoise(0.8f, 0.8f, 2, 0f);

    public override void DrawReflection(Rectangle bounds, float heightRatio, float gap, float startOpacity)
    {
        if (heightRatio <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        var source = new SKRect(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height);

        using SKImage? snapshot = SnapshotUnder(source, out SKRect taken);
        if (snapshot is null) return;

        float reflectionHeight = bounds.Height * Math.Clamp(heightRatio, 0f, 1f);
        float top = bounds.Y + bounds.Height + gap;

        var target = new SKRect(bounds.X, top, bounds.X + bounds.Width, top + reflectionHeight);

        // the fade goes from translucent to zero: the reflection must dissolve rather
        // than break off at the edge. It is drawn inside the mirrored coordinates below,
        // where target.Bottom lands right under the element and target.Top furthest
        // from it — so the opaque end is at target.Bottom. It used to be at target.Top,
        // and the reflection faded in the wrong direction: invisible right under the
        // element and brightest away from it
        using SKShader fade = SKShader.CreateLinearGradient(
            new SKPoint(target.Left, target.Bottom),
            new SKPoint(target.Left, target.Top),
            [
                new SKColor(255, 255, 255, (byte)Math.Clamp(startOpacity * 255f, 0, 255)),
                new SKColor(255, 255, 255, 0),
            ],
            null,
            SKShaderTileMode.Clamp);

        using var paint = new SKPaint { Shader = fade, BlendMode = SKBlendMode.DstIn };

        _canvas.Save();
        _canvas.ClipRect(target);

        // mirror vertically relative to the reflection's top edge
        _canvas.Translate(0, target.Top);
        _canvas.Scale(1, -1);
        _canvas.Translate(0, -target.Top - reflectionHeight);

        // only the part of the element actually taken is reflected, at its own
        // share of the reflection's height — a snapshot cut at the surface's edge
        // must not be stretched over the whole reflection
        float fromTop = (taken.Top - source.Top) / source.Height;
        float toTop = (taken.Bottom - source.Top) / source.Height;

        var flipped = new SKRect(
            taken.Left, target.Top + fromTop * reflectionHeight,
            taken.Right, target.Top + toTop * reflectionHeight);

        // the layer is needed so that the fade applies to the reflection,
        // not to what is already drawn under it
        _canvas.SaveLayer(null);
        _canvas.DrawImage(snapshot, flipped, SKSamplingOptions.Default);
        _canvas.DrawRect(flipped, paint);
        _canvas.Restore();

        _canvas.Restore();
    }

    #region Gradient shaders

    // A gradient used to be a new SKShader, a new SKPaint and two new arrays on every
    // draw: a button with a gradient made four allocations, two of them native, every
    // frame it was drawn — sixty a second while its hover animated. The shader is
    // cached now and drawn with the pooled fill brush.
    //
    // The cache key is what the shader is made of — the stops and the gradient's
    // vector from its center —, not where it is: the shader is made around the
    // origin and the canvas is moved to the gradient's center for the draw. A gradient
    // that scrolls or slides keeps its shader; a pure translation changes no pixel.
    // A gradient whose size, angle or stops change makes a new one, as before, and
    // the bounded cache lets the old ones go.
    //
    // ThreadStatic, as the brush pool: snapshot tests draw in parallel. SKShader itself
    // is immutable, but the cache isn't.

    [ThreadStatic]
    private static GenerationalCache<GradientShaderKey, SKShader>? _gradientShaders;

    [ThreadStatic]
    private static int _gradientShadersCreated;

    /// <summary>Gradient shaders made on this thread: the misses of the cache.</summary>
    internal static int GradientShadersCreated => _gradientShadersCreated;

    /// <summary>Gradient shaders in this thread's cache.</summary>
    internal static int GradientShaderCount => _gradientShaders?.Count ?? 0;

    /// <summary>
    /// What a gradient shader is made of: the stops and the vector from the gradient's
    /// center to its end. Looked up with the caller's array, kept with a copy of it:
    /// an array given to <c>FillGradient</c> may be the application's own, edited in
    /// place before the next draw.
    /// </summary>
    private readonly struct GradientShaderKey : IEquatable<GradientShaderKey>
    {
        private readonly GradientStop[] _stops;
        private readonly float _dx;
        private readonly float _dy;
        private readonly int _hash;

        private GradientShaderKey(GradientStop[] stops, float dx, float dy, int hash)
        {
            _stops = stops;
            _dx = dx;
            _dy = dy;
            _hash = hash;
        }

        public static GradientShaderKey Of(GradientStop[] stops, float dx, float dy)
        {
            var hash = new HashCode();
            hash.Add(dx);
            hash.Add(dy);

            foreach (GradientStop stop in stops)
                hash.Add(stop);

            return new GradientShaderKey(stops, dx, dy, hash.ToHashCode());
        }

        /// <summary>The same key over a copy of the stops: the one the cache keeps.</summary>
        public GradientShaderKey Owned() => new([.. _stops], _dx, _dy, _hash);

        public bool Equals(GradientShaderKey other) =>
            _hash == other._hash
            && _dx.Equals(other._dx)
            && _dy.Equals(other._dy)
            && _stops.AsSpan().SequenceEqual(other._stops);

        public override bool Equals(object? obj) => obj is GradientShaderKey other && Equals(other);

        public override int GetHashCode() => _hash;
    }

    public override void FillGradient(Rectangle bounds, CornerRadius radius, GradientStop[] stops, float angle)
    {
        if (stops.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        // the direction is set by an angle: 0 — left to right, 90 — top to bottom
        float radians = angle * MathF.PI / 180f;

        float halfWidth = bounds.Width / 2f;
        float halfHeight = bounds.Height / 2f;

        float dx = MathF.Cos(radians) * halfWidth;
        float dy = MathF.Sin(radians) * halfHeight;

        float cx = bounds.X + halfWidth;
        float cy = bounds.Y + halfHeight;

        GenerationalCache<GradientShaderKey, SKShader> shaders =
            _gradientShaders ??= new GenerationalCache<GradientShaderKey, SKShader>(64, disposeEvicted: true);

        var key = GradientShaderKey.Of(stops, dx, dy);

        if (!shaders.TryGet(key, out SKShader? shader))
        {
            shader = CreateGradientShader(stops, dx, dy);
            shaders.Add(key.Owned(), shader);
            _gradientShadersCreated++;
        }

        // the pooled brush: opaque black, so the shader's own alpha is all there is —
        // what a new SKPaint gave
        SKPaint paint = FillPaint(Colors.Black);
        paint.Shader = shader;

        // the shader is made around the origin: the gradient's center goes there
        _canvas.Save();
        _canvas.Translate(cx, cy);

        try
        {
            Rectangle local = bounds.Offset(-cx, -cy);

            if (radius.IsZero)
            {
                _canvas.DrawRect(new SKRect(local.X, local.Y, local.X + local.Width, local.Y + local.Height), paint);
            }
            else
            {
                using SKRoundRect rounded = MakeRoundRect(local, radius);
                _canvas.DrawRoundRect(rounded, paint);
            }
        }
        finally
        {
            _canvas.Restore();

            // the brush is the pool's: it mustn't keep a shader the cache may dispose
            paint.Shader = null;
        }
    }

    public override void FillRadialGradient(
        Rectangle bounds, CornerRadius radius, GradientStop[] stops, Point center, float gradientRadius)
    {
        ArgumentNullException.ThrowIfNull(stops);

        if (stops.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        (SKColor[] colors, float[] positions) = Ramp(stops);

        // a radius of nothing is all the last stop: Skia draws nothing for it
        using SKShader shader = gradientRadius > 0f
            ? SKShader.CreateRadialGradient(new SKPoint(center.X, center.Y), gradientRadius, colors, positions, SKShaderTileMode.Clamp)
            : SKShader.CreateColor(colors[^1]);

        FillWithShader(bounds, radius, shader);
    }

    public override void FillSweepGradient(
        Rectangle bounds, CornerRadius radius, GradientStop[] stops, Point center, float startAngle)
    {
        ArgumentNullException.ThrowIfNull(stops);

        if (stops.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;

        (SKColor[] colors, float[] positions) = Ramp(stops);

        // Skia's sweep starts at 0° — right — and goes clockwise, as FillPie does; the
        // start is a turn of the shader round the center
        using SKShader shader = SKShader.CreateSweepGradient(
            new SKPoint(center.X, center.Y), colors, positions,
            SKMatrix.CreateRotationDegrees(startAngle, center.X, center.Y));

        FillWithShader(bounds, radius, shader);
    }

    /// <summary>The shape filled by a shader made for this one draw.</summary>
    private void FillWithShader(Rectangle bounds, CornerRadius radius, SKShader shader)
    {
        SKPaint paint = FillPaint(Colors.Black);
        paint.Shader = shader;

        try
        {
            if (radius.IsZero)
            {
                _canvas.DrawRect(new SKRect(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height), paint);
            }
            else
            {
                using SKRoundRect rounded = MakeRoundRect(bounds, radius);
                _canvas.DrawRoundRect(rounded, paint);
            }
        }
        finally
        {
            // the brush is the pool's: it mustn't keep a shader that is disposed now
            paint.Shader = null;
        }
    }

    private static (SKColor[] Colors, float[] Positions) Ramp(GradientStop[] stops)
    {
        var colors = new SKColor[stops.Length];
        var positions = new float[stops.Length];

        for (int i = 0; i < stops.Length; i++)
        {
            Color c = stops[i].Color;
            colors[i] = new SKColor(c.R, c.G, c.B, c.A);
            positions[i] = Math.Clamp(stops[i].Offset, 0f, 1f);
        }

        return (colors, positions);
    }

    /// <summary>The stroke itself blurred, with a mask filter: no layer the size of the
    /// canvas, as the default's blurred layer needs.</summary>
    public override void DrawGlow(Rectangle rect, CornerRadius radius, Color color, float width, float blur)
    {
        if (color.A == 0 || width <= 0f) return;

        using var paint = new SKPaint
        {
            Color = new SKColor(color.R, color.G, color.B, color.A),
            IsAntialias = true,
            IsStroke = true,
            StrokeWidth = width,
        };

        // sigma = blur / 2: the radius as a box shadow's, see DrawShadow
        if (blur > 0f)
            paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur / 2f);

        try
        {
            if (radius.IsZero)
            {
                _canvas.DrawRect(new SKRect(rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height), paint);
            }
            else
            {
                using SKRoundRect rounded = MakeRoundRect(rect, radius);
                _canvas.DrawRoundRect(rounded, paint);
            }
        }
        finally
        {
            paint.MaskFilter?.Dispose();
        }
    }

    /// <summary>A linear gradient from −(dx, dy) to (dx, dy).</summary>
    private static SKShader CreateGradientShader(GradientStop[] stops, float dx, float dy)
    {
        var colors = new SKColor[stops.Length];
        var positions = new float[stops.Length];

        for (int i = 0; i < stops.Length; i++)
        {
            Color c = stops[i].Color;
            colors[i] = new SKColor(c.R, c.G, c.B, c.A);
            positions[i] = Math.Clamp(stops[i].Offset, 0f, 1f);
        }

        return SKShader.CreateLinearGradient(
            new SKPoint(-dx, -dy),
            new SKPoint(dx, dy),
            colors, positions, SKShaderTileMode.Clamp);
    }

    #endregion

    [ThreadStatic]
    private static SKPoint[]? _meshPoints;

    [ThreadStatic]
    private static SKPoint[]? _meshCoordinates;

    // Keep the short final batch separate from the full-size buffers. Otherwise
    // every frame allocates a new pair of arrays for the same mesh tail.
    [ThreadStatic]
    private static SKPoint[]? _tailPoints;
    [ThreadStatic]
    private static SKPoint[]? _tailCoordinates;

    public override void DrawTexturedTriangles16(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<ushort> indices, Image image)
    {
        ValidateTexturedTriangles(vertices, textureCoordinates, indices, image);
        DrawTexture(vertices, textureCoordinates, indices, image);
    }

    public override void DrawTexturedTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<int> indices, Image image)
    {
        ValidateTexturedTriangles(vertices, textureCoordinates, indices, image);
        DrawTexture(vertices, textureCoordinates, indices, image);
    }

    private void DrawTexture<T>(ReadOnlySpan<Point> vertices, ReadOnlySpan<Point> textureCoordinates,
        ReadOnlySpan<T> indices, Image image) where T : unmanaged, System.Numerics.IBinaryInteger<T>
    {
        if (indices.IsEmpty) return;

        using var shader = SKShader.CreateImage(GetOrCreate(image), SKShaderTileMode.Clamp, SKShaderTileMode.Clamp,
            new SKSamplingOptions(SKFilterMode.Linear));
        using var paint = new SKPaint { Shader = shader };
        DrawTriangles(vertices, indices, paint, textureCoordinates, image.Width, image.Height);
    }

    public override void FillTriangles(ReadOnlySpan<Point> vertices, ReadOnlySpan<int> indices, Color color)
    {
        ValidateTriangles(vertices, indices);
        if (indices.IsEmpty || color.A == 0) return;

        DrawTriangles(vertices, indices, FillPaint(color), default, 0, 0);
    }

    private void DrawTriangles<T>(ReadOnlySpan<Point> vertices, ReadOnlySpan<T> indices, SKPaint paint,
        ReadOnlySpan<Point> textureCoordinates, int width, int height) where T : unmanaged, System.Numerics.IBinaryInteger<T>
    {
        // Skia indices are 16-bit. Expand large meshes in bounded chunks
        // without narrowing a vertex index or splitting a triangle.
        const int limit = 12288;
        int size = Math.Min(limit, indices.Length);
        if (_meshPoints?.Length != size) _meshPoints = new SKPoint[size];
        SKPoint[] points = _meshPoints;
        SKPoint[]? coordinates = null;
        if (!textureCoordinates.IsEmpty)
        {
            if (_meshCoordinates?.Length != size) _meshCoordinates = new SKPoint[size];
            coordinates = _meshCoordinates;
        }
        while (!indices.IsEmpty)
        {
            int count = Math.Min(limit, indices.Length);
            if (points.Length != count)
            {
                if (_tailPoints?.Length != count) _tailPoints = new SKPoint[count];
                points = _tailPoints;
                if (coordinates is not null)
                {
                    if (_tailCoordinates?.Length != count) _tailCoordinates = new SKPoint[count];
                    coordinates = _tailCoordinates;
                }
            }
            for (int i = 0; i < count; i++)
            {
                int index = int.CreateTruncating(indices[i]);
                Point point = vertices[index];
                points[i] = new SKPoint(point.X, point.Y);
                if (coordinates is not null)
                {
                    Point uv = textureCoordinates[index];
                    coordinates[i] = new SKPoint(uv.X * width, uv.Y * height);
                }
            }
            using var mesh = SKVertices.CreateCopy(SKVertexMode.Triangles, points, coordinates, null, null);
            _canvas.DrawVertices(mesh, SKBlendMode.Modulate, paint);
            indices = indices[count..];
        }
    }

    public override void FillPolygon(ReadOnlySpan<Point> points, Color color)
    {
        if (points.Length < 3) return;

        using var builder = new SKPathBuilder();
        builder.MoveTo(points[0].X, points[0].Y);

        for (int i = 1; i < points.Length; i++)
            builder.LineTo(points[i].X, points[i].Y);

        builder.Close();

        using SKPath path = builder.Detach();

        _canvas.DrawPath(path, FillPaint(color));
    }

    private readonly record struct CaptureFrame(
        SKSurface? Surface, SKCanvas Previous, Rectangle Bounds);
}