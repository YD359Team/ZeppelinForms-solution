using System.Globalization;
using ZeppelinForms.Core.Collections;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Input.Mouse;

namespace ZeppelinForms.Forms.Controls.Charts;

/// <summary>Angles in degrees. The zero direction is measured counterclockwise from the right.</summary>
public sealed class AngleAxis
{
    public AngleAxis(float zeroDegrees, bool clockwise)
    {
        if (!float.IsFinite(zeroDegrees)) throw new ArgumentOutOfRangeException(nameof(zeroDegrees));
        ZeroDegrees = zeroDegrees % 360;
        Clockwise = clockwise;
    }

    public float ZeroDegrees { get; }
    public bool Clockwise { get; }
    internal float Radians(float value) => (ZeroDegrees + (Clockwise ? -value : value) % 360) * (MathF.PI / 180);
}

/// <summary>Visible radial interval. A logarithmic scale requires a positive minimum.</summary>
public sealed class RadiusAxis
{
    public RadiusAxis(float minimum, float maximum, bool logarithmic = false, bool inverted = false)
    {
        if (!float.IsFinite(minimum) || (logarithmic && minimum <= 0))
            throw new ArgumentOutOfRangeException(nameof(minimum));
        if (!float.IsFinite(maximum) || maximum <= minimum) throw new ArgumentOutOfRangeException(nameof(maximum));
        Minimum = minimum;
        Maximum = maximum;
        Logarithmic = logarithmic;
        Inverted = inverted;
    }

    public float Minimum { get; }
    public float Maximum { get; }
    public bool Logarithmic { get; }
    public bool Inverted { get; }

    internal float Fraction(float value)
    {
        double f = Logarithmic
            ? Math.Log((double)value / Minimum) / Math.Log((double)Maximum / Minimum)
            : ((double)value - Minimum) / ((double)Maximum - Minimum);
        return (float)(Inverted ? 1 - f : f);
    }

    internal float Value(float fraction)
    {
        double f = Inverted ? 1 - fraction : fraction;
        return (float)(Logarithmic ? Minimum * Math.Pow((double)Maximum / Minimum, f)
            : Minimum + ((double)Maximum - Minimum) * f);
    }
}

/// <summary>A polar polyline. Each sample stores degrees in X and radius in Y.</summary>
public class PolarChart : ChartBase
{
    private Point? _pointer;
    private Point[] _path = [];

    public PolarChart()
    {
        Samples.CollectionChanged += (_, _) => InvalidateVisual();
    }

    public ZfCollection<Point> Samples { get; } = [];

    public AngleAxis AngleAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            InvalidateVisual();
        }
    } = new(0, false);

    public RadiusAxis RadiusAxis
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            InvalidateVisual();
        }
    } = new(0, 1);

    private (Point Center, float Radius) Disc
    {
        get
        {
            var r = ContentBounds;
            float title = TitleHeight;
            return (new Point(r.Center.X, r.Center.Y + title / 2), Math.Min(r.Width, r.Height - title) / 2 - 22);
        }
    }

    public bool TryProject(Point sample, out Point local)
    {
        var (center, radius) = Disc;
        return Project(sample, center, radius, out local);
    }

    private bool Project(Point sample, Point center, float radius, out Point local)
    {
        local = default;
        if (!(radius > 0) || !float.IsFinite(sample.X) || !float.IsFinite(sample.Y) ||
            sample.Y < RadiusAxis.Minimum || sample.Y > RadiusAxis.Maximum) return false;
        local = At(center, sample.X, radius * RadiusAxis.Fraction(sample.Y));
        return true;
    }

    private Point At(Point center, float angle, float radius)
    {
        var (sin, cos) = MathF.SinCos(AngleAxis.Radians(angle));
        return new Point(center.X + radius * cos, center.Y - radius * sin);
    }

    public bool TryUnproject(Point local, out Point sample)
    {
        var (center, radius) = Disc;
        float distance = Point.DistanceBetween(center, local);
        sample = default;
        if (!(radius > 0) || !(distance <= radius + 0.0001f)) return false;
        float angle = MathF.Atan2(center.Y - local.Y, local.X - center.X) * (180 / MathF.PI) - AngleAxis.ZeroDegrees;
        if (AngleAxis.Clockwise) angle = -angle;
        sample = new Point(distance == 0 ? 0 : (angle + 720) % 360, RadiusAxis.Value(Math.Min(1, distance / radius)));
        return true;
    }

    protected override void DrawContent(Graphics g)
    {
        DrawTitle(g);
        var (center, radius) = Disc;
        if (!(radius > 0)) return;
        Color grid = LabelColor.WithA(85);
        for (int i = 1; i <= 4; i++)
        {
            float r = radius * i / 4;
            g.DrawEllipse(new Rectangle(center.X - r, center.Y - r, 2 * r, 2 * r), grid, 1);
            if (radius > 70)
                g.DrawText(RadiusAxis.Value(i / 4f).ToString("G3", CultureInfo.CurrentCulture),
                    new Point(center.X + 3, center.Y - r), LabelColor, EffectiveFont);
        }
        for (int angle = 0; angle < 360; angle += 45)
        {
            g.DrawLine(center, At(center, angle, radius), grid, 1);
            if (radius < 60 && angle % 90 != 0) continue;
            Point label = At(center, angle, radius + 12);
            g.DrawText($"{angle}°", new Rectangle(label.X - 20, label.Y - 10, 40, 20), LabelColor, EffectiveFont);
        }

        if (_path.Length < Samples.Count || _path.Length > Math.Max(1024, 2L * Samples.Count))
            _path = new Point[Samples.Count];
        int count = 0;
        foreach (var sample in Samples)
        {
            if (Project(sample, center, radius, out Point local)) _path[count++] = local;
            else Flush();
        }
        Flush();

        if (ShowReadout && _pointer is Point p && TryUnproject(p, out Point polar))
        {
            g.DrawLine(center, p, LabelColor, 1);
            DrawReadout(g, ContentBounds, p.X, p.Y, $"{polar.X:F1}°", [(polar.Y.ToString("G4", CultureInfo.CurrentCulture), ChartPalette.At(0))]);
        }

        void Flush()
        {
            if (count == 1) g.DrawPoints(_path.AsSpan(0, 1), ChartPalette.At(0), 4);
            if (count > 1) g.DrawPolyline(_path.AsSpan(0, count), ChartPalette.At(0), 2);
            count = 0;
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
