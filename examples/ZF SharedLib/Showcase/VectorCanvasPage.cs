using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;

namespace ZF_SharedLib.Showcase;

internal static class VectorCanvasPage
{
    internal static UIElement Create()
    {
        var board = new VectorCanvas { Height = 360, GridSpacing = 20, SnapToGrid = true };
        var start = new VectorNode(new Rectangle(-240, -40, 100, 60)) { Text = "Input", IsEllipse = true };
        var check = new VectorNode(new Rectangle(-60, -40, 120, 60)) { Text = "Validate" };
        var save = new VectorNode(new Rectangle(140, -100, 100, 60)) { Text = "Save", Group = "results" };
        var retry = new VectorNode(new Rectangle(140, 40, 100, 60)) { Text = "Retry", Group = "results" };
        board.Nodes.AddRange([start, check, save, retry]);
        board.Connectors.AddRange([new(start, check), new(check, save), new(check, retry)]);
        board.SelectNode(check);
        Button ActionButton(string caption, Action run)
        {
            var button = new Button { Text = caption };
            button.Click += (_, _) => run();
            return button;
        }
        var actions = Demo.Row(
            ActionButton("Undo", () => board.Undo()),
            ActionButton("Redo", () => board.Redo()),
            ActionButton("Rotate", () => board.TransformSelection(default, 15, 1)),
            ActionButton("Grow", () => board.TransformSelection(default, 0, 1.1f)),
            ActionButton("Shrink", () => board.TransformSelection(default, 0, 1 / 1.1f)),
            ActionButton("Center", () => board.Camera = default));
        var content = new StackPanel
        {
            Orientation = Orientation.Vertical,
            CrossAxisAlignment = CrossAxisAlignment.Stretch,
            Spacing = 10,
            Children = { board, actions },
        };
        return Demo.Page("Vector canvas", "Drag a node, pan on empty space or zoom with the wheel.",
            Demo.Section("Flowchart", content, "Shift-drag to select a region. Save and Retry move together."));
    }
}
