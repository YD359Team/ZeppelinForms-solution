using System.Globalization;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Core.Text.Syntax;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Forms.Interfaces;
using ZeppelinForms.Forms.Styling;
using ZeppelinForms.Input;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;

using ZeppelinForms.Core.Globalization;

using ZeppelinForms.Forms.Controls;

namespace ZeppelinForms.Forms.Controls.Text;

/// <summary>A code editor: monospace text, line numbers, folding, search/selection
/// highlights, keyword rules and a lightweight completion list.</summary>
/// <remarks>
/// Highlighting uses <see cref="SyntaxTokenizer"/> (trie + literal blocks), not
/// a cascade of regular expressions. Completion suggests keyword lexemes that
/// share the prefix under the caret; a host can replace <see cref="CompletionProvider"/>.
/// </remarks>
public partial class CodeEdit : TextInputControl, ITextCompositionTarget
{
    private readonly TextDocument _document = new() { IsMultiline = true };
    private SyntaxTokenizer? _tokenizer;
    private float _scrollY;
    private bool _dragging;
    private readonly HashSet<int> _foldedLines = []; // start line of a fold
    private readonly List<FoldRegion> _folds = [];
    private readonly HashSet<int> _foldStarts = [];
    private readonly FoldVisibilityIndex _foldVisibility = new();
    private bool _foldIndexDirty = true;
    private readonly List<FoldCheckpoint> _foldCheckpoints = [];
    private long _foldShiftStamp;
    private int _pendingOffset;
    private int _pendingStart;
    private int _pendingEnd;
    private HashSet<int>? _pendingFoldAnchors;
    private readonly List<string> _completionItems = [];
    private int _completionIndex = -1;
    private bool _completionOpen;
    private string _completionPrefix = string.Empty;
    private string? _explicitOccurrenceTerm;
    private string? _occurrenceTerm;

    public CodeEdit()
    {
        TabStop = true;
        SetControlDefault(FontProperty, Font.Monospace);
        SetControlDefault(PaddingProperty, new Thickness(0));
        SetControlDefault(BackgroundProperty, new Color(255, 30, 30, 30));
        SetControlDefault(TextColorProperty, new Color(255, 212, 212, 212));

        _document.EditApplied += OnDocumentEditApplied;

        _document.Changed += (_, _) =>
        {
            if (_completionOpen)
                CloseCompletion();

            if (!_writingText)
                NotifyDocumentChanged(TextProperty, _document);
            TextChanged?.Invoke(this, EventArgs.Empty);
            UpdateOccurrencesFromSelection();
            InvalidateVisual();
        };
        _document.CaretMoved += (_, _) =>
        {
            // A completion list belongs to the prefix at the old caret position.
            // Close it for every caret move, including programmatic and word moves.
            if (_completionOpen)
                CloseCompletion();

            EnsureCaretVisible();
            UpdateOccurrencesFromSelection();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        };

        SyntaxRules = SyntaxRuleSet.CSharp();
    }

    private bool _writingText;

    // ===== IME composition (ITextCompositionTarget) =====
    private string _composition = string.Empty;
    private int _compositionCursor;
    private bool IsComposing => _composition.Length > 0;

    bool ITextCompositionTarget.AcceptsComposition => !IsReadOnly && IsEnabled;

    void ITextCompositionTarget.SetComposition(string text, int cursor)
    {
        ArgumentNullException.ThrowIfNull(text);

        // A preview can be cancelled. Only committed input replaces the selection.
        if (text.Length > 0) CloseCompletion();
        _composition = text;
        _compositionCursor = Math.Clamp(cursor, 0, text.Length);
        InvalidateVisual();
    }

    /// <summary>Drop the in-place composition: focus lost, a click, text set from code.</summary>
    private void ClearComposition()
    {
        if (!IsComposing) return;
        _composition = string.Empty;
        _compositionCursor = 0;
        InvalidateVisual();
    }

    protected override void OnLostFocus()
    {
        base.OnLostFocus();
        ClearComposition();
        CloseCompletion();
    }

    // ===== document / text =====

    [Styled(Category = "Text", AffectsLayout = true, External = true)]
    public string? Text
    {
        get => _document.Text;
        set => SetValue(TextProperty, value ?? string.Empty);
    }
    private static string? TextDefault => string.Empty;

    private void WriteText(string? value)
    {
        ClearComposition();
        _writingText = true;
        try { _document.Text = value ?? string.Empty; }
        finally { _writingText = false; }
    }

    public TextDocument Document => _document;

    public int CaretIndex => _document.CaretIndex;
    public int SelectionStart => _document.SelectionStart;
    public int SelectionLength => _document.SelectionLength;
    public string SelectedText => _document.SelectedText;

    [Styled(Category = "Text")]
    public partial bool IsReadOnly { get; set; }

    public event EventHandler? TextChanged;
    public event EventHandler? SelectionChanged;

    public override bool AcceptsTextInput => IsEnabled && !IsReadOnly;

    // ===== syntax =====

    private SyntaxRuleSet? _syntaxRules;

    /// <summary>Keyword and block rules. Reassigning rebuilds the tokenizer.</summary>
    public SyntaxRuleSet? SyntaxRules
    {
        get => _syntaxRules;
        set
        {
            _syntaxRules = value;
            _tokenizer = value is null ? null : new SyntaxTokenizer(value);
            Retokenize();
            RebuildFolds();
            InvalidateVisual();
        }
    }

    private void Retokenize() => _tokenizer?.RetokenizeBuffer(_document.Buffer);

    // ===== line numbers / gutter =====

    [Styled(Category = "Gutter", AffectsLayout = true)]
    public partial bool ShowLineNumbers { get; set; }
    private static bool ShowLineNumbersDefault => true;

    [Styled(Category = "Gutter")]
    public partial Color LineNumberColor { get; set; }
    private static Color LineNumberColorDefault => new(255, 120, 120, 120);

    [Styled(Category = "Gutter")]
    public partial Color GutterBackground { get; set; }
    private static Color GutterBackgroundDefault => new(255, 37, 37, 38);

    [Styled(Category = "Gutter", AffectsLayout = true)]
    public partial float GutterWidth { get; set; }
    private static float GutterWidthDefault => 48f;

    // ===== folding =====

    [Styled(Category = "Folding")]
    public partial bool IsFoldingEnabled { get; set; }
    private static bool IsFoldingEnabledDefault => true;

    public IReadOnlyCollection<int> FoldedLineStarts => _foldedLines;

