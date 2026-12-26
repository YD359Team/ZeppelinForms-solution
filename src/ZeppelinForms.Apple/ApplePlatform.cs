using CoreFoundation;
using CoreGraphics;
using Foundation;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Skia;
#if IOS
using UIKit;
using SkiaSharp.Views.iOS;
using ZeppelinForms.Input.Pointer;
#else
using AppKit;
using SkiaSharp.Views.Mac;
#endif

namespace ZeppelinForms.Apple;

/// <summary>Embeds one form in a native view. The application owns the
/// AppKit or UIKit event loop and the enclosing window.</summary>
public sealed partial class ApplePlatform : IPlatform
{
    private HostWindow? _window;

    private bool _active = true;
    private bool _visible = true;

    public ApplePlatform()
    {
        SkiaGraphicsBackend.Instance.Register();
        Clipboard.Current = new AppleClipboard();
        View = new HostView(this);
    }

    public SKCanvasView View { get; }

    /// <summary>Forward key window or scene activation changes on the main thread.
    /// A visible but inactive view can still animate.</summary>
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        _window?.UpdateActivation();
    }

    /// <summary>Forward minimization or background transitions on the main thread.
    /// A restored view repaints even if all changes happened while hidden.</summary>
    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        _window?.UpdateVisibility();
    }

    public IPlatformWindow CreateWindow(Form form)
    {
        if (_window is not null)
            throw new NotSupportedException("An Apple host view can display only one form at a time.");

        _window = new HostWindow(this, form);
        form.PlatformWindow = _window;
        form.Platform = this;
        return _window;
    }

    public void Start() { }

    public void Exit() => _window?.Close();

    private sealed partial class HostWindow(ApplePlatform host, Form form) : IPlatformWindow, IFrameDriver
    {
        private NSTimer? _timer;
        private bool _closed;
        private bool _enabled = true;

#if IOS
        private HostView KeyboardView => (HostView)host.View;
#endif
        private bool Active => host._active && host._visible && !_closed;
        internal Form? Input => _enabled && Active ? form : null;
        internal Form Content => form;
        public float Scale { get; internal set; } = 1;
        public IFrameDriver Frames => this;
        public bool IsRunning => _timer is not null;

        public void Show() => UpdateVisibility();

        internal void UpdateVisibility()
        {
            if (_closed) return;
            form.SetWindowOutOfSight(!host._visible);
            UpdateActivation();
            RequestFrame();
        }

        internal void UpdateActivation()
        {
            if (_closed || form.IsActive == Active) return;
            if (!Active)
            {
                form.OnWindowFocusLost();
                CancelInput();
            }
            if (!_closed) form.OnWindowActivated(Active);
#if IOS
            SyncKeyboard();
#endif
        }

        private void CancelInput()
        {
            form.OnCaptureLost();
            form.OnPointerLeaveWindow();
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            Stop();
#if IOS
            HideSoftKeyboard();
#endif
            if (form.IsActive) form.OnWindowFocusLost();
            CancelInput();
            host._window = null;
            form.OnWindowClosed();
        }

        public void Invalidate(Rectangle? rect) => RequestFrame();
        public void Invoke(Action action) => DispatchQueue.MainQueue.DispatchAsync(action);

        public void RequestFrame()
        {
            if (_closed || !host._visible) return;
#if IOS
            host.View.SetNeedsDisplay();
#else
            host.View.NeedsDisplay = true;
#endif
        }

        public void Start(int intervalMs)
        {
            if (_closed || !host._visible || IsRunning) return;
            _timer = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromMilliseconds(Math.Max(1, intervalMs)),
                _ => { if (!_closed) form.Tick(); });
        }

        public void Stop()
        {
            _timer?.Invalidate();
            _timer?.Dispose();
            _timer = null;
        }

        public void SetEnabled(bool enabled)
        {
            if (_closed || _enabled == enabled) return;
            _enabled = enabled;
            if (!enabled)
            {
                if (form.IsActive) form.OnWindowFocusLost();
                CancelInput();
            }
#if IOS
            SyncKeyboard();
#endif
        }

        // The native view receives the rest of a drag begun inside it.
        public void CaptureMouse() { }
        public void ReleaseMouseCapture() { }
        public void SetCursor(CursorKind cursor) { }
        public void SetDragDropEnabled(bool enabled) { }
        public void Activate() { }
    }

    private sealed partial class HostView : SKCanvasView
    {
        private readonly ApplePlatform _host;

        internal HostView(ApplePlatform host) : base(CGRect.Empty)
        {
            _host = host;
            PaintSurface += (_, e) =>
            {
                var canvas = e.Surface.Canvas;
                if (_host._window is not { } window)
                {
                    canvas.Clear();
                    return;
                }

                float width = (float)Bounds.Width;
                float height = (float)Bounds.Height;
                if (width <= 0 || height <= 0 || e.Info.Width <= 0 || e.Info.Height <= 0) return;
                window.Scale = e.Info.Width / width;
                var size = new Size(width, height);
                if (!window.Content.ClientSize.Equals(size))
                    window.Content.ClientSize = size;

                canvas.Save();
                try
                {
                    canvas.ResetMatrix();
                    FormRenderer.Render(window.Content, new SkiaGraphics(canvas), window.Scale);
                    window.Content.TakeDirtyRegion();
                }
                finally
                {
                    canvas.Restore();
                }
            };
        }

#if IOS
        // UIKit's default single-touch delivery keeps the same pointer id
        // from the initial press through release or system cancellation.
        private const int TouchId = 10;

        private PointerEventArgs Contact(NSSet touches)
        {
            var at = ((UITouch)touches.AnyObject!).LocationInView(this);
            return new PointerEventArgs(TouchId, PointerKind.Touch,
                new Point((float)at.X, (float)at.Y), MouseButton.Left, 1);
        }

        public override void TouchesBegan(NSSet touches, UIEvent? evt) =>
            _host._window?.Input?.OnPointerDown(Contact(touches));

        public override void TouchesMoved(NSSet touches, UIEvent? evt) =>
            _host._window?.Input?.OnPointerMove(Contact(touches));

        public override void TouchesEnded(NSSet touches, UIEvent? evt) =>
            _host._window?.Input?.OnPointerUp(Contact(touches));

        public override void TouchesCancelled(NSSet touches, UIEvent? evt) =>
            _host._window?.Input?.OnPointerCancel(TouchId);
#else
        private Point Local(NSEvent e)
        {
            var at = ConvertPointFromView(e.LocationInWindow, null);
            return new Point((float)at.X, (float)(IsFlipped ? at.Y : Bounds.Height - at.Y));
        }

        public override void MouseDown(NSEvent e)
        {
            if (_host._window?.Input is not { } form) return;
            Window?.MakeFirstResponder(this);
            form.OnPointerDown(Local(e));
        }

        public override void MouseDragged(NSEvent e) => _host._window?.Input?.OnPointerMove(Local(e));
        public override void MouseUp(NSEvent e) => _host._window?.Input?.OnPointerUp(Local(e));
#endif
    }
}
