using System.Numerics;
using ZeppelinForms.Drawing.Primitives;

namespace ZeppelinForms.Drawing;

/// <summary>A world center and uniform scale. The default camera shows the
/// origin at the center of the viewport at one local unit per world unit.</summary>
public readonly struct Camera2D
{
    private readonly float _zoom;

    public Camera2D(Point center, float zoom)
    {
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y))
            throw new ArgumentOutOfRangeException(nameof(center));
        CheckZoom(zoom);
        Center = center;
        _zoom = zoom;
    }

    public Point Center { get; }
    public float Zoom => _zoom == 0 ? 1 : _zoom;

    private static void CheckZoom(float zoom)
    {
        if (!(zoom > 0) || !float.IsFinite(zoom) || !float.IsFinite(1 / zoom))
            throw new ArgumentOutOfRangeException(nameof(zoom));
    }

    private static void CheckBounds(Rectangle bounds, string name)
    {
        if (!(bounds.Width > 0 && bounds.Height > 0) ||
            !float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y) ||
            !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom))
            throw new ArgumentOutOfRangeException(name);
    }

    /// <summary>Show the entire world rectangle without stretching it.</summary>
    public static Camera2D Fit(Rectangle world, Rectangle viewport)
    {
        CheckBounds(world, nameof(world));
        CheckBounds(viewport, nameof(viewport));
        return new Camera2D(world.Center, MathF.Min(viewport.Width / world.Width, viewport.Height / world.Height));
    }

    /// <summary>Move the scene by a drag delta in control-local units.</summary>
    public Camera2D Pan(float dx, float dy) =>
        new(new Point(Center.X - dx / Zoom, Center.Y - dy / Zoom), Zoom);

    /// <summary>Set the absolute scale while keeping the world point under the cursor fixed.</summary>
    public Camera2D ZoomAt(Point cursor, float zoom, Rectangle viewport)
    {
        CheckZoom(zoom);
        Point anchor = ToWorld(cursor, viewport);
        Point mid = viewport.Center;
        return new Camera2D(new Point(anchor.X - (cursor.X - mid.X) / zoom,
            anchor.Y - (cursor.Y - mid.Y) / zoom), zoom);
    }

    /// <summary>Map world coordinates to the control, including the viewport offset.</summary>
    public Point ToScreen(Point world, Rectangle viewport)
    {
        CheckBounds(viewport, nameof(viewport));
        Point mid = viewport.Center;
        return new Point(mid.X + (world.X - Center.X) * Zoom, mid.Y + (world.Y - Center.Y) * Zoom);
    }

    /// <summary>Convert a control-local pointer position to world coordinates, even outside the clip.</summary>
    public Point ToWorld(Point screen, Rectangle viewport)
    {
        CheckBounds(viewport, nameof(viewport));
        Point mid = viewport.Center;
        return new Point(Center.X + (screen.X - mid.X) / Zoom, Center.Y + (screen.Y - mid.Y) / Zoom);
    }

    internal Matrix3x2 Transform(Rectangle viewport)
    {
        Point origin = ToScreen(default, viewport);
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y))
            throw new ArgumentOutOfRangeException(nameof(viewport));
        return new Matrix3x2(Zoom, 0, 0, Zoom, origin.X, origin.Y);
    }
}