    public void ToggleFold(int lineStart)
    {
        if (!IsFoldingEnabled || !HasFoldStart(lineStart))
            return;

        if (!_foldedLines.Remove(lineStart))
            _foldedLines.Add(lineStart);

        _foldIndexDirty = true;

        InvalidateVisual();
    }

    /// <summary>Collapse every foldable region.</summary>
    public void CollapseAllFolds()
    {
        if (!IsFoldingEnabled || _folds.Count == 0) return;

        foreach (FoldRegion fold in _folds)
            _foldedLines.Add(fold.StartLine);

        _foldIndexDirty = true;
        InvalidateVisual();
    }

    /// <summary>Expand every folded region.</summary>
    public void ExpandAllFolds()
    {
        if (_foldedLines.Count == 0) return;

        _foldedLines.Clear();
        _foldIndexDirty = true;
        InvalidateVisual();
    }

    private void OnDocumentEditApplied(int position, int removedLength, int insertedLength)
    {
        _tokenizer?.ApplyBufferEdit(_document.Buffer, position, removedLength, insertedLength);

        // A letter between two other letters cannot introduce or remove a
        // delimiter, even inside a comment or a string. The public fold model
        // uses line numbers, so defer shifting private offsets for a typing burst.
        var text = _document.Buffer;
        bool wordEdit = position > 0 && position + insertedLength < text.Length &&
            char.IsAsciiLetterOrDigit(text[position - 1]) &&
            char.IsAsciiLetterOrDigit(text[position + insertedLength]) &&
            ((removedLength == 0 && insertedLength == 1 && char.IsAsciiLetterOrDigit(text[position])) ||
             (removedLength == 1 && insertedLength == 0 && _document.RemovedCharacter is char removed &&
              char.IsAsciiLetterOrDigit(removed)));

        if (_pendingOffset != 0 && (!wordEdit || position > _pendingEnd || position + removedLength < _pendingStart))
            FlushFoldOffsets();

        if (wordEdit)
        {
            if (_pendingOffset == 0)
                _pendingStart = _pendingEnd = position;

            _pendingStart = Math.Min(_pendingStart, position);
            _pendingEnd = Math.Max(_pendingEnd, position + removedLength) + insertedLength - removedLength;
            _pendingOffset += insertedLength - removedLength;
            FoldLastScannedCharacters = 0;
            return;
        }

        // Preserve folds by the opening brace's character offset, not its old line.
        // Line numbers are unstable when text is inserted or removed above a region.
        int removedEnd = position + removedLength;
        int offsetDelta = insertedLength - removedLength;
        HashSet<int>? anchors = _foldedLines.Count == 0 ? null : new HashSet<int>();

        if (anchors is not null)
        {
            foreach (FoldRegion fold in _folds)
            {
                if (!_foldedLines.Contains(fold.StartLine))
                    continue;

                if (fold.StartIndex < position)
                    anchors.Add(fold.StartIndex);
                else if (fold.StartIndex >= removedEnd)
                    anchors.Add(fold.StartIndex + offsetDelta);
                // An opening brace inside the replaced range no longer identifies
                // the same region, so that fold is intentionally discarded.
            }
        }

        _pendingFoldAnchors = anchors;
        _foldIndexDirty = true;
        RebuildFoldsIncremental(position, removedLength, insertedLength);
        RestoreFoldStateAfterEdit();
    }

    private void RestoreFoldStateAfterEdit()
    {
        if (_pendingFoldAnchors is not { } anchors)
            return;

        _foldedLines.Clear();
        foreach (FoldRegion fold in _folds)
        {
            if (anchors.Contains(fold.StartIndex))
                _foldedLines.Add(fold.StartLine);
        }

        _pendingFoldAnchors = null;
    }

    private void FlushFoldOffsets()
    {
        int start = _pendingStart;
        int delta = _pendingOffset;
        _pendingOffset = 0;
        long stamp = ++_foldShiftStamp;
        for (int i = FindFirstFoldCheckpointAtOrAfter(start); i < _foldCheckpoints.Count; i++)
        {
            FoldCheckpoint checkpoint = _foldCheckpoints[i];
            ShiftOpenBraceStack(checkpoint.OpenBraces, start, delta, 0, stamp);
            _foldCheckpoints[i] = checkpoint with { Offset = checkpoint.Offset + delta };
        }

        for (int i = FindFirstFoldEndingAtOrAfter(start); i < _folds.Count; i++)
        {
            FoldRegion fold = _folds[i];
            _folds[i] = fold with
            {
                StartIndex = fold.StartIndex >= start ? fold.StartIndex + delta : fold.StartIndex,
                EndIndex = fold.EndIndex + delta,
            };
        }
    }

    private void RebuildFolds()
    {
        _pendingOffset = 0;
        _foldIndexDirty = true;
        RebuildFoldsFrom(0, 0, default, null);
    }

