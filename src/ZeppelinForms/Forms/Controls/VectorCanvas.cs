using System.Numerics;
using ZeppelinForms.Core.Collections;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Imaging;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;

namespace ZeppelinForms.Forms.Controls;

/// <summary>A diagram item. Each canvas keeps its own edits to the starting rectangle.</summary>
public sealed class VectorNode
{
    public VectorNode(Rectangle bounds)
    {
        if (!Valid(bounds)) throw new ArgumentOutOfRangeException(nameof(bounds));
        Bounds = bounds;
    }

    internal static bool Valid(Rectangle r) =>
        r.Width > 0 && r.Height > 0 && float.IsFinite(r.X) && float.IsFinite(r.Y)
        && float.IsFinite(r.Right) && float.IsFinite(r.Bottom);

    public Rectangle Bounds { get; }
    public string? Text { get; init; }
    public string? PathData { get; init; }
    public Image? Image { get; init; }
    public bool IsEllipse { get; init; }
    public int Layer { get; init; }
    public string? Group { get; init; }
}

/// <summary>An orthogonal link whose endpoints follow the two nodes.</summary>
public sealed class VectorConnector
{
    public VectorConnector(VectorNode source, VectorNode target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        Source = source;
        Target = target;
    }

    public VectorNode Source { get; }
    public VectorNode Target { get; }
}

/// <summary>A retained diagram. Node identity survives sorting, batching and editing.</summary>
public class VectorCanvas : DrawingCanvas
{
    private readonly record struct Pose(Rectangle Box, float Angle);
    private readonly record struct Change(VectorNode Node, Pose Before, Pose After);
    private readonly Dictionary<VectorNode, Pose> _poses = [];
    private readonly HashSet<VectorNode> _selection = [];
    private readonly List<Change[]> _undo = [];
    private readonly Stack<Change[]> _redo = [];
    private const int HistoryLimit = 100;
    private bool _dirty = true;

    public VectorCanvas()
    {
        Nodes.CollectionChanged += (_, _) => SceneChanged();
        Connectors.CollectionChanged += (_, _) => RequestRedraw();
    }

    public ZfCollection<VectorNode> Nodes { get; } = [];
    public ZfCollection<VectorConnector> Connectors { get; } = [];

    public Camera2D Camera
    {
        get;
        set
        {
            field = value;
            RequestRedraw();
        }
    }

