using ZeppelinForms.Drawing.Primitives;

namespace ZeppelinForms.Browser;

/// <summary>Invalidations coalesced until the next animation frame.</summary>
internal sealed class BrowserDamage
{
    private bool _full = true;
    private Rectangle? _bounds;

    internal void Add(Rectangle? bounds)
    {
        if (bounds is not { } rect || rect.Width <= 0 || rect.Height <= 0 ||
            !float.IsFinite(rect.X) || !float.IsFinite(rect.Y) ||
            !float.IsFinite(rect.Right) || !float.IsFinite(rect.Bottom))
            _full = true;
        else if (!_full)
            _bounds = _bounds is { } previous ? previous.Union(rect) : rect;
    }

    // Consume before drawing so an invalidation during paint belongs to the next frame.
    internal PixelRegion? Take(int width, int height, float scale, int windows)
    {
        bool full = _full;
        Rectangle? bounds = _bounds;
        _bounds = null;
        _full = false;
        if (full || windows != 1 || bounds is not { } r ||
            width <= 0 || height <= 0 || !float.IsFinite(scale) || scale <= 0)
            return null;

        // Round outward and include a physical pixel for antialiased edges.
        int left = (int)Math.Clamp(Math.Floor((double)r.X * scale) - 1, 0, width);
        int top = (int)Math.Clamp(Math.Floor((double)r.Y * scale) - 1, 0, height);
        int right = (int)Math.Clamp(Math.Ceiling((double)r.Right * scale) + 1, 0, width);
        int bottom = (int)Math.Clamp(Math.Ceiling((double)r.Bottom * scale) + 1, 0, height);
        if (right <= left || bottom <= top ||
            (left == 0 && top == 0 && right == width && bottom == height))
            return null;

        return new PixelRegion(left, top, right - left, bottom - top);
    }
}

internal readonly record struct PixelRegion(int X, int Y, int Width, int Height)
{
    internal Rectangle LogicalClip(float scale) => new(X / scale, Y / scale, Width / scale, Height / scale);

    // A caret can otherwise copy thousands of full-width scanlines. Keep
    // short or wide bands on the single-copy path and bound retained storage.
    internal const int MaxTileBytes = 256 * 1024;

    internal bool ShouldPack(int stride) =>
        (long)Height * stride >= 64 * 1024 && (long)Width * 4 <= stride / 4 &&
        (long)Width * Height <= MaxTileBytes / 4;

    internal Span<byte> Pack(Span<byte> pixels, int stride, Span<byte> destination)
    {
        int rowBytes = checked(Width * 4);
        Span<byte> packed = destination[..checked(rowBytes * Height)];
        Span<byte> rows = Rows(pixels, stride);
        int left = checked(X * 4);
        for (int i = 0; i < Height; i++)
            rows.Slice(i * stride, stride).Slice(left, rowBytes).CopyTo(packed.Slice(i * rowBytes, rowBytes));
        return packed;
    }

    internal Span<byte> Rows(Span<byte> pixels, int stride) =>
        pixels.Slice(checked(Y * stride), checked(Height * stride));
}
