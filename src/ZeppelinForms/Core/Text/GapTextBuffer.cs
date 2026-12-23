using System.Globalization;

namespace ZeppelinForms.Core.Text;

/// <summary>UTF-16 offsets on both sides of a gap. A newly loaded document can
/// share its input string until the first edit.</summary>
internal sealed class GapTextBuffer(string initial)
{
    private string? _snapshot = initial;
    private char[]? _storage;
    private int _gap;
    private int _free;

    internal int Length => _storage is null ? _snapshot!.Length : _storage.Length - _free;
    internal char this[int index] => _storage is null
        ? _snapshot![index]
        : _storage[index < _gap ? index : index + _free];

    internal string Snapshot => _snapshot ??= Substring(0, Length);

    private ReadOnlySpan<char> Left => _storage is null ? _snapshot.AsSpan() : _storage.AsSpan(0, _gap);
    private ReadOnlySpan<char> Right => _storage.AsSpan(_gap + _free);

    internal string Substring(int start, int length)
    {
        if (length == 0) return string.Empty;
        int left = Math.Clamp(Left.Length - start, 0, length);
        if (left == length) return Left.Slice(start, length).ToString();
        if (left == 0) return Right.Slice(start - _gap, length).ToString();
        return string.Concat(Left[start..], Right[..(length - left)]);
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

        int offset = Right[(start - split)..].IndexOf(value);
        return offset < 0 ? -1 : start + offset;
    }

    internal int LastBreakBefore(int end)
    {
        int split = Left.Length;
        if (end > split)
        {
            int match = Right[..(end - split)].LastIndexOf('\n');
            if (match >= 0) return split + match;
            end = split;
        }
        return Left[..end].LastIndexOf('\n');
    }

    internal int BreakCount => Left.Count('\n') + Right.Count('\n');

    // Only callers that need a contiguous span may move the gap. Never keep a
    // span over another call that could move it, even when reading.
    internal ReadOnlySpan<char> Slice(int start, int length)
    {
        if (start + length <= Left.Length) return Left.Slice(start, length);
        if (start < _gap) MoveGap(start);
        return Right.Slice(start - _gap, length);
    }

    internal int Next(int index)
    {
        if (index >= Length) return Length;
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
        if (_storage is null || length > _storage.Length || length < _storage.Length / 4 && _storage.Length > 4096)
        {
            int capacity = (int)Math.Min(Array.MaxLength, (long)length + Math.Max(128, length / 4));
            var storage = new char[capacity];
            int tail = Length - start - removed;
            Slice(0, start).CopyTo(storage);
            Slice(start + removed, tail).CopyTo(storage.AsSpan(capacity - tail));
            _storage = storage;
            _gap = start;
            _free = capacity - length + insertion.Length;
        }
        else
        {
            MoveGap(start);
            _free += removed;
        }

        insertion.AsSpan().CopyTo(_storage.AsSpan(_gap));
        _gap += insertion.Length;
        _free -= insertion.Length;
        _snapshot = null;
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
