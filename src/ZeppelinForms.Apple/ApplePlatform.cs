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

/// <summary>Host an embedded view or own AppKit windows in desktop mode.
/// The application runs the AppKit or UIKit event loop.</summary>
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
#if !IOS
        if (_desktopWindows is not null) return CreateDesktopWindow(form);
#endif
        return CreateEmbeddedWindow(form);
    }

    private HostWindow CreateEmbeddedWindow(Form form)
    {
        if (_window is not null)
            throw new NotSupportedException("An Apple host view can display only one form at a time.");

        _window = new HostWindow(this, form);
        form.PlatformWindow = _window;
        form.Platform = this;
        return _window;
    }

    public void Start() { }

    public void Exit()
    {
#if !IOS
        if (_desktopWindows is not null)
        {
            foreach (var window in _desktopWindows.ToArray()) window.Close();
            return;
        }
#endif
        _window?.Close();
    }

    private partial class HostWindow(ApplePlatform host, Form form) : IPlatformWindow, IFrameDriver
    {
        private NSTimer? _timer;
        private bool _closed;
        private bool _enabled = true;

#if IOS
        private HostView KeyboardView => (HostView)host.View;
#endif
        private bool Active => _enabled && host._active && host._visible && !_closed;
        internal Form? Input => Active ? form : null;
#if !IOS
        // Finder can drag to a visible window without making it key.
        internal Form? DropTarget => _enabled && host._visible && !_closed && form.AllowDrop ? form : null;
#endif
        internal Form Content => form;
        public float Scale { get; internal set; } = 1;
        public IFrameDriver Frames => this;
        public bool IsRunning => _timer is not null;

        public void Show()
        {
#if !IOS
            if (!_closed) ShowDesktopWindow();
#endif
            UpdateVisibility();
        }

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
            ((HostView)host.View).ResetInput();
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
#if !IOS
            ((HostView)host.View).SetDrops(false);
#endif
            host._window = null;
#if !IOS
            CloseDesktopWindow();
#endif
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
            UpdateActivation();
        }

        // The native view receives the rest of a drag begun inside it.
        public void CaptureMouse() { }
        public void ReleaseMouseCapture() { }
        public void SetCursor(CursorKind cursor)
        {
#if !IOS
            if (Active) ((HostView)host.View).ApplyCursor(cursor);
#endif
        }

        public void SetDragDropEnabled(bool enabled)
        {
#if !IOS
            if (!_closed) ((HostView)host.View).SetDrops(enabled);
#endif
        }
        public void Activate()
        {
#if !IOS
            if (!_closed && _enabled && _native is { IsVisible: true } window)
            {
                window.MakeKeyAndOrderFront(null);
                window.MakeFirstResponder(host.View);
                host.SetActive(window.IsKeyWindow);
            }
#endif
        }
    }

    private sealed partial class HostView : SKCanvasView
    {
        private readonly ApplePlatform _host;

        internal HostView(ApplePlatform host) : base(CGRect.Empty)
        {
            _host = host;
#if IOS
            MultipleTouchEnabled = true;
#else
            // InVisibleRect follows layout and clipping without replacing the
            // tracking area on every resize. AppKit retains it with the view.
            AddTrackingArea(new NSTrackingArea(CGRect.Empty,
                NSTrackingAreaOptions.ActiveInKeyWindow | NSTrackingAreaOptions.InVisibleRect |
                NSTrackingAreaOptions.MouseEnteredAndExited | NSTrackingAreaOptions.MouseMoved,
                this, null));
#endif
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
        private readonly AppleContacts _contacts = new();
        internal void ResetInput() => _contacts.Reset();

        private PointerEventArgs Contact(UITouch touch, AppleContacts.Contact contact)
        {
            var at = touch.LocationInView(this);
            float diameter = (float)touch.MajorRadius * 2;
            return new PointerEventArgs(contact.Id, PointerKind.Touch,
                new Point((float)at.X, (float)at.Y), MouseButton.Left, 1)
            {
                IsPrimary = contact.Primary,
                ContactSize = new Size(diameter, diameter),
            };
        }

        public override void TouchesBegan(NSSet touches, UIEvent? evt)
        {
            if (_host._window?.Input is not { } form) return;
            foreach (UITouch touch in touches)
            {
                if (_host._window?.Input != form) break;
                if (_contacts.Begin((nint)touch.Handle, out var contact))
                    form.OnPointerDown(Contact(touch, contact));
            }
        }

        public override void TouchesMoved(NSSet touches, UIEvent? evt)
        {
            foreach (UITouch touch in touches)
                if (_contacts.Move((nint)touch.Handle, out var contact))
                    _host._window?.Input?.OnPointerMove(Contact(touch, contact));
        }

        public override void TouchesEnded(NSSet touches, UIEvent? evt)
        {
            foreach (UITouch touch in touches)
                if (_contacts.End((nint)touch.Handle, out var contact))
                    _host._window?.Input?.OnPointerUp(Contact(touch, contact));
        }

        public override void TouchesCancelled(NSSet touches, UIEvent? evt)
        {
            foreach (UITouch touch in touches)
                if (_contacts.End((nint)touch.Handle, out var contact))
                    _host._window?.Input?.OnPointerCancel(contact.Id);
        }
#else
        private readonly AppleScroll _scroll = new();
        private int _pressed;

        internal void ResetInput()
        {
            EndDrop();
            _pressed = 0;
            _scroll.Reset();
        }

        private Point Local(NSEvent e) => Local(e.LocationInWindow);

        private Point Local(CGPoint location)
        {
            var at = ConvertPointFromView(location, null);
            return new Point((float)at.X, (float)(IsFlipped ? at.Y : Bounds.Height - at.Y));
        }

        private void PressMouse(NSEvent e, MouseButton button)
        {
            if (_host._window?.Input is not { } form) return;
            Window?.MakeFirstResponder(this);
            if (_host._window?.Input != form) return;
            _pressed |= 1 << (int)button;
            form.OnPointerDown(Local(e), button, Modifiers(e));
        }

        private void ReleaseMouse(NSEvent e, MouseButton button)
        {
            int flag = 1 << (int)button;
            if ((_pressed & flag) == 0) return;
            _pressed &= ~flag;
            _host._window?.Input?.OnPointerUp(Local(e), button, Modifiers(e));
        }

        public override void MouseEntered(NSEvent e)
        {
            MouseMoved(e);
            // The form caches its last cursor across a trip outside this view.
            if (_host._window?.Input is not null) _cursor.Set();
        }
        public override void MouseMoved(NSEvent e) => _host._window?.Input?.OnPointerMove(Local(e), Modifiers(e));
        public override void MouseExited(NSEvent e) => _host._window?.Input?.OnPointerLeaveWindow();

        public override void MouseDown(NSEvent e) => PressMouse(e, MouseButton.Left);
        public override void MouseUp(NSEvent e) => ReleaseMouse(e, MouseButton.Left);
        public override void MouseDragged(NSEvent e)
        {
            if (_pressed != 0) MouseMoved(e);
        }

        public override void RightMouseDown(NSEvent e) => PressMouse(e, MouseButton.Right);
        public override void RightMouseDragged(NSEvent e) => MouseDragged(e);
        public override void RightMouseUp(NSEvent e) => ReleaseMouse(e, MouseButton.Right);

        public override void OtherMouseDown(NSEvent e)
        {
            if (e.ButtonNumber == 2) PressMouse(e, MouseButton.Middle);
        }

        public override void OtherMouseDragged(NSEvent e)
        {
            if (e.ButtonNumber == 2) MouseDragged(e);
        }

        public override void OtherMouseUp(NSEvent e)
        {
            if (e.ButtonNumber == 2) ReleaseMouse(e, MouseButton.Middle);
        }

        public override void ScrollWheel(NSEvent e)
        {
            if (_host._window?.Input is not { } form) return;
            var (vertical, horizontal) = _scroll.Add((double)e.ScrollingDeltaX,
                (double)e.ScrollingDeltaY, e.HasPreciseScrollingDeltas);
            if (vertical != 0 || horizontal != 0)
                form.OnMouseWheel(Local(e), vertical, horizontal);
        }
#endif
    }
}
