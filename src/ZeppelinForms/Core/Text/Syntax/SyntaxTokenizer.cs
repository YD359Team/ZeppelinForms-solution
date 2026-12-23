namespace ZeppelinForms.Core.Text.Syntax;

/// <summary>Tokenizes source text with a trie of keywords and literal block delimiters.</summary>
/// <remarks>
/// Faster than a list of regexes for fixed lexemes: each character walks at most one
/// trie edge, and block openers are tried by length from longest to shortest.
/// Edits are rescanned from the preceding line through the next unchanged lexical
/// boundary; unaffected tokens on either side keep their existing ranges.
/// </remarks>
public sealed class SyntaxTokenizer
{
    private readonly SyntaxRuleSet _rules;
    private readonly KeywordTrie _trie;
    private readonly BlockRule[] _blocksByOpenLength;
    private readonly Func<char, bool> _isIdStart;
    private readonly Func<char, bool> _isIdPart;

    private readonly List<SyntaxToken> _changed = [];
    private List<SyntaxToken> _tokens = [];

    public SyntaxTokenizer(SyntaxRuleSet rules)
    {
        _rules = rules;
        _trie = KeywordTrie.Build(rules.Keywords);
        _blocksByOpenLength = rules.Blocks
            .OrderByDescending(b => b.Open.Length)
            .ToArray();
        _isIdStart = rules.IsIdentifierStart ?? (c => char.IsLetter(c) || c == '_');
        _isIdPart = rules.IsIdentifierPart ?? (c => char.IsLetterOrDigit(c) || c == '_');
    }

    public SyntaxRuleSet Rules => _rules;

    public IReadOnlyList<SyntaxToken> Tokens => _tokens;

    public void Retokenize(string text) => RetokenizeBuffer(new GapTextBuffer(text ?? string.Empty));

    internal void RetokenizeBuffer(GapTextBuffer text)
    {
        ApplyBufferEdit(text, 0, 0, text.Length);
    }

    internal void ApplyEdit(string text, int position, int removedLength, int insertedLength) =>
        ApplyBufferEdit(new GapTextBuffer(text ?? string.Empty), position, removedLength, insertedLength);

    /// <summary>Updates the token stream after one exact text splice.</summary>
    internal void ApplyBufferEdit(GapTextBuffer text, int position, int removedLength, int insertedLength)
    {
        // Everything preceding the edit is unchanged, including the previous LF.
        int restart = text.LastBreakBefore(position) + 1;
        int first = FindTokenAtOrAfter(restart);
        // A token ending exactly at the line start can be an unfinished block
        // that used to reach EOF. Appending text must resume inside that block.
        if (first > 0 && _tokens[first - 1].End >= restart)
            restart = _tokens[--first].Start;

        int offsetDelta = insertedLength - removedLength;
        int newEditEnd = position + insertedLength;
        int suffix = _tokens.Count;
        // A full scan can write straight to its result. Keeping a second list
        // sized for the entire file would double the steady-state token storage.
        bool fullScan = position == 0 && insertedLength == text.Length;
        List<SyntaxToken> changed = fullScan ? [] : _changed;
        changed.Clear();
        int cursor = restart;
        while (cursor < text.Length)
        {
            // Unstyled words leave holes in the token list. A hole alone does
            // not prove that a keyword cannot form across the splice.
            if (cursor > newEditEnd && text[cursor - 1] == '\n' &&
                IsTokenBoundary(cursor - offsetDelta))
            {
                suffix = FindTokenAtOrAfter(cursor - offsetDelta);
                break;
            }

            if (TryReadBlock(text, cursor, out int blockEnd, out SyntaxStyle? blockStyle) &&
                blockStyle is not null)
            {
                changed.Add(new SyntaxToken(cursor, blockEnd - cursor, blockStyle));
                cursor = blockEnd;
                continue;
            }

            char c = text[cursor];
            if (_isIdStart(c))
            {
                int start = cursor++;
                while (cursor < text.Length && _isIdPart(text[cursor]))
                    cursor++;

                ReadOnlySpan<char> word = text.Slice(start, cursor - start);
                if (_trie.TryMatch(word, out SyntaxStyle? keywordStyle) && keywordStyle is not null)
                    changed.Add(new SyntaxToken(start, cursor - start, keywordStyle));
                continue;
            }

            if (char.IsDigit(c) && _rules.NumberStyle is { } numberStyle)
            {
                int start = cursor++;
                while (cursor < text.Length &&
                       (char.IsDigit(text[cursor]) || text[cursor] is '.' or 'x' or 'X' or 'b' or 'B' or '_'))
                    cursor++;
                changed.Add(new SyntaxToken(start, cursor - start, numberStyle));
                continue;
            }

            cursor++;
        }

        if (fullScan)
        {
            _tokens = changed;
            return;
        }

        _tokens.RemoveRange(first, suffix - first);
        _tokens.InsertRange(first, _changed);
        if (offsetDelta != 0)
        {
            for (int i = first + _changed.Count; i < _tokens.Count; i++)
            {
                SyntaxToken token = _tokens[i];
                _tokens[i] = new SyntaxToken(token.Start + offsetDelta, token.Length, token.Style);
            }
        }
        _changed.Clear();
    }

