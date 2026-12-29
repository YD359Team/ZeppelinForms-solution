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
    private PixelPatch _last;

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

        _last = new PixelPatch(x, y, width, height);
        Version++;
    }

    // Each consumer remembers its own version. A renderer that missed a
    // change must not rely on the last patch alone.
    internal PixelPatch ChangesSince(long version) =>
        version == Version - 1 && Version != 0 ? _last : new PixelPatch(0, 0, Width, Height);
}

internal readonly record struct PixelPatch(int X, int Y, int Width, int Height);
