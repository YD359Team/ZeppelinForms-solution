using System.Globalization;

namespace ZeppelinForms.Core.Text;

/// <summary>UTF-16 offsets on both sides of a gap. On large documents a short
/// sequence of local edits can still share the untouched parts of the input.</summary>
internal sealed class GapTextBuffer(string initial)
{
    private string? _snapshot = initial;
    private char[]? _storage;
    private int _gap;
    private int _free;
    private LocalEdit? _local;
    private const int LocalCapacity = 1024;

    // Keep the first few keystrokes off the large object heap. Bound the cost of
    // moving the tail inside the edit and release the source after a large deletion.
    private sealed class LocalEdit(string source, int position)
    {
        internal readonly string Source = source;
        internal readonly char[] Text = new char[LocalCapacity];
        internal int Start = position;
        internal int End = position;
        internal int Count;
        internal char[]? Scratch;

        internal int Length => Start + Count + (Source.Length - End);

        internal bool MatchesSource => Count == End - Start &&
            Text.AsSpan(0, Count).SequenceEqual(Source.AsSpan(Start, Count));

        internal bool TryReplace(int start, int removed, string insertion, int length)
        {
            // Undo or Backspace can restore the original string. In that case
            // the same small buffer can serve the next edit anywhere.
            if (Count == 0 && Start == End) Start = End = start;

            if (start > Start + Count || start + removed < Start || length < Source.Length / 2)
                return false;

            int before = Math.Max(0, start - Start);
            int after = Math.Max(0, Start + Count - (start + removed));
            if (insertion.Length > Text.Length - before - after) return false;

            Text.AsSpan(Count - after, after).CopyTo(Text.AsSpan(before + insertion.Length));
            insertion.AsSpan().CopyTo(Text.AsSpan(before));
            End += Math.Max(0, start + removed - (Start + Count));
            Start = Math.Min(Start, start);
            Count = before + insertion.Length + after;
            return true;
        }
    }

    internal int Length => _local?.Length ?? (_storage is null ? _snapshot!.Length : _storage.Length - _free);

    internal char this[int index]
    {
        get
        {
            if (_local is { } edit)
            {
                if (index < edit.Start) return edit.Source[index];
                int offset = index - edit.Start;
                return offset < edit.Count ? edit.Text[offset] : edit.Source[edit.End + (offset - edit.Count)];
            }

            return _storage is null ? _snapshot![index] : _storage[index < _gap ? index : index + _free];
        }
    }

    internal string Snapshot => _snapshot ??= Substring(0, Length);

    private ReadOnlySpan<char> Left => _local is { } edit ? edit.Source.AsSpan(0, edit.Start)
        : _storage is null ? _snapshot.AsSpan() : _storage.AsSpan(0, _gap);
    private ReadOnlySpan<char> Middle => _local is { } edit ? edit.Text.AsSpan(0, edit.Count) : default;
    private ReadOnlySpan<char> Right => _local is { } edit ? edit.Source.AsSpan(edit.End)
        : _storage.AsSpan(_gap + _free);

    private static ReadOnlySpan<char> Part(ReadOnlySpan<char> piece, int offset, int start, int end) =>
        piece[Math.Clamp(start - offset, 0, piece.Length)..Math.Clamp(end - offset, 0, piece.Length)];

    internal string Substring(int start, int length)
    {
        if (length == 0) return string.Empty;
        if (_snapshot is not null) return _snapshot.Substring(start, length);
        int end = start + length;
        return string.Concat(Part(Left, 0, start, end), Part(Middle, Left.Length, start, end),
            Part(Right, Left.Length + Middle.Length, start, end));
    }

    private void CopyTo(int start, Span<char> destination)
    {
        int end = start + destination.Length;
        var left = Part(Left, 0, start, end);
        var middle = Part(Middle, Left.Length, start, end);
        left.CopyTo(destination);
        middle.CopyTo(destination[left.Length..]);
        Part(Right, Left.Length + Middle.Length, start, end).CopyTo(destination[(left.Length + middle.Length)..]);
    }

    internal int IndexOf(char value, int start = 0)
    {
        int split = Left.Length;
        if (start < split)
        {
            int match = Left[start..].IndexOf(value);
            if (match >= 0) return start + match;
            start = split;
        }

        if (start < split + Middle.Length)
        {
            int match = Middle[(start - split)..].IndexOf(value);
            if (match >= 0) return start + match;
            start = split + Middle.Length;
        }

        int offset = Right[(start - split - Middle.Length)..].IndexOf(value);
        return offset < 0 ? -1 : start + offset;
    }

