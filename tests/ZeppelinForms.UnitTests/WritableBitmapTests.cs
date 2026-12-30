using SkiaSharp;
using Xunit;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Skia;

namespace ZeppelinForms.UnitTests;

public class WritableBitmapTests
{
    [Fact]
    public void SeparateCanvasesCanUploadTheSameImageConcurrently()
    {
        const int size = 512;
        var pixels = new byte[size * size * 4];
        Array.Fill(pixels, byte.MaxValue);
        var image = new Image(size, size, pixels);
        var options = new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken };
        Parallel.For(0, 16, options, _ =>
        {
            using var target = new SKBitmap(8, 8);
            using var canvas = new SKCanvas(target);
            new SkiaGraphics(canvas).DrawImage(new Rectangle(0, 0, 8, 8), image);
            canvas.Flush();
            Assert.Equal(SKColors.White, target.GetPixel(4, 4));
        });
    }

    [Fact]
    public void BrushStampsMergeForEachRendererUntilHistoryExpires()
    {
        var bitmap = new WritableBitmap(64, 64);
        for (int x = 0; x < 17; x++)
            bitmap.UpdatePixels(x, 12, 1, 1, [255, 0, 0, 255]);

        Assert.Equal(new PixelPatch(0, 0, 64, 64), bitmap.ChangesSince(0));
        Assert.Equal(new PixelPatch(1, 12, 16, 1), bitmap.ChangesSince(1));
        Assert.Equal(new PixelPatch(16, 12, 1, 1), bitmap.ChangesSince(16));
        bitmap.UpdatePixels(14, 11, 1, 1, [0, 0, 0, 0]);
        Assert.Equal(new PixelPatch(14, 11, 3, 2), bitmap.ChangesSince(16));
        Assert.Equal(new PixelPatch(14, 11, 1, 1), bitmap.ChangesSince(17));
    }

    [Fact]
    public void StrideSkipsPaddingAndTheImageKeepsItsIdentity()
    {
        var bitmap = new WritableBitmap(3, 2);
        Image image = bitmap.Image;
        bitmap.UpdatePixels(1, 0, 1, 2, [1, 2, 3, 4, 99, 99, 5, 6, 7, 8], 6);
        Assert.Same(image, bitmap.Image);
        Assert.Equal(new byte[] {
            0, 0, 0, 0, 1, 2, 3, 4, 0, 0, 0, 0,
            0, 0, 0, 0, 5, 6, 7, 8, 0, 0, 0, 0 }, image.Pixels);
    }

    [Fact]
    public void OverlappingRowsReadTheOriginalSource()
    {
        var bitmap = new WritableBitmap(2, 3);
        bitmap.UpdatePixels(0, 0, 1, 2, [1, 0, 0, 255, 2, 0, 0, 255]);
        bitmap.UpdatePixels(0, 1, 1, 2, bitmap.Image.Pixels, 8);
        Assert.Equal(1, bitmap.Image.Pixels[8]);
        Assert.Equal(2, bitmap.Image.Pixels[16]);
    }

    [Fact]
    public void InvalidPatchesDoNotWriteAnyRows()
    {
        var bitmap = new WritableBitmap(2, 2);
        Assert.Throws<ArgumentException>("pixels", () => bitmap.UpdatePixels(0, 0, 1, 2, [1, 2, 3, 4]));
        Assert.Throws<ArgumentOutOfRangeException>("stride", () => bitmap.UpdatePixels(0, 0, 1, 2, new byte[8], 3));
        Assert.Throws<ArgumentOutOfRangeException>("width", () => bitmap.UpdatePixels(1, 0, int.MaxValue, 1, []));
        Assert.Throws<OverflowException>(() => new WritableBitmap(int.MaxValue, 2));
        Assert.Equal(new byte[16], bitmap.Image.Pixels);
        Assert.Equal(0L, bitmap.Version);
    }

    [Fact]
    public void SkiaRefreshesPatchesAndCatchesUpAfterMissedUpdates()
    {
        using var target = new SKBitmap(3, 2);
        using var canvas = new SKCanvas(target);
        var g = new SkiaGraphics(canvas);
        var bitmap = new WritableBitmap(3, 2);
        void Draw()
        {
            canvas.Clear(SKColors.White);
            g.DrawImage(new Rectangle(0, 0, 3, 2), bitmap.Image);
            canvas.Flush();
        }

        Draw();
        bitmap.UpdatePixels(1, 0, 1, 2, [255, 0, 0, 255, 0, 255, 0, 255]);
        Draw();
        Assert.Equal(SKColors.Red, target.GetPixel(1, 0));
        Assert.Equal(new SKColor(0, 255, 0), target.GetPixel(1, 1));
        bitmap.UpdatePixels(1, 0, 1, 1, [0, 0, 0, 0]);
        Draw();
        Assert.Equal(SKColors.White, target.GetPixel(1, 0));
        Assert.Equal(new SKColor(0, 255, 0), target.GetPixel(1, 1));
        bitmap.UpdatePixels(0, 0, 1, 1, [0, 0, 255, 255]);
        bitmap.UpdatePixels(2, 1, 1, 1, [255, 0, 0, 255]);
        Draw();
        Assert.Equal(SKColors.Blue, target.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, target.GetPixel(2, 1));
    }
}
