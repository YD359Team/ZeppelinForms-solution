using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class TimelineTests
{
    private static TimeSpan At(int seconds) => TimeSpan.FromSeconds(seconds);

    private static (Form Window, Timeline Ruler) Create()
    {
        var ruler = new Timeline { Duration = At(8), Playhead = At(2) };
        var form = new Form { Size = new Size(408, 100), Content = ruler };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();
        ruler.Focus();
        return (form, ruler);
    }

    [Fact]
    public void OnlyChangesToTheVisibleTimeRaiseAnEvent()
    {
        var ruler = new Timeline { Playhead = At(5), Duration = At(8) };
        Assert.Equal(At(5), ruler.Playhead);
        int changes = 0;
        ruler.PlayheadChanged += (_, _) => changes++;
        ruler.Duration = At(3);
        ruler.Playhead = At(9);
        Assert.Equal(At(3), ruler.Playhead);
        Assert.Equal(1, changes);
        ruler.Duration = TimeSpan.Zero;
        Assert.Equal(TimeSpan.Zero, ruler.Playhead);
        Assert.Equal(2, changes);
        Assert.Throws<ArgumentOutOfRangeException>(() => ruler.Step = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => ruler.Duration = At(-1));
    }

    [Fact]
    public void MarkerNavigationRespectsEditsDuplicatesAndClipBounds()
    {
        var (form, ruler) = Create();
        ruler.Markers.AddRange([At(10), At(6), At(2), At(-1), At(6)]);
        form.OnKeyDown(Key.Right, KeyModifiers.Control, false);
        Assert.Equal(At(6), ruler.Playhead);
        form.OnKeyDown(Key.Right, KeyModifiers.Control, false);
        Assert.Equal(At(8), ruler.Playhead);
        ruler.Markers.ReplaceAll([At(3), At(5)]);
        form.OnKeyDown(Key.Left, KeyModifiers.Control, false);
        Assert.Equal(At(5), ruler.Playhead);
        form.OnKeyDown(Key.Home, KeyModifiers.None, false);
        form.OnKeyDown(Key.Right, KeyModifiers.None, false);
        Assert.Equal(ruler.Step, ruler.Playhead);
        ruler.Step = TimeSpan.MaxValue;
        form.OnKeyDown(Key.Right, KeyModifiers.None, false);
        Assert.Equal(ruler.Duration, ruler.Playhead);
    }

    [Fact]
    public void ADragOutsideTheControlStopsAtTheClipBoundary()
    {
        var (form, ruler) = Create();
        Point origin = ruler.GetAbsolutePosition();
        form.OnPointerDown(new Point(origin.X + ruler.ActualSize.Width / 2, origin.Y + 10));
        Assert.Equal(At(4), ruler.Playhead);
        var outside = new Point(origin.X + ruler.ActualSize.Width + 30, origin.Y + 10);
        form.OnPointerMove(outside);
        form.OnPointerUp(outside);
        Assert.Equal(At(8), ruler.Playhead);
        form.OnPointerMove(origin);
        Assert.Equal(At(8), ruler.Playhead);
    }

    private sealed class RecordingGraphics : HeadlessGraphics
    {
        public List<float> MarkerPositions { get; } = [];

        public override void DrawLine(Point from, Point to, Color color, float width)
        {
            if (width == 3 && from.Y > 0 && from.X == to.X)
                MarkerPositions.Add(from.X);
        }
    }

    [Fact]
    public void DenseMarkersShareOneStrokeAndOutOfRangeTimesStayHidden()
    {
        var (_, ruler) = Create();
        ruler.Markers.AddRange([At(-1), At(2), At(2) + TimeSpan.FromTicks(1), At(6), At(9)]);
        var graphics = new RecordingGraphics();
        ElementTreeRenderer.Draw(ruler, graphics);
        Assert.Collection(graphics.MarkerPositions,
            x => Assert.True(x < ruler.ActualSize.Width / 2),
            x => Assert.True(x > ruler.ActualSize.Width / 2));
    }

    [Fact]
    public void AnInterruptedScrubRestoresThePreviousTime()
    {
        var (form, ruler) = Create();
        Point origin = ruler.GetAbsolutePosition();
        HeadlessInput.TouchDown(form, 1, origin.X + ruler.ActualSize.Width / 2, origin.Y + 10);
        Assert.Equal(At(4), ruler.Playhead);
        HeadlessInput.TouchCancel(form, 1);
        Assert.Equal(At(2), ruler.Playhead);
    }
}
