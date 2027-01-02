using Xunit;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Charts;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class ScientificChartTests
{
    public ScientificChartTests() => _ = new HeadlessPlatform();

    private sealed class Recorder : HeadlessGraphics
    {
        public List<Image> Images { get; } = [];
        public List<Point[]> Lines { get; } = [];
        public override void DrawImage(Rectangle rect, Image image, ImageFlip flip = ImageFlip.None,
            ImageLayout layout = ImageLayout.Stretch) => Images.Add(image);
        public override void DrawLines(ReadOnlySpan<Point> points, Color color, float width) => Lines.Add(points.ToArray());
        public override void DrawPolyline(ReadOnlySpan<Point> points, Color color, float width) => Lines.Add(points.ToArray());
    }

    [Fact]
    public void TheHeatMapCopiesItsSamplesAndReusesTheRasterUntilThePaletteChanges()
    {
        var chart = new HeatMapChart { Size = new Size(200, 126), ColorAxis = new ColorAxis(0, 1, Colors.Black, Colors.White) };
        float[] data = [0, 1, float.NaN, 2];
        chart.SetData(2, 2, data);
        data[0] = 1;
        var g = new Recorder();
        chart.Draw(g);
        chart.Draw(g);
        Assert.Same(g.Images[0], g.Images[1]);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 255, 255, 255, 0, 0, 0, 0, 255, 255, 255, 255 }, g.Images[0].Pixels);
        Assert.True(chart.TryGetCell(new Point(130, 75), out int column, out int row));
        Assert.Equal((1, 1), (column, row));
        Assert.False(chart.TryGetCell(new Point(130, 112), out _, out _));
        chart.ColorAxis = new ColorAxis(-1, 2, Colors.Blue, Colors.Red);
        chart.Draw(g);
        Assert.NotSame(g.Images[0], g.Images[2]);
        Assert.Throws<ArgumentException>(() => chart.SetData(2, 3, data));
        Assert.Equal(2, chart.Rows);
    }

    [Fact]
    public void AnIsolineIsInterpolatedBetweenCentersAndSkipsMissingCells()
    {
        var chart = new HeatMapChart { Size = new Size(200, 126), ContourLevel = 0.5f };
        var g = new Recorder();
        chart.SetData(2, 2, [0, 1, 0, 1]);
        chart.Draw(g);
        Assert.Equal([new Point(100, 25), new Point(100, 75)], Assert.Single(g.Lines));
        chart.SetData(2, 2, [0, 1, float.NaN, 1]);
        chart.Draw(g);
        Assert.Single(g.Lines);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void PolarValuesRoundTripWithRotatedAndLogarithmicAxes(bool clockwise, bool inverted)
    {
        var chart = new PolarChart
        {
            Size = new Size(300, 240),
            AngleAxis = new AngleAxis(90, clockwise),
            RadiusAxis = new RadiusAxis(1, 1000, logarithmic: true, inverted: inverted),
        };
        Assert.True(chart.TryProject(new Point(45, 10), out var p));
        Assert.True(chart.TryUnproject(p, out var value));
        Assert.Equal(45f, value.X, 0.001f);
        Assert.Equal(10f, value.Y, 0.001f);
        Assert.False(chart.TryProject(new Point(0, 0), out _));
        Assert.False(chart.TryUnproject(new Point(0, 0), out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RadiusAxis(0, 10, logarithmic: true));
    }

    [Fact]
    public void AFunctionIsSampledOncePerPointPerPaint()
    {
        int calls = 0;
        var line = new LineChart
        {
            Size = new Size(600, 300),
            FunctionSamples = 100,
            Function = x => { calls++; return x; },
        };
        var g = new Recorder();
        line.Draw(g);
        Assert.Equal(100, calls);
        line.Draw(g);
        Assert.Equal(200, calls);
    }

    [Fact]
    public void DenseSeriesKeepThePeakAndNeverConnectAcrossMissingData()
    {
        const int length = 10000;
        var values = new float[length];
        values[17] = 100;
        values[6789] = float.NaN;
        var series = new ChartSeries();
        series.Values.AddRange(values);
        var chart = new LineChart { Size = new Size(400, 200), Series = { series }, ShowPoints = false };
        chart.Categories.AddRange(Enumerable.Repeat("", length));
        var g = new Recorder();
        chart.Draw(g);
        Assert.Equal(2, g.Lines.Count);
        Assert.True(g.Lines.Sum(points => points.Length) < 2000);
        Assert.Contains(g.Lines[0], p => p.Y < 10);
        Assert.True(g.Lines[0][^1].X < g.Lines[1][0].X);
        Assert.All(g.Lines[1], p => Assert.True(float.IsFinite(p.Y) && p.Y > 100));
    }

    [Fact]
    public void MissingPolarSamplesBreakTheLine()
    {
        var chart = new PolarChart { Size = new Size(300, 240) };
        chart.Samples.AddRange([new(0, 1), new(30, 1), new(60, float.NaN), new(90, 1), new(180, 1)]);
        var g = new Recorder();
        chart.Draw(g);
        Assert.Equal(2, g.Lines.Count);
        Assert.All(g.Lines, line => Assert.Equal(2, line.Length));
    }
}
