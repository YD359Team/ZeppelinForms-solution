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
