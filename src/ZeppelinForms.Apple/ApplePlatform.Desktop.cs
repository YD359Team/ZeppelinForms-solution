#if !IOS
using AppKit;
using CoreGraphics;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Drawing.Primitives;

namespace ZeppelinForms.Apple;

public sealed partial class ApplePlatform
{
    private HashSet<HostWindow>? _desktopWindows;

    public PlatformCapabilities Capabilities => _desktopWindows is null
        ? PlatformCapabilities.None : PlatformCapabilities.WindowHiding | PlatformCapabilities.WindowPositioning;

    /// <summary>Let ZF own a native window for each form. Call on the AppKit
    /// thread after NSApplication starts. The application owns the event loop.</summary>
    public static ApplePlatform CreateDesktop() => new() { _desktopWindows = [] };

    /// <summary>The AppKit window owned by this desktop platform for the form,
    /// or null for a closed, embedded or unrelated form.</summary>
    public NSWindow? GetNativeWindow(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return _desktopWindows?.FirstOrDefault(window => ReferenceEquals(window.Content, form))?.NativeWindow;
    }

    private IPlatformWindow CreateDesktopWindow(Form form)
    {
        // Each window needs independent capture, tracking, keyboard and timer state.
        var surface = _window is null ? this : new ApplePlatform();
        var window = new DesktopWindow(surface, form);
        window.BindDesktop(this);
        window.SetSizeLimits(form.MinimumSize, form.MaximumSize);
        surface._window = window;
        form.PlatformWindow = window;
        form.Platform = this;
        _desktopWindows!.Add(window);
        return window;
    }

    // Only desktop windows expose the desktop contract. Embedded hosts leave
    // visibility, sizing and chrome to the application that owns the view.
    private sealed class DesktopWindow(ApplePlatform surface, Form content)
        : HostWindow(surface, content), IDesktopWindow
    {
        public bool SupportsTransparency => false;
        public bool SupportsPositioning => true;

        public void SetTitle(string? title)
        {
            if (NativeWindow is { } window) window.Title = title ?? string.Empty;
        }

        public void SetOpacity(float opacity)
        {
            if (NativeWindow is { } window) window.AlphaValue = opacity;
        }

        public void SetBounds(Rectangle bounds)
        {
            if (NativeWindow is not { } window) return;
            Size size = Content.ClampToSizeLimits(new Size(bounds.Width, bounds.Height));
            // AppKit resizes from the bottom. Keep the requested top edge and
            // report only the final position, even when DidMove fires inline.
            ApplyingBounds = true;
            try
            {
                var wanted = new CGSize(Math.Max(1, size.Width), Math.Max(1, size.Height));
                if (window.ContentView?.Bounds.Size != wanted) window.SetContentSize(wanted);
                if (NativeWindow is not null) Place(window, bounds.Position);
            }
            finally { ApplyingBounds = false; }
            ReportPosition();
        }

        public void CenterOnScreen()
        {
            if (NativeWindow is not { } window) return;
            Center(window, null);
            ReportPosition();
        }

        public void SetSizeLimits(Size minimum, Size maximum)
        {
            if (NativeWindow is not { } window) return;
            window.ContentMinSize = new CGSize(float.IsNaN(minimum.Width) ? 1 : minimum.Width,
                float.IsNaN(minimum.Height) ? 1 : minimum.Height);
            window.ContentMaxSize = new CGSize(float.IsNaN(maximum.Width) ? float.MaxValue : maximum.Width,
                float.IsNaN(maximum.Height) ? float.MaxValue : maximum.Height);
        }

        public void SetWindowState(WindowState state)
        {
            if (NativeWindow is not { } window) return;
            if (state == WindowState.Minimized)
            {
                if (!window.IsMiniaturized) window.Miniaturize(null);
                return;
            }
            if (window.IsMiniaturized) window.Deminiaturize(null);
            if (window.IsZoomed != (state == WindowState.Maximized)) window.Zoom(null);
        }

        public void SetVisible(bool visible)
        {
            if (NativeWindow is not { } window) return;
            if (visible) Show();
            else
            {
                window.ParentWindow?.RemoveChildWindow(window);
                window.OrderOut(null);
                SetSurfaceHidden();
            }
        }
    }

    private partial class HostWindow
    {
        private ApplePlatform? _desktop;
        private NSWindow? _native;
        internal NSWindow? NativeWindow => _native;

        protected bool ApplyingBounds { get; set; }

        // All displays share one point space. Switching scale at a monitor
        // boundary would make the same desktop position jump on a Retina Mac.
        protected static void Place(NSWindow window, Point position)
        {
            var primary = NSScreen.Screens[0];
            double scale = (double)primary.BackingScaleFactor;
            window.SetFrameTopLeftPoint(new CGPoint(position.X / scale,
                (double)primary.Frame.Height - position.Y / scale));
        }

        protected static void Center(NSWindow window, NSWindow? owner)
        {
            var area = owner?.Frame ?? (window.Screen ?? NSScreen.Screens[0]).VisibleFrame;
            var frame = window.Frame;
            window.SetFrameTopLeftPoint(new CGPoint(area.X + (area.Width - frame.Width) / 2,
                area.Y + (area.Height + frame.Height) / 2));
        }

