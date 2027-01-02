# Vector canvas and flowcharts

Use `VectorCanvas` for a retained, editable diagram. For a paint callback alone
see [Drawing canvas](DrawingCanvas). Open **Vector canvas** in Showcase to try a flowchart.

```csharp
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;

var board = new VectorCanvas { GridSpacing = 20, SnapToGrid = true };
var a = new VectorNode(new Rectangle(-140, -20, 100, 40)) { Text = "Start", IsEllipse = true };
var b = new VectorNode(new Rectangle(40, -20, 100, 40)) { Text = "Review" };
board.Nodes.AddRange([a, b]);
board.Connectors.Add(new VectorConnector(a, b));
board.SelectNode(b);
board.TransformSelection(new Point(20, 0), 15, 1);
```

The world origin starts at the center. Use `WorldToScreen` and `ScreenToWorld`
after layout for control-local coordinates. Drag empty space to pan, use the wheel
to zoom around the cursor, or drag with the middle button anywhere. The primary
touch or pen contact can drag a node or pan. A cancelled drag restores the selection,
view and geometry. Shift-click adds a node. Shift-drag adds nodes inside or crossing
the marquee. Identical nonempty `Group` values select together.

Higher `Layer` values paint last. Ties follow collection order. A node has one
identity even when referenced by several links. Links follow side anchors with
orthogonal segments and skip missing endpoints. Remove unused links from
`Connectors` to release their references. Routing does not avoid other shapes.

`Bounds` is the starting box. Read edited positions with `BoundsOf` and angles
in degrees with `RotationOf`. Edits are per canvas. `Undo` and `Redo` track
up to 100 geometry operations. Changing the node collection clears history.
Use `AddRange` or `ReplaceAll` to batch scene changes. The interval index is
rebuilt on the next query after an edit and reused while panning.

Use `Image` and `PathData` for pictures and SVG path data, or override
`DrawNode` to paint a custom item in its rotated frame. Picking uses the
ellipse or rectangular bounds, including for paths. Connectors are drawn
behind the nodes. This version does not serialize a scene or export SVG.
