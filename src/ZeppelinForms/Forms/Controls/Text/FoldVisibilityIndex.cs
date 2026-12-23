namespace ZeppelinForms.Forms.Controls.Text;

/// <summary>Disjoint hidden line ranges with cumulative hidden counts.
/// Nested folds contribute only the lines that their outer folds do not hide.</summary>
internal sealed class FoldVisibilityIndex
{
    private readonly List<(int Start, int End)> _ranges = [];
    private readonly List<int> _hiddenBefore = [];

    internal void Clear()
    {
        _ranges.Clear();
        _hiddenBefore.Clear();
    }

    internal void Add(int start, int end) => _ranges.Add((start, end));

    internal void Build()
    {
        _ranges.Sort();
        int count = 0;
        for (int i = 0; i < _ranges.Count; i++)
        {
            var range = _ranges[i];
            if (count > 0 && range.Start <= _ranges[count - 1].End + 1)
            {
                var previous = _ranges[count - 1];
                _ranges[count - 1] = (previous.Start, Math.Max(previous.End, range.End));
            }
            else
                _ranges[count++] = range;
        }

        _ranges.RemoveRange(count, _ranges.Count - count);
        int hidden = 0;
        for (int i = 0; i < count; i++)
        {
            _hiddenBefore.Add(hidden);
            hidden += _ranges[i].End - _ranges[i].Start + 1;
        }
    }

    private int LastRangeStartingBefore(int line)
    {
        int low = 0;
        int high = _ranges.Count;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (_ranges[middle].Start < line) low = middle + 1;
            else high = middle;
        }
        return low - 1;
    }

    internal bool IsHidden(int line)
    {
        int index = LastRangeStartingBefore(line + 1);
        return index >= 0 && line <= _ranges[index].End;
    }

    internal int VisibleBefore(int line)
    {
        int index = LastRangeStartingBefore(line);
        if (index < 0) return line;

        var range = _ranges[index];
        return line - _hiddenBefore[index] - (Math.Min(line, range.End + 1) - range.Start);
    }

    internal int ToDocumentLine(int visual)
    {
        int low = 0;
        int high = _ranges.Count;
        while (low < high)
        {
            int middle = low + ((high - low) >> 1);
            if (_ranges[middle].Start - _hiddenBefore[middle] <= visual) low = middle + 1;
            else high = middle;
        }

        if (low == 0) return visual;

        var range = _ranges[low - 1];
        return visual + _hiddenBefore[low - 1] + range.End - range.Start + 1;
    }
}
