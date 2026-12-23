using System.Runtime.InteropServices;

namespace ZeppelinForms.Windows;

public sealed class Win32Clipboard : IClipboard, IClipboardWriter
{
    public static void Register() => Clipboard.Current = new Win32Clipboard();

    public string? GetText()
    {
        if (!NativeMethods.IsClipboardFormatAvailable(NativeConstants.CF_UNICODETEXT))
            return null;

        // the clipboard is a shared system resource; another application may be
        // holding it open, so several attempts are made
        if (!TryOpen()) return null;

        try
        {
            nint handle = NativeMethods.GetClipboardData(NativeConstants.CF_UNICODETEXT);
            if (handle == 0) return null;

            nint pointer = NativeMethods.GlobalLock(handle);
            if (pointer == 0) return null;

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                NativeMethods.GlobalUnlock(handle);
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    public void SetText(string text) => TrySetText(text);

    public bool TrySetText(string text)
    {
        // Allocate and fill the replacement before giving up the old contents.
        // CF_UNICODETEXT cannot represent embedded nulls.
        if (text.Contains('\0')) return false;
        nuint bytes = ((nuint)text.Length + 1) * sizeof(char);
        nint memory = NativeMethods.GlobalAlloc(NativeConstants.GMEM_MOVEABLE, bytes);
        if (memory == 0) return false;

        try
        {
            nint pointer = NativeMethods.GlobalLock(memory);
            if (pointer == 0) return false;
            try
            {
                Marshal.Copy(text.ToCharArray(), 0, pointer, text.Length);
                Marshal.WriteInt16(pointer, checked(text.Length * sizeof(char)), 0);
            }
            finally
            {
                NativeMethods.GlobalUnlock(memory);
            }

            if (!TryOpen()) return false;
            try
            {
                if (!NativeMethods.EmptyClipboard() ||
                    NativeMethods.SetClipboardData(NativeConstants.CF_UNICODETEXT, memory) == 0)
                    return false;

                // Only a successful transfer gives the system ownership.
                memory = 0;
                return true;
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }
        }
        finally
        {
            if (memory != 0) NativeMethods.GlobalFree(memory);
        }
    }

    private static bool TryOpen()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (NativeMethods.OpenClipboard(NativeMethods.GetFocus()))
                return true;

            Thread.Sleep(10);
        }

        return false;
    }
}