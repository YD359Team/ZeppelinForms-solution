# Graphics and effects

ZeppelinForms draws through an abstract `Graphics`; `ZeppelinForms.Skia` implements it with
SkiaSharp on every platform, hardware-accelerated where it can be. The framework itself knows
nothing of Skia, so another graphics stack can be plugged in.

## Independent line segments

For a wireframe or grid, supply pairs of endpoints. This draws two horizontal
lines with no diagonal between them. The renderer consumes the span during
the call, so the same buffer can be reused on the next frame.

```csharp
ReadOnlySpan<Point> edges = [new(0, 0), new(80, 0), new(0, 20), new(80, 20)];
g.DrawLines(edges, Colors.Black, 1);
```

An empty span is valid. An odd count throws before drawing anything.
Skia submits groups of 64 segments together. Other renderers inherit a loop
over `DrawLine` unless they supply their own implementation.

## Vertices and faces

```csharp
ReadOnlySpan<Point> vertices = [new(10, 10), new(90, 10), new(90, 80), new(10, 80)];
g.FillTriangles(vertices, [0, 1, 2, 0, 2, 3], fill);
ReadOnlySpan<ushort> faces = [0, 1, 2, 0, 2, 3];
g.DrawWireframe(vertices, faces, Colors.Black, 1);
g.DrawPoints(vertices, Colors.Black, 5);
g.FillRectangles([new Rectangle(8, 8, 4, 4), new Rectangle(88, 78, 4, 4)], selection);
```

For a projected mesh with an image, supply one UV per vertex. Split a vertex
at a seam if its faces need different UVs. Both Skia and GLES interpolate
coordinates in screen space without perspective correction. The top left
is (0, 0), the bottom right is (1, 1), and sampling clamps at the edges.

```csharp
ReadOnlySpan<Point> uv = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
g.DrawTexturedTriangles(vertices, uv, [0, 1, 2, 0, 2, 3], texture.Image);
```

Here `texture` is a `WritableBitmap`. Edits use the same upload cache as
`DrawImage`. Use `DrawTexturedTriangles` with 32-bit indices or
`DrawTexturedTriangles16(vertices, uv, faces, texture.Image)` to share a
16-bit index buffer with `DrawWireframe`. GLES uploads short indices directly
unless the mesh uses vertex 65535, reserved for primitive restart in WebGL2. Headless validates the arguments without
drawing. Custom renderers must override the method to draw nonempty meshes.

For a mesh editor, project the vertices once and pass the original 16-bit
triangle indices to `DrawWireframe`. It validates the whole mesh before
drawing and expands up to 64 faces at a time into independent line pairs.
Adjacent triangles draw their common edge twice. Use an opaque color if
shared edges should have the same appearance as boundary edges.

The last argument to `DrawPoints` is the diameter of a round marker. Skia
submits blocks of 128 markers and reuses a single paint for a rectangle list.
`FillTriangles` checks all indices before drawing. GLES submits 32-bit indices
to the GPU. Skia draws blocks of vertices. Other backends can fall back to
`FillPolygon` per triangle. All paths use the caller's projected 2D
positions. Adjacent antialiased triangles can show seams. Use a single polygon
for a continuous flat shape.

## Local coordinates

`PushTransform` accepts a `System.Numerics.Matrix3x2`. Inner transforms
apply first. A using block restores both the previous matrix and clip on exit.

```csharp
var view = Matrix3x2.CreateScale(zoom) * Matrix3x2.CreateTranslation(panX, panY);
using (g.PushTransform(view))
{
    g.DrawLines(edges, Colors.Black, 1);
    g.DrawPoints(vertices, Colors.Black, 3);
}
```

For picking, invert the same view matrix. If `Matrix3x2.Invert(view, out var inverse)`
succeeds, `Vector2.Transform(pointer, inverse)` maps a point from the parent
drawing coordinates back into the scene. The drawing scope does not change
control layout or pointer events.

## Updating pixels

Keep a `WritableBitmap` from `ZeppelinForms.Drawing.Imaging` in a field.
Its `Image` stays the same when pixels change. The initial contents are transparent.

```csharp
private readonly WritableBitmap _preview = new(640, 480);

public void UpdateTile(ReadOnlySpan<byte> rgba, int stride)
{
    _preview.UpdatePixels(16, 8, 32, 32, rgba, stride);
    InvalidateVisual();
}

protected override void DrawContent(Graphics g) =>
    g.DrawImage(ContentBounds, _preview.Image);
```

Supply premultiplied RGBA bytes, top row first. The first source pixel goes
to the specified destination coordinates. Stride counts bytes between rows.
Omit it for tightly packed tiles. Use `_preview.UpdatePixels(rgba)` for a
complete tightly packed frame. Perform updates on the drawing thread and
request a repaint afterwards. Writing directly to `Image.Pixels` bypasses
cache tracking.

Skia and GLES track changes independently. For up to 16 updates between
draws, each renderer uploads the bounding rectangle of its missed edits.
A renderer further behind refreshes the entire image. GLES regenerates the mipmaps after a change.

## Drawing in a control

```csharp
protected override void DrawContent(Graphics g)
{
    Rectangle box = ContentBounds;

    g.FillRoundRectangle(box, new CornerRadius(6), Fill);
    g.DrawText(Caption, box, TextColor, EffectiveFont,
        HorizontalContentAlignment.Center, VerticalContentAlignment.Center);
}
```

`Graphics` has rectangles, rounded rectangles, ellipses, arcs, lines, polylines, polygons,
pies, SVG path data (`DrawSvgPath`), images, gradients — linear (`FillGradient`), radial
(`FillRadialGradient`) and sweep (`FillSweepGradient`) —, shadows, a glowing outline
(`DrawGlow`), text and text runs, clips, transforms and layers. A control that needs more draws with Skia itself: `g is SkiaGraphics
skia` gives `skia.Canvas`.

