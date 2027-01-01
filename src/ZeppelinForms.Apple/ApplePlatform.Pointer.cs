#if !IOS
using AppKit;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Input.DragDrop;

namespace ZeppelinForms.Apple;

public sealed partial class ApplePlatform
{
    private sealed partial class HostView
    {
        private NSCursor _cursor = NSCursor.ArrowCursor;

        internal void ApplyCursor(CursorKind kind)
        {
            _cursor = kind switch
            {
                CursorKind.Hand => NSCursor.PointingHandCursor,
                CursorKind.IBeam => NSCursor.IBeamCursor,
                CursorKind.SizeWestEast => NSCursor.ColumnResizeCursor,
                CursorKind.SizeNorthSouth => NSCursor.RowResizeCursor,
                CursorKind.SizeAll => NSCursor.OpenHandCursor,
                CursorKind.SizeNorthWestSouthEast => NSCursor.GetFrameResizeCursor(
                    NSCursorFrameResizePosition.TopLeft, NSCursorFrameResizeDirections.All),
                CursorKind.SizeNorthEastSouthWest => NSCursor.GetFrameResizeCursor(
                    NSCursorFrameResizePosition.TopRight, NSCursorFrameResizeDirections.All),
                CursorKind.Cross => NSCursor.CrosshairCursor,
                CursorKind.No => NSCursor.OperationNotAllowedCursor,
                _ => NSCursor.ArrowCursor,
            };
            _cursor.Set();
        }

        private const string FileType = "public.file-url";
        private const string TextType = "public.utf8-plain-text";
        private Form? _destination;
        private DragDropData? _data;
        private NSDragOperation _operation;

        internal void SetDrops(bool enabled)
        {
            if (enabled) RegisterForDraggedTypes([FileType, TextType]);
            else
            {
                UnregisterDraggedTypes();
                EndDrop();
            }
        }

        private static DragDropData ReadDrop(NSPasteboard board)
        {
            List<string> files = [];
            string? text = null;
            foreach (var item in board.PasteboardItems)
            {
                if (Uri.TryCreate(item.GetStringForType(FileType), UriKind.Absolute, out var url) &&
                    url.IsFile && (url.Host.Length == 0 || url.IsLoopback))
                    files.Add(url.LocalPath);
                text ??= item.GetStringForType(TextType);
            }
            return new DragDropData { Files = files, Text = text };
        }

        private static NSDragOperation Operation(DragDropEffect effect) => effect switch
        {
            DragDropEffect.Copy => NSDragOperation.Copy,
            DragDropEffect.Move => NSDragOperation.Move,
            DragDropEffect.Link => NSDragOperation.Link,
            _ => NSDragOperation.None,
        };

        public override NSDragOperation DraggingEntered(INSDraggingInfo sender)
        {
            EndDrop();
            if (_host._window?.DropTarget is not { } form) return NSDragOperation.None;
            var data = ReadDrop(sender.DraggingPasteboard);
            if (!data.HasFiles && !data.HasText) return NSDragOperation.None;
            _destination = form;
            _data = data;
            return UpdateDrop(sender, entering: true);
        }

        public override NSDragOperation DraggingUpdated(INSDraggingInfo sender) =>
            UpdateDrop(sender, entering: false);

        private NSDragOperation UpdateDrop(INSDraggingInfo sender, bool entering)
        {
            if (_destination is not { } form || form != _host._window?.DropTarget || _data is null)
                return NSDragOperation.None;
            var point = Local(sender.DraggingLocation);
            var keys = Modifiers(NSEvent.CurrentModifierFlags);
            var effect = entering ? form.OnDragEnterWindow(_data, point, keys)
                : form.OnDragOverWindow(_data, point, keys);
            if (_destination != form) return NSDragOperation.None;
            _operation = Operation(effect) & sender.DraggingSourceOperationMask;
            return _operation;
        }

        public override void DraggingExited(INSDraggingInfo? sender) => EndDrop();

        internal void EndDrop()
        {
            var form = _destination;
            _destination = null;
            _data = null;
            _operation = NSDragOperation.None;
            form?.OnDragLeaveWindow();
        }

        public override bool PrepareForDragOperation(INSDraggingInfo sender) =>
            _destination is not null && _destination == _host._window?.DropTarget &&
            (_operation & sender.DraggingSourceOperationMask) != NSDragOperation.None;

        public override bool PerformDragOperation(INSDraggingInfo sender)
        {
            try
            {
                if (!PrepareForDragOperation(sender) || _destination is not { } form || _data is null)
                    return false;
                var effect = form.OnDropWindow(_data, Local(sender.DraggingLocation),
                    Modifiers(NSEvent.CurrentModifierFlags));
                return (Operation(effect) & sender.DraggingSourceOperationMask) != NSDragOperation.None;
            }
            finally { EndDrop(); }
        }
    }
}
#endif
