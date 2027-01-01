using ZeppelinForms.Forms;
using ZeppelinForms.Input.Keyboard;
#if IOS
using Foundation;
using UIKit;
using ZeppelinForms.Forms.Controls.Text;
#else
using AppKit;
#endif

namespace ZeppelinForms.Apple;

public sealed partial class ApplePlatform
{
#if IOS
    private sealed partial class HostWindow : ISoftKeyboard
    {
        internal void SyncKeyboard()
        {
            if (Input?.FocusedElement is { AcceptsTextInput: true } field)
                ShowSoftKeyboard(field.SoftKeyboardKind);
            else
                HideSoftKeyboard();
        }

        public void ShowSoftKeyboard(SoftKeyboardKind kind)
        {
            if (Input is null) return;
            var view = KeyboardView;
            view.ConfigureKeyboard(kind);
            if (!view.IsFirstResponder) view.BecomeFirstResponder();
        }

        public void HideSoftKeyboard()
        {
            if (KeyboardView.IsFirstResponder) KeyboardView.ResignFirstResponder();
        }
    }

    private sealed partial class HostView : IUIKeyInput
    {
        private Form? TextTarget => _host._window?.Input is { FocusedElement.AcceptsTextInput: true } form
            ? form : null;

        public override bool CanBecomeFirstResponder => TextTarget is not null;

        public bool HasText => TextTarget?.FocusedElement switch
        {
            null => false,
            TextBox box => !string.IsNullOrEmpty(box.Text),
            CodeEdit code => code.Document.Buffer.Length > 0,
            RichTextBox rich => rich.Document.Text.Buffer.Length > 0,
            DocumentEdit page => page.Document.Text.Buffer.Length > 0,
            _ => true,
        };

        private SoftKeyboardKind _kind;

        [Export("keyboardType")]
        public UIKeyboardType KeyboardType => _kind switch
            {
                SoftKeyboardKind.Number => UIKeyboardType.NumberPad,
                SoftKeyboardKind.Decimal => UIKeyboardType.DecimalPad,
                SoftKeyboardKind.Phone => UIKeyboardType.PhonePad,
                SoftKeyboardKind.Email => UIKeyboardType.EmailAddress,
                SoftKeyboardKind.Url => UIKeyboardType.Url,
                _ => UIKeyboardType.Default,
            };

        [Export("isSecureTextEntry")]
        public bool SecureTextEntry => _kind == SoftKeyboardKind.Password;

        internal void ConfigureKeyboard(SoftKeyboardKind kind)
        {
            if (_kind == kind) return;
            _kind = kind;
            if (IsFirstResponder) ReloadInputViews();
        }

        public void InsertText(string text)
        {
            if (TextTarget is not { } form) return;
            var target = form.FocusedElement;
            bool afterReturn = false;
            foreach (char c in text)
            {
                // A Return handler can move focus or close the form mid-paste.
                if (TextTarget?.FocusedElement != target) break;
                if (c == '\r' || (c == '\n' && !afterReturn))
                    Press(form, Key.Enter);
                else if (c == '\t')
                    Press(form, Key.Tab);
                else if (!char.IsControl(c))
                    form.OnTextInput(c);
                afterReturn = c == '\r';
            }
        }

        public void DeleteBackward()
        {
            if (TextTarget is { } form) Press(form, Key.Backspace);
        }

        private void Press(Form form, Key key)
        {
            form.OnKeyDown(key, KeyModifiers.None, false);
            if (_host._window?.Input == form) form.OnKeyUp(key, KeyModifiers.None);
        }
    }
#else
    private sealed partial class HostView
    {
        public override bool AcceptsFirstResponder() => true;

        public override bool PerformKeyEquivalent(NSEvent e)
        {
            // AppKit asks about Command shortcuts before sending KeyDown.
            // Leave application and window commands to the native menu.
            if (Window?.FirstResponder == this && _host._window?.Input?.FocusedElement is { AcceptsTextInput: true } &&
                (e.ModifierFlags & NSEventModifierMask.CommandKeyMask) != 0 &&
                TranslateKey(e) is Key.A or Key.C or Key.V or Key.X or Key.Z)
            {
                KeyDown(e);
                KeyUp(e);
                return true;
            }
            return base.PerformKeyEquivalent(e);
        }

        public override void KeyDown(NSEvent e)
        {
            if (_host._window?.Input is not { } form) return;
            var target = form.FocusedElement;
            Key key = TranslateKey(e);
            KeyModifiers modifiers = Modifiers(e);
            if (key != Key.None) form.OnKeyDown(key, modifiers, e.IsARepeat);

            // AppKit has already applied the keyboard layout and Option.
            // Command and Control are shortcuts, and function keys use
            // private-use characters that must never appear in the document.
            if ((modifiers & KeyModifiers.Control) != 0 || e.Characters is not { } characters) return;
            foreach (char c in characters)
            {
                if (_host._window?.Input != form || form.FocusedElement != target) break;
                if (!char.IsControl(c) && c is not (>= '\uF700' and <= '\uF8FF'))
                    form.OnTextInput(c);
            }
        }

        public override void KeyUp(NSEvent e)
        {
            if (_host._window?.Input is not { } form) return;
            Key key = TranslateKey(e);
            if (key != Key.None) form.OnKeyUp(key, Modifiers(e));
        }

        private static KeyModifiers Modifiers(NSEvent e) => Modifiers(e.ModifierFlags);

        private static KeyModifiers Modifiers(NSEventModifierMask flags)
        {
            KeyModifiers result = KeyModifiers.None;
            if ((flags & NSEventModifierMask.ShiftKeyMask) != 0) result |= KeyModifiers.Shift;
            if ((flags & NSEventModifierMask.AlternateKeyMask) != 0) result |= KeyModifiers.Alt;
            if ((flags & (NSEventModifierMask.ControlKeyMask | NSEventModifierMask.CommandKeyMask)) != 0)
                result |= KeyModifiers.Control;
            return result;
        }

        private static Key TranslateKey(NSEvent e)
        {
            // Hardware codes for editing keys do not depend on the input source.
            Key key = e.KeyCode switch
            {
                36 or 76 => Key.Enter, 48 => Key.Tab, 49 => Key.Space,
                51 => Key.Backspace, 53 => Key.Escape, 117 => Key.Delete,
                115 => Key.Home, 119 => Key.End, 116 => Key.PageUp, 121 => Key.PageDown,
                122 => Key.F1, 120 => Key.F2, 99 => Key.F3, 118 => Key.F4,
                96 => Key.F5, 97 => Key.F6, 98 => Key.F7, 100 => Key.F8,
                101 => Key.F9, 109 => Key.F10, 103 => Key.F11, 111 => Key.F12,
                123 => Key.Left, 124 => Key.Right, 125 => Key.Down, 126 => Key.Up,
                _ => Key.None,
            };
            if (key != Key.None || e.CharactersIgnoringModifiers is not { Length: 1 } text) return key;
            char c = char.ToUpperInvariant(text[0]);
            return c is >= 'A' and <= 'Z' or >= '0' and <= '9' ? (Key)c : Key.None;
        }
    }
#endif
}
