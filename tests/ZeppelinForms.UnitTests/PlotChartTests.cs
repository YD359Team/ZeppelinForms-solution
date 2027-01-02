using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls.Charts;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class PlotChartTests
{
    [Fact]
    public void AStreamingWindowPublishesOnlyTheFinalBatch()
    {
        var series = new ChartSeries { Values = { 1, 2, 3 } };
        int changes = 0;
        series.Values.CollectionChanged += (_, _) => changes++;
        series.AppendWindow([4, 5], 4);
        Assert.Equal([2f, 3f, 4f, 5f], series.Values.ToArray());
        series.AppendWindow([6, 7, 8, 9], 2);
        Assert.Equal([8f, 9f], series.Values.ToArray());
        Assert.Equal(2, changes);
        Assert.Throws<ArgumentOutOfRangeException>(() => series.AppendWindow([], 0));
    }

    [Fact]
    public void HistogramCountsTheLastEdgeOnceAndIgnoresMissingAndOutOfRangeValues()
    {
        var bins = PlotSeries.Histogram("Counts", [-1, 0, 0.3, 1, 2, 3, 3.1, double.NaN], 0, 3, 3);
        Assert.Equal([2d, 1d, 2d], bins.Data.Select(b => b.Y));
        Assert.Equal(3d, bins.Data[^1].B);
    }

    [Fact]
    public void BoxWhiskersAndQuartilesUseOnlyFiniteValues()
    {
        var box = PlotSeries.Box("Group", 1, [4, 2, double.NaN, 1, 3]);
        var p = Assert.Single(box.Data);
        Assert.Equal((1d, 1.75, 2.5, 3.25, 4d), (p.A, p.B, p.Y, p.C, p.D));
        Assert.Throws<ArgumentException>(() => PlotSeries.Box("Missing", 0, [double.NaN]));
    }

    [Fact]
    public void ASharedInvertedLogAxisZoomsAndResetsAndDetachesWithTheView()
    {
        var axis = new PlotAxis(1, 100, true, true);
        Assert.Equal(10d, axis.ValueAt(0.5), 0.00001);
        Assert.Equal(0.5, axis.Normalize(10), 0.00001);
        var chart = new PlotChart
        {
            XAxis = axis,
            YAxis = new PlotAxis(0, 10),
            Series = { PlotSeries.Bubbles("Weight", [(2, 2, 9)]), PlotSeries.Vectors("Flow", [(10, 5, 1, 1)]) },
            SecondarySeries = { PlotSeries.Box("Score", 4, [0.2, 0.7]) },
            Annotations = { (20, 2, "Mark") },
        };
        var peer = new PlotChart { XAxis = axis };
        var form = new Form { Size = new Size(500, 300), Content = chart };
        var other = new Form { Size = new Size(500, 300), Content = peer };
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(form);
        var linked = platform.CreateWindow(other);
        try
        {
            form.UpdateLayout();
            other.UpdateLayout();
            chart.Draw(new HeadlessGraphics());
            other.TakeDirtyRegion();
            form.OnPointerDown(new Point(120, 110));
            form.OnPointerUp(new Point(315, 110));
            Assert.InRange(axis.Minimum, 1.1, 9);
            Assert.InRange(axis.Maximum, 20, 99);
            Assert.NotNull(other.TakeDirtyRegion());
            other.Content = null;
            other.TakeDirtyRegion();
            axis.Reset();
            Assert.Equal(1d, axis.Minimum);
            Assert.Equal(100d, axis.Maximum);
            Assert.Null(other.TakeDirtyRegion());
        }
        finally
        {
            linked.Close();
            window.Close();
        }
    }
}