        protected void ReportPosition()
        {
            if (ApplyingBounds || _native is not { } window) return;
            var primary = NSScreen.Screens[0];
            var frame = window.Frame;
            var scale = primary.BackingScaleFactor;
            Content.OnWindowMoved(new Point((float)(frame.X * scale),
                (float)((primary.Frame.Height - frame.Y - frame.Height) * scale)));
        }

        private void Moved(object? sender, EventArgs e) => ReportPosition();

        internal void BindDesktop(ApplePlatform desktop)
        {
            _desktop = desktop;
            var size = Content.ClampToSizeLimits(Content.Size);
            _native = new NSWindow(new CGRect(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height)),
                NSWindowStyle.Titled | NSWindowStyle.Closable |
                (Content.CanResize ? NSWindowStyle.Resizable : 0) |
                (Content.CanMinimize ? NSWindowStyle.Miniaturizable : 0),
                NSBackingStore.Buffered, false)
            {
                Title = Content.ShownTitle ?? string.Empty,
                ContentView = host.View,
                AcceptsMouseMovedEvents = true,
            };
            _native.WindowShouldClose = _ => _enabled && Content.RequestClose(CloseReason.UserClosing);
            _native.DidResize += Resized;
            _native.DidBecomeKey += BecameKey;
            _native.DidResignKey += ResignedKey;
            _native.DidMiniaturize += Minimized;
            _native.DidDeminiaturize += Restored;
            _native.WillClose += Closing;
            switch (Content.WindowStartupLocation)
            {
                case WindowStartupLocation.Manual:
                    Place(_native, Content.Position);
                    break;
                case WindowStartupLocation.CenterOwner when Content.Owner is { } owner:
                    Center(_native, desktop.GetNativeWindow(owner));
                    break;
                case WindowStartupLocation.CenterScreen:
                    Center(_native, null);
                    break;
                default:
                    _native.Center();
                    break;
            }
            _native.DidMove += Moved;
        }

        internal void SetSurfaceHidden() => host.SetVisible(false);

        private void SyncClientSize()
        {
            // AppKit can deliver input before the first Skia paint. Hit testing
            // already needs the view's client area at that point.
            var bounds = host.View.Bounds.Size;
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            var size = new Size((float)bounds.Width, (float)bounds.Height);
            if (Content.ClientSize.Equals(size)) return;
            Content.ClientSize = size;
            Content.Invalidate();
        }

        private void Resized(object? sender, EventArgs e)
        {
            if (_native is not { } window) return;
            SyncClientSize();
            if (!_closed) Content.OnWindowResized(Content.ClientSize);
            if (!_closed && !window.IsMiniaturized)
                Content.SetWindowStateFromPlatform(window.IsZoomed ? WindowState.Maximized : WindowState.Normal);
        }

        private void BecameKey(object? sender, EventArgs e)
        {
            if (!_enabled)
            {
                // AppKit can make a disabled owner key from the Window menu.
                // Return the keyboard to its modal child, including nested dialogs.
                Form target = Content;
                NSWindow? dialog = null;
                while (target.OwnedForms.LastOrDefault(child => child.IsDialog &&
                    _desktop?.GetNativeWindow(child) is { IsVisible: true }) is { } next)
                {
                    target = next;
                    dialog = _desktop?.GetNativeWindow(next);
                }
                if (dialog is not null)
                {
                    dialog.MakeKeyAndOrderFront(null);
                    dialog.MakeFirstResponder(dialog.ContentView);
                    return;
                }
            }
            host.SetActive(true);
        }
        private void ResignedKey(object? sender, EventArgs e) => host.SetActive(false);
        private void Minimized(object? sender, EventArgs e)
        {
            host.SetVisible(false);
            Content.SetWindowStateFromPlatform(WindowState.Minimized);
        }

        private void Restored(object? sender, EventArgs e)
        {
            Content.SetWindowStateFromPlatform(_native?.IsZoomed == true ? WindowState.Maximized : WindowState.Normal);
            host.SetVisible(true);
        }

        private void ShowDesktopWindow()
        {
            if (_native is not { } window) return;
            if (Content.Owner is { } owner && _desktop?.GetNativeWindow(owner) is { } parent &&
                window.ParentWindow != parent)
            {
                window.ParentWindow?.RemoveChildWindow(window);
                parent.AddChildWindow(window, NSWindowOrderingMode.Above);
            }
            SyncClientSize();
            if (_closed) return;
            window.MakeKeyAndOrderFront(null);
            window.MakeFirstResponder(host.View);
            host.SetVisible(true);
            host.SetActive(window.IsKeyWindow);
            ReportPosition();
        }

        private void Closing(object? sender, EventArgs e)
        {
            // AppKit is already closing this window. Do not call Close on it again.
            DetachDesktopWindow();
            Close();
        }

        private void CloseDesktopWindow()
        {
            var window = _native;
            DetachDesktopWindow();
            window?.Close();
        }

        private void DetachDesktopWindow()
        {
            if (_native is not { } window) return;
            _native = null;
            _desktop?._desktopWindows?.Remove(this);
            _desktop = null;
            window.WindowShouldClose = null;
            window.DidResize -= Resized;
            window.DidMove -= Moved;
            window.ParentWindow?.RemoveChildWindow(window);
            window.DidBecomeKey -= BecameKey;
            window.DidResignKey -= ResignedKey;
            window.DidMiniaturize -= Minimized;
            window.DidDeminiaturize -= Restored;
            window.WillClose -= Closing;
        }
    }
}
#endif
