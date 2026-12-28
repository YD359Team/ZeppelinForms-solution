using SkiaSharp;
using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Headless;
using ZeppelinForms.Skia;

namespace ZeppelinForms.UnitTests;

public class DrawLinesTests
{
    private sealed class Recorder : HeadlessGraphics
    {
        public List<(Point, Point, Color, float)> Lines { get; } = [];

        public override void DrawLine(Point from, Point to, Color color, float width) =>
            Lines.Add((from, to, color, width));
    }

    [Fact]
    public void PairsStayIndependentAndKeepTheirStyle()
    {
        var g = new Recorder();
        Point[] points = [new(1, 2), new(3, 4), new(8, 9), new(8, 9)];
        g.DrawLines([], Colors.Black, 1);
        g.DrawLines(points, Colors.Black, 2);
        Assert.Collection(g.Lines,
            line => Assert.Equal((points[0], points[1], Colors.Black, 2f), line),
            line => Assert.Equal((points[2], points[3], Colors.Black, 2f), line));
    }

    [Fact]
    public void AnUnpairedEndpointFailsBeforeDrawing()
    {
        var g = new Recorder();
        Assert.Throws<ArgumentException>("points", () => g.DrawLines(new Point[129], Colors.Black, 1));
        Assert.Empty(g.Lines);
    }

    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(129)]
    public void SkiaDrawsEverySegmentWithoutConnectingNeighbours(int count)
    {
        using var bitmap = new SKBitmap(24, count * 6);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        var g = new SkiaGraphics(canvas);
        var points = new Point[count * 2];
        for (int i = 0; i < count; i++)
        {
            points[i * 2] = new Point(2, 6 * i + 2);
            points[i * 2 + 1] = new Point(20, 6 * i + 2);
        }

        g.DrawLines(points, Colors.Black, 2);
        canvas.Flush();
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(SKColors.Black, bitmap.GetPixel(10, i * 6 + 2));
            Assert.Equal(SKColors.White, bitmap.GetPixel(10, i * 6 + 5));
        }
    }
}
