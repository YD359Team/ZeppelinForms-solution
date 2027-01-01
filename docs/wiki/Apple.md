# macOS and iOS

On macOS, create the desktop platform in the AppKit application delegate
after launch. AppKit runs the event loop. ZF creates a native window for each
form and follows key window changes, minimization, restoration and closing.

```csharp
var platform = ApplePlatform.CreateDesktop();
new App(platform) { MainForm = new Form { Title = "Library" } }.Run();
```

Use `platform.GetNativeWindow(form)` for AppKit integration while a desktop
form is open. It returns null after closing and for embedded views.

Use `tool.Show(owner)` for a modeless child or `await dialog.ShowDialogAsync<T>(owner)`
for a result. The desktop host attaches the child above its native parent.
A modal owner ignores input and native close requests until its last dialog ends.
If you open a dialog from another dialog, activating the blocked owner redirects
keyboard focus to the innermost visible dialog. Use a separate form for each
pending result.
Use `Accept(value)` or `Cancel()`. The native close button invokes `Form.Closing`
and a handler can cancel it. A direct AppKit `NSWindow.Close()` bypasses that
request. Use `Form.Close()` for a cancellable programmatic close.

`Hide()` and `Show()` keep the same desktop window. The host updates the title,
opacity and content size of an open window. Use `WindowStartupLocation.Manual` and `Position` to place the
top left of the window in screen pixels from the primary display's upper left.
The desktop uses the primary display scale for all positions. Sizes stay in
logical points. Use `CenterOwner` for dialogs or call `CenterToScreen()` on an
open window. There is no synchronous nested dialog loop.

On macOS both the embedded view and the desktop host use system cursors and
accept incoming file URLs and plain text. Set `AllowDrop` on the form and
the receiving control, choose an effect in `DragOver`, and read `e.Data.Files`
or `e.Data.Text` in `Drop`. The source must allow the requested operation.
Try dropping a Finder file or selected text on the sample's main field.
Dragging out of the application and promised files are not supported.

The default constructor continues to embed one form in an AppKit or UIKit view.
In embedded mode the application owns both the native window and event loop.

The macOS deployment target is 15.0. The [native CI run](https://github.com/YD359Team/ZeppelinForms-solution/actions/runs/51554679850)
used Xcode 26.0.1 on an Intel Mac for the desktop and iPhone simulator checks.
On a Mac with Xcode and the .NET 10 SDK, build both targets from the repository root.

```sh
dotnet workload install macos ios
dotnet build src/ZeppelinForms.Apple/ZeppelinForms.Apple.csproj -c Release
```

The sample lives in `examples/Apple`. Run it interactively with
`dotnet build examples/Apple/AppleDemo.csproj -t:Run -f net10.0-macos`,
or choose `net10.0-ios` for the iPhone simulator.

In the macOS sample, type in the main field and click **Open dialog**.
Change the text and choose **Apply** to update the owner. Open it again and
close the dialog from the title bar to discard changes. In both cases the
main text field should accept the next keystroke.

When packaging a macOS app with HarfBuzzSharp 15, the SDK's default install
name may exceed the space in the arm64 Mach-O header, even on Intel hosts.
If `install_name_tool` reports that the updated load commands do not fit,
copy the `UseShortHarfBuzzInstallName` target from
[`AppleDemo.csproj`](../../examples/Apple/AppleDemo.csproj) into the app project.
It uses the existing MonoBundle search path for HarfBuzzSharp only.

On Intel and Apple Silicon the following checks launch the sample, wait for a native
paint with a nonempty form and simulate a press interrupted by focus loss.
They check that the next tap works, wait for a repaint after restoring the
view and check Cyrillic input, emoji deletion and input while inactive.
The macOS check constructs key events, hides and restores an owned window,
cancels a native close, then checks acceptance, cancellation, overlapping dialogs and
focus restoration through nested windows. The iOS check calls the view's
`UIKeyInput` methods directly. Both verify that closing twice raises one
`Closed` event and removes the form from `Form.OpenForms`.

```sh
bash examples/Apple/smoke.sh macos
bash examples/Apple/smoke.sh ios
```

Reference the project from a .NET macOS or iOS application. Create the host
on the main thread after native startup. Keep the platform and app with the
view controller. The following example assumes a dedicated controller with
no other content.

```csharp
using ZeppelinForms;
using ZeppelinForms.Apple;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;

private ApplePlatform? _platform;
private App? _app;

public override void ViewDidLoad()
{
    base.ViewDidLoad();
    _platform = new ApplePlatform();
    _app = new App(_platform)
    {
        MainForm = new Form { Content = new Button { Text = "Hello" } }
    };
    _platform.View.Frame = View.Bounds;
    View.AddSubview(_platform.View);
    _app.Run();
}
```

Pin the view to the host's content area with native constraints or update
its frame after resizing. On iOS, use the safe area for edge controls.

Forward lifecycle changes on the main thread as in [AppleDemo](../../examples/Apple/Program.cs).
The host assumes an active, visible view until told otherwise. Set the initial
state before `Run()` if the window or scene starts inactive or hidden.

| Host call | AppKit | UIKit |
| --- | --- | --- |
| `SetActive(false)` | DidResignKey | WillResignActive |
| `SetActive(true)` | DidBecomeKey | DidBecomeActive |
| `SetVisible(false)` | DidMiniaturize | DidEnterBackground |
| `SetVisible(true)` | DidDeminiaturize | WillEnterForeground |

Losing activation cancels pending presses. Visible windows keep animating.
Hiding the view also pauses animations until it returns. Restoring visibility
alone does not override an explicit `SetActive(false)`.

Call `_platform?.Exit()` when permanently removing the host, before
disposing its native view.

## Pointer input

On macOS, set `window.AcceptsMouseMovedEvents = true` as in the sample.
The view tracks hover in its visible bounds and forwards left, right and
middle buttons with keyboard modifiers. Scroll wheels and trackpads report
both axes. Fractional trackpad deltas accumulate between events.

On iOS, the view enables multiple touches and forwards each finger under
a stable pointer ID with its contact diameter. Only the first finger is
primary. Lifting it does not turn a second finger into a mouse press.
Deactivation clears pending contacts on both hosts.

## Keyboard input

On macOS, make the view the first responder after showing the window with
`window.MakeFirstResponder(platform.View)`. Clicking the view also gives
it keyboard focus. AppKit supplies printable characters in the current
layout. Arrow keys, Home, End, Page Up, Page Down, Tab, Return, F1–F12 and deletion
go through the form's keyboard handlers. Command maps to Control for
editing shortcuts such as Select All, Copy, Paste and Undo.

On iOS, focusing an editable field requests the on-screen keyboard.
`SoftKeyboardKind` selects the keyboard layout. Moving focus to a button
dismisses the keyboard. Set `Form.FocusOnShow = false` to wait for a tap.
The view accepts committed text and Backspace through `UIKeyInput`.
There is no marked-text composition or native selection interface yet.

## Smoke checks

- Type in the sample field. On macOS, select all with Command+A and
  replace the text. On iOS, tap the button and check that the keyboard hides.

- Resize the view and check that a button responds at its drawn location.
- Drag from the button and release outside. On iOS, cancel a touch and check
  that the next press works.
- Switch away while pressing the button. Return and check that only a new
  press can click it. Minimize or background the app during an animation,
  then check that it resumes without jumping ahead.
- Close the form during animation and verify that ticks stop.

The host covers drawing, pointer input, timers and plain text
clipboard integration. Multiple iOS windows, full IME support, native menus,
drag and drop, accessibility and store packaging are still pending.
