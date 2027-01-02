using System.Globalization;
using ZeppelinForms.Core.Collections;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;

namespace ZeppelinForms.Forms.Controls.Charts;

/// <summary>A shared numeric interval. Assign one axis to several plots to synchronize zoom.</summary>
public sealed class PlotAxis
{
    private readonly double _start;
    private readonly double _end;
    internal event Action? Changed;

    public PlotAxis(double minimum, double maximum, bool logarithmic = false, bool inverted = false)
    {
        Logarithmic = logarithmic;
        Inverted = inverted;
        _start = minimum;
        _end = maximum;
        SetRange(minimum, maximum);
    }

    public double Minimum { get; private set; }
    public double Maximum { get; private set; }
    public bool Logarithmic { get; }
    public bool Inverted { get; }
    public Func<double, string>? Formatter { get; init; }

    public void SetRange(double minimum, double maximum)
    {
        if (!double.IsFinite(minimum) || (Logarithmic && minimum <= 0))
            throw new ArgumentOutOfRangeException(nameof(minimum));
        if (!double.IsFinite(maximum - minimum) || maximum <= minimum ||
            (Logarithmic && Math.Log(maximum) <= Math.Log(minimum)))
            throw new ArgumentOutOfRangeException(nameof(maximum));
        if (minimum == Minimum && maximum == Maximum) return;
        Minimum = minimum;
        Maximum = maximum;
        Changed?.Invoke();
    }

    public void Reset() => SetRange(_start, _end);

    public double Normalize(double value)
    {
        double f = Logarithmic
            ? (Math.Log(value) - Math.Log(Minimum)) / (Math.Log(Maximum) - Math.Log(Minimum))
            : (value - Minimum) / (Maximum - Minimum);
        return Inverted ? 1 - f : f;
    }

    public double ValueAt(double fraction)
    {
        double f = Inverted ? 1 - fraction : fraction;
        if (f == 0) return Minimum;
        if (f == 1) return Maximum;
        return Logarithmic
            ? Math.Exp(Math.Log(Minimum) + (Math.Log(Maximum) - Math.Log(Minimum)) * f)
            : Minimum + (Maximum - Minimum) * f;
    }

    internal string Label(double value) => Formatter?.Invoke(value) ?? value.ToString("G4", CultureInfo.CurrentCulture);
}

/// <summary>A plot series built from a snapshot of samples. Replace it in the plot to refresh it.</summary>
public sealed class PlotSeries
{
    internal enum Kind { Histogram, Box, Bubble, Vector, Area }
    internal readonly record struct Sample(double X, double Y, double A = 0, double B = 0, double C = 0, double D = 0);
    internal Kind Style { get; }
    internal Sample[] Data { get; }
    public string Name { get; }