## Element-wide looks

Every element, with its descendants:

| Property | |
| -------- | - |
| `Opacity` | 0 — invisible, 1 — opaque |
| `BoxShadow` | A CSS-like shadow |
| `Glow` | Light along the border: a neon outline, standing or running, see [Light](#light) |
| `Halo` | Light behind the element, see [Light](#light) |
| `CornerRadius`, `Background`, `BorderColor`, `BorderWidth` | The decoration of `Decorated*` controls |
| `TranslateX/Y`, `ScaleX/Y`, `Rotation` | Transforms around the center; clicks follow them |
| `Effects` | A chain of visual effects |
| `BlendMode` | How the element is put over what is under it |

All of them are styled: a style sheet or a transition can set them.

## Effects

```csharp
glass.Effects.Add(new AcrylicEffect { /* blur, tint, noise */ });
caption.Effects.Add(new BlurEffect(3f));
picture.Effects.Add(new ReflectionEffect { /* height, gap, fade */ });
logo.Glitch();          // and logo.StopGlitch()
```

`AcrylicEffect` blurs what is under the element, `BlurEffect` the element itself,
`ReflectionEffect` mirrors it under itself, `TransformEffect` skews and turns it.

## Light

`Glow` lights an element's border as a neon tube does: the line, a white-hot core in it,
and its light diffused round it. With `GlowMotion.Comet` a comet of light with a fading
tail runs round the border instead — clockwise, once a `Period`; with reduced motion it
stands.

```csharp
card.Glow = new Glow(Colors.Cyan, Blur: 14, Width: 2);
button.Glow = new Glow(Colors.HotPink, 10, 2.5f, GlowMotion.Comet)
{
    Period = TimeSpan.FromSeconds(2),
    CometLength = 0.3f,     // the share of the border it covers, its tail included
};
```

`Halo` is light behind an element. `HaloShape.Content` — the default — draws what the
element draws once more in the halo's color, blurred: a glyph glows round its own strokes,
a panel round what it holds. `HaloShape.Radial` is a round light, a lamp behind the element.

```csharp
star.Halo = new Halo(Colors.Gold, Radius: 14);
avatar.Halo = new Halo(Colors.White, 40, HaloShape.Radial);
```

Both are styled properties, and both reach past the element as a shadow does — the dirty
region takes their light:

```css
.neon   { Glow: #00E5FF 14 2; }
.comet  { Glow: #FF2D95 10 2.5 comet; }
.lit    { Halo: #FFD700 14; }
.lamp   { Halo: #FFFFFF 40 radial; }
```

## Blend modes

`BlendMode` puts an element over what is drawn under it as Avalonia's `BitmapBlendingMode`
and CSS `mix-blend-mode` do:

```csharp
var tint = new Panel
{
    Background = new Color(255, 0xE5, 0x39, 0x35),
    BlendMode = BlendMode.Multiply,
};
```

| Group | Modes |
| ----- | ----- |
| Separable | `Multiply`, `Screen`, `Overlay`, `Darken`, `Lighten`, `ColorDodge`, `ColorBurn`, `HardLight`, `SoftLight`, `Difference`, `Exclusion`, `Plus` |
| Non-separable | `Hue`, `Saturation`, `Color`, `Luminosity` |
| Porter–Duff | `Source`, `Destination`, `DestinationOver`, `SourceIn`, `DestinationIn`, `SourceOut`, `DestinationOut`, `SourceAtop`, `DestinationAtop`, `Xor` |

An element with a mode other than `Normal` is drawn into a layer of its own, which costs what
an opacity below 1 costs. What it blends with ends at the nearest ancestor with a layer of its
own — an opacity below 1, a mode, an effect — as CSS isolates a stacking context.
`DestinationOut` cuts the element's shape out of what is under it; `DestinationIn` makes it a
mask.

In a control's own drawing, `g.DrawBlendedImage(rect, image, BlendMode.Screen)` draws one
picture in a mode, and `g.SaveLayer(opacity, mode)` … `g.Restore()` anything. A backend
without blend modes draws as `Normal` rather than not at all.

## Images

```csharp
var logo = new PictureBox { Layout = ImageLayout.Zoom };
logo.LoadAsset("logo.png");                  // Assets/logo.png next to the executable

Image photo = Image.LoadFromFile(path);
Image remote = await Image.LoadFromUriAsync(uri);
```

PNG, JPEG, WebP, GIF and BMP are read. SVG files are not: vector icons are SVG path data —
`SvgIcon { PathData = "…" }`, `IconSource.FromPath("…")`.

## Fonts

```csharp
Font.Default = new Font("Inter", 14).WithFile("Assets/Inter-Regular.ttf");
label.Font = Font.Default.WithSize(20).WithWeight(FontWeight.SemiBold);
```

`Font.Default` is the font of everything that sets none; `Form.Font` overrides it for one
form. `TextStyle` (`Title`, `Subtitle`, `Body`, `Caption`…) picks a size and weight from the
theme's type ramp.

### Characters the font lacks

When a font has no glyph for a character — Hebrew, Arabic, CJK, emoji in a Latin font — it is
looked for in **`FontFallbacks`** first, in the order added, then in the system's fonts:

```csharp
FontFallbacks.Add("Assets/NotoSansHebrew-Regular.ttf");
FontFallbacks.Add("Assets/NotoSansJP-Regular.otf");
```

On a desktop this makes text look the same on every machine. In the browser there are no
system fonts at all, so the fallbacks are the only way to show such text — see
[The browser](Browser#fonts).
