using Xunit;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class VectorCanvasTests
{
    private sealed class Recorder : HeadlessGraphics
    {
        public List<Point[]> Routes { get; } = [];
        public int Boxes { get; private set; }
        public override void DrawRectangle(Rectangle rect, Color color, float width) => Boxes++;
        public override void DrawPolyline(ReadOnlySpan<Point> points, Color color, float width) => Routes.Add(points.ToArray());
    }

    [Fact]
    public void LayersAndGroupsSurviveReorderingButRemovedNodesLeaveTheHistory()
    {
        var board = new VectorCanvas();
        var top = new VectorNode(new Rectangle(0, 0, 80, 40)) { Group = "A", Layer = 2, IsEllipse = true };
        var other = new VectorNode(new Rectangle(120, 0, 80, 40)) { Group = "A" };
        var back = new VectorNode(top.Bounds);
        board.Nodes.AddRange([top, other, back]);
        Assert.Same(top, board.NodeAt(new Point(40, 20)));
        Assert.Same(back, board.NodeAt(new Point(1, 1)));
        board.SelectNode(top);
        board.Nodes.Move(0, 1);
        Assert.True(board.IsSelected(other));
        board.TransformSelection(new Point(10, 0), 90, 2);
        Assert.Equal(90f, board.RotationOf(other));
        Assert.Equal(160f, board.BoundsOf(top).Width);
        Assert.True(board.Undo());
        Assert.Equal(top.Bounds, board.BoundsOf(top));
        Assert.True(board.Redo());
        board.Nodes.Remove(other);
        Assert.False(board.IsSelected(other));
        Assert.False(board.Undo());
    }

    [Fact]
    public void OnlyVisibleNodesAndLiveLinksArePainted()
    {
        var board = new VectorCanvas { Size = new Size(400, 200) };
        var left = new VectorNode(new Rectangle(-120, -20, 60, 40));
        var right = new VectorNode(new Rectangle(60, 10, 60, 40));
        board.Nodes.AddRange([left, right, new VectorNode(new Rectangle(900, 0, 30, 30))]);
        board.Connectors.Add(new VectorConnector(left, right));
        var g = new Recorder();
        board.Draw(g);
        Assert.Equal(2, g.Boxes);
        var route = Assert.Single(g.Routes);
        Assert.Equal(new Point(-60, 0), route[0]);
        Assert.Equal(new Point(60, 30), route[^1]);
        Assert.Equal(route[1].X, route[2].X);
        board.Nodes.Remove(left);
        board.Draw(g);
        Assert.Single(g.Routes);
    }

    [Fact]
    public void TouchCancellationRollsBackAndOneDragCreatesOneUndoStep()
    {
        var node = new VectorNode(new Rectangle(-40, -20, 80, 40));
        var board = new VectorCanvas { Nodes = { node }, GridSpacing = 10, SnapToGrid = true };
        var form = new Form { Size = new Size(400, 200), Content = board };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            Point center = board.WorldToScreen(default);
            HeadlessInput.TouchDown(form, 0, center.X, center.Y);
            HeadlessInput.TouchDown(form, 1, center.X, center.Y);
            HeadlessInput.TouchMove(form, 1, center.X + 32, center.Y);
            HeadlessInput.TouchUp(form, 1, center.X + 32, center.Y);
            Assert.Equal(node.Bounds, board.BoundsOf(node));
            HeadlessInput.TouchMove(form, 0, center.X + 26, center.Y);
            Assert.Equal(-10f, board.BoundsOf(node).X);
            HeadlessInput.TouchCancel(form, 0);
            Assert.Equal(node.Bounds, board.BoundsOf(node));
            Assert.False(board.Undo());
            Assert.False(board.IsSelected(node));

            form.OnPointerDown(center);
            form.OnPointerMove(new Point(center.X + 12, center.Y));
            form.OnPointerUp(new Point(center.X + 24, center.Y));
            Assert.Equal(-20f, board.BoundsOf(node).X);
            Assert.True(board.Undo());
            Assert.False(board.Undo());
            Assert.Equal(node.Bounds, board.BoundsOf(node));
        }
        finally { window.Close(); }
    }
}