    private PlotSeries(string name, Kind style, Sample[] data)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Style = style;
        Data = data;
    }

    /// <summary>Equal-width bins. The final bin includes the upper endpoint.</summary>
    public static PlotSeries Histogram(string name, ReadOnlySpan<double> values, double minimum, double maximum, int bins)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bins);
        var axis = new PlotAxis(minimum, maximum);
        var counts = new int[bins];
        foreach (double value in values)
        {
            if (!(value >= minimum && value <= maximum)) continue;
            counts[Math.Min(bins - 1, (int)(axis.Normalize(value) * bins))]++;
        }
        var data = new Sample[bins];
        for (int i = 0; i < bins; i++)
            data[i] = new Sample(axis.ValueAt((i + 0.5) / bins), counts[i],
                axis.ValueAt((double)i / bins), axis.ValueAt((i + 1d) / bins));
        return new PlotSeries(name, Kind.Histogram, data);
    }

    /// <summary>One box with linearly interpolated quartiles and min/max whiskers.</summary>
    public static PlotSeries Box(string name, double x, ReadOnlySpan<double> values)
    {
        if (!double.IsFinite(x)) throw new ArgumentOutOfRangeException(nameof(x));
        var sorted = values.ToArray();
        int n = 0;
        foreach (double value in sorted)
            if (double.IsFinite(value)) sorted[n++] = value;
        if (n == 0) throw new ArgumentException("Supply at least one finite sample.", nameof(values));
        Array.Sort(sorted, 0, n);
        double Quantile(double fraction)
        {
            double position = fraction * (n - 1);
            int i = (int)position;
            double f = position - i;
            return sorted[i] * (1 - f) + sorted[Math.Min(n - 1, i + 1)] * f;
        }
        return new PlotSeries(name, Kind.Box, [new Sample(x, Quantile(0.5), sorted[0], Quantile(0.25), Quantile(0.75), sorted[n - 1])]);
    }

    /// <summary>Bubble area is proportional to the positive weight.</summary>
    public static PlotSeries Bubbles(string name, ReadOnlySpan<(double X, double Y, double Weight)> values)
    {
        var data = new Sample[values.Length];
        for (int i = 0; i < data.Length; i++)
        {
            var v = values[i];
            if (!(v.Weight > 0) || !double.IsFinite(v.Weight)) throw new ArgumentOutOfRangeException(nameof(values));
            data[i] = new Sample(v.X, v.Y, v.Weight);
        }
        return new PlotSeries(name, Kind.Bubble, data);
    }

    /// <summary>Arrow offsets are in data units.</summary>
    public static PlotSeries Vectors(string name, ReadOnlySpan<(double X, double Y, double DX, double DY)> values)
    {
        var data = new Sample[values.Length];
        for (int i = 0; i < data.Length; i++)
        {
            var v = values[i];
            data[i] = new Sample(v.X, v.Y, v.DX, v.DY);
        }
        return new PlotSeries(name, Kind.Vector, data);
    }

    /// <summary>A nonnegative band on consecutive integer categories.</summary>
    public static PlotSeries StackedArea(string name, ReadOnlySpan<double> values)
    {
        var data = new Sample[values.Length];
        for (int i = 0; i < data.Length; i++)
        {
            if (values[i] < 0 || !double.IsFinite(values[i])) throw new ArgumentOutOfRangeException(nameof(values));
            data[i] = new Sample(i, values[i]);
        }
        return new PlotSeries(name, Kind.Area, data);
    }
}

/// <summary>Numeric plots with a shared horizontal interval and optional right-side scale.</summary>
public class PlotChart : ChartBase
{
    private bool _attached;
    private readonly HashSet<PlotAxis> _watched = [];
    private Point? _cursor;
    private float? _drag;
    private double[] _stack = [];

    public PlotChart()
    {
        Series.CollectionChanged += OnDataCollectionChanged;
        SecondarySeries.CollectionChanged += OnDataCollectionChanged;
        Annotations.CollectionChanged += OnDataCollectionChanged;
    }

    public ZfCollection<PlotSeries> Series { get; } = [];
    public ZfCollection<PlotSeries> SecondarySeries { get; } = [];
    public ZfCollection<(double X, double Y, string Text)> Annotations { get; } = [];