    internal int LastBreakBefore(int end)
    {
        int split = Left.Length + Middle.Length;
        if (end > split)
        {
            int match = Right[..(end - split)].LastIndexOf('\n');
            if (match >= 0) return split + match;
            end = split;
        }
        if (end > Left.Length)
        {
            int match = Middle[..(end - Left.Length)].LastIndexOf('\n');
            if (match >= 0) return Left.Length + match;
            end = Left.Length;
        }
        return Left[..end].LastIndexOf('\n');
    }

    internal int BreakCount => Left.Count('\n') + Middle.Count('\n') + Right.Count('\n');

    // A span is valid until the next call that moves the gap or reuses the scratch space.
    internal ReadOnlySpan<char> Slice(int start, int length)
    {
        if (_snapshot is not null) return _snapshot.AsSpan(start, length);
        if (start + length <= Left.Length) return Left.Slice(start, length);
        if (_local is { } edit)
        {
            int offset = start - edit.Start;
            if (offset >= edit.Count) return Right.Slice(offset - edit.Count, length);
            if (offset >= 0 && offset + length <= edit.Count) return Middle.Slice(offset, length);

            // A lexer often asks for a single line that straddles the edit.
            if (length <= 4096)
            {
                edit.Scratch ??= new char[4096];
                var line = edit.Scratch.AsSpan(0, length);
                CopyTo(start, line);
                return line;
            }

            AllocateGap(start, 0, 0, Length);
        }
        if (start < _gap) MoveGap(start);
        return Right.Slice(start - _gap, length);
    }

    internal int Next(int index)
    {
        if (index >= Length) return Length;
        if (_local is not null && Length - index > 64)
        {
            // Leave room for a split surrogate pair. An unusually long cluster
            // needs the full remainder before we can decide where it ends.
            int size = StringInfo.GetNextTextElementLength(Slice(index, 64));
            if (size < 63) return index + size;
        }
        return index + StringInfo.GetNextTextElementLength(Slice(index, Length - index));
    }

    internal int Previous(int index)
    {
        if (index <= 0) return 0;
        char last = this[index - 1];
        if (last == '\n' && index > 1 && this[index - 2] == '\r') return index - 2;
        if (last <= 127 && (index == 1 || this[index - 2] <= 127)) return index - 1;

        // A fixed lookbehind can start inside a combining sequence or a flag.
        int from = LastBreakBefore(index - 1) + 1;
        ReadOnlySpan<char> line = Slice(from, index - from);
        while (true)
        {
            int size = StringInfo.GetNextTextElementLength(line);
            if (size == line.Length) return from;
            line = line[size..];
            from += size;
        }
    }

    internal int ElementCount()
    {
        int count = 0;
        for (int i = 0; i < Length; i = Next(i)) count++;
        return count;
    }

    internal void Replace(int start, int removed, string insertion)
    {
        int length = checked(Length - removed + insertion.Length);
        if (_storage is null && _local is null && Length >= 42_500 && insertion.Length <= LocalCapacity && length >= Length / 2)
            _local = new LocalEdit(_snapshot!, start);

        if (_local?.TryReplace(start, removed, insertion, length) == true)
        {
            if (_local.MatchesSource)
            {
                _snapshot = _local.Source;
                _local.Count = 0;
                _local.End = _local.Start;
            }
            else
                _snapshot = null;
            return;
        }

        if (_storage is null || length > _storage.Length || length < _storage.Length / 4 && _storage.Length > 4096)
            AllocateGap(start, removed, insertion.Length, length);
        else
        {
            MoveGap(start);
            _free += removed;
        }

        insertion.AsSpan().CopyTo(_storage!.AsSpan(_gap));
        _gap += insertion.Length;
        _free -= insertion.Length;
        _snapshot = null;
    }

    private void AllocateGap(int start, int removed, int inserted, int length)
    {
        int capacity = (int)Math.Min(Array.MaxLength, (long)length + Math.Max(128, length / 4));
        var storage = new char[capacity];
        int tail = Length - start - removed;
        CopyTo(0, storage.AsSpan(0, start));
        CopyTo(start + removed, storage.AsSpan(capacity - tail));
        _storage = storage;
        _local = null;
        _gap = start;
        _free = capacity - length + inserted;
    }

    private void MoveGap(int start)
    {
        if (start < _gap)
            _storage.AsSpan(start, _gap - start).CopyTo(_storage.AsSpan(start + _free));
        else if (start > _gap)
            _storage.AsSpan(_gap + _free, start - _gap).CopyTo(_storage.AsSpan(_gap));
        _gap = start;
    }
}
