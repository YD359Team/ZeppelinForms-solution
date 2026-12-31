using System.Runtime.InteropServices.JavaScript;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Browser;

/// <summary>
/// The only place where the project meets JavaScript. Everything else works
/// with ordinary types, so that browser specifics don't spread around.
/// </summary>
/// <remarks>
/// Every call from JS is one step of the UI loop and goes through App.RunGuarded:
/// what escapes it is offered to App.UnhandledException. Unhandled, it reaches JS as
/// before — an error in the browser console. Frames and the invoke queue are guarded
/// one window and one action at a time inside BrowserPlatform instead.
/// </remarks>
internal static partial class Interop
{
    internal const string ModuleName = "zf";

    // ==== C# -> JS ====

    [JSImport("prefersReducedMotion", ModuleName)]
    internal static partial bool PrefersReducedMotion();

    [JSImport("prefersDarkColorScheme", ModuleName)]
    internal static partial bool PrefersDarkColorScheme();

    /// <summary>The CSS system color AccentColor as computed, "rgb(r, g, b)";
    /// an empty string where the browser doesn't support it.</summary>
    [JSImport("systemAccentColor", ModuleName)]
    internal static partial string SystemAccentColor();

    /// <summary>Apply a snapshot of the accessibility tree to the ARIA mirror,
    /// see AriaSnapshot.</summary>
    [JSImport("updateAccessibilityTree", ModuleName)]
    internal static partial void UpdateAccessibilityTree(string json);

    /// <summary>Have a screen reader say the text: into the polite live region,
    /// or the assertive one.</summary>
    [JSImport("announce", ModuleName)]
    internal static partial void Announce(string text, bool assertive);

    [JSImport("forcedColorsActive", ModuleName)]
    internal static partial bool ForcedColorsActive();

    /// <summary>The forced-colors system colors, "|"-separated, in the order of
    /// HighContrastPalette.</summary>
    [JSImport("systemColors", ModuleName)]
    internal static partial string SystemColors();

    /// <summary>The browser's text size as a multiplier of the standard 16px: its
    /// "Font size" setting, read from the CSS "medium" size.</summary>
    [JSImport("textScale", ModuleName)]
    internal static partial double TextScale();

    /// <summary>The page address. HttpClient in a browser doesn't know its origin
    /// by itself, and it doesn't accept relative addresses without a BaseAddress.</summary>
    [JSImport("baseUri", ModuleName)]
    internal static partial string BaseUri();

    /// <summary>Bind to the canvas and hang the event handlers.</summary>
    [JSImport("init", ModuleName)]
    internal static partial void Init(string canvasId, bool webGl);

