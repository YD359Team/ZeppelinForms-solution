using System.Globalization;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Input.Mouse;

namespace ZeppelinForms.Forms.Controls.Charts;

/// <summary>A clamped linear color ramp. Missing samples are transparent.</summary>
public sealed class ColorAxis
{
    public ColorAxis(float minimum, float maximum, Color low, Color high)
    {
        if (!float.IsFinite(minimum)) throw new ArgumentOutOfRangeException(nameof(minimum));
        if (!float.IsFinite(maximum) || maximum <= minimum) throw new ArgumentOutOfRangeException(nameof(maximum));
        Minimum = minimum;
        Maximum = maximum;
        Low = low;
        High = high;
    }

    public float Minimum { get; }
    public float Maximum { get; }
    public Color Low { get; }
    public Color High { get; }

    public Color Map(float value) => float.IsFinite(value)
        ? Color.Lerp(Low, High, (float)(((double)value - Minimum) / ((double)Maximum - Minimum)))
        : Colors.Transparent;
}

/// <summary>Row-major scalar samples with the first row at the top. One cached image per data or palette change.</summary>
public class HeatMapChart : ChartBase
{
    private float[] _values = [];
    private Image? _image;
    private Point? _pointer;
    private Point[]? _contour;
    public int Columns { get; private set; }
    public int Rows { get; private set; }

    public ColorAxis ColorAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            _image = null;
            InvalidateVisual();
        }
    } = new(0, 1, ChartPalette.At(0), ChartPalette.At(3));

    /// <summary>Optional isoline interpolated between sample centers. Cells touching missing data are skipped.</summary>
    public float? ContourLevel
    {
        get;
        set
        {
            if (value is float level && !float.IsFinite(level)) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
            _contour = null;
            InvalidateVisual();
        }
    }

    /// <summary>Copy a complete grid. Pass zero rows and columns with an empty span to clear it.</summary>
    public void SetData(int columns, int rows, ReadOnlySpan<float> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(columns);
        ArgumentOutOfRangeException.ThrowIfNegative(rows);
        if ((columns == 0) != (rows == 0) || (long)columns * rows != values.Length || values.Length > Array.MaxLength / 4)
            throw new ArgumentException("The dimensions must describe one RGBA image with one value per pixel.", nameof(values));

        _values = values.ToArray();
        Columns = columns;
        Rows = rows;
        _image = null;
        _contour = null;
        InvalidateVisual();
    }

    private Rectangle Plot
    {
        get
        {
            var r = ContentBounds;
            return new Rectangle(r.X, r.Y + TitleHeight, r.Width, r.Height - TitleHeight - 26);
        }
    }

    public bool TryGetCell(Point local, out int column, out int row)
    {
        var plot = Plot;
        column = row = -1;
        if (_values.Length == 0 || plot.Width <= 0 || plot.Height <= 0 || !plot.Contains(local)
            || local.X >= plot.Right || local.Y >= plot.Bottom) return false;
        column = Math.Min(Columns - 1, (int)((local.X - plot.X) / plot.Width * Columns));
        row = Math.Min(Rows - 1, (int)((local.Y - plot.Y) / plot.Height * Rows));
        return true;
    }

    private Image Raster()
    {
        var rgba = new byte[4 * _values.Length];
        for (int i = 0; i < _values.Length; i++)
        {
            Color c = ColorAxis.Map(_values[i]);
            rgba[i * 4] = (byte)((c.R * c.A + 127) / 255);
            rgba[i * 4 + 1] = (byte)((c.G * c.A + 127) / 255);
            rgba[i * 4 + 2] = (byte)((c.B * c.A + 127) / 255);
            rgba[i * 4 + 3] = c.A;
        }
        return new Image(Columns, Rows, rgba);
    }

    private Point[] Trace(float level, Rectangle plot)
    {
        var lines = new List<Point>();
        Span<Point> cuts = stackalloc Point[4];
        float w = plot.Width / Columns, h = plot.Height / Rows;
        for (int y = 0; y + 1 < Rows; y++)
        for (int x = 0; x + 1 < Columns; x++)
        {
            int i = y * Columns + x;
            float a = _values[i], b = _values[i + 1], c = _values[i + Columns + 1], d = _values[i + Columns];
            if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c) || !float.IsFinite(d)) continue;
            float left = plot.X + (x + 0.5f) * w, top = plot.Y + (y + 0.5f) * h;
            int n = 0;
            if ((a < level) != (b < level)) cuts[n++] = new Point(left + w * Fraction(a, b), top);
            if ((b < level) != (c < level)) cuts[n++] = new Point(left + w, top + h * Fraction(b, c));
            if ((c < level) != (d < level)) cuts[n++] = new Point(left + w * Fraction(d, c), top + h);
            if ((d < level) != (a < level)) cuts[n++] = new Point(left, top + h * Fraction(a, d));
            // In a saddle, join the two edges around each corner opposite the center's sign.
            if (n == 4 && (((double)a + b + c + d) / 4 < level) != (a < level))
                (cuts[1], cuts[3]) = (cuts[3], cuts[1]);
            for (int j = 0; j < n; j++) lines.Add(cuts[j]);
        }
        return lines.ToArray();

        float Fraction(float a, float b) => (float)(((double)level - a) / ((double)b - a));
    }

    private Rectangle _contourBounds;

    protected override void DrawContent(Graphics g)
    {
        DrawTitle(g);
        var plot = Plot;
        if (_values.Length == 0 || plot.Width <= 0 || plot.Height <= 0) return;
        g.DrawImage(plot, _image ??= Raster());
        if (ContourLevel is float level)
        {
            if (_contour is null || _contourBounds != plot)
            {
                _contour = Trace(level, plot);
                _contourBounds = plot;
            }
            if (_contour.Length > 0) g.DrawLines(_contour, LabelColor, 1.5f);
        }
        if (plot.Width >= 160)
        {
            g.DrawText(ColorAxis.Minimum.ToString("G4", CultureInfo.CurrentCulture),
                new Rectangle(plot.X, plot.Bottom, 56, 26), LabelColor, EffectiveFont);
            g.DrawText(ColorAxis.Maximum.ToString("G4", CultureInfo.CurrentCulture),
                new Rectangle(plot.Right - 56, plot.Bottom, 56, 26), LabelColor, EffectiveFont);
            float step = (plot.Width - 112) / 64;
            for (int i = 0; i < 64; i++)
                g.FillRectangle(new Rectangle(plot.X + 56 + i * step, plot.Bottom + 8, step + 0.5f, 10),
                    Color.Lerp(ColorAxis.Low, ColorAxis.High, i / 63f));
        }

        if (ShowReadout && _pointer is Point p && TryGetCell(p, out int column, out int row))
        {
            float value = _values[row * Columns + column];
            if (!float.IsFinite(value)) return;
            float w = plot.Width / Columns, h = plot.Height / Rows;
            g.DrawRectangle(new Rectangle(plot.X + column * w, plot.Y + row * h, w, h), LabelColor, 1);
            DrawReadout(g, ContentBounds, p.X, p.Y, $"[{column}, {row}]", [(value.ToString("G5", CultureInfo.CurrentCulture), ColorAxis.Map(value))]);
        }
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        _pointer = LocalPointer(e.Location);
        InvalidateVisual();
    }

    protected override void OnMouseExit(MouseMoveEventArgs e)
    {
        _pointer = null;
        InvalidateVisual();
    }
}
