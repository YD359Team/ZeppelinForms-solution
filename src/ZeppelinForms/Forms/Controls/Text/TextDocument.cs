using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ZeppelinForms.Forms.Interfaces;

namespace ZeppelinForms.Core.Text;

/// <summary>Text with a caret and selection. Knows nothing about drawing or input.</summary>
public sealed class TextDocument
{
    // A single ring keeps undo and redo in chronological order. Moving the
    // cursor does not copy an edit or charge its text to the budget twice.
    private TextEdit?[] _history = [];
    private int _head, _count, _cursor;
    private long _historyBytes;

    /// <summary>Maximum combined undo and redo entries. Zero disables history.</summary>
    public int UndoLimit
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
            TrimHistory();
        }
    } = 1000;

    /// <summary>Combined UTF-16 bytes of inserted and removed text. Excludes
    /// object overhead, spare capacity, and rich formatting metadata.</summary>
    public long UndoTextByteLimit
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
            TrimHistory();
        }
    } = 64L * 1024 * 1024;

    private bool _applyingHistory;

    /// <summary>The window for merging sequential typing into one operation.</summary>
    public TimeSpan MergeWindow { get; set; } = TimeSpan.FromSeconds(1);

    public bool CanUndo => _cursor > 0;
    public bool CanRedo => _cursor < _count;

    private GapTextBuffer _text = new(string.Empty);
    internal GapTextBuffer Buffer => _text;
    internal int Revision { get; private set; }

    /// <summary>Where each line starts, made on the first question after a change: the
    /// line of an index and the index of a line are a binary search and a lookup instead
    /// of a scan of the text and a split of it into a new array.</summary>
    private int[]? _lineStarts;

    /// <summary>Fenwick tree of lazy suffix shifts applied to the cached line starts.</summary>
    private int[]? _lineStartDeltas;

    // Unused entries between the two runs of starts. A nearby Enter or
    // Backspace changes the gap instead of copying the rest of the index.
    private int _gapLine;
    private int _freeLines;

    public string Text
    {
        get => _text.Snapshot;
        set
        {
            int oldLength = _text.Length;
            SetText(value ?? string.Empty);
            StyleEdit?.Invoke(null, oldLength, _text.Length, false);
            EditApplied?.Invoke(0, oldLength, _text.Length);
            CaretIndex = Math.Min(CaretIndex, _text.Length);
            SelectionAnchor = CaretIndex;

            ClearHistory();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public int CaretIndex { get; private set; }
    public int SelectionAnchor { get; private set; }

    public int SelectionStart => Math.Min(SelectionAnchor, CaretIndex);
    public int SelectionLength => Math.Abs(CaretIndex - SelectionAnchor);
    public string SelectedText => _text.Substring(SelectionStart, SelectionLength);

    public int MaxLength { get; set; } = int.MaxValue;
    public bool IsMultiline { get; set; }

    public event EventHandler? Changed;
    public event EventHandler? CaretMoved;

    /// <summary>The exact splice applied to the text, including undo and redo.</summary>
    internal event Action<int, int, int>? EditApplied;

    // Formatting follows the same history entry through undo and redo, including
    // merged typing. Assigning Text has no history entry.
    internal event Action<TextEdit?, int, int, bool>? StyleEdit;

    // A single deleted character is no longer in the buffer by the time a
    // consumer sees the edit. Retain just that code unit, never the removed text.
    internal char? RemovedCharacter { get; private set; }

    public string[] Lines => Text.Split('\n');

    /// <summary>Number of logical lines, including an empty final line after a trailing newline.</summary>
    internal int LineCount => LineStarts.Length - _freeLines;

    /// <summary>Length of a line without its terminating newline.</summary>
    internal int GetLineLength(int line)
    {
        if ((uint)line >= (uint)LineCount)
            throw new ArgumentOutOfRangeException(nameof(line));

        return LineLength(line);
    }

    /// <summary>Materialize only the requested line, without splitting the whole document.</summary>
    internal string GetLineText(int line)
    {
        if ((uint)line >= (uint)LineCount)
            throw new ArgumentOutOfRangeException(nameof(line));

        return _text.Substring(LineStartAt(line), LineLength(line));
    }

    /// <summary>A text put in whole: the line index is made again when it is next
    /// asked for.</summary>
    private void SetText(string text)
    {
        RemovedCharacter = null;
        _text = new GapTextBuffer(text);
        Revision++;
        _lineStarts = null;
        _lineStartDeltas = null;
    }

    /// <summary>
    /// <paramref name="length"/> characters at <paramref name="position"/> replaced by
    /// <paramref name="insertion"/> — every edit, undo and redo goes through here.
    /// </summary>
    /// <remarks>
    /// Nearby edits reuse the gap. Only a reader of Text needs a new string.
    /// An edit without line breaks on either side — a typed key, a deleted
    /// character — keeps the line index and moves the starts after it, instead of
    /// making it again: the lines are the same, only shifted.
    /// </remarks>
    private void Splice(int position, int length, string insertion)
    {
        int first = 0, deleted = 0, added = 0;
        if (_lineStarts is not null)
        {
            first = UpperBoundLineStart(position);
            if (length != 0) deleted = UpperBoundLineStart(position + length) - first;
            added = insertion.AsSpan().Count('\n');
        }

        RemovedCharacter = length == 1 ? _text[position] : null;
        _text.Replace(position, length, insertion);
        Revision++;
        if (_lineStarts is null) return;

        if (deleted != 0 || added != 0)
        {
            int newCount = LineCount - deleted + added;
            // Grow lazily for a large paste. Also release a disproportionately
            // large index after deleting most of the document.
            if (newCount > _lineStarts.Length ||
                (_lineStarts.Length > 1024 && newCount < _lineStarts.Length / 4))
            {
                _lineStarts = null;
                _lineStartDeltas = null;
                return;
            }

            MoveLineGap(first);
            _freeLines += deleted;
            for (int i = 0; i < insertion.Length; i++)
            {
                if (insertion[i] != '\n') continue;
                _lineStarts[_gapLine] = position + i + 1 - DeltaAt(_gapLine);
                _gapLine++;
                _freeLines--;
            }
        }

        // Every surviving start after the edit receives the same offset.
        // Record that suffix shift in O(log N) instead of rewriting every entry.
        int shift = insertion.Length - length;
        if (shift != 0) ShiftLineStartsFrom(first + added, shift);
    }

    private int Slot(int line) => line < _gapLine ? line : line + _freeLines;

    private void MoveLineGap(int line)
    {
        if (_gapLine == line) return;
        int[] starts = LineStarts;
        int distance = Math.Abs(line - _gapLine);
        if (_freeLines != 0)
        {
            // Deltas belong to physical slots. For a distant move flatten
            // them in linear time instead of doing two tree walks per line.
            if (_lineStartDeltas is { } tree && distance > starts.Length / 8)
            {
                for (int i = starts.Length; i > 0; i--)
                {
                    int parent = i + (i & -i);
                    if (parent <= starts.Length) tree[parent] -= tree[i];
                }
                int delta = 0;
                for (int i = 0; i < starts.Length; i++)
                {
                    delta += tree[i + 1];
                    starts[i] += delta;
                }
                Array.Clear(tree);
            }

            int source = line < _gapLine ? line : _gapLine + _freeLines;
            int destination = line < _gapLine ? line + _freeLines : _gapLine;
            Array.Copy(starts, source, starts, destination, distance);
            if (_lineStartDeltas is not null && distance <= starts.Length / 8)
                for (int i = 0; i < distance; i++)
                    starts[destination + i] += DeltaAt(source + i) - DeltaAt(destination + i);
        }
        _gapLine = line;
    }

    private int[] LineStarts
    {
        get
        {
            if (_lineStarts is not null) return _lineStarts;

            // Count first, then allocate one array with room for nearby edits.
            _gapLine = _text.BreakCount + 1;
            _freeLines = Math.Clamp(_gapLine / 16, 8, 4096);
            var starts = new int[_gapLine + _freeLines];
            int line = 1;

            for (int i = _text.IndexOf('\n'); i >= 0; i = _text.IndexOf('\n', i + 1))
                starts[line++] = i + 1;

            _lineStartDeltas = null;
            return _lineStarts = starts;
        }
    }

    /// <summary>Actual line start after applying all lazy suffix shifts.</summary>
    private int LineStartAt(int line)
    {
        int[] starts = LineStarts;
        int slot = Slot(line);
        return starts[slot] + DeltaAt(slot);
    }

    private int DeltaAt(int line)
    {
        int delta = 0;

        if (_lineStartDeltas is { } tree)
        {
            for (int i = line + 1; i > 0; i -= i & -i)
                delta += tree[i];
        }

        return delta;
    }

    /// <summary>First line whose current start is strictly after the given position.</summary>
    private int UpperBoundLineStart(int position)
    {
        int[] starts = LineStarts;
        int count = starts.Length;

        if (_lineStartDeltas is not { } tree)
        {
            int low = 0;
            int high = count - _freeLines;
            while (low < high)
            {
                int middle = low + ((high - low) >> 1);
                if (starts[Slot(middle)] <= position)
                    low = middle + 1;
                else
                    high = middle;
            }
            return low;
        }

        // Fenwick binary lifting finds the upper bound in O(log N), combining
        // the base line start and its accumulated suffix delta in one traversal.
        int index = 0;
        int delta = 0;
        int bit = 1;
        while (bit <= count / 2)
            bit <<= 1;

        for (; bit > 0; bit >>= 1)
        {
            int next = index + bit;
            if (next > count)
                continue;

            int candidateDelta = delta + tree[next];
            // The gap has the key of the preceding line, so the search
            // crosses either all of it or none of it. Line zero never moves.
            int slot = next - 1;
            bool within = slot >= _gapLine && slot < _gapLine + _freeLines;
            if (within ? LineStartAt(_gapLine - 1) <= position : starts[slot] + candidateDelta <= position)
            {
                index = next;
                delta = candidateDelta;
            }
        }

        return index > _gapLine ? index - _freeLines : index;
    }

    /// <summary>Add a shift to all line starts from <paramref name="firstLine"/> onward.</summary>
    private void ShiftLineStartsFrom(int firstLine, int shift)
    {
        int count = LineStarts.Length;
        firstLine = Slot(firstLine);
        if (firstLine >= count) return;

        int[] tree = _lineStartDeltas ??= new int[count + 1];
        for (int i = firstLine + 1; i < tree.Length; i += i & -i)
            tree[i] += shift;
    }

    /// <summary>The characters of a line, its line break left out.</summary>
    private int LineLength(int line)
    {
        int start = LineStartAt(line);
        int end = line + 1 < LineCount ? LineStartAt(line + 1) - 1 : _text.Length;
        return end - start;
    }

    // ===== movement =====

    public void SetCaret(int index, bool extendSelection = false, bool keepDesiredColumn = false)
    {
        if (!keepDesiredColumn)
            _desiredColumn = null;

        CaretIndex = Math.Clamp(index, 0, _text.Length);

        if (!extendSelection)
            SelectionAnchor = CaretIndex;

        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public void MoveLeft(bool extend) => SetCaret(_text.Previous(CaretIndex), extend);
    public void MoveRight(bool extend) => SetCaret(_text.Next(CaretIndex), extend);

    public void MoveToLineStart(bool extend) => SetCaret(LineStart(CaretIndex), extend);
    public void MoveToLineEnd(bool extend) => SetCaret(LineEnd(CaretIndex), extend);

    private int? _desiredColumn;

    public void MoveVertical(int delta, bool extend)
    {
        var (line, column) = ToPosition(CaretIndex);

        // keep the original column while moving vertically: a short line
        // must not "eat" the position forever
        _desiredColumn ??= column;

        SetCaret(FromPosition(line + delta, _desiredColumn.Value), extend, keepDesiredColumn: true);
    }

    public void SelectAll()
    {
        SelectionAnchor = 0;
        SetCaret(_text.Length, extendSelection: true);
    }

    // ===== editing =====

    public bool DeleteSelection()
    {
        if (SelectionLength == 0) return false;

        Replace(SelectionStart, SelectionLength, string.Empty);
        return true;
    }

    /// <summary>Insert text in place of the selection. What doesn't fit into
    /// MaxLength is cut off by visible characters.</summary>
    /// <remarks>
    /// Previously an insertion that didn't fit was dropped entirely: pasting
    /// a long text into a field with a limit inserted nothing at all. System
    /// fields insert as much as fits, and so does this now. The quick check
    /// by chars goes first: for ordinary typing it is enough, and counting
    /// text elements is needed only near the limit.
    /// </remarks>
    public void Insert(string value)
    {
        value ??= string.Empty;
        if (value.Length == 0 && SelectionLength == 0) return;

        int start = SelectionStart;
        int length = SelectionLength;

        if (value.Length > 0 && _text.Length - length + value.Length > MaxLength)
        {
            int room = MaxLength - (Length - TextElements.Count(SelectedText));

            if (room <= 0) return;

            if (TextElements.Count(value) > room)
                value = new StringInfo(value).SubstringByTextElements(0, room);
        }

        Replace(start, length, value);
    }

    public void Backspace()
    {
        if (DeleteSelection()) return;
        if (CaretIndex == 0) return;

        int start = _text.Previous(CaretIndex);
        Replace(start, CaretIndex - start, string.Empty);
    }

    public void Delete()
    {
        if (DeleteSelection()) return;
        if (CaretIndex >= _text.Length) return;

        int end = _text.Next(CaretIndex);
        Replace(CaretIndex, end - CaretIndex, string.Empty);
    }

    public int Length => _text.ElementCount();

    // ===== coordinates =====

    public (int Line, int Column) ToPosition(int index)
    {
        index = Math.Clamp(index, 0, _text.Length);

        // The last line whose (possibly lazily shifted) start is at or before the index.
        int line = Math.Max(0, UpperBoundLineStart(index) - 1);
        return (line, index - LineStartAt(line));
    }

    public int FromPosition(int line, int column)
    {
        line = Math.Clamp(line, 0, LineCount - 1);

        return LineStartAt(line) + Math.Clamp(column, 0, LineLength(line));
    }

    private int LineStart(int index)
    {
        var (line, _) = ToPosition(index);
        return FromPosition(line, 0);
    }

    private int LineEnd(int index)
    {
        var (line, _) = ToPosition(index);
        return FromPosition(line, LineLength(line));
    }

    /// <summary>The single point of editing: any change of the text passes
    /// through here and goes into the history.</summary>
    private void Replace(int position, int length, string insertion)
    {
        string removed = length > 0 ? _text.Substring(position, length) : string.Empty;

        if (removed.Length == 0 && insertion.Length == 0) return;

        int caretBefore = CaretIndex;
        int anchorBefore = SelectionAnchor;

        Splice(position, length, insertion);

        CaretIndex = position + insertion.Length;
        SelectionAnchor = CaretIndex;

        if (!_applyingHistory)
        {
            var edit = new TextEdit(position, removed, insertion, caretBefore, anchorBefore, CaretIndex);

            Remember(edit);
            StyleEdit?.Invoke(edit, length, insertion.Length, false);
        }

        EditApplied?.Invoke(position, length, insertion.Length);
        Changed?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (!CanUndo || _applyingHistory) return false;

        TextEdit edit = _history[SlotOfEdit(--_cursor)]!;

        _applyingHistory = true;
        try
        {
            Splice(edit.Position, edit.InsertedLength, edit.RemovedText);
            StyleEdit?.Invoke(edit, edit.InsertedLength, edit.RemovedText.Length, true);
            EditApplied?.Invoke(edit.Position, edit.InsertedLength, edit.RemovedText.Length);

            CaretIndex = edit.CaretBefore;
            SelectionAnchor = edit.AnchorBefore;
        }
        finally
        {
            _applyingHistory = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo || _applyingHistory) return false;

        TextEdit edit = _history[SlotOfEdit(_cursor++)]!;

        _applyingHistory = true;
        try
        {
            Splice(edit.Position, edit.RemovedText.Length, edit.InsertedText);
            StyleEdit?.Invoke(edit, edit.RemovedText.Length, edit.InsertedLength, true);
            EditApplied?.Invoke(edit.Position, edit.RemovedText.Length, edit.InsertedLength);

            CaretIndex = edit.CaretAfter;
            SelectionAnchor = CaretIndex;
        }
        finally
        {
            _applyingHistory = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        CaretMoved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private int SlotOfEdit(int index) => (_head + index) % _history.Length;

    private static long TextBytes(TextEdit edit) =>
        sizeof(char) * ((long)edit.RemovedText.Length + edit.InsertedLength);

    private void RemoveHistoryEntry(int slot)
    {
        _historyBytes -= TextBytes(_history[slot]!);
        _history[slot] = null;
        _count--;
    }

    private void TrimHistory()
    {
        // Keep a contiguous path from the current document. Once no undo
        // entries remain, discard the furthest redo first.
        while (_count > UndoLimit || _historyBytes > UndoTextByteLimit)
        {
            if (_cursor == 0) RemoveHistoryEntry(SlotOfEdit(_count - 1));
            else
            {
                RemoveHistoryEntry(_head);
                _head = SlotOfEdit(1);
                _cursor--;
            }
        }
    }

    private void Remember(TextEdit edit)
    {
        long bytes = TextBytes(edit);
        if (UndoLimit == 0 || bytes > UndoTextByteLimit)
        {
            // An unrecorded edit breaks the path back to every older state.
            ClearHistory();
            return;
        }

        // A new edit cuts off the redo branch.
        while (_count > _cursor) RemoveHistoryEntry(SlotOfEdit(_count - 1));
        if (_cursor > 0)
        {
            TextEdit last = _history[SlotOfEdit(_cursor - 1)]!;
            if (TextBytes(last) <= UndoTextByteLimit - bytes && last.TryMerge(edit, MergeWindow))
            {
                _historyBytes += bytes;
                TrimHistory();
                return;
            }
        }

        if (_count == _history.Length)
        {
            var larger = new TextEdit?[Math.Max(4, _count * 2)];
            for (int i = 0; i < _count; i++) larger[i] = _history[SlotOfEdit(i)];
            _history = larger;
            _head = 0;
        }

        _history[SlotOfEdit(_count)] = edit;
        _count++;
        _cursor++;
        _historyBytes += bytes;
        TrimHistory();
    }

    public void ClearHistory()
    {
        while (_count > 0) RemoveHistoryEntry(SlotOfEdit(_count - 1));
        _head = _cursor = 0;
    }

    public void SelectWord()
    {
        int start = CaretIndex, end = CaretIndex;

        while (start > 0 && !char.IsWhiteSpace(_text[start - 1])) start--;
        while (end < _text.Length && !char.IsWhiteSpace(_text[end])) end++;

        SelectionAnchor = start;
        SetCaret(end, extendSelection: true);
    }

    public void SelectLine()
    {
        var (line, _) = ToPosition(CaretIndex);

        SelectionAnchor = FromPosition(line, 0);
        SetCaret(FromPosition(line, LineLength(line)), extendSelection: true);
    }

    public void MoveWordLeft(bool extend) => SetCaret(PreviousWord(), extend);

    private int PreviousWord()
    {
        int index = CaretIndex;

        while (index > 0 && char.IsWhiteSpace(_text[index - 1])) index--;
        while (index > 0 && !char.IsWhiteSpace(_text[index - 1])) index--;

        return index;
    }

    public void MoveWordRight(bool extend) => SetCaret(NextWord(), extend);

    private int NextWord()
    {
        int index = CaretIndex;

        while (index < _text.Length && !char.IsWhiteSpace(_text[index])) index++;
        while (index < _text.Length && char.IsWhiteSpace(_text[index])) index++;

        return index;
    }

    internal void DeleteWord(bool backward)
    {
        if (DeleteSelection()) return;
        int start = backward ? PreviousWord() : CaretIndex;
        int end = backward ? CaretIndex : NextWord();
        if (end > start) Replace(start, end - start, string.Empty);
    }
}