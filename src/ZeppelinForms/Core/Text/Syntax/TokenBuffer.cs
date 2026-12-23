using System.Collections;

namespace ZeppelinForms.Core.Text.Syntax;

/// <summary>Two token sequences meeting at the last edit. Tokens after the gap
/// have a shared offset, so local typing does not rewrite the remaining file.</summary>
internal sealed class TokenBuffer : IReadOnlyList<SyntaxToken>
{
    private SyntaxToken[] _storage;
    private int _gapStart;
    private int _gapLength;
    private int _rightOffset;

    internal TokenBuffer(List<SyntaxToken> tokens)
    {
        _storage = tokens.ToArray();
        _gapStart = _storage.Length;
    }

    public int Count => _storage.Length - _gapLength;

    public SyntaxToken this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return index < _gapStart
                ? _storage[index]
                : Shift(_storage[index + _gapLength], _rightOffset);
        }
    }

    internal void Replace(int first, int suffix, List<SyntaxToken> changed, int offsetDelta)
    {
        // Move only the tokens between the previous and current edit. Use one
        // array so distant edits do not leave two document-sized spare capacities.
        MoveGap(suffix);
        int removed = suffix - first;
        Array.Clear(_storage, first, removed);
        _gapStart = first;
        _gapLength += removed;

        int newCount = Count + changed.Count;
        if (_gapLength < changed.Count ||
            (_storage.Length > 4096 && newCount < _storage.Length / 4))
            Resize((int)Math.Min(Array.MaxLength, (long)newCount + Math.Max(64, newCount / 4)));

        changed.CopyTo(_storage, _gapStart);
        _gapStart += changed.Count;
        _gapLength -= changed.Count;
        _rightOffset += offsetDelta;
    }

    private void MoveGap(int index)
    {
        while (_gapStart > index)
        {
            int source = --_gapStart;
            int target = source + _gapLength;
            _storage[target] = Shift(_storage[source], -_rightOffset);
            if (source != target) _storage[source] = default;
        }

        while (_gapStart < index)
        {
            int source = _gapStart + _gapLength;
            int target = _gapStart++;
            _storage[target] = Shift(_storage[source], _rightOffset);
            if (source != target) _storage[source] = default;
        }
    }

    private void Resize(int capacity)
    {
        var storage = new SyntaxToken[capacity];
        int rightCount = Count - _gapStart;
        Array.Copy(_storage, storage, _gapStart);
        Array.Copy(_storage, _gapStart + _gapLength, storage, capacity - rightCount, rightCount);
        _gapLength = capacity - Count;
        _storage = storage;
    }

    private static SyntaxToken Shift(SyntaxToken token, int offset) =>
        new(token.Start + offset, token.Length, token.Style);

    public IEnumerator<SyntaxToken> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