    private int FindLastFoldCheckpointAtOrBefore(int offset)
    {
        int low = 0;
        int high = _foldCheckpoints.Count - 1;
        int result = 0;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            if (_foldCheckpoints[middle].Offset <= offset)
            {
                result = middle;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return result;
    }

    private int FindFirstFoldCheckpointAtOrAfter(int offset)
    {
        int low = 0;
        int high = _foldCheckpoints.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_foldCheckpoints[middle].Offset < offset)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    private int FindFirstFoldEndingAtOrAfter(int offset)
    {
        int low = 0;
        int high = _folds.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (_folds[middle].EndIndex < offset)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    private readonly List<FoldCheckpoint> _changedCheckpoints = [];
    private readonly List<FoldRegion> _changedFolds = [];

    private void RebuildFoldsIncremental(int editPosition, int removedLength, int insertedLength)
    {
        if (_foldCheckpoints.Count == 0)
        {
            RebuildFolds();
            return;
        }

        // Resume at the start of the edited line. The checkpoint carries both
        // lexical mode and unmatched opening braces, so multiline constructs
        // crossing that line keep their meaning.
        int checkpointIndex = FindLastFoldCheckpointAtOrBefore(editPosition);
        FoldCheckpoint checkpoint = _foldCheckpoints[checkpointIndex];

        // Keep the old suffix until the new scan reaches a checkpoint with the
        // same lexical state and the same unmatched opening braces.
        int oldSuffixStart = editPosition + removedLength;
        int newSuffixStart = editPosition + insertedLength;
        int offsetDelta = insertedLength - removedLength;
        // Keep the existing lists in place. Only the rescanned part needs
        // scratch storage, even if the edit is on line one of a large file.
        RebuildFoldsFrom(
            checkpoint.Offset,
            checkpoint.Line,
            checkpoint.State,
            checkpoint.OpenBraces,
            oldSuffixStart,
            newSuffixStart,
            offsetDelta,
            checkpointIndex,
            FindFirstFoldEndingAtOrAfter(checkpoint.Offset));
        _changedCheckpoints.Clear();
        _changedFolds.Clear();
    }

    private void RebuildFoldsFrom(
        int startOffset,
        int startLine,
        FoldParserState initialState,
        OpenBraceNode? initialOpenBraces,
        int oldSuffixStart = int.MaxValue,
        int newSuffixStart = int.MaxValue,
        int offsetDelta = 0,
        int resumeCheckpoint = -1,
        int firstFold = 0)
    {
        bool incremental = resumeCheckpoint >= 0;
        List<FoldCheckpoint> checkpoints = incremental ? _changedCheckpoints : _foldCheckpoints;
        List<FoldRegion> folds = incremental ? _changedFolds : _folds;
        if (!incremental)
        {
            _folds.Clear();
            _foldCheckpoints.Clear();
        }

        // Structural folds come from braces in the text, not from highlight BlockRules
        // (strings/comments also contain braces that must be ignored).
        var text = _document.Buffer;
        OpenBraceNode? openBraces = initialOpenBraces;

        bool inLineComment = initialState.InLineComment;
        bool inBlockComment = initialState.InBlockComment;
        bool inString = initialState.InString;
        bool inChar = initialState.InChar;
        bool verbatim = initialState.Verbatim;
        bool inRawString = initialState.InRawString;
        int rawQuoteCount = initialState.RawQuoteCount;
        int currentLine = startLine;

        if (!incremental)
            AddFoldCheckpoint(checkpoints, startOffset, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);

        FoldLastScannedCharacters = 0;
        for (int i = startOffset; i < text.Length; i++)
        {
            // The previous iteration has fully processed the line break. Capture
            // state at the next line's first character before reading that line.
            if (i > startOffset && text[i - 1] == '\n')
            {
                currentLine++;
                AddFoldCheckpoint(checkpoints, i, currentLine, inLineComment, inBlockComment,
                    inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);

                if (incremental &&
                    i >= newSuffixStart &&
                    TryReuseFoldSuffix(
                        i,
                        currentLine,
                        inLineComment,
                        inBlockComment,
                        inString,
                        inChar,
                        verbatim,
                        inRawString,
                        rawQuoteCount,
                        openBraces,
                        oldSuffixStart,
                        offsetDelta,
                        resumeCheckpoint,
                        firstFold))
                {
                    FoldLastScannedCharacters = i - startOffset;
                    return;
                }
            }

            FoldLastScannedCharacters = i - startOffset + 1;
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (inRawString)
            {
                if (c == 34)
                {
                    int quoteRun = 1;
                    while (i + quoteRun < text.Length && text[i + quoteRun] == 34)
                        quoteRun++;

                    if (quoteRun >= rawQuoteCount)
                    {
                        inRawString = false;
                        rawQuoteCount = 0;
                        i += quoteRun - 1;
                    }
                }
                continue;
            }

            if (inLineComment)
            {
                if (c == '\n') inLineComment = false;
                continue;
            }
            if (inBlockComment)
            {
                if (c == '*' && next == '/') { inBlockComment = false; i++; }
                continue;
            }
            if (inString)
            {
                if (verbatim)
                {
                    if (c == '"' && next == '"') { i++; continue; }
                    if (c == '"')
                    {
                        inString = false;
                        verbatim = false;
                    }
                }
                else
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"')
                    {
                        inString = false;
                        verbatim = false;
                    }
                }
                continue;
            }
            if (inChar)
            {
                if (c == '\\') { i++; continue; }
                if (c == '\'') inChar = false;
                continue;
            }

            if ((c == (char)36 || c == (char)64) &&
                TrySkipInterpolatedString(text, i, out int interpolatedEnd))
            {
                // The interpolated string is opaque to folding, but its line breaks
                // still advance the line number of the code that follows it.
                for (int skipped = i; skipped < interpolatedEnd; skipped++)
                    if (text[skipped] == '\n')
                        currentLine++;

                FoldLastScannedCharacters = interpolatedEnd - startOffset;
                i = interpolatedEnd - 1;
                continue;
            }

            if (c == '/' && next == '/') { inLineComment = true; i++; continue; }
            if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }

            // Raw string delimiters may contain three or more quotes. Count them
            // so braces inside the literal never become structural fold markers.
            if (c == 36)
            {
                int prefixEnd = i;
                while (prefixEnd < text.Length && text[prefixEnd] == 36)
                    prefixEnd++;

                if (prefixEnd < text.Length && text[prefixEnd] == 34)
                {
                    int quoteRun = 0;
                    while (prefixEnd + quoteRun < text.Length && text[prefixEnd + quoteRun] == 34)
                        quoteRun++;

                    if (quoteRun >= 3)
                    {
                        inRawString = true;
                        rawQuoteCount = quoteRun;
                        i = prefixEnd + quoteRun - 1;
                        continue;
                    }
                }
            }

            if (c == 34)
            {
                int quoteRun = 1;
                while (i + quoteRun < text.Length && text[i + quoteRun] == 34)
                    quoteRun++;

                if (quoteRun >= 3)
                {
                    inRawString = true;
                    rawQuoteCount = quoteRun;
                    i += quoteRun - 1;
                    continue;
                }
            }

            if (c == '@' && next == '"') { inString = true; verbatim = true; i++; continue; }
            if (c == 36 && next == '"') { inString = true; verbatim = false; i++; continue; }
            if (c == '"') { inString = true; verbatim = false; continue; }
            if (c == '\'') { inChar = true; continue; }

            if (c == '{')
                openBraces = new OpenBraceNode(currentLine, i, openBraces);
            else if (c == '}' && openBraces is { } opening)
            {
                openBraces = opening.Parent;
                int openLine = opening.Line;
                int openIndex = opening.Index;
                int closeLine = currentLine;
                if (closeLine > openLine)
                    folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(checkpoints, text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }

        if (incremental)
            CommitFoldPatch(resumeCheckpoint, firstFold, _foldCheckpoints.Count, _folds.Count);
    }

    private void CommitFoldPatch(int resume, int firstFold, int checkpointEnd, int foldEnd)
    {
        ReplaceRange(_foldCheckpoints, resume + 1, checkpointEnd, _changedCheckpoints);
        ReplaceRange(_folds, firstFold, foldEnd, _changedFolds);
    }

    private static void ReplaceRange<T>(List<T> target, int start, int end, List<T> replacement)
    {
        if (end - start == replacement.Count)
        {
            for (int i = 0; i < replacement.Count; i++) target[start + i] = replacement[i];
            return;
        }

        target.RemoveRange(start, end - start);
        target.InsertRange(start, replacement);
    }

    internal int FoldLastScannedCharacters { get; private set; }

    private bool TryReuseFoldSuffix(
        int newOffset,
        int newLine,
        bool inLineComment,
        bool inBlockComment,
        bool inString,
        bool inChar,
        bool verbatim,
        bool inRawString,
        int rawQuoteCount,
        OpenBraceNode? openBraces,
        int oldSuffixStart,
        int offsetDelta,
        int resumeCheckpoint,
        int firstFold)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart) return false;

        int checkpointIndex = FindFirstFoldCheckpointAtOrAfter(oldOffset);
        if (checkpointIndex == _foldCheckpoints.Count) return false;
        FoldCheckpoint oldCheckpoint = _foldCheckpoints[checkpointIndex];
        if (oldCheckpoint.Offset != oldOffset) return false;

        var newState = new FoldParserState(
            inLineComment, inBlockComment, inString, inChar,
            verbatim, inRawString, rawQuoteCount);
        if (newState != oldCheckpoint.State)
            return false;

        int lineDelta = newLine - oldCheckpoint.Line;
        if (!FoldBraceStacksMatch(openBraces, oldCheckpoint.OpenBraces,
                oldSuffixStart, offsetDelta, lineDelta))
            return false;

        // The current checkpoint already represents the convergence point. Reuse
        // only folds that close after it; earlier folds were produced by this scan.
        int suffixFold = FindFirstFoldEndingAtOrAfter(oldOffset);
        CommitFoldPatch(resumeCheckpoint, firstFold, checkpointIndex + 1, suffixFold);
        if (offsetDelta == 0 && lineDelta == 0) return true;

        for (int i = firstFold + _changedFolds.Count; i < _folds.Count; i++)
        {
            FoldRegion fold = _folds[i];

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds[i] = new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta);
        }

