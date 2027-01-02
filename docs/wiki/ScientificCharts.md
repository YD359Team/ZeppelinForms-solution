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
