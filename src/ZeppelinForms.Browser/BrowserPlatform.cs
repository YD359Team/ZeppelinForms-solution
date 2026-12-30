using System.Collections.Concurrent;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;

namespace ZeppelinForms.Browser;

/// <summary>
/// The browser platform. There is one canvas for the whole application, so windows
/// here are layers on a shared surface rather than separate system windows: the
/// surface, the Invoke queue and input distribution live in the platform, the
/// windows only know their place on it.
///
/// It doesn't implement INestedLoopSupport: blocking the thread and keeping on
/// receiving events is impossible in a browser, so Form.ShowDialog honestly
/// throws — only ShowDialogAsync works.
/// </summary>
public sealed partial class BrowserPlatform : IPlatform, IAppLifecycle, ISystemMotionSettings
{
    /// <summary>The dimming under a modal dialog. A browser has no windows of its
    /// own, and without it it's unclear that the form below stopped taking input.</summary>
    private static readonly Color s_scrim = new(96, 0, 0, 0);

    public event EventHandler? Paused;
    public event EventHandler? Resumed;
    public event EventHandler? Saving;

    private bool _reducedMotion;

    public bool PrefersReducedMotion => _reducedMotion;

    /// <summary>The tab's title blinks for attention; the badge is there in a browser with
    /// the Badging API — it shows on an installed web application. A page has no windows to
    /// place or hide, no tray and no progress on a taskbar.</summary>
    public PlatformCapabilities Capabilities =>
        PlatformCapabilities.WindowAttention
        | (_supportsAppBadge ??= Interop.SupportsAppBadge() ? PlatformCapabilities.TaskbarBadge : PlatformCapabilities.None)
        | (Interop.SupportsNotifications() ? PlatformCapabilities.Notifications : PlatformCapabilities.None);

    private PlatformCapabilities? _supportsAppBadge;

    /// <summary>The setting changed on the fly — the media query reports it.</summary>
    event EventHandler? ISystemMotionSettings.Changed
    {
        add => _motionChanged += value;
        remove => _motionChanged -= value;
    }

    private EventHandler? _motionChanged;

