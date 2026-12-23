#if IOS
using UIKit;
#else
using AppKit;
#endif

namespace ZeppelinForms.Apple;

internal sealed class AppleClipboard : IClipboard, IClipboardWriter
{
    public void SetText(string text) => TrySetText(text);

#if IOS
    public string? GetText() => UIPasteboard.General.String;

    public bool TrySetText(string text)
    {
        UIPasteboard.General.String = text;
        return true;
    }
#else
    private const string PlainText = "public.utf8-plain-text";

    public string? GetText() => NSPasteboard.GeneralPasteboard.GetStringForType(PlainText);

    public bool TrySetText(string text)
    {
        var board = NSPasteboard.GeneralPasteboard;
        board.ClearContents();
        return board.SetStringForType(text, PlainText);
    }
#endif
}
