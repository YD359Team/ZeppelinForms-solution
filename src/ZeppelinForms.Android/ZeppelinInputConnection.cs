using System.Globalization;
using Android.Views.InputMethods;
using Java.Lang;
using ZeppelinForms.Forms;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.Android;

/// <summary>A bridge between the IME and the form.</summary>
/// <remarks>
/// <para>
/// fullEditor: false means we don't keep an editable buffer on the Android side —
/// the text lives in the form's TextDocument. Simple IME presses then come as key
/// events, and suggestions, autocorrection and emoji — through CommitText.
/// </para>
/// <para>
/// Since 0.15 the word being composed goes to the form as a composition: a text field
/// shows it underlined at the caret, and it enters the text when the keyboard commits
/// it. A focused element that doesn't show compositions gets it the old way — typed,
/// and erased and typed again with each new version.
/// </para>
/// <para>
/// Each call from the IME is one step of the UI loop, guarded by App.RunGuarded.
/// RestartInput can leave callbacks queued for the previous field. A stale
/// connection must never finish a word or delete text in its successor.
/// </para>
/// </remarks>
internal sealed class ZeppelinInputConnection(ZeppelinView view, Form form)
    : BaseInputConnection(view, fullEditor: false)
{
    /// <summary>How many visible characters of composing text stand in the field
    /// right now. The IME replaces that text on every change, so it is erased
    /// before the next version goes in.</summary>
    private int _composing;

    private readonly int _version = form.TextInputVersion;
    private readonly ZeppelinView _view = view;
    private readonly int _connectionVersion = view.InputConnectionVersion;
    private bool IsCurrent => form.TextInputVersion == _version &&
        _view.InputConnectionVersion == _connectionVersion && _view.IsInputTarget(form);

    /// <summary>The composition the form shows, for FinishComposingText to commit.</summary>
    private string _composingText = string.Empty;

    /// <summary>The final text: it replaces whatever is still being composed.</summary>
    public override bool CommitText(ICharSequence? text, int newCursorPosition)
    {
        if (!IsCurrent) return false;
        string value = text?.ToString() ?? string.Empty;

        App.RunGuarded(() =>
        {
            if (form.FocusedAcceptsComposition)
            {
                _composingText = string.Empty;
                form.OnCompositionCommit(value);
                return;
            }

            ReplaceComposing(value);
            _composing = 0;
        });

        return true;
    }

    /// <summary>The word being typed, in its current version.</summary>
    /// <remarks>
    /// Keyboards with suggestions send a growing word — "h", "he", "hel" — and each
    /// call replaces the previous one. This used to call CommitText, so every version
    /// was inserted on top of the last and "hel" came out as "hhehel". There is still
    /// no underlined "being composed" state in TextDocument, and faking it here is
    /// not our business; but the text itself must be right.
    /// <para>
    /// Since 0.15 the state exists — in the field, not in TextDocument: a field that
    /// shows compositions gets the word as one and underlines it. The typing path
    /// remains for the elements that don't.
    /// </para>
    /// </remarks>
    public override bool SetComposingText(ICharSequence? text, int newCursorPosition)
    {
        if (!IsCurrent) return false;
        string value = text?.ToString() ?? string.Empty;

        App.RunGuarded(() =>
        {
            if (form.FocusedAcceptsComposition)
            {
                _composingText = value;
                form.OnCompositionUpdate(value, value.Length);
                return;
            }

            ReplaceComposing(value);
            _composing = new StringInfo(value).LengthInTextElements;
        });

        return true;
    }

    /// <summary>The composed text stays as it is — it simply stops being replaceable.
    /// Shown as a composition, it is committed into the text now.</summary>
    public override bool FinishComposingText()
    {
        if (!IsCurrent) return false;
        App.RunGuarded(() =>
        {
            if (_composingText.Length > 0 && form.FocusedAcceptsComposition)
                form.OnCompositionCommit(_composingText);

            _composingText = string.Empty;
            _composing = 0;
        });

        return true;
    }

    /// <summary>Autocorrection and suggestions come as "erase so many characters and
    /// insert this": the erasing must be done, otherwise the word doubles.</summary>
    public override bool DeleteSurroundingText(int beforeLength, int afterLength)
    {
        if (!IsCurrent) return false;
        App.RunGuarded(() =>
        {
            Press(Key.Backspace, beforeLength);
            Press(Key.Delete, afterLength);
        });

        return true;
    }

    private void ReplaceComposing(string text)
    {
        // Backspace in TextDocument erases a visible character, not a char —
        // exactly the unit _composing is counted in
        Press(Key.Backspace, _composing);

        if (IsCurrent) form.DeliverText(text, _version);
    }

    private void Press(Key key, int count)
    {
        for (int i = 0; i < count && IsCurrent; i++)
        {
            form.OnKeyDown(key, KeyModifiers.None, false);
            form.OnKeyUp(key, KeyModifiers.None);
        }
    }
}