# Heat maps and polar plots

The **Charts** gallery contains both examples. Import
`ZeppelinForms.Forms.Controls.Charts` and `ZeppelinForms.Drawing.Primitives`.

## Heat map

```csharp
var heat = new HeatMapChart
{
    ColorAxis = new ColorAxis(-1, 1, Colors.Blue, Colors.Red),
    ContourLevel = 0,
};
heat.SetData(3, 2, [-1, -0.5f, 0, 0.5f, 1, float.NaN]);
```

Supply one value per cell from left to right, then top to bottom. The chart
copies the span. Finite values outside the axis range clamp to its endpoints.
Nonfinite samples are transparent and break the optional contour. The contour
interpolates between sample centers and resolves ambiguous cells by their center
value. Use `TryGetCell` with control-local coordinates after layout. The color
legend is outside the data rectangle. Call `SetData(0, 0, [])` to clear the chart.

The color raster is reused until the data or palette changes. Contours also
depend on the plot size and level. The benchmark scenarios measure warmed
repaints of 10,000, 100,000 and 1,000,000 cells. They exclude data ingestion.

## Polar coordinates

```csharp
var polar = new PolarChart
{
    AngleAxis = new AngleAxis(90, clockwise: true),
    RadiusAxis = new RadiusAxis(1, 1000, logarithmic: true),
};
polar.Samples.AddRange([new(0, 10), new(45, 50), new(90, 100)]);
```

X holds degrees and Y holds the radius. The default zero points right and
angles increase counterclockwise. The example uses compass bearings. Invert
the radius axis with `inverted: true`. The logarithmic minimum must be positive.
Samples are connected in collection order. Repeat the first point to close
a curve. A nonfinite or out-of-range sample starts a gap. Use `TryProject`
and `TryUnproject` for coordinate conversions after layout. At the center
the angle is defined as zero. Turn off pointer readouts with `ShowReadout`.

## Dense line charts

A `LineChart` samples a function once per requested point during a paint.
A pointer readout can evaluate one more point at the exact cursor position.
For category series with more than four samples per horizontal unit, the
renderer retains the first, last, minimum and maximum of each bucket in
their original order. Missing and infinite values interrupt the line. Hover
still looks up the original data. Use `ShowPoints = false` for long traces.

To feed a scrolling trace, initialize a fixed number of category labels,
then call `series.AppendWindow(batch, capacity)` on the UI thread. The newest
values survive and observers get one notification per batch. A full window
is copied when it shifts. Batch the producer's updates at the display rate.

## Linked numeric plots

```csharp
var days = new PlotAxis(0, 7)
{
    Formatter = day => new DateTime(2027, 1, 1).AddDays(day).ToString("dd MMM"),
};
var arrivals = new PlotChart
{
    XAxis = days, YAxis = new PlotAxis(0, 5),
    Series = { PlotSeries.Histogram("Visits", [0.1, 1, 1.2, 6, 7], 0, 7, 7) },
};
var load = new PlotChart
{
    XAxis = days, YAxis = new PlotAxis(0, 100),
    Series = { PlotSeries.Box("Latency", 3, [20, 30, 40, 85, 95]) },
    Annotations = { (3.5, 60, "Review") },
};
```

Drag horizontally to select a range. Right-click resets the original interval.
Changes to the same axis update every attached plot. Use `SecondarySeries`
with `SecondaryYAxis` for another scale on the right. Each axis supports
logarithmic and reversed scales. A formatter maps numeric tick values to
dates, elapsed time or category labels. Hover reads the primary coordinates.
Annotations are also in the primary scale.

- Histogram bins include their lower bound. Only the last includes its upper bound.
- Boxes interpolate quartiles at ranks `p * (n - 1)`. Whiskers span the finite sample range.
- Bubble weight sets the squared radius in logical units. Vector components
  are offsets in data units.
- Stacked areas use nonnegative samples at consecutive integer positions.
  Use a linear Y axis so the zero baseline is visible.

Series copy the input at creation. Replace a series or use `Series.ReplaceAll`
for a batch update. After layout, use the standard `RenderToImage()` on
the chart for raster export on a host that supports snapshots.
