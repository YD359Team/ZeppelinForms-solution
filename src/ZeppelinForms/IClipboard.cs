using System;
using System.Collections.Generic;
using System.Text;

namespace ZeppelinForms;

public interface IClipboard
{
    string? GetText();
    void SetText(string text);
}

// A cut needs to distinguish a rejected write from a successful one.
// Existing third-party clipboards still have the original SetText contract.
internal interface IClipboardWriter
{
    bool TrySetText(string text);
}

public static class Clipboard
{
    public static IClipboard Current { get; set; } = new NotRegisteredClipboard();

    internal static bool TrySetText(string text)
    {
        IClipboard clipboard = Current;
        if (clipboard is IClipboardWriter writer)
            return writer.TrySetText(text);

        clipboard.SetText(text);
        return true;
    }

    private sealed class NotRegisteredClipboard : IClipboard, IClipboardWriter
    {
        public bool TrySetText(string text) => false;
        public string? GetText() => null;
        public void SetText(string text) { }
    }
}
