# ZeppelinForms

![Logo](https://raw.githubusercontent.com/YD359Team/ZeppelinForms-solution/master/assets/ZF_13_medium.jpg)

**ZeppelinForms (ZF)** is a modern, cross-platform UI framework that combines straightforward code-behind
development with hardware-accelerated rendering and a unified approach to building native applications across platforms.

### ⚙️ Current Status

![CI](https://github.com/YD359Team/ZeppelinForms-solution/actions/workflows/ci.yml/badge.svg)

![Example 1](https://raw.githubusercontent.com/YD359Team/ZeppelinForms-solution/master/assets/zf1.jpg)
![Example 2](https://raw.githubusercontent.com/YD359Team/ZeppelinForms-solution/master/assets/zf2.jpg)
![Example 3](https://raw.githubusercontent.com/YD359Team/ZeppelinForms-solution/master/assets/zf3.jpg)

[Try the showcase in your browser](https://yd359team.github.io/) ·
[Read the wiki](https://github.com/YD359Team/ZeppelinForms-solution/wiki) ·
[See what changed](CHANGELOG.md)

The tables below describe the code on this branch. The [latest release](https://github.com/YD359Team/ZeppelinForms-solution/releases/latest)
lists the packages and extensions available to install.

| Platform | Host | What to expect |
| --- | --- | --- |
| Windows | Win32 | Desktop windows, native file dialogs and embedded HWNDs |
| Linux | X11 | Desktop windows, positioning and embedded X11 windows |
| Linux | Wayland | Native compositor connection. The compositor chooses window positions |
| Browser | WebAssembly | Canvas 2D or optional [WebGL2](docs/wiki/Browser.md) in the showcase, async dialogs and browser file pickers. Clipboard access depends on browser permissions |
| Android | Activity | Touch input, on-screen keyboard and async dialogs on a shared surface |
| macOS | AppKit | Experimental native windows or embedded view on macOS 15+, built from source |
| iOS | UIKit | Experimental single-form view, tested in the iPhone simulator |
| Headless | In-process | Layout, input and drawing tests without a native window |

[NativeAOT smoke tests](docs/wiki/Testing.md#nativeaot) open and paint Win32 and X11 windows on x64 and render the F12 inspector through Skia.

On macOS, [ApplePlatform.CreateDesktop()](docs/wiki/Apple.md) creates an AppKit window per form with owned windows, hide/show and asynchronous dialogs. The default constructor retains the embedded view on both Apple platforms.
AppKit forwards hover, three mouse buttons and two-axis scrolling. It supports system cursors, incoming file and text drops, and desktop window placement.
UIKit tracks simultaneous touches. Both hosts support drawing, timers and plain text clipboard access.
Forward activation and visibility changes with `SetActive` and `SetVisible`
to cancel interrupted presses and pause animations while hidden.
AppKit forwards basic keys and text. UIKit provides on-screen input through
`UIKeyInput`. Marked text for IME composition, accessibility and multiple
iOS windows are still pending.
The project is outside the main solution and has no NuGet package.

### 🛫 Projects using ZeppelinForms

<a href="https://github.com/YD359Team/MdlVisZF"><img src="https://raw.githubusercontent.com/YD359Team/MdlVisZF/2a2cfa73009a229b22563591477f23688dfb5e70/assets/MdlVisZF.webp" alt="MdlVisZF logo" width="64" height="64" align="left"></a>

**[MdlVisZF](https://github.com/YD359Team/MdlVisZF)** is a Warcraft III model editor written in C#.
It uses ZeppelinForms for the dockable model browser, 3D viewport and animation timeline
on Windows, Linux, macOS and WebAssembly. [Try it in your browser](https://yd359team.github.io/MdlVisZF/).

<br clear="left">

[![MdlVisZF showing the Reforged HD model of Drek’Thar, the model browser and the animation timeline](assets/projects/MdlVisZF.webp)](https://github.com/YD359Team/MdlVisZF)

### 🐥 TL;DR

Build a form in C# or compiled `.zfml`, style it with `.zss` and handle events
in code. Share the form across hosts and select the platform at startup.
The core targets .NET 10 and the renderer is a separate package.

### 🧠 Philosophy

In short: combine the simplicity of WinForms with selected ideas from WPF and Flutter, the cross-platform capabilities of Avalonia, and get rid of tons of legacy baggage along the way.

* No dependency on a specific platform
* No dependency on a specific graphics stack

And if the project is modern, why not take advantage of the full capabilities of .NET 10 and C# 14?

### 🖌️ Rendering

| # | Name      | Status |
| - | --------- | ------ |
| 1 | SkiaSharp | ✅     |
| 2 | GLES      | ✅     |

ZeppelinForms itself knows nothing about Skia, because it is implemented in a separate project, `ZeppelinForms.Skia`. This means that the graphics layer is completely decoupled from the framework logic.

As a result, the framework can be integrated with DirectX or virtually any other graphics stack.

If hardware acceleration is unavailable, the framework falls back to software rendering.

### 📟 Forms

**Forms** are the only type of window in ZeppelinForms, just like in WinForms.

| # | Name                  | Status |
| - | --------------------- | ------ |
| 1 | Debugger              | ✅*     |
| 2 | Overlays              | ✅**    |
| 3 | Toast Notifications   | ✅***   |
| 4 | ToolTips              | ✅      |
| 5 | Dialog Windows        | ✅      |
| 6 | Open/Save File Dialog | ✅****  |
| 7 | MessageBox            | ✅      |
| 8 | InputBox              | ✅      |
| 9 | Clipboard             | ✅      |
| 10 | Folder Dialog        | ✅****  |
| 11 | Drag&Drop (internal) | ✅      |

\* — F12 opens the inspector — the element under the cursor with its margin and padding, and its properties in a property grid — and the accessibility audit \
\*\* — the API will be extended further \
\*\*\* — some limitations and unfinished parts remain \
\*\*\*\* — Windows uses system dialogs and Linux tries the XDG desktop portal.
`FileDialogOptions.UseNative = false` selects the managed dialog on desktop.
Use `PickedFile` and its streams when a browser cannot provide a local path.

### 🛣️ Layout

* Supports `Measure` and `Arrange`
* All controls support docking
* Supports horizontal and vertical alignment, including content alignment

### 🧩 Controls

All controls must inherit from `UIElement`, either directly or indirectly through `UnitControl`, `PanelControl`, or `WrapControl`.

There are no WinForms-style components that are not considered actual controls, such as `Timer` or `BackgroundWorker`.

#### UIElement

The common base type for all controls. A form is not a `UIElement`, but its `Content` can be any `UIElement`.

Unlike WinForms, all controls support:

* Internal padding
* Transparency
* Shadows (`box-shadow`)
* Scaling

#### Base class hierarchy

`UIElement` defines geometry, input and painting entry points. Decoration —
background, corner radius, border — lives one level down. Inherit the closest
base that already does what you need:

`Draw` is sealed in every `Decorated*` class: it fills the background, calls
your content, then draws the border. Override these instead:

| Base | Override | Sealed |
| ---- | -------- | ------ |
| `DecoratedControl` | `DrawContent` (required), `DrawDecoration` | `Draw` |
| `DecoratedPanel` | `DrawContent`, `DrawDecoration`, `MeasureContentOverride`, `ArrangeContentOverride` | `Draw`, `MeasureOverride`, `ArrangeOverride` |
| `DecoratedWrapControl` | `DrawContent`, `DrawDecoration` | `Draw` |

`Decorated*` is not a fourth category — it is a decoration layer inside each of
the three. `DecoratedControl` is a `UnitControl`, so it inherits every default
`UnitControl` sets, alignment included.

`DrawContent` runs before children, `DrawDecoration` after them and outside
their clip — that is where selection outlines, resize handles and drop
indicators go. For state-dependent colors override `CurrentBackground` and
`CurrentBorderColor` rather than painting the background yourself.

`Shape` is the one deliberate exception: shapes have their own `Fill` and
`Stroke`, so an inherited `Background` would only confuse.

#### Styled Properties

Any property a theme may set must be declared as a styled property. A plain
auto-property gets overwritten by the theme, is invisible to `PropertyGrid`
and does not trigger a repaint. A source generator expands three lines into
the registration, the backing field and the accessors:

```csharp
[Styled(Category = "Menu")]
public partial Color HoverColor { get; set; }

private static Color HoverColorDefault => new(255, 232, 240, 254);
```

Requirements: the property is `partial` with a getter and a setter, and the type
declaring it is a `partial` descendant of `UIElement`. The default comes from a
static property named `<Name>Default`; omit it when `default(T)` will do.

Flags: `AffectsLayout = true` when the value changes measurement — the setter
then invalidates layout instead of only repainting. `Inherits = true` when the
value cascades down the tree, as `TextColor` does.

Value precedence, highest first — `GetValueSource` tells which one a value came from:

1. set from user code
2. a binding
3. a style — a style sheet, or a `Style` of the application, a form or an element
4. for inherited properties (`Inherits = true`): the nearest ancestor's value of
   one of the three above
5. a theme rule
6. control default — `SetControlDefault` from a constructor
7. the default — the `<Name>Default` property, or `default(T)`

A constructor must use `SetControlDefault`: a plain assignment there would mark
the value as user-set and lock the theme out for good. ZF0006 reports this.

`External = true` when the value lives in another object, as `TextBox.Text` does
in its `TextDocument`. The generator then emits only the registration; the
control writes the accessors itself, routing the setter through
`SetValue(Property, value)` and exposing a `Write<Name>` method for the
registration to call directly.

#### Control catalog

Find a control by task below. The [showcase source](examples/ZF%20SharedLib/Showcase)
has runnable examples. The table lists concrete controls in the core library.
Platform-specific views and abstract base classes are described separately.

<!-- controls:start -->
| Task | Controls |
| --- | --- |
| Display text | `Label`, `RichLabel`, `LinkLabel`, `HintLabel`, `MarkdownViewer` |
| Enter values | `TextBox`, `MaskedTextBox`, `AutoCompleteBox`, `NumericUpDown` |
| Edit formatted text, code and pages | `RichTextBox`, `CodeEdit`, `DocumentEdit` |
| Run actions | `Button`, `PrimaryButton`, `SecondaryButton`, `DangerButton`, `SplitButton`, `ToggleButton`, `AttachButton`, `AppBarButton` |
| Choose values | `CheckBox`, `RadioButton`, `ToggleSwitch`, `ComboBox`, `CheckedComboBox` |
| Pick dates and colors | `Calendar`, `DateTimePicker`, `TimePicker`, `ColorPicker` |
| Adjust ranges and show progress | `TrackBar`, `RangeSlider`, `Timeline`, `ScrollBar`, `ProgressBar`, `CircularProgressBar`, `Loader` |
| Work with lists and trees | `ItemsControl`, `ListBox`, `CheckedListBox`, `DragList`, `TreeView`, `TreeViewItem` |
| Display and edit data | `Table`, `DataGridView`, `TreeDataGrid`, `PropertyGrid` |
| Lay out children | `Panel`, `StackPanel`, `VirtualizingStackPanel`, `WrapPanel`, `Grid`, `UniformGrid`, `DockPanel`, `GridSplitter`, `SplitContainer` |
| Adapt or wrap content | `Border`, `GradientBorder`, `GroupBox`, `Spoiler`, `LayoutBuilder`, `AdaptiveLayout`, `ZoomBox`, `GripBox` |
| Organize a workspace | `DockHost`, `SplitView`, `TabControl`, `TabStrip`, `MenuBar`, `MenuList` |
| Navigate | `Page`, `PageControl`, `PageIndicator`, `NavigationHost`, `NavigationBar`, `AppBar`, `Scaffold` |
| Handle touch and insets | `SafeArea`, `RefreshContainer`, `SwipeView`, `BottomSheet` |
| Show overlays | `ToolTip`, `FlyoutPresenter`, `Snackbar` |
| Draw custom graphics | [`DrawingCanvas`](docs/wiki/DrawingCanvas.md), cached backgrounds, frame profiler |
| Edit diagrams | [`VectorCanvas`](docs/wiki/VectorCanvas.md) with groups, connectors, selection and undo |
| Display images and maps | `PictureBox`, `ImageViewer`, `ImageGallery`, `SvgIcon`, `MapControl` |
| Draw shapes | `LineShape`, `RectangleShape`, `EllipseShape`, `PolygonShape` |
| Plot data | `BarChart`, `LineChart`, `PieChart`, `RadarChart`, `CandlestickChart`, [`HeatMapChart`](docs/wiki/ScientificCharts.md), [`PolarChart`](docs/wiki/ScientificCharts.md), [`PlotChart`](docs/wiki/ScientificCharts.md) |
<!-- controls:end -->

#### Choosing an editor

- `TextBox` edits plain text. Use `MaskedTextBox` for a fixed input pattern.
- `RichTextBox` keeps formatted spans in its document while exposing plain `Text` for binding.
- `CodeEdit` adds line numbers, syntax highlighting, folding and completion.
- `DocumentEdit` lays out pages with margins, headers and footers. `PrintRequested`
  gives the host a snapshot to send to a printer.

See [the three document editors](examples/ZF%20SharedLib/Showcase/EditorsPage.cs)
for formatting commands, folding and print handling.

#### Trees, docking and native content

- [TreeDataGrid](examples/ZF%20SharedLib/Showcase/TreePage.cs) adds columns to
  expandable rows and sorts siblings within each parent.
- [DockHost](docs/wiki/Docking.md) groups tools in tabs, splits and floating windows.
  A `DockPanel` lays children along the edges of a container.
- [NativeControlHost](examples/ZF%20SharedLib/Showcase/NativePage.cs) is the base
  for `HwndHost` on Windows, `X11WindowHost` on X11 and `HtmlElementHost` in the browser.
- [Mobile and navigation](docs/wiki/Mobile-and-Navigation.md) covers page stacks,
  navigation bars, sheets, swipes and safe areas.

#### Your Own Controls

A control of another package — a PDF view, a chart, a code editor — is written
against the public API alone, as the built-in ones are. Reference the
`ZeppelinForms` package: it brings the generator for `[Styled]` and lists the
assembly's controls for the style sheets.

```csharp
public partial class Swatch : DecoratedControl
{
    public static readonly PseudoClass Chosen = PseudoClass.Register("chosen");

    // in every theme, unless the application's theme has a rule of its own
    static Swatch() =>
        Theme.RegisterDefault<Swatch>(static (swatch, theme) => swatch.Fill = theme.Colors.Accent);

    [Styled(Category = "Appearance")]
    public partial Color Fill { get; set; }

    protected override void DrawContent(Graphics g)
    {
        if (g is SkiaGraphics skia)     // draw with Skia itself, at the element's place
            skia.Canvas.DrawRect(/* … */);
        else
            g.FillRectangle(LocalBounds, Fill);
    }
}
```

| Need                            | API                                                     |
| ------------------------------- | ------------------------------------------------------- |
| The form the element is in      | `FindForm()`                                            |
| Take the keyboard focus         | `Focus()`, `Form.FocusedElement`                        |
| A flyout or a popup             | `FindForm()?.ShowFlyout(anchor, content)`               |
| A theme rule for every theme    | `Theme.RegisterDefault<T>(…)`                           |
| A state for style sheets        | `PseudoClass.Register`, `SetPseudoClass`                |
| Input method composition        | `ITextCompositionTarget`, `ReportTextInputArea(caret)`  |
| Copy / paste menu of its own    | override `GetDefaultContextMenu()`                      |
| Draw with Skia directly         | `SkiaGraphics.Canvas`                                   |

`tests/ZeppelinForms.ExternalControlTests` builds such controls without access to
the framework's internals, so a member they need can't quietly turn internal.

### 🎄 Themes

Built-in light and dark themes are included. A theme is a set of appliers
matched by control type; they are applied from the base type down, so a
specific applier extends the base one instead of replacing it.

A theme never overwrites a value set from user code — see Styled Properties
above for the full precedence. `ClearValue` gives a property back to the theme.

Also available fluent and high contrast themes!

### 🎞️ Motion

Transitions belong to the property system, not to individual controls. A rule on
a property makes assignment the target while the visible value travels to it:

```csharp
card.Transitions.Add(Transition.Ease(UIElement.BackgroundProperty, 200));
list.ChildrenLayoutTransition = LayoutTransition.Speed();
list.ChildrenEnterTransition = VisibilityTransition.Slide(220, 0f, -12f);
list.ChildrenExitTransition = VisibilityTransition.Fade(160);
```

Reading a property returns the target — bindings and logic never see a halfway
value — while the intermediate value is handed out inside drawing only.

Layout travel works by the FLIP rule: an element the layout moved is already in
its new place but is drawn from the old one. Nothing in the controls knows about
it, because expanding a tree node, reflowing a `WrapPanel` and inserting into a
`DragList` are all the same event: a changed position in `Arrange`.

`Motion.Preference` follows the system setting where the platform has one, and
reduced motion makes all of the above instant while leaving scroll inertia and
loading indicators alone.

### 🔗 Bindings

Any styled property can be bound to a property of any object:

```csharp
nameBox.Bind(TextBox.TextProperty, user, nameof(User.Name), BindingMode.TwoWay);
statusLabel.Bind(Label.TextProperty, user, nameof(User.Status));
saveButton.Bind(UIElement.IsEnabledProperty, user, nameof(User.HasChanges));
```

`OneWay` follows the source; `TwoWay` also writes back. A source implementing
`INotifyPropertyChanged` pushes its changes to the target — without it a binding
only reads the source once, when it is created.

A binding holds its target weakly, so a model outliving a window does not keep
that window alive. `Unbind` drops one property, `UnbindAll` drops them all, and
`ClearValue` removes the binding together with the value.

Assigning a bound property from code wins over the binding: in `TwoWay` the
value goes to the source, in `OneWay` the binding is broken — otherwise the next
source change would silently overwrite what was just written.

#### MVVM

A view model is an element's or a form's `DataContext`, inherited down the tree. Markup
says what it is with `x:DataType`, and every `{Bind …}` is checked against it at build
time and compiled into plain property reads — no reflection, so trimming and native AOT
keep it:

```xml
<StackPanel Class="MyApp.ProfileCard" xmlns:vm="using:MyApp.ViewModels" x:DataType="vm:ProfileViewModel">
  <Label Text="{Bind Greeting}"/>
  <TextBox Text="{Bind Name, Mode=TwoWay}"/>
  <TextBox Text="{Bind Address.City, Mode=TwoWay}"/>
  <PrimaryButton Text="Save" Command="{Bind Save}"/>
</StackPanel>
```

```csharp
var card = new ProfileCard { DataContext = new ProfileViewModel() };
```

Every object on a path is followed: a new `Address` is read and followed in its turn. In
C#, the same bindings without property names:

```csharp
status.Bind(Label.TextProperty, (OrderViewModel vm) => vm.Status);
name.Bind(TextBox.TextProperty, (OrderViewModel vm) => vm.Name, (vm, value) => vm.Name = value);
```

A view model needs `INotifyPropertyChanged` and `ICommand` and nothing of the framework:
CommunityToolkit.Mvvm's `[ObservableProperty]` and `[RelayCommand]` work as they are.

### 🛠️ Getting Started

The UI references the `ZeppelinForms` package; the application references the package
of its platform as well, which brings the framework with it:

| Platform    | Package                 | Started by                                   |
| ----------- | ----------------------- | -------------------------------------------- |
| Windows     | `ZeppelinForms.Windows` | `new App(new WindowsPlatform())` (namespace `ZeppelinForms.Windows`) |
| Linux (X11 or Wayland) | `ZeppelinForms.Linux` | `new App(LinuxPlatform.Create())` (namespace `ZeppelinForms.Linux`) |
| Browser     | `ZeppelinForms.Browser` | `BrowserApp.RunAsync(…)`                     |
| Android     | `ZeppelinForms.Android` | `AndroidApp.Run(activity, …)`                |

For [macOS and iOS](examples/Apple), reference the `ZeppelinForms.Apple` project
and attach `ApplePlatform.View` to the native window or controller. For tests,
use `HeadlessPlatform` from `ZeppelinForms.Headless` in the core package.

A desktop application is a `WinExe` (Windows) or `Exe` project for `net10.0`; see
[ZF_ProcessMonitor](https://github.com/YD359Team/ZF_ProcessMonitor) for a complete one.

Or the whole application at once — a shared project with the form and its pages, and a
project per platform that starts it (Windows and Linux, WebAssembly, Android):

```
dotnet new install ZeppelinForms.Templates
dotnet new zf-app -n Notes
```

Creating an application in Windows:

```csharp
public class Program
{
    [STAThread]   // drag and drop from other applications needs a single-threaded apartment
    static void Main()
    {
        WindowsPlatform windowsPlatform = new();
        App myApp = new(windowsPlatform)
        {
            MainForm = new MainForm(),
            StartupTheme = Themes.FluentLight,   // optional: the theme to start with
            Icon = Icon.FromFile(Path.Combine(Assets.Root, "app.ico")),  // optional
        };
        myApp.Run();
    }
}
```

On Linux, `LinuxPlatform.Create()` tries Wayland in a Wayland session and falls
back to X11. Set `ZF_LINUX_BACKEND=x11` or `ZF_LINUX_BACKEND=wayland` to select
a backend explicitly.

```csharp
public class Program
{
    static void Main()
    {
        App myApp = new(LinuxPlatform.Create())
        {
            MainForm = new MainForm()
        };
        myApp.Run();
    }
}
```

Creating an application in the browser (WebAssembly):

```csharp
public class Program
{
    static Task Main() => BrowserApp.RunAsync(
        () => new MainForm(),
        font: "/fonts/Inter-Regular.ttf",
        preload: ["/Assets/Logo.png"]);
}
```

A factory is passed rather than a form instance: a form measures text in its
constructor, and the text measurer only exists once the platform has been created.

The browser has no system fonts and no local file system, so `font` and `preload`
name files served from `wwwroot`. `BrowserApp` downloads them into the virtual
file system before the first form is built, after which `Image.LoadAsset` and
`Font.WithFile` work exactly as they do on the desktop.

Two host files are needed alongside the application. `wwwroot/index.html`:

```html
<body>
    <canvas id="zf-canvas"></canvas>
    <script type="module" src="main.js"></script>
</body>
```

and `wwwroot/main.js`, which loads the runtime and wires up the JavaScript module:

```javascript
import { dotnet } from "./_framework/dotnet.js";
import * as zf from "./zf.js";

const runtime = await dotnet.create();
runtime.setModuleImports("zf", { ...zf });

const exports = await runtime.getAssemblyExports("ZeppelinForms.Browser");
globalThis.zfExports = exports.ZeppelinForms.Browser.Interop;

await runtime.runMain();
```

`zf.js` ships with `ZeppelinForms.Browser` and has to be copied into the
application's `wwwroot`. Refresh the copy when updating the package so that
the hidden text area reports the start of IME composition, including when
focus changes before the first candidate appears. See `examples/ZF Wasm`
for a complete project.

On Android `AndroidApp.Run(this, () => new MainForm(), assets: ["logo.png"])` is called
from the activity's `OnCreate`; the files named in `assets` are copied out of the APK's
assets so that `Assets.Root` finds them. When Android recreates the activity, its forms
close and the factory creates a fresh main form. See `examples/ZF Android`.

### 📁 Files and Assets

| File | What it is | How it is used |
| ---- | ---------- | -------------- |
| `.zss` | Style sheet: CSS-like rules over the controls and their properties | `App.Styles.Load(path, watch: true)`, `form.Styles.Add(StyleSheet.LoadAsset("app.zss"))`, `StyleSheet.Parse(text)` |
| `.zfml` | Markup: a tree of controls compiled into C# at build time | picked up by the package's build on its own — no project change |
| `.ico` | Window and application icon | `Icon.FromFile(path)` — `Icon` reads ICO files only, not PNG |
| `.png`, `.jpg`, `.webp`, `.gif`, `.bmp` | Images | `Image.LoadAsset("logo.png")`, `Image.LoadFromFile`, `Image.LoadFromUri` |
| `.ttf`, `.otf` | Fonts | `Font.Default.WithFile(path)` |

SVG files are not read; vector icons are given as SVG path data, `IconSource.FromPath(…)`.

**Assets** are looked up in `Assets.Root`, the `Assets` folder next to the executable.
They are not copied there by themselves; the project copies them:

```xml
<ItemGroup>
  <None Include="Assets\**\*" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

**Style sheets** in short:

```css
$radius: 6;

Button.primary {
    BackgroundColor: @Accent;            /* a theme color */
    CornerRadius: $radius;
    transition: BackgroundColor 150ms ease-out;

    &:hover { BackgroundColor: @AccentHover; }
}

DataGridView { ShowAlternateRows: true; }
```

Property names are the C# ones (or the same in kebab case), values are written as the
C# would construct them (`Padding: 14 6`). A mistake skips its declaration and is
reported with its file, line and column; the Visual Studio extension highlights `.zss`
and lists the problems in the Error List. `watch: true` reloads a sheet on every save.

The styles of `.zfml` markup (`<Type.Styles>`) are checked the same way when the file
is opened or saved: the host parses them as the sheet the application builds from
them, and a value that can't be read, an easing or a pseudo-class nobody has goes to
the Error List at its line of the markup. Their shape and the controls and properties
they name are the build's — ZF2012 and ZF2013 — and aren't reported twice.

**Icons.** `App.Icon` is the icon of every form without one of its own and of the
taskbar button; without it the ZeppelinForms logo is used. `Form.Icon` overrides it
for one window and can be changed while the window is open. The icon of the executable
itself — the one Explorer shows and a pinned taskbar button keeps — is set in the
project file:

```xml
<PropertyGroup>
  <ApplicationIcon>Assets\app.ico</ApplicationIcon>
</PropertyGroup>
```

### 📺 Previewer

Extensions for Visual Studio 2022 (17.10 and later) and 2026, VS Code and Rider (2025.2.1 and
later) — all three attached to every release, all three running the same previewer and
language server on the machine's .NET 10. See `tools/ZeppelinForms.VisualStudio`,
`tools/ZeppelinForms.VSCode` and `tools/ZeppelinForms.Rider`.

In Visual Studio `Ctrl`+`Alt`+`Shift`+`P` (View › Other Windows › ZeppelinForms Preview) shows the
preview of the active project: every form with a parameterless constructor, and every
method marked `[Preview]` (namespace `ZeppelinForms.Design`). What `Main` does before
showing a form — loading style sheets, choosing a theme — goes into a `[PreviewSetup]`
method. The extension also highlights `.zss` style sheets and reports their problems in
the Error List, and completes `.zfml` and `.zss` as you type — elements, attributes,
values, the paths of `{Bind …}` from `x:DataType`, the properties a sheet's block can set —
with the summaries on hover, from the ZeppelinForms language server it ships.

VS Code (ZeppelinForms: Open Preview) and Rider (View › Tool Windows › ZeppelinForms Preview)
show the same preview beside the editor, and complete, document and check `.zfml` and `.zss`
as you type from the same server.

### 📝 Markup

Code-first is the main way, and markup is an option for the parts that read better as a
tree — a whole window included. A `.zfml` file names its class with `Class`; at build time
the generator turns it into C# — a field for every `Name` and an `InitializeComponent()` of
plain `new`, assignments, `+=` and `Add`. No reflection, so trimming and native AOT keep it
all.

A form, `MainForm.zfml` — the root is the `Form`, with nothing before it but the XML
declaration:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Form Class="MyApp.MainForm" Title="Hello" Size="480,320" WindowStartupLocation="CenterScreen">
  <StackPanel Orientation="Vertical" Spacing="10" Padding="24">
    <Label Text="What is your name?"/>
    <TextBox Name="NameBox" Watermark="Your name"/>
    <PrimaryButton Text="Greet" Click="OnGreet"/>
  </StackPanel>
</Form>
```

and its behaviour, `MainForm.cs`:

```csharp
public partial class MainForm
{
    private async void OnGreet(object? sender, MouseClickEventArgs e) =>
        await MessageBox.ShowAsync(this, $"Hello, {NameBox.Text}!");
}
```

The generator writes the base class, the fields and a constructor that builds the markup;
`new MainForm()` is run as any form. Any element can be the root as well — a card, a page:
`<StackPanel Class="MyApp.SignUpCard" …>`.

- Values are written as in style sheets: `Padding="14 6"` is `new Thickness(14, 6)`,
  `Size="260,NaN"`, `Background="#0d6efd"`, enum members, static members by name
- Children go to the first property that takes them — one marked `[Content]`, then
  `Children`, `Items`, `Nodes`, `Content`, `Child`; `<Border.Child>` names one
- `{Bind Name.Property}` binds a styled property to a named element, `Mode=TwoWay`
  both ways; `{x:Null}` is null; `<x:String>` is a text item of a list
- `x:Class`, `x:Name` and the `xmlns` lines of XAML are understood too, and needed by none;
  `xmlns:my="using:MyApp.Controls"` brings the application's controls in as `<my:Gauge>`
- An unknown type, property, event or value is a ZF2xxx error at its line of the
  markup, and so is a handler of the wrong signature
- A class whose code declares no constructor gets one that calls
  `InitializeComponent`; Hot Reload builds the markup again after an edit

#### Design apart from code

A form in code can keep its controls apart from what they do, as WinForms does:
`MainForm.design.cs` holds the fields and an `InitializeComponent()` that makes, wires and
lays them out, `MainForm.cs` the handlers. The framework gives the design part what it
gives markup — a constructor when the class declares none, Hot Reload of
`InitializeComponent`, no CS8618 for the fields it assigns, ZF0007 for a constructor that
forgets to build it — and nests it under `MainForm.cs` in Solution Explorer and Rider.

```csharp
// MainForm.design.cs
partial class MainForm
{
    private TextBox _name;
    private PrimaryButton _greet;

    private void InitializeComponent()
    {
        Title = "Hello";

        _name = new TextBox { Watermark = "Your name" };
        _greet = new PrimaryButton { Text = "Greet" };
        _greet.Click += OnGreet;

        Content = new StackPanel { Spacing = 10, Padding = new Thickness(24), Children = { _name, _greet } };
    }
}

// MainForm.cs
public partial class MainForm : Form
{
    private async void OnGreet(object? sender, MouseClickEventArgs e) =>
        await MessageBox.ShowAsync(this, $"Hello, {_name.Text}!");
}
```

#### Templates

```
dotnet new install ZeppelinForms.Templates
dotnet new zf-app -n Notes                 # Notes, Notes.Desktop, Notes.Browser, Notes.Android
dotnet new zf-form -n OrderForm            # OrderForm.cs + OrderForm.design.cs
dotnet new zf-form-markup -n FeedbackForm  # FeedbackForm.cs + FeedbackForm.zfml
dotnet new zf-stylesheet -n app            # app.zss
```

### 🔥 Hot Reload

Visual Studio's Hot Reload and `dotnet watch` work with code-first forms. After every
applied edit the open forms restyle, measure and redraw everything, so an edited `Draw`,
`MeasureOverride` or theme rule shows at once, and pages made by factories — the entries
of a `SplitView`, the pages of a `PageControl` — are made again when their assembly
changed. A form built in its constructor builds itself again in `OnHotReload`:

```csharp
public class MainForm : Form
{
    public MainForm()
    {
        Title = "Orders";
        Content = CreateContent();
    }

    private UIElement CreateContent() => new StackPanel { /* ... */ };

    protected override void OnHotReload(HotReloadEventArgs e) =>
        Content = CreateContent();
}
```

`UIElement.OnHotReload` does the same for a control that builds its children itself, and
`HotReload.Applied` is raised once the forms have caught up. Style sheets loaded from
files with `watch: true` follow their saves on their own; markup and `.design.cs` parts are
built again with no code of one's own.

### 🧪 Snapshot Tests

Reference snapshots are stored in:

`tests/ZeppelinForms.UnitTests/Snapshots/Expected/{win,linux}`

Text rendering differs between platforms, so separate snapshot sets are maintained for Windows and Linux.

Local snapshot update:
- bash: `ZF_UPDATE_SNAPSHOTS=true dotnet test`
- PowerShell: `$env:ZF_UPDATE_SNAPSHOTS='true'; dotnet test`

`ZF_CREATE_SNAPSHOTS=true` only adds the missing ones, leaving the existing as they are.

The GLES backend is checked against Skia with no reference images: `GlesSkiaParityTests`
draw the same forms with both and compare the pictures, in an OpenGL ES context of Mesa's
without a window — on Linux, in CI on every push.

### 📈 Benchmarks

`bench/ZeppelinForms.Benchmarks` measures layout, rendering, text and the
scrolling of a virtualized list against a stored baseline:

```powershell
dotnet run --project bench/ZeppelinForms.Benchmarks -c Release
dotnet run --project bench/ZeppelinForms.Benchmarks -c Release -- --update-baseline
```

Run-to-run spread on a desktop machine reaches tens of percent, so a single run
proves nothing: take the median of three, and record a baseline only from a quiet
machine. See the [large-document measurements](https://github.com/YD359Team/ZeppelinForms-solution/issues/54) for results and remaining costs.

### ✈️ Platform Verification

The following environments have been used for manual testing and validation.

**Windows**
- Windows 11 Pro 26H2

**Linux (X11)**
- Debian under WSL2
- Ubuntu 26.04.1 LTS (x86-64, VirtualBox)

**WebAssembly (WASM)**
- Yandex Browser (desktop)
- Yandex Browser (mobile)
- Brave (mobile)

**Android**
- Android Emulator (Pixel device profile, Visual Studio)

**Continuous Integration**

- [Main CI](.github/workflows/ci.yml) builds the desktop projects on Windows and
  the main solution on Linux, including Android and WebAssembly. Linux tests use Xvfb.
- [Apple hosts](.github/workflows/apple.yml) checks the separate Apple project
  and runs the [sample](examples/Apple) on macOS and an iPhone simulator.
  The [first successful run](https://github.com/YD359Team/ZeppelinForms-solution/actions/runs/51554679850)
  used macOS 15.8.3 on Intel and Xcode 26.0.1. Both hosts painted a nonempty
  form and raised one `Closed` event for two calls to `Exit()`. The sample now
  also checks a simulated press across focus loss and a repaint after
  restoring the view. It checks text insertion and deletion through synthetic
  AppKit key events and UIKit input callbacks. Native gestures and physical devices still need
  manual testing.


---

ZeppelinForms. Fully free. For everyone.
