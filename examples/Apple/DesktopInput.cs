#if !IOS
using AppKit;
using CoreGraphics;
using Foundation;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.DragDrop;

namespace AppleDemo;

internal sealed partial class Demo
{
    private void CheckDesktopInput(Form owner)
    {
        // The smoke harness explicitly activates the primary view. A new
        // window may never become key on an unattended runner.
        HeadlessInput.MoveMouse(owner, 12, 12);
        if (NSCursor.CurrentCursor.Handle != NSCursor.IBeamCursor.Handle)
            throw new InvalidOperationException("The text box did not set its AppKit cursor.");
        Console.WriteLine("ZF_MACOS_CURSOR_OK");

        var target = new Button { Docking = Dock.Fill, AllowDrop = true };
        var tool = new Form
        {
            Size = new(300, 180),
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new(120, 140),
            Content = target,
            AllowDrop = true,
        };
        tool.Show(owner);
        try
        {
            var window = Platform.GetNativeWindow(tool) ?? throw new InvalidOperationException("No tool window.");
            var view = window.ContentView ?? throw new InvalidOperationException("No drop view.");
            if (tool.ClientSize.Width != 300 || tool.ClientSize.Height != 180)
                throw new InvalidOperationException($"No initial client area before painting: {tool.ClientSize}");
            var scale = NSScreen.Screens[0].BackingScaleFactor;
            if (Math.Abs((double)(window.Frame.X * scale) - 120) > 1)
                throw new InvalidOperationException("The startup position was ignored.");
            tool.Position = new(180, 160);
            tool.Size = new(340, 210);
            var frame = window.Frame;
            if (Math.Abs((double)(frame.X * scale) - 180) > 1 ||
                Math.Abs((double)((NSScreen.Screens[0].Frame.Height - frame.Y - frame.Height) * scale) - 160) > 1)
                throw new InvalidOperationException("A resize moved the top left corner.");
            window.SetFrameTopLeftPoint(new CGPoint(140, (double)NSScreen.Screens[0].Frame.Height - 120));
            if (Math.Abs(tool.Position.X - 140 * (double)scale) > 1 || Math.Abs(tool.Position.Y - 120 * (double)scale) > 1)
                throw new InvalidOperationException("The form missed a native move.");
            tool.CenterToScreen();
            if (tool.ClientSize.Width != 340 || tool.ClientSize.Height != 210)
                throw new InvalidOperationException($"The client did not resize before painting: {tool.ClientSize}");
            tool.UpdateLayout();
            Console.WriteLine("ZF_MACOS_POSITION_OK");

            using var board = NSPasteboard.CreateWithUniqueName();
            try
            {
                using var file = new NSPasteboardItem();
                using var text = new NSPasteboardItem();
                file.SetStringForType("file:///tmp/%D0%AF%20book.txt", "public.file-url");
                text.SetStringForType("Library", "public.utf8-plain-text");
                if (!board.WriteObjects([file, text])) throw new InvalidOperationException("No pasteboard data.");
                int leaves = 0, drops = 0;
                target.DragOver += (_, e) => e.Effect = DragDropEffect.Copy;
                target.DragLeave += (_, _) => leaves++;
                target.Drop += (_, e) =>
                {
                    if (e.Data.Text != "Library" || e.Data.Files.Count != 1 || e.Data.Files[0] != "/tmp/Я book.txt")
                        throw new InvalidOperationException("The pasteboard payload was lost.");
                    drops++;
                };
                Console.WriteLine("ZF_MACOS_PASTEBOARD_OK");
                using var info = new SampleDrag(window, board);
                if (view.DraggingEntered(info) != NSDragOperation.None || view.PerformDragOperation(info))
                    throw new InvalidOperationException("A move-only source was copied.");
                info.DraggingSourceOperationMask = NSDragOperation.Copy;
                var entered = view.DraggingEntered(info);
                if (entered != NSDragOperation.Copy)
                    throw new InvalidOperationException($"Drag enter returned {entered}, target {target.ActualSize}, leaves {leaves}.");
                if (view.DraggingUpdated(info) != NSDragOperation.Copy ||
                    !view.PrepareForDragOperation(info) || !view.PerformDragOperation(info))
                    throw new InvalidOperationException("The view refused a valid drop.");
                view.DraggingEntered(info);
                tool.AllowDrop = false;
                view.DraggingExited(info);
                if (drops != 1 || leaves != 3 || view.DraggingEntered(info) != NSDragOperation.None)
                    throw new InvalidOperationException("Drop registration or cleanup failed.");
            }
            finally { board.ReleaseGlobally(); }
            Console.WriteLine("ZF_MACOS_POSITION_CURSOR_DROP_OK");
        }
        finally { tool.Close(); }
    }

    // The smoke runner has no Finder gesture. Invoke the view's callbacks
    // directly with a private AppKit pasteboard and window coordinates.
    private sealed class SampleDrag(NSWindow window, NSPasteboard board) : INSDraggingInfo
    {
        public ObjCRuntime.NativeHandle Handle => default;
        public void Dispose() { }
        public NSWindow DraggingDestinationWindow => window;
        public NSDragOperation DraggingSourceOperationMask { get; set; } = NSDragOperation.Move;
        public CGPoint DraggingLocation => new(40, 50);
        public NSPasteboard DraggingPasteboard => board;
        public nint DraggingSequenceNumber => 1;
        public NSObject DraggingSource => window;
        public bool AnimatesToDestination { get; set; }
        public nint NumberOfValidItemsForDrop { get; set; }
        public NSDraggingFormation DraggingFormation { get; set; }
        public NSSpringLoadingHighlight SpringLoadingHighlight => default;
        public CGPoint DraggedImageLocation => default;
        public NSImage DraggedImage => throw new NotSupportedException();
        public void ResetSpringLoading() { }
        public void SlideDraggedImageTo(CGPoint point) => throw new NotSupportedException();
        public string[] PromisedFilesDroppedAtDestination(NSUrl url) => throw new NotSupportedException();
        public void EnumerateDraggingItems(NSDraggingItemEnumerationOptions options, NSView? view,
            IntPtr classes, NSDictionary? searchOptions, NSDraggingEnumerator enumerator) =>
            throw new NotSupportedException();
    }
}
#endif
