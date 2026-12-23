using System.Collections;

namespace ZeppelinForms.Core.Text.Syntax;

/// <summary>Two token sequences meeting at the last edit. Tokens after the gap
/// have a shared offset, so local typing does not rewrite the remaining file.</summary>
internal sealed class TokenBuffer : IReadOnlyList<SyntaxToken>
{
    private readonly List<SyntaxToken> _left;
    private readonly List<SyntaxToken> _right = [];
    private int _rightOffset;

    internal TokenBuffer(List<SyntaxToken> tokens) => _left = tokens;

    public int Count => _left.Count + _right.Count;

    public SyntaxToken this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return index < _left.Count
                ? _left[index]
                : Shift(_right[Count - index - 1], _rightOffset);
        }
    }

    internal void Replace(int first, int suffix, List<SyntaxToken> changed, int offsetDelta)
    {
        // Move only the tokens between the previous and current edit. The right
        // sequence is reversed, making either direction a pair of stack operations.
        while (_left.Count > suffix)
        {
            _right.Add(Shift(_left[^1], -_rightOffset));
            _left.RemoveAt(_left.Count - 1);
        }

        while (_left.Count < suffix)
        {
            _left.Add(Shift(_right[^1], _rightOffset));
            _right.RemoveAt(_right.Count - 1);
        }

        _left.RemoveRange(first, suffix - first);
        _left.AddRange(changed);
        _rightOffset += offsetDelta;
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