    private int FindTokenAtOrAfter(int position)
    {
        int low = 0;
        int high = _tokens.Count;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (_tokens[middle].Start < position)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private bool IsTokenBoundary(int position)
    {
        int index = FindTokenAtOrAfter(position);
        return (index == 0 || _tokens[index - 1].End <= position) &&
               (index == _tokens.Count || _tokens[index].Start >= position);
    }

    public SyntaxStyle? StyleAt(int index)
    {
        int low = 0;
        int high = _tokens.Count - 1;

        while (low <= high)
        {
            int middle = low + ((high - low) >> 1);
            SyntaxToken token = _tokens[middle];

            if (index < token.Start)
                high = middle - 1;
            else if (index >= token.End)
                low = middle + 1;
            else
                return token.Style;
        }

        return _rules.DefaultStyle;
    }

    private bool TryReadBlock(GapTextBuffer text, int index, out int end, out SyntaxStyle? style)
    {
        end = index;
        style = null;

        foreach (BlockRule block in _blocksByOpenLength)
        {
            if (!StartsWith(text, index, block.Open))
                continue;

            // a preprocessor marker is only a directive at the start of a line
            if (block.Open == "#" && block.EndsAtLineBreak && !IsLineStart(text, index))
                continue;

            int pos = index + block.Open.Length;

            if (block.EndsAtLineBreak)
            {
                int lineEnd = text.IndexOf('\n', pos);
                end = lineEnd < 0 ? text.Length : lineEnd;
                style = block.Style;
                return true;
            }

            int depth = 1;
            while (pos < text.Length)
            {
                if (block.Escape is { } esc && text[pos] == esc && pos + 1 < text.Length)
                {
                    pos += 2;
                    continue;
                }

                if (block.AllowNesting && StartsWith(text, pos, block.Open))
                {
                    depth++;
                    pos += block.Open.Length;
                    continue;
                }

                if (StartsWith(text, pos, block.Close))
                {
                    depth--;
                    pos += block.Close.Length;
                    if (depth == 0)
                    {
                        end = pos;
                        style = block.Style;
                        return true;
                    }
                    continue;
                }

                pos++;
            }

            // unclosed: colour to the end
            end = text.Length;
            style = block.Style;
            return true;
        }

        return false;
    }

    private static bool IsLineStart(GapTextBuffer text, int index)
    {
        int i = index - 1;
        while (i >= 0 && text[i] is ' ' or '\t') i--;
        return i < 0 || text[i] == '\n';
    }

    private static bool StartsWith(GapTextBuffer text, int index, string value)
    {
        if (index + value.Length > text.Length) return false;
        for (int i = 0; i < value.Length; i++)
        {
            if (text[index + i] != value[i]) return false;
        }
        return true;
    }

    /// <summary>Trie of keywords — O(length) lookup, no regex engine.</summary>
    private sealed class KeywordTrie
    {
        private readonly Node _root = new();

        public static KeywordTrie Build(IEnumerable<KeywordRule> rules)
        {
            var trie = new KeywordTrie();
            foreach (KeywordRule rule in rules)
                trie.Add(rule);
            return trie;
        }

        private void Add(KeywordRule rule)
        {
            string lex = rule.IgnoreCase ? rule.Lexeme.ToLowerInvariant() : rule.Lexeme;
            Node node = _root;
            foreach (char ch in lex)
            {
                char key = rule.IgnoreCase ? char.ToLowerInvariant(ch) : ch;
                if (!node.Next.TryGetValue(key, out Node? child))
                {
                    child = new Node();
                    node.Next[key] = child;
                }
                node = child;
            }
            node.Style = rule.Style;
            node.IgnoreCase = rule.IgnoreCase;
        }

        public bool TryMatch(ReadOnlySpan<char> word, out SyntaxStyle? style)
        {
            style = null;
            Node node = _root;

            // try exact first
            if (Walk(word, caseSensitive: true, ref node) && node.Style is not null)
            {
                style = node.Style;
                return true;
            }

            node = _root;
            if (Walk(word, caseSensitive: false, ref node) && node is { Style: not null, IgnoreCase: true })
            {
                style = node.Style;
                return true;
            }

            return false;
        }

        private static bool Walk(ReadOnlySpan<char> word, bool caseSensitive, ref Node node)
        {
            foreach (char ch in word)
            {
                char key = caseSensitive ? ch : char.ToLowerInvariant(ch);
                if (!node.Next.TryGetValue(key, out Node? next))
                    return false;
                node = next;
            }
            return true;
        }

        private sealed class Node
        {
            public Dictionary<char, Node> Next { get; } = new();
            public SyntaxStyle? Style { get; set; }
            public bool IgnoreCase { get; set; }
        }
    }
}