    /// <summary>Grid spacing in world units. Zero hides the grid and disables snapping.</summary>
    public float GridSpacing
    {
        get;
        set
        {
            if (value < 0 || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
            RequestRedraw();
        }
    }

    public bool SnapToGrid { get; set; }
    public event EventHandler? SelectionChanged;
    public event EventHandler? GeometryChanged;

    public Point WorldToScreen(Point world) => Camera.ToScreen(world, ContentBounds);
    public Point ScreenToWorld(Point local) => Camera.ToWorld(local, ContentBounds);
    public Rectangle BoundsOf(VectorNode node) => PoseOf(node).Box;
    public float RotationOf(VectorNode node) => PoseOf(node).Angle;
    public bool IsSelected(VectorNode node) => _selection.Contains(node);

    private Pose PoseOf(VectorNode node) => _poses.TryGetValue(node, out var pose)
        ? pose : new Pose(node.Bounds, 0);

    private void SceneChanged()
    {
        CancelDrag();
        _dirty = true;
        if (_poses.Count != 0 || _selection.Count != 0)
        {
            var live = new HashSet<VectorNode>(Nodes);
            foreach (var node in _poses.Keys)
                if (!live.Contains(node)) _poses.Remove(node);
            if (_selection.RemoveWhere(node => !live.Contains(node)) != 0)
                SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        // Removed items must not stay rooted through a history entry or the index.
        _undo.Clear();
        _redo.Clear();
        _index.Clear();
        _visible.Clear();
        _members.Clear();
        RequestRedraw();
    }

    /// <summary>Select a node and its group. Pass null to clear the selection.</summary>
    public void SelectNode(VectorNode? node, bool additive = false)
    {
        if (node is not null && !Nodes.Contains(node)) throw new ArgumentException("Unknown node.", nameof(node));
        var selected = additive ? new HashSet<VectorNode>(_selection) : new HashSet<VectorNode>();
        if (node is not null) AddGroup(selected, node);
        SelectSet(selected);
    }

    private void AddGroup(HashSet<VectorNode> selected, VectorNode node)
    {
        if (!selected.Add(node) || string.IsNullOrEmpty(node.Group)) return;
        foreach (var other in Nodes)
            if (other.Group == node.Group) selected.Add(other);
    }

    private void SelectSet(HashSet<VectorNode> selected)
    {
        if (_selection.SetEquals(selected)) return;
        _selection.Clear();
        _selection.UnionWith(selected);
        RequestRedraw();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rotate in degrees and scale about the selection center, then translate in world units.</summary>
    public void TransformSelection(Point translation, float degrees, float scale)
    {
        if (!float.IsFinite(translation.X) || !float.IsFinite(translation.Y))
            throw new ArgumentOutOfRangeException(nameof(translation));
        if (!float.IsFinite(degrees)) throw new ArgumentOutOfRangeException(nameof(degrees));
        if (!(scale > 0) || !float.IsFinite(scale)) throw new ArgumentOutOfRangeException(nameof(scale));
        if (_pointer.HasValue || _selection.Count == 0) return;
        var changes = Snapshot();
        Rectangle extent = changes[0].Before.Box;
        foreach (var change in changes) extent = extent.Union(change.Before.Box);
        Point center = extent.Center;
        for (int i = 0; i < changes.Length; i++)
        {
            Pose before = changes[i].Before;
            Point p = Rotate(before.Box.Center, center, degrees);
            float w = before.Box.Width * scale, h = before.Box.Height * scale;
            var box = new Rectangle(center.X + (p.X - center.X) * scale + translation.X - w / 2,
                center.Y + (p.Y - center.Y) * scale + translation.Y - h / 2, w, h);
            if (!VectorNode.Valid(box)) throw new ArgumentOutOfRangeException(nameof(scale));
            changes[i] = changes[i] with { After = new Pose(box, (before.Angle + degrees % 360) % 360) };
        }
        Commit(changes);
    }

    private Change[] Snapshot() => _selection.Select(n => new Change(n, PoseOf(n), PoseOf(n))).ToArray();

    private void Commit(Change[] changes)
    {
        if (!Array.Exists(changes, c => c.Before != c.After)) return;
        _redo.Clear();
        if (_undo.Count >= HistoryLimit) _undo.RemoveAt(0);
        _undo.Add(changes);
        Apply(changes, true);
    }

    public bool Undo()
    {
        if (_pointer.HasValue || _undo.Count == 0) return false;
        var changes = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(changes);
        Apply(changes, false);
        return true;
    }

    public bool Redo()
    {
        if (_pointer.HasValue || !_redo.TryPop(out var changes)) return false;
        _undo.Add(changes);
        Apply(changes, true);
        return true;
    }

    private void Apply(Change[] changes, bool forward)
    {
        foreach (var change in changes) _poses[change.Node] = forward ? change.After : change.Before;
        _dirty = true;
        RequestRedraw();
        GeometryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static Point Rotate(Point point, Point center, float degrees)
    {
        if (degrees == 0) return point;
        var (sin, cos) = MathF.SinCos(degrees * (MathF.PI / 180));
        float dx = point.X - center.X, dy = point.Y - center.Y;
        return new Point(center.X + dx * cos - dy * sin, center.Y + dx * sin + dy * cos);
    }

    // A sorted interval index. Prefix right edges avoid walking all the nodes
    // left of the viewport, including when a large node spans several small ones.
    private readonly record struct Entry(VectorNode Node, Rectangle Area, int Order, float Right);
    private readonly List<Entry> _index = [];
    private readonly List<Entry> _visible = [];
    private readonly HashSet<VectorNode> _members = [];

    private static Rectangle Extent(Pose pose)
    {
        if (pose.Angle == 0) return pose.Box;
        var (sin, cos) = MathF.SinCos(pose.Angle * (MathF.PI / 180));
        float w = MathF.Abs(cos) * pose.Box.Width + MathF.Abs(sin) * pose.Box.Height;
        float h = MathF.Abs(sin) * pose.Box.Width + MathF.Abs(cos) * pose.Box.Height;
        return new Rectangle(pose.Box.Center.X - w / 2, pose.Box.Center.Y - h / 2, w, h);
    }

    private void Query(Rectangle view)
    {
        if (_dirty)
        {
            _index.Clear();
            _members.Clear();
            for (int i = 0; i < Nodes.Count; i++)
            {
                var node = Nodes[i];
                if (_members.Add(node)) _index.Add(new Entry(node, Extent(PoseOf(node)), i, 0));
            }
            _index.Sort(static (a, b) => a.Area.X.CompareTo(b.Area.X));
            float right = float.NegativeInfinity;
            for (int i = 0; i < _index.Count; i++)
            {
                right = MathF.Max(right, _index[i].Area.Right);
                _index[i] = _index[i] with { Right = right };
            }
            _dirty = false;
        }

        _visible.Clear();
        int lo = 0, hi = _index.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_index[mid].Right < view.X) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < _index.Count && _index[i].Area.X <= view.Right; i++)
        {
            var r = _index[i].Area;
            if (r.Right >= view.X && r.Bottom >= view.Y && r.Y <= view.Bottom) _visible.Add(_index[i]);
        }
        _visible.Sort(static (a, b) => a.Node.Layer == b.Node.Layer
            ? a.Order.CompareTo(b.Order) : a.Node.Layer.CompareTo(b.Node.Layer));
    }

    /// <summary>Find the frontmost node at a world point. Custom paths use their bounding box.</summary>
    public VectorNode? NodeAt(Point world)
    {
        Query(new Rectangle(world.X, world.Y, 0, 0));
        for (int i = _visible.Count - 1; i >= 0; i--)
        {
            var node = _visible[i].Node;
            Pose pose = PoseOf(node);
            var p = Rotate(world, pose.Box.Center, -pose.Angle);
            if (!pose.Box.Contains(p)) continue;
            float x = 2 * (p.X - pose.Box.Center.X) / pose.Box.Width;
            float y = 2 * (p.Y - pose.Box.Center.Y) / pose.Box.Height;
            if (!node.IsEllipse || x * x + y * y <= 1) return node;
        }
        return null;
    }

    protected override void DrawContent(Graphics g)
    {
        base.DrawContent(g);
        var bounds = ContentBounds;
        if (!VectorNode.Valid(bounds)) return;
        var origin = ScreenToWorld(bounds.Position);
        var view = new Rectangle(origin.X, origin.Y, bounds.Width / Camera.Zoom, bounds.Height / Camera.Zoom);
        using var viewport = g.PushViewport(bounds, Camera);
        var colors = App.Theme.Colors;
        float pixel = 1 / Camera.Zoom;
        if (GridSpacing * Camera.Zoom >= 6)
        {
            var ink = colors.Text.WithA(28);
            float x = MathF.Ceiling(view.X / GridSpacing) * GridSpacing;
            float y = MathF.Ceiling(view.Y / GridSpacing) * GridSpacing;
            for (int i = 0; i <= view.Width / GridSpacing; i++)
            {
                float at = x + i * GridSpacing;
                g.DrawLine(new Point(at, view.Y), new Point(at, view.Bottom), ink, pixel);
            }
            for (int i = 0; i <= view.Height / GridSpacing; i++)
            {
                float at = y + i * GridSpacing;
                g.DrawLine(new Point(view.X, at), new Point(view.Right, at), ink, pixel);
            }
        }

        Query(view.Inflate(2 * pixel));
        foreach (var link in Connectors)
        {
            if (!_members.Contains(link.Source) || !_members.Contains(link.Target)) continue;
            var a = PoseOf(link.Source);
            var b = PoseOf(link.Target);
            if (!Extent(a).Union(Extent(b)).IntersectsWith(view)) continue;
            DrawLink(g, a, b, colors.Text, 1.5f * pixel);
        }
        foreach (var entry in _visible)
        {
            var pose = PoseOf(entry.Node);
            var c = pose.Box.Center;
            using var transform = g.PushTransform(Matrix3x2.CreateRotation(pose.Angle * (MathF.PI / 180), new Vector2(c.X, c.Y)));
            DrawNode(g, entry.Node, pose.Box, IsSelected(entry.Node));
        }

        if (_pointer.HasValue && _marquee)
        {
            g.FillRectangle(_band, colors.Accent.WithA(36));
            g.DrawRectangle(_band, colors.Accent, pixel);
        }
    }

    /// <summary>Draw one visible node in world units. The canvas applies the node rotation.</summary>
    protected virtual void DrawNode(Graphics g, VectorNode node, Rectangle bounds, bool selected)
    {
        var colors = App.Theme.Colors;
        var stroke = selected ? colors.Accent : colors.Text;
        float width = (selected ? 2 : 1) / Camera.Zoom;
        if (node.IsEllipse)
        {
            g.FillEllipse(bounds, colors.ControlFill);
            g.DrawEllipse(bounds, stroke, width);
        }
        else
        {
            g.FillRectangle(bounds, colors.ControlFill);
            g.DrawRectangle(bounds, stroke, width);
        }
        g.Save();
        try
        {
            g.ClipRect(bounds);
            if (node.Image is { } image) g.DrawImage(bounds, image);
            if (node.PathData is { } path) g.DrawSvgPath(path, bounds, stroke, width);
            if (node.Text is { } text) g.DrawText(text, bounds, colors.Text, EffectiveFont);
        }
        finally { g.Restore(); }
    }

    private static void DrawLink(Graphics g, Pose source, Pose target, Color color, float width)
    {
        Point a = source.Box.Center, b = target.Box.Center;
        bool horizontal = MathF.Abs(b.X - a.X) >= MathF.Abs(b.Y - a.Y);
        float sign = horizontal ? MathF.Sign(b.X - a.X) : MathF.Sign(b.Y - a.Y);
        if (sign == 0) return;
        Point from = Anchor(source, sign, horizontal), to = Anchor(target, -sign, horizontal);
        float mid = horizontal ? (from.X + to.X) / 2 : (from.Y + to.Y) / 2;
        Point p = horizontal ? new Point(mid, from.Y) : new Point(from.X, mid);
        Point q = horizontal ? new Point(mid, to.Y) : new Point(to.X, mid);
        g.DrawPolyline([from, p, q, to], color, width);
    }

    private static Point Anchor(Pose pose, float sign, bool horizontal)
    {
        var r = pose.Box;
        var edge = horizontal ? new Point(r.Center.X + sign * r.Width / 2, r.Center.Y)
            : new Point(r.Center.X, r.Center.Y + sign * r.Height / 2);
        return Rotate(edge, r.Center, pose.Angle);
    }

    private int? _pointer;
    private Camera2D _before;
    private Point _start;
    private bool _marquee;
    private Rectangle _band;
    private Change[] _moving = [];
    private HashSet<VectorNode> _previous = [];

    private Point Local(Point p)
    {
        Point origin = GetAbsolutePosition();
        return new Point(p.X - origin.X, p.Y - origin.Y);
    }

    protected override void OnPointerDown(PointerEventArgs e)
    {
        if (!IsEnabled || _pointer.HasValue || !e.IsPrimary || e.Button is not (MouseButton.Left or MouseButton.Middle))
            return;
        Point local = Local(e.Location);
        if (!ContentBounds.Contains(local) || !VectorNode.Valid(ContentBounds)) return;
        _before = Camera;
        _start = local;
        _previous = new HashSet<VectorNode>(_selection);
        _pointer = e.PointerId;
        CaptureMouse();
        e.Handled = true;
        if (e.Button == MouseButton.Middle) return;
        Point world = ScreenToWorld(local);
        var hit = NodeAt(world);
        bool additive = (e.Modifiers & KeyModifiers.Shift) != 0;
        if (hit is null && additive)
        {
            _marquee = true;
            _band = new Rectangle(world, Size.Empty);
            return;
        }
        if (hit is null || !_selection.Contains(hit)) SelectNode(hit, additive);
        if (hit is not null && _pointer.HasValue) _moving = Snapshot();
    }

    protected override void OnPointerMove(PointerEventArgs e)
    {
        if (e.PointerId != _pointer) return;
        e.Handled = true;
        UpdateDrag(Local(e.Location));
    }

    private void UpdateDrag(Point local)
    {
        if (!VectorNode.Valid(ContentBounds)) return;
        float dx = local.X - _start.X, dy = local.Y - _start.Y;
        if (_marquee)
        {
            Point a = ScreenToWorld(_start), b = ScreenToWorld(local);
            _band = new Rectangle(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
            RequestRedraw();
        }
        else if (_moving.Length == 0) Camera = _before.Pan(dx, dy);
        else
        {
            dx /= _before.Zoom;
            dy /= _before.Zoom;
            if (SnapToGrid && GridSpacing > 0 && (dx != 0 || dy != 0))
            {
                var origin = _moving[0].Before.Box;
                dx = MathF.Round((origin.X + dx) / GridSpacing) * GridSpacing - origin.X;
                dy = MathF.Round((origin.Y + dy) / GridSpacing) * GridSpacing - origin.Y;
            }
            for (int i = 0; i < _moving.Length; i++)
            {
                var c = _moving[i];
                var next = c.Before with { Box = c.Before.Box.Offset(dx, dy) };
                _poses[c.Node] = next;
                _moving[i] = c with { After = next };
            }
            _dirty = true;
            RequestRedraw();
        }
    }

    protected override void OnPointerUp(PointerEventArgs e)
    {
        if (e.PointerId != _pointer) return;
        e.Handled = true;
        UpdateDrag(Local(e.Location));
        var changes = _moving;
        bool select = _marquee;
        EndDrag();
        ReleaseMouseCapture();
        if (select)
        {
            Query(_band);
            var selected = new HashSet<VectorNode>(_selection);
            foreach (var item in _visible) AddGroup(selected, item.Node);
            SelectSet(selected);
        }
        else Commit(changes);
    }

    private void EndDrag()
    {
        _pointer = null;
        _moving = [];
        _previous.Clear();
        _marquee = false;
        RequestRedraw();
    }

    private void CancelDrag()
    {
        if (!_pointer.HasValue) return;
        foreach (var change in _moving) _poses[change.Node] = change.Before;
        _dirty = true;
        Camera = _before;
        var previous = _previous;
        _previous = [];
        EndDrag();
        ReleaseMouseCapture();
        SelectSet(previous);
    }

    protected override void OnPointerCanceled(PointerCancelEventArgs e)
    {
        if (_pointer == e.PointerId) CancelDrag();
    }

    protected override void OnDetached()
    {
        CancelDrag();
        base.OnDetached();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!IsEnabled || _pointer.HasValue || !VectorNode.Valid(ContentBounds)) return;
        var cursor = Local(e.Location);
        float zoom = Math.Clamp(Camera.Zoom * MathF.Pow(1.2f, e.Delta / 120f), 0.05f, 64f);
        Camera = Camera.ZoomAt(cursor, zoom, ContentBounds);
        e.Handled = true;
    }
}