    /// <summary>Copy a finished frame onto the canvas. The Span arrives in JS
    /// as a view right onto the WASM memory, with no copy on this side.</summary>
    [JSImport("present", ModuleName)]
    internal static partial void Present(
        [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels,
        int width,
        int height);

    [JSImport("presentBand", ModuleName)]
    internal static partial void PresentBand(
        [JSMarshalAs<JSType.MemoryView>] Span<byte> rows,
        int x, int y, int width, int height);

    [JSImport("presentTile", ModuleName)]
    internal static partial void PresentTile(
        [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels,
        int x, int y, int width, int height);

    // ==== the page's history ====

    /// <summary>A new entry of the page's history, with the location after the #.</summary>
    [JSImport("historyPush", ModuleName)]
    internal static partial void HistoryPush(string location);

    /// <summary>The current entry's location after the #; no new entry.</summary>
    [JSImport("historyReplace", ModuleName)]
    internal static partial void HistoryReplace(string location);

    /// <summary>Back by as many entries; the popstate it causes is not reported.</summary>
    [JSImport("historyBack", ModuleName)]
    internal static partial void HistoryBack(int count);

    /// <summary>What followed the # in the address the page was opened at, without it.</summary>
    [JSImport("initialRoute", ModuleName)]
    internal static partial string InitialRoute();

    /// <summary>Request one frame through requestAnimationFrame.</summary>
    [JSImport("requestFrame", ModuleName)]
    internal static partial void RequestFrame();

    /// <summary>Queue a microtask to drain the Invoke queue.
    /// Not through a frame: Invoke must work even when no frames are requested.</summary>
    [JSImport("scheduleDrain", ModuleName)]
    internal static partial void ScheduleDrain();

    [JSImport("setCursor", ModuleName)]
    internal static partial void SetCursor(string cssCursor);

    [JSImport("setTitle", ModuleName)]
    internal static partial void SetTitle(string title);

    [JSImport("setFavicon", ModuleName)]
    internal static partial void SetFavicon(string dataUrl);

    /// <summary>Blink the tab's title while the page is in the background, until it is
    /// shown or focused.</summary>
    [JSImport("requestAttention", ModuleName)]
    internal static partial void RequestAttention();

    /// <summary>The browser has the Badging API: an installed web application's badge.</summary>
    [JSImport("supportsAppBadge", ModuleName)]
    internal static partial bool SupportsAppBadge();

    /// <summary>The installed application's badge; 0 clears it.</summary>
    [JSImport("setAppBadge", ModuleName)]
    internal static partial void SetAppBadge(int count);

    /// <summary>The browser has the Notification API, and the user hasn't refused it.</summary>
    [JSImport("supportsNotifications", ModuleName)]
    internal static partial bool SupportsNotifications();

    /// <summary>Show a web notification, asking the permission first where it wasn't
    /// given yet. Its click and its closing come back by the id.</summary>
    [JSImport("showNotification", ModuleName)]
    internal static partial void ShowNotification(int id, string title, string body, string icon);

    /// <summary>A notification was clicked: the page is brought forward by the script.</summary>
    [JSExport]
    internal static void OnNotificationClicked(int id) =>
        App.RunGuarded(() => Platform?.HandleNotificationClicked(id));

    /// <summary>A notification went — or never came: the permission was refused.</summary>
    [JSExport]
    internal static void OnNotificationClosed(int id) =>
        App.RunGuarded(() => Platform?.HandleNotificationClosed(id));

    /// <summary>The page's color scheme and theme color; an empty background gives the
    /// theme color back to the page's own.</summary>
    [JSImport("setTitleBarAppearance", ModuleName)]
    internal static partial void SetTitleBarAppearance(bool dark, string background);

    /// <summary>The viewport size in physical pixels and devicePixelRatio.</summary>
    [JSImport("viewportWidth", ModuleName)]
    internal static partial int ViewportWidth();

    [JSImport("viewportHeight", ModuleName)]
    internal static partial int ViewportHeight();

    [JSImport("devicePixelRatio", ModuleName)]
    internal static partial double DevicePixelRatio();

    /// <summary>Open the system file picker. Returns the names separated by line
    /// breaks, and puts the files themselves into /uploads of the virtual FS.
    /// An empty string — cancelled.</summary>
    [JSImport("pickFiles", ModuleName)]
    internal static partial Task<string> PickFilesAsync(string accept, bool multiple);

    /// <summary>Hand a file to the user as a download.</summary>
    [JSImport("downloadFile", ModuleName)]
    internal static partial void DownloadFile(string fileName, string base64);

    /// <summary>The browser's save dialog where it has one: "id\nname", an empty string
    /// when cancelled. Id 0 — no dialog, the file is to go out as a download.</summary>
    [JSImport("pickSaveFile", ModuleName)]
    internal static partial Task<string> PickSaveFileAsync(string suggestedName, string filters);

    /// <summary>Write a file picked by <see cref="PickSaveFileAsync"/>: through its handle,
    /// or as a download for id 0.</summary>
    [JSImport("writePickedFile", ModuleName)]
    internal static partial Task WritePickedFileAsync(int id, string fileName, string base64);

    [JSImport("readClipboard", ModuleName)]
    internal static partial Task<string> ReadClipboardAsync();

    [JSImport("writeClipboard", ModuleName)]
    internal static partial void WriteClipboard(string text);

    /// <summary>The focused field's caret, in the canvas's logical units: the hidden text
    /// area that takes input methods and the on-screen keyboard goes there.</summary>
    [JSImport("setTextInputArea", ModuleName)]
    internal static partial void SetTextInputArea(double x, double y, double width, double height);

    [JSImport("clearTextInputArea", ModuleName)]
    internal static partial void ClearTextInputArea();

    // ==== native elements among the form's, see BrowserNativeSlot ====

    [JSImport("createSlot", ModuleName)]
    internal static partial int CreateSlot();

    /// <summary>The slot's element from a tag and its attributes as JSON; null — no slot.</summary>
    [JSImport("createSlotElement", ModuleName)]
    internal static partial JSObject? CreateSlotElement(int slot, string tag, string attributesJson);

    [JSImport("placeSlot", ModuleName)]
    internal static partial void PlaceSlot(
        int slot, double x, double y, double width, double height,
        double visibleX, double visibleY, double visibleWidth, double visibleHeight);

    [JSImport("hideSlot", ModuleName)]
    internal static partial void HideSlot(int slot);

    [JSImport("focusSlot", ModuleName)]
    internal static partial void FocusSlot(int slot);

    [JSImport("destroySlotElement", ModuleName)]
    internal static partial void DestroySlotElement(int slot);

    [JSImport("destroySlot", ModuleName)]
    internal static partial void DestroySlot(int slot);

    /// <summary>A slot's element took the keyboard by itself.</summary>
    [JSExport]
    internal static void OnSlotFocused(int slot) =>
        App.RunGuarded(() => BrowserNativeSlot.OnFocused(slot));

    /// <summary>The contents of the picked files: JSON of the form [{name, data}],
    /// data in base64. Written into /uploads, where an ordinary File reads them.</summary>
    [JSExport]
    internal static void OnFilesPicked(string json) =>
        App.RunGuarded(() => BrowserFilePicker.Save(json));

    // ==== JS -> C# ====
    // There is one canvas and one platform, so no window identifier comes from JS:
    // the platform itself decides whom to give the input to.

    internal static BrowserPlatform? Platform;

    // guarded inside: one window's tick and one queued action at a time
    [JSExport]
    internal static void OnFrame(double timestampMs) => Platform?.HandleFrame(timestampMs);

    [JSExport]
    internal static void OnDrain() => Platform?.DrainInvokes();

    /// <summary>A screen reader acted on a node of the ARIA mirror: "click" — the
    /// default action, "focus" — moved its own focus there.</summary>
    [JSExport]
    internal static void OnAccessibilityAction(string id, string action) =>
        App.RunGuarded(() => Platform?.AriaMirror?.Act(id, action));

    [JSExport]
    internal static void OnWebGlLost() => App.RunGuarded(() => Platform?.ContextLost());

    [JSExport]
    internal static void OnResize(int physicalWidth, int physicalHeight, double scale) =>
        App.RunGuarded(() => Platform?.HandleResize(physicalWidth, physicalHeight, (float)scale));

    /// <summary>kind: 0 — mouse, 1 — touch, 2 — pen. timestampMs — browser time
    /// since the page started loading, not TickCount64: BrowserWindow converts it,
    /// here it goes as is.</summary>
    [JSExport]
    internal static void OnPointerMove(
        double x, double y, int pointerId, int kind, double pressure, double timestampMs, int modifiers) =>
        App.RunGuarded(() =>
            Platform?.InputTarget()?.HandlePointerMove(x, y, pointerId, kind, pressure, timestampMs, modifiers));

    [JSExport]
    internal static void OnPointerDown(
        double x, double y, int pointerId, int kind, int button, double pressure, double timestampMs, int modifiers) =>
        App.RunGuarded(() =>
            Platform?.InputTarget()?.HandlePointerDown(x, y, pointerId, kind, button, pressure, timestampMs, modifiers));

    [JSExport]
    internal static void OnPointerUp(
        double x, double y, int pointerId, int kind, int button, double pressure, double timestampMs, int modifiers) =>
        App.RunGuarded(() =>
            Platform?.InputTarget()?.HandlePointerUp(x, y, pointerId, kind, button, pressure, timestampMs, modifiers));

    [JSExport]
    internal static void OnPointerCancel(int pointerId) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandlePointerCancel(pointerId));

    [JSExport]
    internal static void OnPointerLeave() =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandlePointerLeave());

