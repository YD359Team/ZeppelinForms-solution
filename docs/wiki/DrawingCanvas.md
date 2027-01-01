# Drawing canvas and frame profiling

`DrawingCanvas` is an interactive leaf control. It fills its slot and accepts
the usual focus, mouse, capture and pointer events. Use the **Drawing canvas**
page in the showcase to compare automatic updates and manual steps.

```csharp
var canvas = new DrawingCanvas { Profiler = new FrameProfiler() };
canvas.Paint += (_, e) =>
{
    var area = e.Bounds;
    e.Graphics.DrawLine(area.Position, new Point(area.Right, area.Bottom), Colors.Black, 2);
};
canvas.RequestRedraw();
```

Import `ZeppelinForms.Forms.Controls`, `ZeppelinForms.Drawing.Primitives`
and `ZeppelinForms.Diagnostics`. Coordinates are local to the control.
The graphics object is valid only inside the callback. Drawing is clipped
to the content rectangle. Balance any extra Save and Restore calls.

## Scheduling

The default `FramesPerSecond = 0` requests no recurring updates.
Set it to 30 for a live preview. The form clock limits the actual rate
and suspends updates when the canvas is hidden or scrolled out of view.
An exposure, resize or another control's repaint can also call Paint.
Use elapsed time for simulation, since the number of paints varies.

Call `RequestRedraw(region)` with a rectangle in local coordinates for small
edits. This skips layout. Include both old and new bounds of moving content.
A transform or effect in the parent chain falls back to a full form repaint.
The platform decides how much of the surface to present.

## Measurements

Assign a separate `FrameProfiler` to each canvas or to `form.Profiler`.
Read the last completed sample and use `Reset()` to start over.
Set the property to null to disable measurement.

- `LastLayoutTime` measures layout performed inside the form renderer.
  It is zero on a canvas and excludes layout already done for input or ticks.
- `LastRenderTime` measures drawing on the calling thread, including the
  drawing callback. GPU completion and presentation are outside the sample.
- `LastAllocatedBytes` counts managed bytes on the drawing thread.
- `FrameCount` counts completed draws. `FramesPerSecond` averages intervals
  between completed draws over at least half a second and holds the last
  reading while idle.

See [Graphics and effects](Graphics-and-Effects) for images, meshes and transforms.

## Cached backgrounds and frame history

Use `PaintStatic` for the grid or image below `Paint`. Changing an event
subscription, content bounds, theme or renderer invalidates the cache.
Detaching releases it. For changes to your own data (including camera zoom),
call `canvas.InvalidateStaticLayer()`. An ordinary `RequestRedraw()` reuses it.
Budget one extra surface per cached canvas. Without capture support the
background callback runs each frame.

```csharp
var profiler = new FrameProfiler();
canvas.Profiler = profiler;
canvas.PaintStatic += (_, e) => DrawGrid(e.Graphics, e.Bounds);
canvas.Paint += (_, e) =>
{
    DrawScene(e.Graphics);
    profiler.DrawPanel(e.Graphics, new Rectangle(e.Bounds.X, e.Bounds.Y, 420, 106),
        canvas.EffectiveFont);
};
```

The overlay displays the last 120 completed frames. Cyan measures CPU time,
green tracks allocated bytes and orange marks collections since the previous
sample (taller for older generations). Collections are process-wide. The
overlay itself contributes to the current frame. Call `Reset()` between runs.

## Camera and viewport

Import `ZeppelinForms.Drawing`. A `Camera2D` is an immutable value. Its default
center is the world origin and its default zoom is 1. A viewport is a rectangle
in the drawing canvas, including its local offset. Use the same rectangle for
painting and hit testing. For example, given a nonempty `view` and world bounds:

```csharp
var camera = Camera2D.Fit(worldBounds, view);
camera = camera.Pan(dx, dy);
camera = camera.ZoomAt(localCursor, camera.Zoom * 1.25f, view);
Point hit = camera.ToWorld(localCursor, view);
Point label = camera.ToScreen(hit, view);
using (g.PushViewport(view, camera))
{
    DrawScene(g);
}
```

The cursor and drag deltas are in control-local units. Positive deltas move
the scene right and down. Zoom is an absolute positive scale. Each viewport
clips before applying its camera and restores both on disposal. Draw overlays
after the scope. Call `RequestRedraw()` after changing the camera, or
`InvalidateStaticLayer()` if the cached background also moves. The showcase
keeps the profiler and grid fixed while the waveform and mesh move.

## Viewport input

For orbit or pan gestures, subclass `DrawingCanvas` and call `CaptureMouse()`
in `OnMouseDown`. Check the initiating button in `OnMouseUp`, even when the
cursor is outside the viewport. Call `ReleaseMouseCapture()` on completion.
In `OnPointerCanceled`, discard the pending operation and clear drag state.

In the browser, a second mouse button can interrupt a drag. A pen stroke
receives the intermediate positions and pressures when the browser provides
coalesced samples. Loss of capture or window focus cancels the stroke.
