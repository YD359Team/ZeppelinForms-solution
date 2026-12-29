using Xunit;
using ZeppelinForms.Apple;

namespace ZeppelinForms.UnitTests;

public class AppleInputTests
{
    [Fact]
    public void FingersKeepSeparateIdsWithoutPromotingASecondFinger()
    {
        var contacts = new AppleContacts();
        Assert.True(contacts.Begin(11, out var first));
        Assert.False(contacts.Begin(11, out _));
        Assert.True(contacts.Begin(12, out var second));
        Assert.NotEqual(first.Id, second.Id);
        Assert.True(first.Primary);
        Assert.False(second.Primary);
        Assert.True(contacts.End(11, out var released));
        Assert.Equal(first, released);
        Assert.True(contacts.Move(12, out var moved));
        Assert.Equal(second, moved);
        Assert.True(contacts.Begin(13, out var third));
        Assert.False(third.Primary);
        Assert.False(contacts.End(11, out _));
    }

    [Fact]
    public void LosingFocusDiscardsLateEventsAndAllowsANewGesture()
    {
        var contacts = new AppleContacts();
        contacts.Begin(21, out var old);
        contacts.Begin(22, out _);
        contacts.Reset();
        Assert.False(contacts.Move(21, out _));
        Assert.False(contacts.End(22, out _));
        Assert.True(contacts.Begin(21, out var fresh));
        Assert.True(fresh.Primary);
        Assert.NotEqual(old.Id, fresh.Id);
    }

    [Fact]
    public void BothScrollAxesAccumulateFractionsUntilFocusIsLost()
    {
        var scroll = new AppleScroll();
        Assert.Equal((0, 0), scroll.Add(0.75, -0.5, true));
        Assert.Equal((-1, 1), scroll.Add(0.75, -0.75, true));
        scroll.Reset();
        Assert.Equal((0, 0), scroll.Add(0.5, -0.75, true));
        scroll.Reset();
        Assert.Equal((120, -240), scroll.Add(-2, 1, false));
    }
}