    /// <summary>The deltas are already in pixels: zf.js brings lines and pages
    /// to pixels by deltaMode before calling.</summary>
    [JSExport]
    internal static void OnWheel(double x, double y, double deltaY, double deltaX) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleWheel(x, y, deltaY, deltaX));

    [JSExport]
    internal static void OnContextMenu(double x, double y) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleContextMenu(x, y));

    /// <summary>code — the physical key, key — the character according to the layout.
    /// The former is needed for navigation, the latter for text input.</summary>
    [JSExport]
    internal static void OnKeyDown(string code, string key, int modifiers, bool isRepeat) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleKeyDown(code, key, modifiers, isRepeat));

    [JSExport]
    internal static void OnKeyUp(string code, int modifiers) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleKeyUp(code, modifiers));

    [JSExport]
    internal static void OnPaste(string text) => App.RunGuarded(() =>
    {
        if (Platform?.InputTarget() is not { } target || text.Length == 0) return;
        BrowserClipboard.ReceivePaste(text);
        // Use the focused editor's paste path for newlines, limits and undo.
        target.HandleKeyDown("KeyV", "v", 2, false);
        if (Platform?.InputTarget() == target) target.HandleKeyUp("KeyV", 2);
    });

    // One hidden textarea serves every field, including dialogs. Its DOM
    // focus need not change when the user clicks a different editor.
    private static WeakReference<BrowserWindow>? s_composingWindow;
    private static int s_composingVersion;

    [JSExport]
    internal static void OnCompositionStart()
    {
        BrowserWindow? window = Platform?.InputTarget();
        s_composingWindow = window is null ? null : new WeakReference<BrowserWindow>(window);
        s_composingVersion = window?.Form.TextInputVersion ?? 0;
    }

    private static BrowserWindow? CompositionTarget()
    {
        // Older applications copied zf.js before it forwarded compositionstart.
        // Capture their first update so an existing site can still type.
        if (s_composingWindow is null) OnCompositionStart();
        if (s_composingWindow is null || !s_composingWindow.TryGetTarget(out var window)) return null;
        return window == Platform?.InputTarget() && window.Form.TextInputVersion == s_composingVersion
            ? window : null;
    }

    /// <summary>The input method's composition so far, from the hidden text area.</summary>
    [JSExport]
    internal static void OnCompositionUpdate(string text, int cursor) =>
        App.RunGuarded(() => CompositionTarget()?.HandleCompositionUpdate(text, cursor));

    [JSExport]
    internal static void OnCompositionCommit(string text) =>
        App.RunGuarded(() =>
        {
            BrowserWindow? target = CompositionTarget();
            s_composingWindow = null;
            target?.HandleCompositionCommit(text);
        });

    /// <summary>Text typed on a phone's keyboard: it comes without a key to read.</summary>
    [JSExport]
    internal static void OnTextInput(string text) =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleTextInput(text));

    [JSExport]
    internal static void OnFocusLost() =>
        App.RunGuarded(() => Platform?.InputTarget()?.HandleFocusLost());

    [JSExport]
    internal static void OnVisibilityChange(bool visible) =>
        App.RunGuarded(() =>
        {
            // back on the tab: the accent may have been changed in the system meanwhile,
            // and the browser has no event for it
            if (visible) Platform?.RefreshAppearance();

            Platform?.HandleVisibilityChange(visible);
        });

    [JSExport]
    internal static void OnColorSchemeChange() =>
        App.RunGuarded(() => Platform?.RefreshAppearance());

    [JSExport]
    internal static void OnReducedMotionChange(bool reduced) =>
        App.RunGuarded(() => Platform?.HandleReducedMotionChange(reduced));

    [JSExport]
    internal static void OnPageHide() =>
        App.RunGuarded(() => Platform?.HandlePageHide());

    /// <summary>The browser's back button: the page's history went one entry back.</summary>
    [JSExport]
    internal static void OnHistoryBack() =>
        App.RunGuarded(() => Platform?.HandleHistoryBack());

    /// <summary>The page's safe area, env(safe-area-inset-*), in CSS pixels.</summary>
    [JSExport]
    internal static void OnSafeArea(double left, double top, double right, double bottom) =>
        App.RunGuarded(() => Platform?.HandleSafeArea(left, top, right, bottom));

    /// <summary>The CSS name of the cursor for each kind. Default and Arrow are the
    /// same thing in a browser: we have no arrow of our own, the system draws it.</summary>
    internal static string ToCssCursor(CursorKind cursor) => cursor switch
    {
        CursorKind.Hand => "pointer",
        CursorKind.IBeam => "text",
        CursorKind.Wait => "wait",
        CursorKind.SizeWestEast => "ew-resize",
        CursorKind.SizeNorthSouth => "ns-resize",
        CursorKind.SizeNorthWestSouthEast => "nwse-resize",
        CursorKind.SizeNorthEastSouthWest => "nesw-resize",
        CursorKind.SizeAll => "move",
        CursorKind.Cross => "crosshair",
        CursorKind.No => "not-allowed",
        _ => "default",
    };
}