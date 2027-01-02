# The browser

`ZeppelinForms.Browser` runs the same forms in WebAssembly, drawn into a canvas with
SkiaSharp. The [showcase](https://yd359team.github.io/) is such an application —
`examples/ZF Wasm` in the repository.

## Optional WebGL2 renderer

Open the published showcase with `?webgl2` to render through the GLES backend.
Without this parameter, or when initial context creation fails, the showcase
uses Skia and Canvas 2D. Actual hardware acceleration depends on the browser
and driver. The GPU path draws directly to the canvas. Losing the context
pauses rendering until it can rebuild the surface.

See `examples/ZF Wasm` for the host. Include `WebGl.cs`, the native bridge
`zf_webgl.cpp` as a NativeFileReference, the ZeppelinForms.Gles project,
and the WebGL2 linker flag from the sample project. Pass the platform factory
to `BrowserApp.RunWithPlatformAsync`. Keep the canvas id in the native bridge
in sync with the host and use the matching `zf.js`. Existing Skia applications
can keep calling `RunAsync`.

## Starting

```csharp
public static class Program
{
    static Task Main()
    {
        // characters the font lacks: added before RunAsync, which downloads them
        FontFallbacks.Add("/fonts/NotoSansHebrew-Regular.ttf");
        FontFallbacks.Add("/fonts/NotoSansJP-Regular.otf");

        return BrowserApp.RunAsync(
            () => new MainForm(),
            font: "/fonts/Inter-Regular.ttf",
            preload: ["/Assets/Logo.png"]);
    }
}
```

| Parameter | |
| --------- | - |
| `mainForm` | A factory: a form measures text in its constructor, and the text measurer exists only once the platform is made |
| `font` | The font file — also its address on the server. Becomes `Font.Default` |
| `preload` | Files needed synchronously later — pictures for `Image.LoadAsset` and the like |
| `fontFamily`, `fontSize` | The default font's family (from the file name by default) and size |
| `canvasId` | The canvas to draw into, `zf-canvas` by default |
| `theme` | The theme to start with |

The browser has no file system: `BrowserApp` downloads `font`, `preload` and the
`FontFallbacks` into a virtual one before the first form is built, after which
`Image.LoadAsset` and `Font.WithFile` work as on the desktop. A file the server doesn't have
fails the start with a message in the browser's console.

## Host files

`wwwroot/index.html`:

```html
<head>
    <meta name="viewport" content="width=device-width, initial-scale=1, user-scalable=no, viewport-fit=cover, interactive-widget=resizes-content" />
</head>
<body>
    <canvas id="zf-canvas"></canvas>
    <script type="module" src="main.js"></script>
</body>
```

`wwwroot/main.js`:

```javascript
import { dotnet } from "./_framework/dotnet.js";
import * as zf from "./zf.js";

const runtime = await dotnet.create();
runtime.setModuleImports("zf", { ...zf });

const exports = await runtime.getAssemblyExports("ZeppelinForms.Browser");
globalThis.zfExports = exports.ZeppelinForms.Browser.Interop;

await runtime.runMain();
```

`zf.js` ships with `ZeppelinForms.Browser`; copy it into the application's `wwwroot`. A
project made by `dotnet new zf-app` has these three files already, `zf.js` of the
templates' version.

`viewport-fit=cover` lets the page go under a phone's notch and gesture bar and tells the
form where they are (`Form.SafeAreaInsets`); `interactive-widget=resizes-content` makes the
page shorter when the on-screen keyboard opens, so the focused field is lifted above it.

## Partial repainting

Deploy the matching `zf.js` with the browser assembly. Version 0.22.1 added
`presentBand` and 0.22.2 adds `presentTile`. Refresh cached copies when upgrading.

For one form the Canvas 2D host combines visual invalidations until the next
frame, rounds the bounds outward at the current display scale and clips drawing.
It sends the result in one call. When a band is at least 64 KiB and the dirty
rectangle covers at most a quarter of the canvas width and fits in 256 KiB,
the host packs just those pixels into a reusable buffer. For example, a
4 × 1080 strip on a 1920 × 1080 canvas transfers 17,280 bytes instead of
8,294,400. Other partial repaints copy the affected rows in full. Both paths
update only the dirty rectangle on the canvas.

Initial paint, resizing, full invalidation, stacked dialogs and WebGL2 use
a complete frame.

## The back button and the address

A `NavigationHost` makes its pages entries of the page's history: the back and forward
buttons go through the stack, the address after the `#` is the stack's location, and a
link with a route opens the page it names. See
[Mobile and navigation](Mobile-and-Navigation#in-a-browser-the-address-and-the-back-button).

## Fonts

A browser gives Skia **no fonts at all**. The text is drawn with the one font given to
`BrowserApp`, and a character it lacks — Hebrew, Arabic, CJK, emoji in a Latin font — is
drawn as an empty box unless a fallback has it:

1. Put the font file in `wwwroot/fonts/` (with its license — the Noto fonts are under the
   SIL Open Font License, `OFL.txt`).
2. Add it with `FontFallbacks.Add("/fonts/…")` before `BrowserApp.RunAsync`.

Fallbacks are searched in the order added. CJK fonts are large — several megabytes — and
every visitor downloads them on the first visit: a subset with the characters the
application needs is lighter.

## What differs

- **Dialogs are async-only**: there is no nested loop, so `ShowDialogAsync`,
  `MessageBox.ShowAsync`, `InputBox.ShowAsync`.
- **No system drag and drop** — drag and drop inside the application works.
- **No windows**: one form fills the canvas; `Position`, `TopMost` and the size limits are
  accepted and do nothing.
- **File pickers** are the browser's own, through `IFilePicker`. A picked file is read
  from the copy the page was given; `FileDialog.PickSaveFileAsync` writes through the
  browser's save dialog (Chromium) or as a download (elsewhere) — see
  [Picked files](Forms-and-Windows#picked-files).
- Trimmed publishing (`PublishTrimmed`) is supported: the framework is annotated for the
  trimmer.

## Publishing to GitHub Pages

`dotnet publish -c Release` and serve `publish/wwwroot`. The showcase's workflow
(`yd359team.github.io/.github/workflows/showcase.yml`) builds `examples/ZF Wasm` from the
framework's `master` by default; run it by hand with another `ref` to see a branch before
it is merged.

## Showcase startup

The sample shows an indeterminate progress bar while the runtime and assets load.
An initialization error leaves a retry button and the original error in the browser console.
Add `?page=Drawing%20canvas` to open a demo by its menu name. With WebGL use
`?webgl2&page=Drawing%20canvas`. An unknown name leaves the Home page selected.
