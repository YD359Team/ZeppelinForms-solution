#if !IOS
using AppKit;
using CoreGraphics;
using ZeppelinForms.Forms;

namespace ZeppelinForms.Apple;

public sealed partial class ApplePlatform
{
    private HashSet<HostWindow>? _desktopWindows;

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
        var window = surface.CreateEmbeddedWindow(form);
        form.Platform = this;
        window.BindDesktop(this);
        _desktopWindows!.Add(window);
        return window;
    }

    private sealed partial class HostWindow
    {
        private ApplePlatform? _desktop;
        private NSWindow? _native;
        internal NSWindow? NativeWindow => _native;

        internal void BindDesktop(ApplePlatform desktop)
        {
            _desktop = desktop;
            var size = Content.Size;
            _native = new NSWindow(new CGRect(0, 0, Math.Max(1, size.Width), Math.Max(1, size.Height)),
                NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Resizable | NSWindowStyle.Miniaturizable,
                NSBackingStore.Buffered, false)
            {
                Title = Content.Title ?? string.Empty,
                ContentView = host.View,
                AcceptsMouseMovedEvents = true,
            };
            _native.DidBecomeKey += BecameKey;
            _native.DidResignKey += ResignedKey;
            _native.DidMiniaturize += Minimized;
            _native.DidDeminiaturize += Restored;
            _native.WillClose += Closing;
            _native.Center();
        }

        private void BecameKey(object? sender, EventArgs e) => host.SetActive(true);
        private void ResignedKey(object? sender, EventArgs e) => host.SetActive(false);
        private void Minimized(object? sender, EventArgs e) => host.SetVisible(false);
        private void Restored(object? sender, EventArgs e) => host.SetVisible(true);

        private void ShowDesktopWindow()
        {
            if (_native is not { } window) return;
            window.MakeKeyAndOrderFront(null);
            window.MakeFirstResponder(host.View);
            host.SetVisible(true);
            host.SetActive(window.IsKeyWindow);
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
            window.DidBecomeKey -= BecameKey;
            window.DidResignKey -= ResignedKey;
            window.DidMiniaturize -= Minimized;
            window.DidDeminiaturize -= Restored;
            window.WillClose -= Closing;
        }
    }
}
#endif
