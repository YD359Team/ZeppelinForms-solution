using Xunit;
using ZeppelinForms.Browser;
using ZeppelinForms.Drawing.Primitives;

namespace ZeppelinForms.UnitTests;

public class BrowserDamageTests
{
    private static BrowserDamage AfterFirstFrame()
    {
        var damage = new BrowserDamage();
        damage.Add(new Rectangle(1, 2, 3, 4));
        Assert.Null(damage.Take(100, 50, 1, 1));
        return damage;
    }

    [Fact]
    public void NarrowRepaintsTransferOnlyTheDirtyPixelsIncludingTheLastCorner()
    {
        const int stride = 1920 * 4;
        var region = new PixelRegion(1916, 0, 4, 1080);
        Assert.True(region.ShouldPack(stride));
        byte[] frame = new byte[stride * 1080];
        for (int row = 0; row < 1080; row++)
            frame.AsSpan((row + 1) * stride - 16, 16).Fill((byte)(1 + row % 255));

        byte[] scratch = new byte[PixelRegion.MaxTileBytes];
        Span<byte> packed = region.Pack(frame, stride, scratch);
        Assert.Equal(17280, packed.Length);
        for (int row = 0; row < 1080; row++)
            Assert.True(packed.Slice(row * 16, 16).SequenceEqual(frame.AsSpan((row + 1) * stride - 16, 16)));

        frame[41 * stride + 1918 * 4] = 123;
        var middle = new PixelRegion(1918, 41, 1, 12);
        Assert.True(middle.ShouldPack(stride));
        Span<byte> reused = middle.Pack(frame, stride, scratch);
        Assert.Equal(48, reused.Length);
        Assert.Equal(123, reused[0]);
        Assert.Equal(53, reused[^1]);
    }

    [Fact]
    public void WideShortAndOversizedRepaintsUseTheOriginalBand()
    {
        const int stride = 1024 * 4;
        Assert.False(new PixelRegion(0, 0, 257, 16).ShouldPack(stride));
        Assert.False(new PixelRegion(0, 0, 1, 15).ShouldPack(stride));
        Assert.True(new PixelRegion(0, 0, 256, 256).ShouldPack(stride));
        Assert.False(new PixelRegion(0, 0, 256, 257).ShouldPack(stride));
    }

    [Fact]
    public void DirtyBoundsAreMergedRoundedOutAndClamped()
    {
        BrowserDamage damage = AfterFirstFrame();
        damage.Add(new Rectangle(-3, 3, 10, 4));
        damage.Add(new Rectangle(10, 6, 5, 5));
        PixelRegion region = Assert.IsType<PixelRegion>(damage.Take(100, 50, 1.5f, 1));
        Assert.Equal(new PixelRegion(0, 3, 24, 15), region);
        Assert.Equal(new Rectangle(0, 2, 16, 10), region.LogicalClip(1.5f));
    }

    [Fact]
    public void FullRequestsOverrideSmallInvalidationsInEitherOrder()
    {
        BrowserDamage damage = AfterFirstFrame();
        var small = new Rectangle(2, 3, 4, 5);
        damage.Add(small);
        damage.Add(null);
        damage.Add(small);
        Assert.Null(damage.Take(100, 50, 1, 1));
        damage.Add(small);
        Assert.Null(damage.Take(100, 50, 1, 2));
        damage.Add(small);
        Assert.Equal(new PixelRegion(1, 2, 6, 7), damage.Take(100, 50, 1, 1));
    }

    [Fact]
    public void ResizingReplacesTheOldClipAndTheLastRowFitsTheBuffer()
    {
        BrowserDamage damage = AfterFirstFrame();
        damage.Add(new Rectangle(3, 4, 5, 6));
        damage.Add(null);
        Assert.Null(damage.Take(10, 8, 1, 1));
        damage.Add(new Rectangle(7, 7, 8, 8));
        PixelRegion region = Assert.IsType<PixelRegion>(damage.Take(10, 8, 1, 1));
        Assert.Equal(new PixelRegion(6, 6, 4, 2), region);
        byte[] frame = new byte[320];
        region.Rows(frame, 40).Fill(42);
        Assert.Equal(0, frame[239]);
        Assert.Equal(42, frame[240]);
        Assert.Equal(42, frame[^1]);
    }
}
