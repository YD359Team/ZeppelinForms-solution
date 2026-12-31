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
    // Both ranges use source coordinates. Edits before the second range only
    // change its logical offset, so jumping between two sites never moves the tail.
    private LocalEdit? _second;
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

        internal int Delta => Count - (End - Start);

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

    internal int Length => _local is { } first ? first.Source.Length + first.Delta + (_second?.Delta ?? 0) : (_storage is null ? _snapshot!.Length : _storage.Length - _free);

    internal char this[int index]
    {
        get
        {
            if (_local is { } edit)
            {
                if (index < edit.Start) return edit.Source[index];
                int offset = index - edit.Start;
                if (offset < edit.Count) return edit.Text[offset];
                index -= edit.Delta;
                if (_second is { } second && index >= second.Start)
                {
                    if (index - second.Start < second.Count) return second.Text[index - second.Start];
                    index -= second.Delta;
                }
                return edit.Source[index];
            }

            return _storage is null ? _snapshot![index] : _storage[index < _gap ? index : index + _free];
        }
    }

    internal string Snapshot => _snapshot ??= Substring(0, Length);

    // Walk the source slices and inserted runs in document order. Empty pieces
    // are valid at either end and after a deletion.
    private int PieceCount => _local is null ? 2 : _second is null ? 3 : 5;

    private ReadOnlySpan<char> Piece(int index)
    {
        if (_local is not { } first)
        {
            if (_storage is null) return index == 0 ? _snapshot.AsSpan() : default;
            return index == 0 ? _storage.AsSpan(0, _gap) : _storage.AsSpan(_gap + _free);
        }

        return index switch
        {
            0 => first.Source.AsSpan(0, first.Start),
            1 => first.Text.AsSpan(0, first.Count),
            2 => first.Source.AsSpan(first.End, (_second?.Start ?? first.Source.Length) - first.End),
            3 => _second!.Text.AsSpan(0, _second.Count),
            _ => first.Source.AsSpan(_second!.End),
        };
    }

    internal string Substring(int start, int length)
    {
        if (length == 0) return string.Empty;
        if (_snapshot is not null) return _snapshot.Substring(start, length);
        return string.Create(length, (buffer: this, start),
            static (span, state) => state.buffer.CopyTo(state.start, span));
    }

    private void CopyTo(int start, Span<char> destination)
    {
        for (int i = 0; i < PieceCount && !destination.IsEmpty; i++)
        {
            ReadOnlySpan<char> piece = Piece(i);
            if (start >= piece.Length)
            {
                start -= piece.Length;
                continue;
            }

            int count = Math.Min(piece.Length - start, destination.Length);
            piece.Slice(start, count).CopyTo(destination);
            destination = destination[count..];
            start = 0;
        }
        if (!destination.IsEmpty) throw new ArgumentOutOfRangeException(nameof(start));
    }

    internal int IndexOf(char value, int start = 0)
    {
        int offset = 0;
        for (int i = 0; i < PieceCount; i++)
        {
            ReadOnlySpan<char> piece = Piece(i);
            if (start < offset + piece.Length)
            {
                int from = Math.Max(0, start - offset);
                int match = piece[from..].IndexOf(value);
                if (match >= 0) return offset + from + match;
            }
            offset += piece.Length;
        }
        return -1;
    }

    internal int LastBreakBefore(int end)
    {
        int offset = Length;
        for (int i = PieceCount - 1; i >= 0; i--)
        {
            ReadOnlySpan<char> piece = Piece(i);
            offset -= piece.Length;
            if (end <= offset) continue;
            int match = piece[..Math.Min(end - offset, piece.Length)].LastIndexOf('\n');
            if (match >= 0) return offset + match;
        }
        return -1;
    }

    internal int BreakCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < PieceCount; i++) count += Piece(i).Count('\n');
            return count;
        }
    }

    // A span is valid until the next call that moves the gap or reuses the scratch space.
    internal ReadOnlySpan<char> Slice(int start, int length)
    {
        if (_snapshot is not null) return _snapshot.AsSpan(start, length);
        if (_local is { } edit)
        {
            int offset = start;
            for (int i = 0; i < PieceCount; i++)
            {
                ReadOnlySpan<char> piece = Piece(i);
                if (offset + length <= piece.Length) return piece.Slice(offset, length);
                if (offset < piece.Length) break;
                offset -= piece.Length;
            }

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
        if (start + length <= _gap) return _storage.AsSpan(start, length);
        if (start < _gap) MoveGap(start);
        return _storage.AsSpan(start + _free, length);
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

    private bool TryLocalReplace(LocalEdit first, int start, int removed, string insertion, int length)
    {
        if (insertion.Length > LocalCapacity || length < first.Source.Length / 2) return false;

        if (_second is { } second)
        {
            if (start + removed <= second.Start + first.Delta &&
                first.TryReplace(start, removed, insertion, length))
            {
                if (first.MatchesSource)
                {
                    _local = second;
                    _second = null;
                }
                return true;
            }

            // A replacement spanning both edits needs a contiguous buffer.
            if (start < first.Start + first.Count ||
                !second.TryReplace(start - first.Delta, removed, insertion, length))
                return false;
            if (second.MatchesSource) _second = null;
            return true;
        }

        if (first.TryReplace(start, removed, insertion, length))
        {
            if (first.MatchesSource)
            {
                _snapshot = first.Source;
                first.Count = 0;
                first.End = first.Start;
            }
            return true;
        }

        // A full local run cannot be split in the middle of its inserted text.
        bool before = start + removed < first.Start;
        if (!before && start <= first.Start + first.Count) return false;
        int position = before ? start : start - first.Delta;
        var other = new LocalEdit(first.Source, position);
        if (!other.TryReplace(position, removed, insertion, length)) return false;
        if (other.MatchesSource) return true;
        _local = before ? other : first;
        _second = before ? first : other;
        return true;
    }

    internal void Replace(int start, int removed, string insertion)
    {
        int length = checked(Length - removed + insertion.Length);
        if (_storage is null && _local is null && Length >= 42_500 && insertion.Length <= LocalCapacity && length >= Length / 2)
            _local = new LocalEdit(_snapshot!, start);

        if (_local is { } first)
        {
            _snapshot = null;
            if (TryLocalReplace(first, start, removed, insertion, length)) return;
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
        _second = null;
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
