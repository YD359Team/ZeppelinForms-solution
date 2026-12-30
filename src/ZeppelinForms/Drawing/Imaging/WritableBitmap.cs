namespace ZeppelinForms.Drawing.Imaging;

/// <summary>A reusable image in premultiplied RGBA byte order. Update it on
/// the drawing thread, then invalidate the control displaying the image.</summary>
public sealed class WritableBitmap
{
    /// <summary>The same image can stay assigned to a control across updates.
    /// Always write through UpdatePixels so renderer caches see the change.</summary>
    public Image Image { get; }
    public int Width => Image.Width;
    public int Height => Image.Height;

    internal long Version { get; private set; }
    private const int HistorySize = 16;
    private readonly PixelPatch[] _patches = new PixelPatch[HistorySize];

    public WritableBitmap(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Image = new Image(width, height, new byte[checked(width * height * 4)]) { SourceBitmap = this };
    }

    /// <summary>Replace all pixels from tightly packed rows.</summary>
    public void UpdatePixels(ReadOnlySpan<byte> pixels) =>
        UpdatePixels(0, 0, Width, Height, pixels);

    /// <summary>Replace a rectangle. Stride is measured in bytes. Zero means
    /// tightly packed rows. The last row needs no trailing padding.</summary>
    public void UpdatePixels(int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Width - x);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, Height - y);

        int bytes = width * 4;
        if (stride == 0) stride = bytes;
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, bytes);
        if ((long)(height - 1) * stride + bytes > pixels.Length)
            throw new ArgumentException("The pixel buffer does not contain every row.", nameof(pixels));

        Span<byte> destination = Image.Pixels;
        if (width == Width && stride == bytes)
            pixels[..(bytes * height)].CopyTo(destination[(y * bytes)..]);
        else
        {
            // Moving a rectangle inside the same image must not overwrite
            // source rows that have yet to be read.
            if (pixels.Overlaps(destination))
                pixels = pixels[..((height - 1) * stride + bytes)].ToArray();

            for (int row = 0; row < height; row++)
                pixels.Slice(row * stride, bytes).CopyTo(destination[(((y + row) * Width + x) * 4)..]);
        }

        _patches[(int)(Version % HistorySize)] = new PixelPatch(x, y, width, height);
        Version++;
    }

    // Renderers may be several brush stamps apart. Keep only the rectangles,
    // since the image already contains the latest pixels for their union.
    internal PixelPatch ChangesSince(long version)
    {
        if (version < 0 || version >= Version || Version - version > HistorySize)
            return new PixelPatch(0, 0, Width, Height);

        PixelPatch first = _patches[(int)(version % HistorySize)];
        int left = first.X, top = first.Y;
        int right = left + first.Width, bottom = top + first.Height;
        for (long i = version + 1; i < Version; i++)
        {
            PixelPatch patch = _patches[(int)(i % HistorySize)];
            left = Math.Min(left, patch.X);
            top = Math.Min(top, patch.Y);
            right = Math.Max(right, patch.X + patch.Width);
            bottom = Math.Max(bottom, patch.Y + patch.Height);
        }
        return new PixelPatch(left, top, right - left, bottom - top);
    }
}

internal readonly record struct PixelPatch(int X, int Y, int Width, int Height);