    public PlotAxis XAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            WatchAxes();
        }
    } = new(0, 1);

    public PlotAxis YAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            WatchAxes();
        }
    } = new(0, 1);

    public PlotAxis SecondaryYAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            WatchAxes();
        }
    } = new(0, 1);

    private void WatchAxes()
    {
        foreach (var axis in _watched) axis.Changed -= InvalidateVisual;
        _watched.Clear();
        if (_attached)
        {
            _watched.Add(XAxis);
            _watched.Add(YAxis);
            _watched.Add(SecondaryYAxis);
            foreach (var axis in _watched) axis.Changed += InvalidateVisual;
        }
        InvalidateVisual();
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        _attached = true;
        WatchAxes();
    }

    protected override void OnDetached()
    {
        _attached = false;
        _cursor = null;
        _drag = null;
        WatchAxes();
        base.OnDetached();
    }

    private Rectangle Plot
    {
        get
        {
            var r = ContentBounds;
            float top = TitleHeight + 10;
            return new Rectangle(r.X + 56, r.Y + top, r.Width - (SecondarySeries.Count == 0 ? 72 : 112),
                r.Height - top - 52);
        }
    }

    protected override void DrawContent(Graphics g)
    {
        DrawTitle(g);
        var plot = Plot;
        if (plot.Width < 30 || plot.Height < 30) return;

        int ticks = Math.Clamp((int)(plot.Width / 90), 1, 6);
        for (int i = 0; i <= ticks; i++)
        {
            double f = (double)i / ticks;
            float x = Math.Clamp(plot.X + (float)f * plot.Width, ContentBounds.X + 36, ContentBounds.Right - 36);
            g.DrawText(XAxis.Label(XAxis.ValueAt(f)), new Rectangle(x - 36, plot.Bottom + 2, 72, 22), LabelColor, EffectiveFont);
        }
        int rows = Math.Clamp((int)(plot.Height / 36), 1, 5);
        for (int i = 0; i <= rows; i++)
        {
            double f = (double)i / rows;
            float y = plot.Bottom - (float)f * plot.Height;
            g.DrawLine(new Point(plot.X, y), new Point(plot.Right, y), LabelColor.WithA(65), 1);
            g.DrawText(YAxis.Label(YAxis.ValueAt(f)), new Rectangle(plot.X - 56, y - 10, 54, 20), LabelColor, EffectiveFont);
            if (SecondarySeries.Count != 0)
                g.DrawText(SecondaryYAxis.Label(SecondaryYAxis.ValueAt(f)),
                    new Rectangle(plot.Right + 2, y - 10, 54, 20), LabelColor, EffectiveFont);
        }
        g.Save();
        try
        {
            g.ClipRect(plot);
            DrawSeries(g, plot, Series, YAxis, 0);
            DrawSeries(g, plot, SecondarySeries, SecondaryYAxis, Series.Count);
            foreach (var (x, y, text) in Annotations)
            {
                var point = Project(x, y, plot, YAxis);
                if (plot.Contains(point)) g.DrawText(text, point, LabelColor, EffectiveFont);
            }

            if (_cursor is Point p)
            {
                if (_drag is float start)
                    g.FillRectangle(new Rectangle(Math.Min(start, p.X), plot.Y, Math.Abs(start - p.X), plot.Height), HoverColor);
                else if (ShowReadout && plot.Contains(p))
                {
                    g.DrawLine(new Point(plot.X, p.Y), new Point(plot.Right, p.Y), LabelColor, 1);
                    g.DrawLine(new Point(p.X, plot.Y), new Point(p.X, plot.Bottom), LabelColor, 1);
                    string x = XAxis.Label(XAxis.ValueAt((p.X - plot.X) / plot.Width));
                    string y = YAxis.Label(YAxis.ValueAt((plot.Bottom - p.Y) / plot.Height));
                    DrawReadout(g, plot, p.X, p.Y, x, [(y, LabelColor)]);
                }
            }
        }
        finally { g.Restore(); }

        int count = Series.Count + SecondarySeries.Count;
        if (count == 0) return;
        float width = ContentBounds.Width / count;
        for (int i = 0; i < count; i++)
        {
            var series = i < Series.Count ? Series[i] : SecondarySeries[i - Series.Count];
            var slot = new Rectangle(ContentBounds.X + width * i, plot.Bottom + 26, width, 22);
            g.Save();
            g.ClipRect(slot);
            g.FillEllipse(new Rectangle(slot.X + 3, slot.Y + 7, 8, 8), ChartPalette.At(i));
            g.DrawText(series.Name, new Rectangle(slot.X + 14, slot.Y, Math.Max(0, width - 14), 22), LabelColor, EffectiveFont);
            g.Restore();
        }
    }

    private Point Project(double x, double y, Rectangle plot, PlotAxis axis) =>
        new(plot.X + (float)XAxis.Normalize(x) * plot.Width, plot.Bottom - (float)axis.Normalize(y) * plot.Height);

    private static bool Valid(Point point) => float.IsFinite(point.X) && float.IsFinite(point.Y);

    private void DrawSeries(Graphics g, Rectangle plot, ZfCollection<PlotSeries> series, PlotAxis axis, int offset)
    {
        Array.Clear(_stack);
        for (int s = 0; s < series.Count; s++)
        {
            var item = series[s];
            Color color = ChartPalette.At(offset + s);
            if (item.Style == PlotSeries.Kind.Area && item.Data.Length > _stack.Length)
                Array.Resize(ref _stack, item.Data.Length);
            Point? previousTop = null, previousBottom = null;
            for (int i = 0; i < item.Data.Length; i++)
            {
                var sample = item.Data[i];
                Point p = Project(sample.X, sample.Y, plot, axis);
                if (item.Style == PlotSeries.Kind.Area)
                {
                    double baseline = _stack[i];
                    _stack[i] += sample.Y;
                    var bottom = Project(sample.X, baseline, plot, axis);
                    var top = Project(sample.X, _stack[i], plot, axis);
                    if (Valid(top) && Valid(bottom))
                    {
                        if (previousTop is Point a && previousBottom is Point b)
                            g.FillPolygon([b, a, top, bottom], color.WithA(190));
                        previousTop = top;
                        previousBottom = bottom;
                    }
                    else previousTop = previousBottom = null;
                    continue;
                }
                if (!Valid(p)) continue;
                switch (item.Style)
                {
                    case PlotSeries.Kind.Histogram:
                        var first = Project(sample.A, axis.Logarithmic ? axis.Minimum : 0, plot, axis);
                        var last = Project(sample.B, sample.Y, plot, axis);
                        if (Valid(first) && Valid(last))
                            g.FillRectangle(new Rectangle(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y),
                                Math.Abs(first.X - last.X), Math.Abs(first.Y - last.Y)), color.WithA(190));
                        break;
                    case PlotSeries.Kind.Bubble:
                        float r = (float)Math.Min(Math.Sqrt(sample.A), Math.Max(plot.Width, plot.Height) * 2);
                        g.FillEllipse(new Rectangle(p.X - r, p.Y - r, r * 2, r * 2), color.WithA(175));
                        break;
                    case PlotSeries.Kind.Box:
                        var min = Project(sample.X, sample.A, plot, axis);
                        var q1 = Project(sample.X, sample.B, plot, axis);
                        var q3 = Project(sample.X, sample.C, plot, axis);
                        var max = Project(sample.X, sample.D, plot, axis);
                        if (!Valid(min) || !Valid(max) || !Valid(q1) || !Valid(q3)) break;
                        g.DrawLine(min, max, color, 1);
                        g.DrawLine(new Point(p.X - 6, min.Y), new Point(p.X + 6, min.Y), color, 1);
                        g.DrawLine(new Point(p.X - 6, max.Y), new Point(p.X + 6, max.Y), color, 1);
                        var box = new Rectangle(p.X - 12, Math.Min(q1.Y, q3.Y), 24, Math.Abs(q1.Y - q3.Y));
                        g.FillRectangle(box, color.WithA(130));
                        g.DrawRectangle(box, color, 1);
                        g.DrawLine(new Point(p.X - 12, p.Y), new Point(p.X + 12, p.Y), color, 2);
                        break;
                    case PlotSeries.Kind.Vector:
                        var end = Project(sample.X + sample.A, sample.Y + sample.B, plot, axis);
                        float length = Point.DistanceBetween(p, end);
                        if (!(length > 0) || !float.IsFinite(length)) break;
                        float size = Math.Min(7, length * 0.4f);
                        float dx = (end.X - p.X) / length * size, dy = (end.Y - p.Y) / length * size;
                        g.DrawLine(p, end, color, 1.5f);
                        g.FillPolygon([end, new(end.X - dx - dy / 2, end.Y - dy + dx / 2),
                            new(end.X - dx + dy / 2, end.Y - dy - dx / 2)], color);
                        break;
                }
            }
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p = LocalPointer(e.Location);
        if (!IsEnabled || !Plot.Contains(p)) return;
        if (e.Button == MouseButton.Right) XAxis.Reset();
        else if (e.Button == MouseButton.Left)
        {
            _drag = p.X;
            _cursor = p;
            CaptureMouse();
        }
        else return;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        _cursor = LocalPointer(e.Location);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_drag is not float start || e.Button != MouseButton.Left) return;
        _drag = null;
        ReleaseMouseCapture();
        e.Handled = true;
        InvalidateVisual();
        var plot = Plot;
        if (plot.Width <= 0) return;
        float end = Math.Clamp(LocalPointer(e.Location).X, plot.X, plot.Right);
        start = Math.Clamp(start, plot.X, plot.Right);
        if (Math.Abs(end - start) < 4) return;
        double a = XAxis.ValueAt((start - plot.X) / plot.Width);
        double b = XAxis.ValueAt((end - plot.X) / plot.Width);
        if (a != b && (!XAxis.Logarithmic || Math.Log(a) != Math.Log(b)))
            XAxis.SetRange(Math.Min(a, b), Math.Max(a, b));
    }

    protected override void OnPointerCanceled(PointerCancelEventArgs e)
    {
        _drag = null;
        _cursor = null;
        InvalidateVisual();
    }

    protected override void OnMouseExit(MouseMoveEventArgs e)
    {
        if (_drag.HasValue) return;
        _cursor = null;
        InvalidateVisual();
    }
}