    internal void HandleReducedMotionChange(bool reduced)
    {
        if (reduced == _reducedMotion) return;

        _reducedMotion = reduced;
        _motionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static BrowserPlatform? Current { get; private set; }

    private readonly string _canvasId;
    private readonly BrowserSurface _surface;
    private readonly List<BrowserWindow> _windows = [];
    private BrowserWindow[]? _frameWindows;
    private readonly Action _paint;

    /// <summary>The ARIA mirror; null when turned off by <see cref="AccessibilityMirror"/>.</summary>
    internal BrowserAccessibility? AriaMirror { get; private set; }

    /// <summary>Mirror the accessibility tree into hidden DOM for screen readers.
    /// On by default; set before the first window to turn it off — an application
    /// with its own DOM for that, or a canvas that is decoration in a larger page.</summary>
    public static bool AccessibilityMirror { get; set; } = true;

    private readonly ConcurrentQueue<Action> _invokeQueue = new();

    private int _physicalWidth;
    private int _physicalHeight;
    private bool _initialized;
    private readonly BrowserDamage _damage = new();
    private bool _paintPending;

    private BrowserPlatform(string canvasId, IGraphicsBackend graphics, Func<int, int, GlTarget>? target)
    {
        _canvasId = canvasId;
        _paint = Paint;
        Graphics = graphics;
        _surface = new BrowserSurface(graphics, target);
    }

    /// <summary>What the canvas is drawn with.</summary>
    public IGraphicsBackend Graphics { get; }

    public static BrowserPlatform Create(string canvasId = "zf-canvas") =>
        Create(Skia.SkiaGraphicsBackend.Instance, canvasId);

    /// <summary>The platform drawing with <paramref name="graphics"/>: its services are
    /// registered here, and the canvas is drawn through its surface.</summary>
    public static BrowserPlatform Create(IGraphicsBackend graphics, string canvasId = "zf-canvas") =>
        CreateCore(graphics, canvasId, null);

    /// <summary>Use an existing WebGL2 context. The caller supplies the GLES
    /// entry points and a callback that makes this canvas current.</summary>
    public static BrowserPlatform CreateWebGl(IGraphicsBackend graphics, Func<string, nint> getProcAddress,
        Action makeCurrent, string canvasId = "zf-canvas")
    {
        ArgumentNullException.ThrowIfNull(getProcAddress);
        ArgumentNullException.ThrowIfNull(makeCurrent);
        return CreateCore(graphics, canvasId, (w, h) => new GlTarget
        {
            Width = w, Height = h, Framebuffer = 0, IsGles = true,
            StencilBits = 8, SampleCount = 0, GetProcAddress = getProcAddress, MakeCurrent = makeCurrent,
        });
    }

    private static BrowserPlatform CreateCore(IGraphicsBackend graphics, string canvasId, Func<int, int, GlTarget>? target)
    {
        ArgumentNullException.ThrowIfNull(graphics);

        graphics.Register();
        BrowserClipboard.Register();
      
        Displays.Current = new BrowserDisplayProvider();

        var platform = new BrowserPlatform(canvasId, graphics, target);
        Current = platform;

        platform._reducedMotion = Interop.PrefersReducedMotion();
        ZeppelinForms.Animation.Motion.UseSystemSettings(platform);

        platform.InitAppearance();

        return platform;
    }

    /// <summary>
    /// Fetch files from the server and put them into the virtual FS at the same paths.
    /// Needed by everything that reads from disk synchronously — Image.LoadAsset,
    /// Font.WithFile — because in a browser nothing can be downloaded on the go:
    /// fetch is asynchronous, and those calls can't wait.
    ///
    /// The paths are absolute and match the addresses on the server: "/Assets/x.png"
    /// is downloaded from wwwroot/Assets/x.png and lands at the same place in the FS.
    /// </summary>
    public static async Task PreloadAsync(params string[] paths)
    {
        using HttpClient http = new() { BaseAddress = new Uri(Interop.BaseUri()) };

        foreach (string path in paths)
        {
            // a leading slash would take the request to the site root, past the base address
            using HttpResponseMessage response = await http.GetAsync(path.TrimStart('/'));

            response.EnsureSuccessStatusCode();

            // a single-page application server answers an unknown address not with 404
            // but with its index.html and status 200. Without this check the HTML goes
            // into the file system under the name of a picture or a font, and the error
            // surfaces much later — in the decoder
            if (response.Content.Headers.ContentType?.MediaType is "text/html")
            {
                throw new InvalidDataException(
                    $"The server returned HTML instead of a file at {path}. " +
                    "Most likely the resource isn't published, and the request was " +
                    "taken over by the application page fallback.");
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync();

            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            File.WriteAllBytes(path, bytes);
        }
    }

    internal float Scale { get; private set; } = 1f;

    /// <summary>The canvas size in logical units.</summary>
    internal Size CanvasSize => new(_physicalWidth / Scale, _physicalHeight / Scale);

    /// <summary>The bottom form takes the whole canvas; everything above it is dialogs.</summary>
    private BrowserWindow? Root => _windows.Count > 0 ? _windows[0] : null;

    /// <summary>Whether the window is the bottom one: the page is its, not a dialog's.</summary>
    internal bool IsRoot(BrowserWindow window) => ReferenceEquals(Root, window);

    public IPlatformWindow CreateWindow(Form form)
    {
        var window = new BrowserWindow(this, form);

        _windows.Add(window);
        _frameWindows = null;
        form.PlatformWindow = window;
        form.Platform = this;

        if (!_initialized)
        {
            _initialized = true;
            Interop.Platform = this;

            if (AccessibilityMirror)
                AriaMirror = new BrowserAccessibility(this);

            // init calls resize itself, and that calls HandleResize: the canvas size
            // is unknown until then, there is nothing to lay out
            Interop.Init(_canvasId, _surface.UsesWebGl);
            Interop.SetTitle(form.Title ?? string.Empty);
            if (form.Icon is { } icon)
            {
                // browsers accept ICO, and a data address spares a separate file
                // in wwwroot — the icon keeps a single source
                string base64 = Convert.ToBase64String(icon.GetRawData());
                Interop.SetFavicon($"data:image/x-icon;base64,{base64}");
            }
        }
        else
        {
            LayoutOverlay(window);

            // deferred, like every other repaint here: a dialog's window is created
            // in the middle of BeginDialog, before it is shown and before its owner
            // is dimmed — painting right away drew that half-made state
            Invalidate();
        }

        return window;
    }

    internal void BringToFront(BrowserWindow window)
    {
        // the bottom form is not raised: it is stretched over the canvas,
        // and the dialogs under it would become invisible
        if (_windows.Count < 2 || _windows[0] == window) return;
        if (_windows[^1] == window) return;

        _windows.Remove(window);
        _windows.Add(window);
        _frameWindows = null;

        Invalidate();
    }

    internal void Remove(BrowserWindow window)
    {
        if (!_windows.Remove(window)) return;
        _frameWindows = null;

        Invalidate();
    }

    /// <summary>The browser owns the loop, so this returns control immediately.
    /// Everything else happens in event handlers and rAF.</summary>
    public void Start() { }

    public void Exit()
    {
        // from the end: closing removes the window from the list
        for (int i = _windows.Count - 1; i >= 0; i--)
            _windows[i].Close();
    }

    // ==== the surface ====

    internal void ContextLost() => _surface.LoseContext();

    internal void HandleResize(int physicalWidth, int physicalHeight, float scale)
    {
        Scale = scale <= 0 ? 1f : scale;
        _physicalWidth = physicalWidth;
        _physicalHeight = physicalHeight;

        _surface.Resize(physicalWidth, physicalHeight);

        if (Root is { } root)
        {
            root.Form.ClientSize = CanvasSize;
            root.Form.PerformLayout();
        }

        // dialogs are tied to the canvas center, and it has just moved
        for (int i = 1; i < _windows.Count; i++)
            LayoutOverlay(_windows[i]);

        // synchronous on purpose, unlike everything else: resizing a canvas clears
        // it, and waiting for the next frame would flash an empty canvas
        _damage.Add(null);
        _paintPending = false;
        Paint();
    }

    /// <summary>A dialog keeps its own size and stands in the center.
    /// If it doesn't fit, it shrinks to the canvas: it has nowhere else to go,
    /// nothing beyond the canvas edges is visible.</summary>
    private void LayoutOverlay(BrowserWindow window)
    {
        Size canvas = CanvasSize;
        Size requested = window.Form.Size;

        // a form whose Size was never set has the desktop default, 800×600 —
        // here it gets the share of the surface an unsized dialog always had
        bool sized = window.Form.IsSizeSet;

        float width = !sized || requested.IsWidthAuto || requested.Width <= 0
            ? canvas.Width * 0.6f
            : Math.Min(requested.Width, canvas.Width);

        float height = !sized || requested.IsHeightAuto || requested.Height <= 0
            ? canvas.Height * 0.4f
            : Math.Min(requested.Height, canvas.Height);

        window.Form.ClientSize = new Size(width, height);
        window.Origin = new Point((canvas.Width - width) / 2f, (canvas.Height - height) / 2f);

        window.Form.PerformLayout();
    }

    internal void Invalidate() => Invalidate(null);

    internal void Invalidate(Rectangle? bounds)
    {
        // Several controls can change before the scheduled callback runs.
        _damage.Add(bounds);
        if (_paintPending) return;

        _paintPending = true;
        Interop.RequestFrame();
    }

    private void Paint()
    {
        PixelRegion? region = _damage.Take(_physicalWidth, _physicalHeight, Scale, _windows.Count);
        // The default WebGL framebuffer is discarded after presentation.
        if (_surface.UsesWebGl) region = null;
        try
        {
            PaintLayers(region);
        }
        catch
        {
            // A failed frame may leave the backing store only partly updated.
            _damage.Add(null);
            throw;
        }
    }

    private void PaintLayers(PixelRegion? region)
    {
        if (_surface.BeginFrame() is not { } g)
        {
            _damage.Add(null);
            return;
        }

        for (int i = 0; i < _windows.Count; i++)
        {
            BrowserWindow window = _windows[i];
            bool isRoot = i == 0;

            if (!isRoot)
                DimBelow(g);

            FormRenderer.Render(
                window.Form,
                g,
                Scale,
                clip: region?.LogicalClip(Scale),
                clearBackground: isRoot,
                origin: window.Origin);

            window.Form.TakeDirtyRegion();
        }

        _surface.EndFrame(region);

        // after the frame: layout is done, and the bounds are the drawn ones
        AriaMirror?.AfterPaint(_windows);
    }

    private void DimBelow(Graphics g)
    {
        g.Save();
        g.Scale(Scale, Scale);

        g.FillRectangle(new Rectangle(Point.Empty, CanvasSize), s_scrim);

        g.Restore();
    }

    // ==== frames and the queue ====

    internal void HandleFrame(double timestampMs)
    {
        // A tick can open, close or raise another window. Keep this frame's
        // order stable and rebuild the snapshot only when the stack changes.
        BrowserWindow[] windows = _frameWindows ??= _windows.ToArray();
        foreach (BrowserWindow window in windows)
            window.HandleFrame(timestampMs);

        // an animation tick marks the canvas stale — it is checked after it
        if (!_paintPending) return;

        _paintPending = false;
        App.RunGuarded(_paint);
    }

    internal void Enqueue(Action action)
    {
        _invokeQueue.Enqueue(action);
        Interop.ScheduleDrain();
    }

    internal void DrainInvokes()
    {
        // Count is fixed up front: an action may queue a new one, and without
        // this draining the queue might never end
        int pending = _invokeQueue.Count;

        // each action on its own: one that threw used to leave the rest of the queue
        // until the next microtask, which nothing would schedule
        for (int i = 0; i < pending; i++)
        {
            if (_invokeQueue.TryDequeue(out Action? result)) 
            {
                App.RunGuarded(result);
            }
        }
    }

    // ==== input ====

    /// <summary>Input goes to the topmost window that accepts it. The dialog's owner
    /// is muted through SetEnabled meanwhile, so no separate modality check is needed.</summary>
    internal BrowserWindow? InputTarget()
    {
        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            if (_windows[i].IsInputEnabled)
                return _windows[i];
        }

        return null;
    }

    internal void HandleVisibilityChange(bool visible)
    {
        if (visible)
            Resumed?.Invoke(this, EventArgs.Empty);
        else
            Paused?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>pagehide rather than beforeunload: on mobile browsers the latter often
    /// doesn't come at all, while the former is the last guaranteed point.</summary>
    internal void HandlePageHide() => Saving?.Invoke(this, EventArgs.Empty);
}