        long shiftStamp = ++_foldShiftStamp;
        for (int i = resumeCheckpoint + 1 + _changedCheckpoints.Count; i < _foldCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = _foldCheckpoints[i];
            _foldCheckpoints[i] = new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftStamp));
        }

        return true;
    }

    private static bool FoldBraceStacksMatch(
        OpenBraceNode? current,
        OpenBraceNode? previous,
        int oldSuffixStart,
        int offsetDelta,
        int lineDelta)
    {
        while (current is not null && previous is not null)
        {
            int expectedIndex = previous.Index +
                (previous.Index >= oldSuffixStart ? offsetDelta : 0);
            int expectedLine = previous.Line +
                (previous.Index >= oldSuffixStart ? lineDelta : 0);

            if (current.Index != expectedIndex || current.Line != expectedLine)
                return false;

            current = current.Parent;
            previous = previous.Parent;
        }

        return current is null && previous is null;
    }

    private static OpenBraceNode? ShiftOpenBraceStack(
        OpenBraceNode? node,
        int oldSuffixStart,
        int offsetDelta,
        int lineDelta,
        long shiftStamp)
    {
        if (offsetDelta == 0 && lineDelta == 0) return node;

        // Reuse the old suffix only after the parser state and brace stack have
        // converged. Nodes created after the splice cannot occur in the retained
        // prefix. Shift each reused node once, even when thousands of checkpoints
        // share it. Earlier ancestors keep their original coordinates.
        for (OpenBraceNode? current = node; current is not null; current = current.Parent)
        {
            if (current.ShiftStamp == shiftStamp || current.Index < oldSuffixStart)
                break;

            current.Line += lineDelta;
            current.Index += offsetDelta;
            current.ShiftStamp = shiftStamp;
        }

        return node;
    }

    // An interpolated string is opaque to structural folding. Its interpolation
    // expressions can contain nested strings and comments; treating the first nested
    // quote as the end of the outer string corrupts lexical state. Verbatim strings
    // may span lines, so keep scanning until their actual closing delimiter.
    private static bool TrySkipInterpolatedString(GapTextBuffer text, int start, out int end)
    {
        end = start;
        int cursor = start;
        bool verbatim = false;

        if (text[cursor] == (char)64 && cursor + 2 < text.Length &&
            text[cursor + 1] == (char)36 && text[cursor + 2] == (char)34)
        {
            cursor += 2;
            verbatim = true;
        }
        else if (text[cursor] == (char)36)
        {
            cursor++;
            if (cursor < text.Length && text[cursor] == (char)64)
            {
                verbatim = true;
                cursor++;
            }
        }
        else
        {
            return false;
        }

        if (cursor >= text.Length || text[cursor] != (char)34)
            return false;

        int quoteCount = 1;
        while (cursor + quoteCount < text.Length && text[cursor + quoteCount] == (char)34)
            quoteCount++;
        if (quoteCount >= 3)
            return false;

        cursor++;
        while (cursor < text.Length)
        {
            char c = text[cursor];
            if (c == (char)10 && !verbatim)
                return false;

            if (c == '{')
            {
                if (cursor + 1 < text.Length && text[cursor + 1] == '{')
                {
                    cursor += 2;
                    continue;
                }
                cursor++;
                if (!SkipInterpolationExpression(text, ref cursor))
                    return false;
                continue;
            }

            if (verbatim)
            {
                if (c == (char)34 && cursor + 1 < text.Length && text[cursor + 1] == (char)34)
                {
                    cursor += 2;
                    continue;
                }
                if (c == (char)34)
                {
                    end = cursor + 1;
                    return true;
                }
            }
            else
            {
                if (c == (char)92)
                {
                    cursor += Math.Min(2, text.Length - cursor);
                    continue;
                }
                if (c == (char)34)
                {
                    end = cursor + 1;
                    return true;
                }
            }
            cursor++;
        }
        return false;
    }

    private static int FindDelimiter(GapTextBuffer text, string delimiter, int start)
    {
        for (int i = start; i <= text.Length - delimiter.Length; i++)
            if (text[i] == delimiter[0] && text.Slice(i, delimiter.Length).SequenceEqual(delimiter.AsSpan()))
                return i;
        return -1;
    }

    private static bool SkipInterpolationExpression(GapTextBuffer text, ref int cursor)
    {
        int depth = 0;
        while (cursor < text.Length)
        {
            char c = text[cursor];
            char next = cursor + 1 < text.Length ? text[cursor + 1] : (char)0;

            if (c == '/' && next == '/')
            {
                // A line comment belongs to the interpolation expression, not
                // the surrounding string. Verbatim interpolated strings may
                // continue on the next line after the comment.
                cursor += 2;
                while (cursor < text.Length && text[cursor] != (char)10)
                    cursor++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                int close = FindDelimiter(text, "*/", cursor + 2);
                if (close < 0)
                    return false;
                cursor = close + 2;
                continue;
            }

            if ((c == (char)36 || c == (char)64) &&
                TrySkipInterpolatedString(text, cursor, out int nestedInterpolatedEnd))
            {
                cursor = nestedInterpolatedEnd;
                continue;
            }

            if (c == (char)64 && next == (char)34)
            {
                cursor += 2;
                while (cursor < text.Length)
                {
                    if (text[cursor] == (char)34 && cursor + 1 < text.Length && text[cursor + 1] == (char)34)
                    {
                        cursor += 2;
                        continue;
                    }
                    if (text[cursor++] == (char)34)
                        break;
                }
                continue;
            }

            if (c == (char)34)
            {
                int quoteCount = 1;
                while (cursor + quoteCount < text.Length && text[cursor + quoteCount] == (char)34)
                    quoteCount++;
                if (quoteCount >= 3)
                {
                    string delimiter = new((char)34, quoteCount);
                    int close = FindDelimiter(text, delimiter, cursor + quoteCount);
                    if (close < 0 || text.Slice(cursor, close - cursor).IndexOf((char)10) >= 0)
                        return false;
                    cursor = close + quoteCount;
                    continue;
                }
                cursor++;
                while (cursor < text.Length)
                {
                    if (text[cursor] == (char)92)
                    {
                        cursor += Math.Min(2, text.Length - cursor);
                        continue;
                    }
                    if (text[cursor++] == (char)34)
                        break;
                }
                continue;
            }

            if (c == (char)39)
            {
                cursor++;
                while (cursor < text.Length)
                {
                    if (text[cursor] == (char)92)
                    {
                        cursor += Math.Min(2, text.Length - cursor);
                        continue;
                    }
                    if (text[cursor++] == (char)39)
                        break;
                }
                continue;
            }

            if (c == '{')
            {
                depth++;
                cursor++;
                continue;
            }
            if (c == '}')
            {
                if (depth == 0)
                {
                    cursor++;
                    return true;
                }
                depth--;
                cursor++;
                continue;
            }
            cursor++;
        }
        return false;
    }
    private static void AddFoldCheckpoint(
        List<FoldCheckpoint> checkpoints,
        int offset,
        int line,
        bool inLineComment,
        bool inBlockComment,
        bool inString,
        bool inChar,
        bool verbatim,
        bool inRawString,
        int rawQuoteCount,
        OpenBraceNode? openBraces)
    {
        checkpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private void EnsureFoldIndex()
    {
        if (!_foldIndexDirty) return;

        _foldStarts.Clear();
        _foldVisibility.Clear();
        foreach (FoldRegion fold in _folds)
        {
            _foldStarts.Add(fold.StartLine);
            if (_foldedLines.Contains(fold.StartLine))
                _foldVisibility.Add(fold.StartLine + 1, fold.EndLine);
        }

        _foldVisibility.Build();
        _foldIndexDirty = false;
    }

    private bool HasFoldStart(int line)
    {
        EnsureFoldIndex();
        return _foldStarts.Contains(line);
    }

    internal bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;
        EnsureFoldIndex();
        return _foldVisibility.IsHidden(line);
    }

    // ===== duplicate line / selection =====

    /// <summary>When true, Ctrl+D duplicates the current line or selection.</summary>
    [Styled(Category = "Editing")]
    public partial bool DuplicateLineEnabled { get; set; }
    private static bool DuplicateLineEnabledDefault => true;

    public void DuplicateLineOrSelection()
    {
        if (IsReadOnly) return;

        if (SelectionLength > 0)
        {
            string selected = SelectedText;
            int insertAt = SelectionStart + SelectionLength;
            _document.SetCaret(insertAt);
            _document.Insert(selected);
            return;
        }

        var (line, _) = _document.ToPosition(CaretIndex);
        int start = _document.FromPosition(line, 0);
        int end = line + 1 < _document.LineCount
            ? _document.FromPosition(line + 1, 0)
            : _document.Buffer.Length;
        string slice = _document.Buffer.Substring(start, end - start);
        if (!slice.EndsWith('\n'))
            slice += "\n";
        _document.SetCaret(end);
        _document.Insert(slice);
    }

    // ===== occurrences =====

    [Styled(Category = "Search")]
    public partial Color OccurrenceBrush { get; set; }
    private static Color OccurrenceBrushDefault => new(120, 255, 213, 79);

    [Styled(Category = "Selection")]
    public partial Color SelectionBrush { get; set; }
    private static Color SelectionBrushDefault => new(100, 0, 120, 215);

    /// <summary>Highlight every occurrence of <paramref name="term"/> (case-sensitive).</summary>
    public void HighlightOccurrences(string? term)
    {
        _explicitOccurrenceTerm = string.IsNullOrEmpty(term) ? null : term;
        _occurrenceTerm = _explicitOccurrenceTerm;
        InvalidateVisual();
    }

    private void UpdateOccurrencesFromSelection()
    {
        // The selection temporarily overrides an explicit search. Clearing it
        // should never leave the last selected word highlighted by accident.
        _occurrenceTerm = _explicitOccurrenceTerm;
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
                _occurrenceTerm = term;
        }
    }

    // ===== completion =====

    /// <summary>Produces completion items for the prefix under the caret.
    /// Default: keyword lexemes from <see cref="SyntaxRules"/> that start with the prefix.</summary>
    public Func<string, IEnumerable<string>>? CompletionProvider { get; set; }

    [Styled(Category = "Completion")]
    public partial bool IsCompletionEnabled { get; set; }
    private static bool IsCompletionEnabledDefault => true;

    public void CloseCompletion()
    {
        _completionOpen = false;
        _completionIndex = -1;
        _completionItems.Clear();
        InvalidateVisual();
    }

    private void TryOpenCompletion()
    {
        if (!IsCompletionEnabled || IsReadOnly) return;

        string prefix = PrefixAtCaret();
        if (prefix.Length == 0)
        {
            CloseCompletion();
            return;
        }

        IEnumerable<string> source = CompletionProvider?.Invoke(prefix)
            ?? DefaultKeywordCompletions(prefix);

        _completionItems.Clear();
        _completionItems.AddRange(source.Distinct().OrderBy(s => s).Take(30));
        _completionPrefix = prefix;
        _completionOpen = _completionItems.Count > 0;
        _completionIndex = _completionOpen ? 0 : -1;
        InvalidateVisual();
    }

    private IEnumerable<string> DefaultKeywordCompletions(string prefix) =>
        // TryOpenCompletion already removes duplicates after filtering. Doing
        // so before matching builds a set of every keyword on each keystroke.
        _syntaxRules?.Keywords.Select(rule => rule.Lexeme)
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        var text = _document.Buffer;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text.Substring(i, CaretIndex - i);
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

        // Completion can remain open while host state changes. Re-check the
        // editing policy at acceptance time, not only when the list is opened.
        if (IsReadOnly || !IsCompletionEnabled || !IsEnabled)
        {
            CloseCompletion();
            return;
        }

        string item = _completionItems[_completionIndex];
        int start = CaretIndex - _completionPrefix.Length;
        _document.SetCaret(start);
        _document.SetCaret(CaretIndex + _completionPrefix.Length, extendSelection: true);
        _document.Insert(item);
        CloseCompletion();
    }

    // ===== editing =====

    protected override void OnTextInput(char c)
    {
        if (IsReadOnly || (char.IsControl(c) && c is not '\n' and not '\t')) return;
        if (c == '\r') c = '\n';
        _document.Insert(c.ToString());
        ResetCaretBlink();
        if (char.IsLetterOrDigit(c) || c == '_')
            TryOpenCompletion();
        else
            CloseCompletion();
    }


    /// <inheritdoc cref="TextDocument.UndoLimit"/>
    public int UndoLimit
    {
        get => _document.UndoLimit;
        set => _document.UndoLimit = value;
    }

    /// <inheritdoc cref="TextDocument.UndoTextByteLimit"/>
    public long UndoTextByteLimit
    {
        get => _document.UndoTextByteLimit;
        set => _document.UndoTextByteLimit = value;
    }

    /// <summary>Whether <see cref="Undo"/> has an edit to take back.</summary>
    public bool CanUndo => _document.CanUndo && !IsReadOnly;

    /// <summary>Whether <see cref="Redo"/> has an edit to bring back.</summary>
    public bool CanRedo => _document.CanRedo && !IsReadOnly;

    /// <summary>Take back the last edit. Ctrl+Z.</summary>
    public void Undo()
    {
        if (!IsReadOnly) _document.Undo();
    }

    /// <summary>Bring back the last undone edit. Ctrl+Y or Ctrl+Shift+Z.</summary>
    public void Redo()
    {
        if (!IsReadOnly) _document.Redo();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (IsComposing)
        {
            e.Handled = true;
            return;
        }

        bool ctrl = e.Modifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.Modifiers.HasFlag(KeyModifiers.Shift);

        if (_completionOpen)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    CloseCompletion();
                    e.Handled = true;
                    return;
                case Key.Up:
                    _completionIndex = Math.Max(0, _completionIndex - 1);
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                case Key.Down:
                    _completionIndex = Math.Min(_completionItems.Count - 1, _completionIndex + 1);
                    InvalidateVisual();
                    e.Handled = true;
                    return;
                case Key.Tab:
                case Key.Enter:
                    AcceptCompletion();
                    e.Handled = true;
                    return;
            }
        }

        switch (e.Key)
        {
            case Key.D when ctrl && DuplicateLineEnabled && !IsReadOnly:
                DuplicateLineOrSelection();
                e.Handled = true;
                break;
            case Key.Space when ctrl && IsCompletionEnabled:
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Backspace when !IsReadOnly:
                if (ctrl) _document.DeleteWord(backward: true);
                else _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                if (ctrl) _document.DeleteWord(backward: false);
                else _document.Delete();
                e.Handled = true;
                break;
            case Key.Left when ctrl:
                _document.MoveWordLeft(shift); e.Handled = true; break;
            case Key.Right when ctrl:
                _document.MoveWordRight(shift); e.Handled = true; break;
            case Key.Left:
                _document.MoveLeft(shift); CloseCompletion(); e.Handled = true; break;
            case Key.Right:
                _document.MoveRight(shift); CloseCompletion(); e.Handled = true; break;
            case Key.Up:
                _document.MoveVertical(-1, shift); CloseCompletion(); e.Handled = true; break;
            case Key.Down:
                _document.MoveVertical(1, shift); CloseCompletion(); e.Handled = true; break;
            case Key.Home when ctrl:
                _document.SetCaret(0, shift); e.Handled = true; break;
            case Key.End when ctrl:
                _document.SetCaret(_document.Buffer.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                CopySelection();
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                CutSelection();
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                Paste();
                e.Handled = true; break;
            case Key.Z when ctrl && shift && !IsReadOnly:
                Redo(); e.Handled = true; break;
            case Key.Z when ctrl && !IsReadOnly:
                Undo(); e.Handled = true; break;
            case Key.Y when ctrl && !IsReadOnly:
                Redo(); e.Handled = true; break;
            case Key.Enter when !IsReadOnly:
                OnTextInput('\n'); e.Handled = true; break;
            case Key.Tab when !IsReadOnly && !_completionOpen:
                _document.Insert("    "); e.Handled = true; break;
        }
    }

    // ===== pointer =====
    // Mouse Location is in form coordinates (see TextBox.IndexFromPoint).

    private Point ToLocal(Point absolute)
    {
        Point origin = GetAbsolutePosition();
        return new Point(absolute.X - origin.X, absolute.Y - origin.Y);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.Button != MouseButton.Left) return;
        Focus();
        ClearComposition();

        Point local = ToLocal(e.Location);
        float gutter = ShowLineNumbers || IsFoldingEnabled ? GutterWidth : 0;

        if (gutter > 0 && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);

            // The fold control is a separate hit target. Handle it before the
            // line-number selection so clicking the disclosure triangle never
            // changes the text selection or caret.
            if (IsFoldingEnabled && local.X < Math.Min(gutter, Math.Max(18, GutterWidth * 0.4f)) &&
                HasFoldStart(line))
            {
                ToggleFold(line);
                e.Handled = true;
                return;
            }

            if (!ShowLineNumbers)
            {
                e.Handled = true;
                return;
            }

            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.LineCount
                ? _document.FromPosition(line + 1, 0)
                : _document.Buffer.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    private bool IsFoldMarkerAt(Point absolute)
    {
        if (!IsFoldingEnabled) return false;

        Point local = ToLocal(absolute);
        float gutter = ShowLineNumbers || IsFoldingEnabled ? GutterWidth : 0;
        float hitWidth = Math.Min(gutter, Math.Max(18, GutterWidth * 0.4f));

        if (local.X < 0 || local.X >= hitWidth || local.Y < 0 || local.Y >= LocalBounds.Height)
            return false;

        int line = LineAtLocalY(local.Y);
        return HasFoldStart(line);
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        Cursor = IsFoldMarkerAt(e.Location) ? CursorKind.Hand : CursorKind.IBeam;

        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseExit(MouseMoveEventArgs e)
    {
        Cursor = CursorKind.IBeam;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnPointerCanceled(PointerCancelEventArgs e)
    {
        base.OnPointerCanceled(e);
        _dragging = false;
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    internal int VisibleLinesBefore(int line)
    {
        if (_foldedLines.Count == 0 || !IsFoldingEnabled) return line;
        EnsureFoldIndex();
        return _foldVisibility.VisibleBefore(line);
    }

    internal int VisualToDocumentLine(int visualIndex)
    {
        int lineCount = _document.LineCount;
        if (_foldedLines.Count == 0 || !IsFoldingEnabled)
            return Math.Min(visualIndex, lineCount - 1);

        EnsureFoldIndex();
        int visibleCount = _foldVisibility.VisibleBefore(lineCount);
        return _foldVisibility.ToDocumentLine(Math.Min(visualIndex, visibleCount - 1));
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers || IsFoldingEnabled ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.LineCount ? _document.GetLineText(line) : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Buffer.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = VisibleLinesBefore(_document.LineCount);
        float content = visible * lineHeight + Padding.Vertical;
        return Math.Max(0, content - LocalBounds.Height);
    }


    /// <summary>The wheel scrolls by lines. At either end it goes on to the panel
    /// around the field, as it does from a list and from <see cref="TextBox"/>.</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Handled) return;

        float before = _scrollY;
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float step = 3 * lineHeight;
        float next = _scrollY - e.Delta / 120f * step;
        float max = MaxScrollY();
        _scrollY = Math.Clamp(next, 0, max);

        if (Math.Abs(before - _scrollY) > 0.01f)
        {
            e.Handled = true;
            InvalidateVisual();
        }
    }

    // ===== drawing =====

    /// <summary>Text colour for the dark editor surface. A theme may have forced
    /// <see cref="UIElement.TextColor"/> to a near-black <c>c.Text</c>; on this
    /// control that is unreadable, so fall back to the editor default.</summary>
    private Color ResolveEditorTextColor()
    {
        Color c = TextColor;
        int y = (c.R * 299 + c.G * 587 + c.B * 114) / 1000;
        return y < 80 ? new Color(255, 212, 212, 212) : c;
    }


    protected override void DrawContent(Graphics g)
    {
        Rectangle bounds = LocalBounds;
        float gutter = ShowLineNumbers || IsFoldingEnabled ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        int lineCount = _document.LineCount;
        Color textColor = ResolveEditorTextColor();

        if (gutter > 0)
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        int visibleCount = VisibleLinesBefore(lineCount);
        // Collapsing a large block or resizing can leave the old scroll offset
        // past the end. Clamp before calculating the visible row interval.
        _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, visibleCount * lineHeight + Padding.Vertical - bounds.Height));
        float originY = Padding.Top - _scrollY;
        int first = Math.Clamp((int)Math.Ceiling(-originY / lineHeight) - 1, 0, visibleCount);
        int last = Math.Clamp((int)Math.Floor((bounds.Height - originY) / lineHeight), -1, visibleCount - 1);
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lineCount)) + 1);

        LastDrawnLineCount = 0;
        for (int visual = first; visual <= last; visual++)
        {
            int line = VisualToDocumentLine(visual);
            float y = originY + visual * lineHeight;
            int lineStart = _document.FromPosition(line, 0);
            string lineText = _document.GetLineText(line);
            int lineLen = lineText.Length;

            DrawLineHighlights(g, lineStart, lineLen, lineText, gutter + Padding.Left, y, lineHeight, font);

            // syntax-coloured runs
            DrawSyntaxLine(g, lineStart, lineLen, lineText, gutter + Padding.Left, y, lineHeight, font, textColor);
            LastDrawnLineCount++;
        }

        g.Restore();

        // Line numbers and fold markers have their own viewport. Partially
        // visible rows must not paint outside the editor when it scrolls.
        if (gutter > 0)
        {
            g.Save();
            g.ClipRect(new Rectangle(0, 0, Math.Min(gutter, bounds.Width), bounds.Height));
            for (int visual = first; visual <= last; visual++)
            {
                int line = VisualToDocumentLine(visual);
                float y = originY + visual * lineHeight;
                if (ShowLineNumbers)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);
                }

                if (IsFoldingEnabled && HasFoldStart(line))
                {
                    // Draw a disclosure triangle rather than a text glyph:
                    // its shape and alignment must not depend on the font.
                    float centerY = y + lineHeight * 0.5f;
                    ReadOnlySpan<Point> marker = _foldedLines.Contains(line)
                        ? [new Point(5, centerY - 4), new Point(5, centerY + 4), new Point(11, centerY)]
                        : [new Point(4, centerY - 2.5f), new Point(12, centerY - 2.5f), new Point(8, centerY + 3.5f)];
                    g.FillPolygon(marker, LineNumberColor);
                }
            }
            g.Restore();
        }

        if (IsFocused && (IsComposing || (CaretVisible && SelectionLength == 0)))
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    internal int LastDrawnLineCount { get; private set; }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, string lineText, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen == 0 || (SelectionLength == 0 && string.IsNullOrEmpty(_occurrenceTerm))) return;
        // Only shape a highlight when this particular line has a visible match.
        TextLineLayout? layout = null;

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
                layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
                foreach ((float left, float right) in layout.SelectionBounds(from, to))
                    g.FillRectangle(new Rectangle(x0 + left, y, Math.Max(1, right - left), lineHeight), SelectionBrush);
            }
        }

        if (_occurrenceTerm is { Length: > 0 } term)
        {
            int idx = 0;
            while ((idx = lineText.IndexOf(term, idx, StringComparison.Ordinal)) >= 0)
            {
                int abs = lineStart + idx;
                if (!(abs >= selA && abs < selB))
                {
                    layout ??= TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
                    foreach ((float left, float right) in layout.SelectionBounds(idx, idx + term.Length))
                        g.FillRectangle(new Rectangle(x0 + left, y, Math.Max(1, right - left), lineHeight), OccurrenceBrush);
                }
                idx += term.Length;
            }
        }
    }

    private void DrawSyntaxLine(
        Graphics g, int lineStart, int lineLen, string lineText,
        float x, float y, float lineHeight, Font font, Color defaultColor)
    {
        if (lineLen == 0) return;

        // Keep a single font for the line so measure, hit-test and draw share the same advances.
        // Syntax only changes colour (TextBox lays out one font per row for the same reason).
        if (_tokenizer is null)
        {
            g.DrawText(lineText, new Point(x, y), defaultColor, font);
            return;
        }

        // Tokens are sorted and non-overlapping. Walk only the ranges that touch this
        // line instead of asking StyleAt for every character on every repaint.
        IReadOnlyList<SyntaxToken> tokens = _tokenizer.Tokens;
        int low = 0;
        int high = tokens.Count;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (tokens[middle].End <= lineStart)
                low = middle + 1;
            else
                high = middle;
        }

        Color plainColor = _tokenizer.Rules.DefaultStyle?.Foreground ?? defaultColor;
        int lineEnd = lineStart + lineLen;
        int cursor = lineStart;
        var runs = new List<TextRun>();

        void AddRun(int start, int end, Color color)
        {
            if (end <= start) return;

            runs.Add(new TextRun(lineText.Substring(start - lineStart, end - start))
            {
                Font = font,
                Color = color,
            });
        }

        for (int i = low; i < tokens.Count; i++)
        {
            SyntaxToken token = tokens[i];
            if (token.Start >= lineEnd) break;

            int start = Math.Max(cursor, token.Start);
            int end = Math.Min(lineEnd, token.End);
            if (start > cursor)
                AddRun(cursor, start, plainColor);

            if (end > start)
            {
                AddRun(start, end, token.Style.Foreground ?? defaultColor);
                cursor = end;
            }
        }

        if (cursor < lineEnd)
            AddRun(cursor, lineEnd, plainColor);

        if (runs.Count > 0)
            g.DrawRuns(runs, new Rectangle(x, y, Math.Max(1, LocalBounds.Width), lineHeight),
                font, defaultColor, HorizontalContentAlignment.Left, VerticalContentAlignment.Top);
    }

    private void DrawCaret(Graphics g, float gutter, Font font, float lineHeight)
    {
        var (line, col) = _document.ToPosition(IsComposing ? SelectionStart : CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = VisibleLinesBefore(line);

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.LineCount ? _document.GetLineText(line) : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
            g.FillRectangle(new Rectangle(x, y, compW, lineHeight), Background);
            g.DrawText(_composition, new Point(x, y), caretColor, font);
            g.DrawRectangle(new Rectangle(x, y + lineHeight - 2, Math.Max(2, compW), 1), caretColor, 1);
            int cc = Math.Min(_compositionCursor, _composition.Length);
            x += TextMeasurer.Current.MeasureTextWidth(_composition, cc, font);
        }

        g.FillRectangle(new Rectangle(x, y, 1, lineHeight), caretColor);

        if (IsFocused)
            ReportTextInputArea(new Rectangle(x, y, 1, lineHeight));
    }

    private void DrawCompletion(Graphics g, float gutter, Font font, float lineHeight)
    {
        var (line, col) = _document.ToPosition(CaretIndex);
        int visualLine = VisibleLinesBefore(line);

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Buffer, lineStart, col, font);

        float width = 220;
        float height = Math.Min(8, _completionItems.Count) * lineHeight + 4;
        var box = new Rectangle(x, y, width, height);
        g.FillRectangle(box, new Color(255, 45, 45, 48));
        g.DrawRectangle(box, new Color(255, 70, 70, 70), 1);

        for (int i = 0; i < _completionItems.Count && i < 8; i++)
        {
            float iy = y + 2 + i * lineHeight;
            if (i == _completionIndex)
                g.FillRectangle(new Rectangle(x + 1, iy, width - 2, lineHeight), new Color(255, 0, 122, 204));
            g.DrawText(_completionItems[i], new Point(x + 6, iy), TextColor, font);
        }
    }

    private static float Measure(GapTextBuffer text, int start, int length, Font font)
    {
        if (length <= 0 || start >= text.Length) return 0;
        length = Math.Min(length, text.Length - start);
        // Prefix width of the line segment — same basis TextBox uses via LayOutLine
        string piece = text.Substring(start, length);
        return TextMeasurer.Current.MeasureTextWidth(piece, piece.Length, font);
    }

    private void EnsureCaretVisible()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        var (line, _) = _document.ToPosition(CaretIndex);
        int visual = VisibleLinesBefore(line);

        float caretY = visual * lineHeight;
        float view = Math.Max(0, LocalBounds.Height);
        if (caretY < _scrollY) _scrollY = caretY;
        else if (caretY + lineHeight > _scrollY + view) _scrollY = caretY + lineHeight - view;
        _scrollY = Math.Max(0, _scrollY);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(availableSize.Width, 400), Math.Min(availableSize.Height, 240));

    private readonly record struct FoldRegion(int StartLine, int EndLine, int StartIndex, int EndIndex);

    private readonly record struct FoldParserState(
        bool InLineComment,
        bool InBlockComment,
        bool InString,
        bool InChar,
        bool Verbatim,
        bool InRawString,
        int RawQuoteCount);

    private readonly record struct FoldCheckpoint(
        int Offset,
        int Line,
        FoldParserState State,
        OpenBraceNode? OpenBraces);

    private sealed class OpenBraceNode(int line, int index, OpenBraceNode? parent)
    {
        internal int Line { get; set; } = line;
        internal int Index { get; set; } = index;
        internal OpenBraceNode? Parent { get; } = parent;
        internal long ShiftStamp { get; set; }
    }
    /// <inheritdoc />
    protected override List<MenuItem>? GetDefaultContextMenu()
    {
        if (!IsEnabled) return null;

        bool selection = SelectionLength > 0;
        bool editable = !IsReadOnly;

        return
        [
            Command(ZfText.Undo, CanUndo, Undo, Key.Z),
            Command(ZfText.Redo, CanRedo, Redo, Key.Y),
            MenuItem.Separator,
            Command(ZfText.Cut, editable && selection, CutSelection, Key.X),
            Command(ZfText.Copy, selection, CopySelection, Key.C),
            Command(ZfText.Paste, editable, Paste, Key.V),
            MenuItem.Separator,
            Command(ZfText.SelectAll, _document.Buffer.Length > 0, () => _document.SelectAll(), Key.A),
        ];

        static MenuItem Command(TextKey caption, bool enabled, Action run, Key key, KeyModifiers modifiers = KeyModifiers.Control)
        {
            var item = new MenuItem
            {
                Text = Localization.Get(caption),
                IsEnabled = enabled,
                InputGestureText = new KeyGesture(key, modifiers).ToString(),
            };
            item.Click += (_, _) => run();
            return item;
        }
    }

    private void CopySelection()
    {
        if (SelectionLength > 0)
            Clipboard.Current.SetText(SelectedText);
    }

    private void CutSelection()
    {
        if (IsReadOnly || SelectionLength == 0) return;
        if (Clipboard.TrySetText(SelectedText))
            _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
