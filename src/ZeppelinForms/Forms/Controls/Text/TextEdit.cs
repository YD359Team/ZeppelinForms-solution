using System.Text;

namespace ZeppelinForms.Core.Text;

/// <summary>One editing operation. Stores both what was inserted and what was
/// removed, so that undo requires no recomputation.</summary>
public sealed class TextEdit
{
    private readonly string _initialInsertedText;
    private StringBuilder? _mergedInsertedText;
    private string? _insertedTextSnapshot;

    public TextEdit(
        int position,
        string removed,
        string inserted,
        int caretBefore,
        int anchorBefore,
        int caretAfter)
    {
        Position = position;
        RemovedText = removed;
        _initialInsertedText = inserted;
        _insertedTextSnapshot = inserted;
        CaretBefore = caretBefore;
        AnchorBefore = anchorBefore;
        CaretAfter = caretAfter;
    }

    public int Position { get; }
    public string RemovedText { get; }

    /// <summary>
    /// Materializes the merged insertion only when it is requested. Sequential
    /// typing appends to a builder instead of copying the accumulated string
    /// for every keystroke.
    /// </summary>
    public string InsertedText =>
        _insertedTextSnapshot ??= _mergedInsertedText!.ToString();

    internal int InsertedLength => _mergedInsertedText?.Length ?? _initialInsertedText.Length;

    // Only rich documents retain the styled fragments on the other side of this edit.
    internal List<RichTextSpan>? RemovedSpans { get; set; }

    public int CaretBefore { get; }
    public int AnchorBefore { get; }
    public int CaretAfter { get; private set; }

    public DateTime Timestamp { get; private set; } = DateTime.UtcNow;

    public bool TryMerge(TextEdit next, TimeSpan window)
    {
        if (next.Timestamp - Timestamp > window) return false;
        if (RemovedText.Length > 0 || next.RemovedText.Length > 0) return false;
        if (next.Position != Position + InsertedLength) return false;

        string nextText = next._mergedInsertedText is null
            ? next._initialInsertedText
            : next.InsertedText;
        if (nextText is "\n" or " ") return false;

        _mergedInsertedText ??= new StringBuilder(_initialInsertedText);
        _mergedInsertedText.Append(nextText);
        _insertedTextSnapshot = null;

        CaretAfter = next.CaretAfter;
        Timestamp = next.Timestamp;
        return true;
    }
}
