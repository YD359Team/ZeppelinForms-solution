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
    private readonly List<FoldCheckpoint> _foldCheckpoints = [];
    private HashSet<int>? _pendingFoldAnchors;
    private readonly List<string> _completionItems = [];
    private int _completionIndex = -1;
    private bool _completionOpen;
    private string _completionPrefix = string.Empty;
#pragma warning disable CS0414
    private int _occurrenceStart = -1;
    private int _occurrenceLength;
#pragma warning restore CS0414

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
                NotifyBoundValueChanged(TextProperty, _document.Text);
            TextChanged?.Invoke(this, EventArgs.Empty);
            UpdateOccurrencesFromSelection();
            InvalidateVisual();
        };
        _document.CaretMoved += (_, _) =>
        {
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

        // composition replaces the selection, as typing does
        if (text.Length > 0 && !IsComposing && SelectionLength > 0)
            DeleteSelectionForComposition();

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

    private void DeleteSelectionForComposition()
    {
        if (SelectionLength <= 0) return;
        _document.DeleteSelection();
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

    private void Retokenize() => _tokenizer?.Retokenize(_document.Text);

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
        if (!_foldedLines.Remove(lineStart))
            _foldedLines.Add(lineStart);
        InvalidateVisual();
    }

    public void ExpandAllFolds()
    {
        _foldedLines.Clear();
        InvalidateVisual();
    }

    private void OnDocumentEditApplied(int position, int removedLength, int insertedLength)
    {
        // Preserve folds by the opening brace's character offset, not its old line.
        // Line numbers are unstable when text is inserted or removed above a region.
        int removedEnd = position + removedLength;
        int offsetDelta = insertedLength - removedLength;
        var anchors = new HashSet<int>();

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

        _pendingFoldAnchors = anchors;
        _tokenizer?.ApplyEdit(_document.Text, position, removedLength, insertedLength);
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

    private void RebuildFolds() => RebuildFoldsFrom(0, 0, default, null);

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
        int suffixCheckpointIndex = FindFirstFoldCheckpointAtOrAfter(oldSuffixStart);
        FoldCheckpoint[] oldSuffixCheckpoints = _foldCheckpoints
            .GetRange(suffixCheckpointIndex, _foldCheckpoints.Count - suffixCheckpointIndex)
            .ToArray();

        // Folds are appended when their closing brace is parsed, so EndIndex is
        // monotonically increasing. Binary search avoids scanning the whole list.
        int suffixFoldIndex = FindFirstFoldEndingAtOrAfter(oldSuffixStart);
        FoldRegion[] oldSuffixFolds = _folds
            .GetRange(suffixFoldIndex, _folds.Count - suffixFoldIndex)
            .ToArray();

        int affectedFoldIndex = FindFirstFoldEndingAtOrAfter(checkpoint.Offset);
        if (affectedFoldIndex < _folds.Count)
            _folds.RemoveRange(affectedFoldIndex, _folds.Count - affectedFoldIndex);
        if (_foldCheckpoints.Count > checkpointIndex + 1)
            _foldCheckpoints.RemoveRange(checkpointIndex + 1, _foldCheckpoints.Count - checkpointIndex - 1);

        RebuildFoldsFrom(
            checkpoint.Offset,
            checkpoint.Line,
            checkpoint.State,
            checkpoint.OpenBraces,
            oldSuffixStart,
            newSuffixStart,
            offsetDelta,
            oldSuffixCheckpoints,
            oldSuffixFolds);
    }

    private void RebuildFoldsFrom(
        int startOffset,
        int startLine,
        FoldParserState initialState,
        OpenBraceNode? initialOpenBraces,
        int oldSuffixStart = int.MaxValue,
        int newSuffixStart = int.MaxValue,
        int offsetDelta = 0,
        FoldCheckpoint[]? oldSuffixCheckpoints = null,
        FoldRegion[]? oldSuffixFolds = null)
    {
        if (startOffset == 0)
        {
            _folds.Clear();
            _foldCheckpoints.Clear();
        }

        // Structural folds come from braces in the text, not from highlight BlockRules
        // (strings/comments also contain braces that must be ignored).
        string text = _document.Text;
        OpenBraceNode? openBraces = initialOpenBraces;

        bool inLineComment = initialState.InLineComment;
        bool inBlockComment = initialState.InBlockComment;
        bool inString = initialState.InString;
        bool inChar = initialState.InChar;
        bool verbatim = initialState.Verbatim;
        bool inRawString = initialState.InRawString;
        int rawQuoteCount = initialState.RawQuoteCount;
        int currentLine = startLine;

        if (_foldCheckpoints.Count == 0)
            AddFoldCheckpoint(startOffset, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);

        FoldLastScannedCharacters = 0;
        for (int i = startOffset; i < text.Length; i++)
        {
            // The previous iteration has fully processed the line break. Capture
            // state at the next line's first character before reading that line.
            if (i > startOffset && text[i - 1] == '\n')
            {
                currentLine++;
                AddFoldCheckpoint(i, currentLine, inLineComment, inBlockComment,
                    inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);

                if (oldSuffixCheckpoints is not null &&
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
                        oldSuffixCheckpoints,
                        oldSuffixFolds!))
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

            if ((c == '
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    // A single-line interpolated string is opaque to structural folding. Its
    // interpolation expressions can contain nested strings and comments; treating
    // the first nested quote as the end of the outer string corrupts lexical state.
    // Multiline strings stay in the checkpointed scanner so edits can resume inside them.
    private static bool TrySkipSingleLineInterpolatedString(string text, int start, out int end)
    {
        end = start;
        int cursor = start;
        int dollarCount = 0;
        bool verbatim = false;

        if (text[cursor] == '@' && cursor + 2 < text.Length &&
            text[cursor + 1] == '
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') && TrySkipSingleLineInterpolatedString(text, i, out int interpolatedEnd))
            {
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 && text[cursor + 2] == '"')
        {
            cursor += 2;
            dollarCount = 1;
            verbatim = true;
        }
        else if (text[cursor] == '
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') && TrySkipSingleLineInterpolatedString(text, i, out int interpolatedEnd))
            {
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
)
        {
            while (cursor < text.Length && text[cursor] == '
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') && TrySkipSingleLineInterpolatedString(text, i, out int interpolatedEnd))
            {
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
)
            {
                dollarCount++;
                cursor++;
            }

            if (cursor < text.Length && text[cursor] == '@')
            {
                verbatim = true;
                cursor++;
            }
        }
        else
        {
            return false;
        }

        if (dollarCount != 1 || cursor >= text.Length || text[cursor] != '"')
            return false;

        int quoteCount = 1;
        while (cursor + quoteCount < text.Length && text[cursor + quoteCount] == '"')
            quoteCount++;
        if (quoteCount >= 3)
            return false;

        cursor++;
        while (cursor < text.Length)
        {
            char c = text[cursor];
            if (c == '\n')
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
                if (c == '"' && cursor + 1 < text.Length && text[cursor + 1] == '"')
                {
                    cursor += 2;
                    continue;
                }
                if (c == '"')
                {
                    end = cursor + 1;
                    return true;
                }
            }
            else
            {
                if (c == '\\')
                {
                    cursor += Math.Min(2, text.Length - cursor);
                    continue;
                }
                if (c == '"')
                {
                    end = cursor + 1;
                    return true;
                }
            }

            cursor++;
        }

        return false;
    }

    private static bool SkipInterpolationExpression(string text, ref int cursor)
    {
        int depth = 0;
        while (cursor < text.Length)
        {
            char c = text[cursor];
            char next = cursor + 1 < text.Length ? text[cursor + 1] : '\0';

            if (c == '/' && next == '/')
            {
                int lineEnd = text.IndexOf('\n', cursor + 2);
                if (lineEnd < 0)
                    return false;
                cursor = lineEnd + 1;
                continue;
            }

            if (c == '/' && next == '*')
            {
                int close = text.IndexOf("*/", cursor + 2, StringComparison.Ordinal);
                if (close < 0)
                    return false;
                cursor = close + 2;
                continue;
            }

            if ((c == '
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') && TrySkipSingleLineInterpolatedString(text, i, out int interpolatedEnd))
            {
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') &&
                TrySkipSingleLineInterpolatedString(text, cursor, out int nestedInterpolatedEnd))
            {
                cursor = nestedInterpolatedEnd;
                continue;
            }

            if (c == '@' && next == '"')
            {
                cursor += 2;
                while (cursor < text.Length)
                {
                    if (text[cursor] == '"' && cursor + 1 < text.Length && text[cursor + 1] == '"')
                    {
                        cursor += 2;
                        continue;
                    }
                    if (text[cursor++] == '"')
                        break;
                }
                continue;
            }

            if (c == '"')
            {
                int quoteCount = 1;
                while (cursor + quoteCount < text.Length && text[cursor + quoteCount] == '"')
                    quoteCount++;
                if (quoteCount >= 3)
                {
                    string delimiter = new('"', quoteCount);
                    int close = text.IndexOf(delimiter, cursor + quoteCount, StringComparison.Ordinal);
                    if (close < 0 || text.AsSpan(cursor, close - cursor).IndexOf('\n') >= 0)
                        return false;
                    cursor = close + quoteCount;
                    continue;
                }

                cursor++;
                while (cursor < text.Length)
                {
                    if (text[cursor] == '\\')
                    {
                        cursor += Math.Min(2, text.Length - cursor);
                        continue;
                    }
                    if (text[cursor++] == '"')
                        break;
                }
                continue;
            }

            if (c == '\'')
            {
                cursor++;
                while (cursor < text.Length)
                {
                    if (text[cursor] == '\\')
                    {
                        cursor += Math.Min(2, text.Length - cursor);
                        continue;
                    }
                    if (text[cursor++] == '\'')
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

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
 || c == '@') && TrySkipSingleLineInterpolatedString(text, i, out int interpolatedEnd))
            {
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
                    _folds.Add(new FoldRegion(openLine, closeLine, openIndex, i));
            }
        }

        if (text.Length > startOffset && text[^1] == '\n')
        {
            currentLine++;
            AddFoldCheckpoint(text.Length, currentLine, inLineComment, inBlockComment,
                inString, inChar, verbatim, inRawString, rawQuoteCount, openBraces);
        }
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
        IReadOnlyList<FoldCheckpoint> oldSuffixCheckpoints,
        IReadOnlyList<FoldRegion> oldSuffixFolds)
    {
        int oldOffset = newOffset - offsetDelta;
        if (oldOffset < oldSuffixStart)
            return false;

        int low = 0;
        int high = oldSuffixCheckpoints.Count - 1;
        int checkpointIndex = -1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int candidateOffset = oldSuffixCheckpoints[middle].Offset;
            if (candidateOffset == oldOffset)
            {
                checkpointIndex = middle;
                break;
            }

            if (candidateOffset < oldOffset)
                low = middle + 1;
            else
                high = middle - 1;
        }

        if (checkpointIndex < 0)
            return false;

        FoldCheckpoint oldCheckpoint = oldSuffixCheckpoints[checkpointIndex];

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
        foreach (FoldRegion fold in oldSuffixFolds)
        {
            if (fold.EndIndex < oldOffset)
                continue;

            bool startsInSuffix = fold.StartIndex >= oldSuffixStart;
            _folds.Add(new FoldRegion(
                fold.StartLine + (startsInSuffix ? lineDelta : 0),
                fold.EndLine + lineDelta,
                fold.StartIndex + (startsInSuffix ? offsetDelta : 0),
                fold.EndIndex + offsetDelta));
        }

        var shiftedBraceNodes = new Dictionary<OpenBraceNode, OpenBraceNode>(ReferenceEqualityComparer.Instance);
        for (int i = checkpointIndex + 1; i < oldSuffixCheckpoints.Count; i++)
        {
            FoldCheckpoint oldCheckpointAfter = oldSuffixCheckpoints[i];
            _foldCheckpoints.Add(new FoldCheckpoint(
                oldCheckpointAfter.Offset + offsetDelta,
                oldCheckpointAfter.Line + lineDelta,
                oldCheckpointAfter.State,
                ShiftOpenBraceStack(
                    oldCheckpointAfter.OpenBraces,
                    oldSuffixStart,
                    offsetDelta,
                    lineDelta,
                    shiftedBraceNodes)));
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
        Dictionary<OpenBraceNode, OpenBraceNode> shiftedNodes)
    {
        if (node is null)
            return null;

        if (shiftedNodes.TryGetValue(node, out OpenBraceNode cached))
            return cached;

        var path = new List<OpenBraceNode>();
        OpenBraceNode? current = node;
        while (current is not null && !shiftedNodes.ContainsKey(current))
        {
            path.Add(current);
            current = current.Parent;
        }

        OpenBraceNode? parent = current is null ? null : shiftedNodes[current];
        for (int i = path.Count - 1; i >= 0; i--)
        {
            OpenBraceNode item = path[i];
            bool startsInSuffix = item.Index >= oldSuffixStart;
            parent = new OpenBraceNode(
                item.Line + (startsInSuffix ? lineDelta : 0),
                item.Index + (startsInSuffix ? offsetDelta : 0),
                parent);
            shiftedNodes[item] = parent;
        }

        return parent;
    }

    private void AddFoldCheckpoint(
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
        _foldCheckpoints.Add(new FoldCheckpoint(
            offset,
            line,
            new FoldParserState(inLineComment, inBlockComment, inString, inChar,
                verbatim, inRawString, rawQuoteCount),
            openBraces));
    }

    internal IReadOnlyList<(int StartLine, int EndLine)> FoldRegions =>
        _folds.Select(fold => (fold.StartLine, fold.EndLine)).ToArray();

    private bool IsLineHidden(int line)
    {
        if (!IsFoldingEnabled || _foldedLines.Count == 0) return false;

        foreach (FoldRegion fold in _folds)
        {
            if (_foldedLines.Contains(fold.StartLine) &&
                line > fold.StartLine && line <= fold.EndLine)
                return true;
        }
        return false;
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
        int end = line + 1 < _document.Lines.Length
            ? _document.FromPosition(line + 1, 0)
            : _document.Text.Length;
        string slice = _document.Text[start..end];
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
        if (string.IsNullOrEmpty(term))
        {
            _occurrenceTerm = null;
            _occurrenceStart = -1;
            _occurrenceLength = 0;
        }
        else
        {
            _occurrenceStart = 0; // flag: search whole text
            _occurrenceLength = term.Length;
            _occurrenceTerm = term;
        }
        InvalidateVisual();
    }

    private string? _occurrenceTerm;

    private void UpdateOccurrencesFromSelection()
    {
        if (SelectionLength is > 0 and < 64)
        {
            string term = SelectedText;
            if (!term.Contains('\n') && !string.IsNullOrWhiteSpace(term))
            {
                _occurrenceTerm = term;
                _occurrenceLength = term.Length;
                _occurrenceStart = 0;
                return;
            }
        }
        // keep explicit HighlightOccurrences term if selection is empty
        if (SelectionLength == 0 && _occurrenceTerm is not null)
            return;
        if (SelectionLength == 0)
        {
            _occurrenceTerm = null;
            _occurrenceLength = 0;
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
        _syntaxRules?.KeywordLexemes
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ?? [];

    private string PrefixAtCaret()
    {
        string text = _document.Text;
        int i = CaretIndex;
        while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
            i--;
        return text[i..CaretIndex];
    }

    private void AcceptCompletion()
    {
        if (!_completionOpen || _completionIndex < 0 || _completionIndex >= _completionItems.Count)
            return;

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
                _document.Backspace();
                TryOpenCompletion();
                e.Handled = true;
                break;
            case Key.Delete when !IsReadOnly:
                _document.Delete();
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
                _document.SetCaret(_document.Text.Length, shift); e.Handled = true; break;
            case Key.Home:
                _document.MoveToLineStart(shift); e.Handled = true; break;
            case Key.End:
                _document.MoveToLineEnd(shift); e.Handled = true; break;
            case Key.A when ctrl:
                _document.SelectAll(); e.Handled = true; break;
            case Key.C when ctrl:
                if (SelectionLength > 0) Clipboard.Current.SetText(SelectedText);
                e.Handled = true; break;
            case Key.X when ctrl && !IsReadOnly:
                if (SelectionLength > 0)
                {
                    Clipboard.Current.SetText(SelectedText);
                    _document.DeleteSelection();
                }
                e.Handled = true; break;
            case Key.V when ctrl && !IsReadOnly:
                if (Clipboard.Current.GetText() is { Length: > 0 } paste)
                    _document.Insert(paste);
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        if (ShowLineNumbers && local.X < gutter)
        {
            int line = LineAtLocalY(local.Y);
            int start = _document.FromPosition(line, 0);
            int end = line + 1 < _document.Lines.Length
                ? _document.FromPosition(line + 1, 0)
                : _document.Text.Length;
            _document.SetCaret(start);
            _document.SetCaret(end, extendSelection: true);

            if (IsFoldingEnabled && local.X < Math.Max(14, GutterWidth * 0.35f))
            {
                foreach (FoldRegion fold in _folds)
                {
                    if (fold.StartLine == line)
                    {
                        ToggleFold(line);
                        break;
                    }
                }
            }

            e.Handled = true;
            return;
        }

        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: e.Modifiers.HasFlag(KeyModifiers.Shift));
        _dragging = true;
        CaptureMouse();
        CloseCompletion();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (!_dragging) return;
        _document.SetCaret(IndexFromPoint(e.Location), extendSelection: true);
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button == MouseButton.Left)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    private int LineAtLocalY(float localY)
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        float rel = localY + _scrollY - Padding.Top;
        int visual = Math.Max(0, (int)(rel / lineHeight));
        return VisualToDocumentLine(visual);
    }

    private int VisualToDocumentLine(int visualIndex)
    {
        int visual = 0;
        for (int line = 0; line < _document.Lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;
            if (visual == visualIndex) return line;
            visual++;
        }
        return Math.Max(0, _document.Lines.Length - 1);
    }

    /// <summary>Document index under a form-space point — same contract as TextBox.IndexFromPoint.</summary>
    private int IndexFromPoint(Point absolute)
    {
        Point local = ToLocal(absolute);
        Font font = EffectiveFont;
        float gutter = ShowLineNumbers ? GutterWidth : 0;

        int line = LineAtLocalY(local.Y);
        int lineStart = _document.FromPosition(line, 0);
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;

        float x = local.X - gutter - Padding.Left;
        if (x <= 0 || lineText.Length == 0)
            return lineStart;

        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        int column = layout.IndexAt(x);
        return Math.Min(lineStart + column, _document.Text.Length);
    }

    private float MaxScrollY()
    {
        float lineHeight = TextMeasurer.LineHeight(EffectiveFont);
        int visible = 0;
        string[] lines = _document.Lines;
        for (int i = 0; i < lines.Length; i++)
            if (!IsLineHidden(i)) visible++;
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
        float gutter = ShowLineNumbers ? GutterWidth : 0;
        Font font = EffectiveFont;
        float lineHeight = TextMeasurer.LineHeight(font);
        string[] lines = _document.Lines;
        Color textColor = ResolveEditorTextColor();

        if (ShowLineNumbers)
        {
            g.FillRectangle(new Rectangle(0, 0, gutter, bounds.Height), GutterBackground);
        }

        g.Save();
        g.ClipRect(new Rectangle(gutter, 0, bounds.Width - gutter, bounds.Height));

        float y = Padding.Top - _scrollY;
        int digits = Math.Max(2, (int)Math.Log10(Math.Max(1, lines.Length)) + 1);

        for (int line = 0; line < lines.Length; line++)
        {
            if (IsLineHidden(line)) continue;

            if (y + lineHeight >= 0 && y <= bounds.Height)
            {
                int lineStart = _document.FromPosition(line, 0);
                int lineLen = lines[line].Length;

                DrawLineHighlights(g, lineStart, lineLen, gutter + Padding.Left, y, lineHeight, font);

                // syntax-coloured runs
                DrawSyntaxLine(g, lineStart, lineLen, lines[line], gutter + Padding.Left, y, lineHeight, font, textColor);

                if (ShowLineNumbers)
                {
                    // line numbers are drawn outside the text clip — restore after loop
                }
            }

            y += lineHeight;
        }

        g.Restore();

        // line numbers + fold markers over the gutter
        if (ShowLineNumbers)
        {
            y = Padding.Top - _scrollY;
            for (int line = 0; line < lines.Length; line++)
            {
                if (IsLineHidden(line)) continue;
                if (y + lineHeight >= 0 && y <= bounds.Height)
                {
                    string num = (line + 1).ToString(CultureInfo.CurrentCulture).PadLeft(digits);
                    float numX = gutter - 8 - TextMeasurer.Current.MeasureText(num, font).Width;
                    g.DrawText(num, new Point(Math.Max(4, numX), y), LineNumberColor, font);

                    if (IsFoldingEnabled && _folds.Any(f => f.StartLine == line))
                    {
                        string mark = _foldedLines.Contains(line) ? "+" : "−";
                        g.DrawText(mark, new Point(2, y), LineNumberColor, font);
                    }
                }
                y += lineHeight;
            }
        }

        if (IsFocused && CaretVisible && SelectionLength == 0)
            DrawCaret(g, gutter, font, lineHeight);

        if (_completionOpen)
            DrawCompletion(g, gutter, font, lineHeight);
    }

    private void DrawLineHighlights(Graphics g, int lineStart, int lineLen, float x0, float y, float lineHeight, Font font)
    {
        if (lineLen < 0) return;
        int take = Math.Min(lineLen, Math.Max(0, _document.Text.Length - lineStart));
        string lineText = take == 0 ? string.Empty : _document.Text.Substring(lineStart, take);
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);

        int selA = SelectionStart;
        int selB = selA + SelectionLength;

        if (SelectionLength > 0)
        {
            int from = Math.Max(selA, lineStart) - lineStart;
            int to = Math.Min(selB, lineStart + lineText.Length) - lineStart;
            if (from < to)
            {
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
        var (line, col) = _document.ToPosition(CaretIndex);
        if (IsLineHidden(line)) return;

        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + visualLine * lineHeight;
        string lineText = line < _document.Lines.Length ? _document.Lines[line] : string.Empty;
        TextLineLayout layout = TextMeasurer.LayOutLine(lineText, font, Core.Text.FlowDirection.LeftToRight);
        float x = gutter + Padding.Left + layout.CaretX(Math.Clamp(col, 0, lineText.Length));

        Color caretColor = ResolveEditorTextColor();
        if (IsComposing)
        {
            float compW = TextMeasurer.Current.MeasureTextWidth(_composition, _composition.Length, font);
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
        int visualLine = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visualLine++;

        float y = Padding.Top - _scrollY + (visualLine + 1) * lineHeight;
        int lineStart = _document.FromPosition(line, 0);
        float x = gutter + Padding.Left + Measure(_document.Text, lineStart, col, font);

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

    private static float Measure(string text, int start, int length, Font font)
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
        int visual = 0;
        for (int i = 0; i < line; i++)
            if (!IsLineHidden(i)) visual++;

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

    private sealed record OpenBraceNode(int Line, int Index, OpenBraceNode? Parent);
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
            Command(ZfText.SelectAll, _document.Text.Length > 0, () => _document.SelectAll(), Key.A),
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
        Clipboard.Current.SetText(SelectedText);
        _document.DeleteSelection();
    }

    private void Paste()
    {
        if (IsReadOnly) return;
        if (Clipboard.Current.GetText() is { Length: > 0 } text)
            _document.Insert(text);
    }

}
