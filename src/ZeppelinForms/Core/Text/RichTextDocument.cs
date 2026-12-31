using System.Text;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Core.Text;

/// <summary>Plain text plus a list of formatting spans. Caret, selection and undo
/// live on the inner <see cref="TextDocument"/>; spans are shifted on every edit.</summary>
public sealed class RichTextDocument
{
    private readonly List<RichTextSpan> _spans = [];
    public TextDocument Text { get; } = new() { IsMultiline = true };

    public IReadOnlyList<RichTextSpan> Spans => _spans;

    public string Content
    {
        get => Text.Text;
        set
        {
            Text.Text = value ?? string.Empty;
            _spans.Clear();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? Changed;

    public RichTextDocument()
    {
        Text.StyleEdit += ApplyTextEdit;
        Text.Changed += OnTextChanged;
    }

    private void OnTextChanged(object? sender, EventArgs e)
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Apply <paramref name="style"/> to <c>[start, start+length)</c>,
    /// splitting and merging spans so neighbours with the same look stay one.</summary>
    public void ApplyStyle(int start, int length, RichTextStyle style)
    {
        if (length <= 0) return;

        int end = (int)Math.Min((long)start + length, Text.Buffer.Length);
        start = Math.Clamp(start, 0, Text.Buffer.Length);
        length = end - start;
        if (length <= 0) return;

        // collect covering spans, then replace the range with one styled span
        var next = new List<RichTextSpan>();

        foreach (RichTextSpan span in _spans)
        {
            if (span.End <= start || span.Start >= end)
            {
                next.Add(span);
                continue;
            }

            if (span.Start < start)
                next.Add(new RichTextSpan(span.Start, start - span.Start, span.Style));

            if (span.End > end)
                next.Add(new RichTextSpan(end, span.End - end, span.Style));
        }

        next.Add(new RichTextSpan(start, length, style));
        next.Sort((a, b) => a.Start.CompareTo(b.Start));
        _spans.Clear();
        _spans.AddRange(MergeAdjacent(next));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyStyleToSelection(RichTextStyle style)
    {
        if (Text.SelectionLength > 0)
            ApplyStyle(Text.SelectionStart, Text.SelectionLength, style);
    }

    /// <summary>Overlay only explicitly supplied formatting, preserving other attributes.</summary>
    internal void ApplyStyleOverlay(int start, int length, RichTextStyle style) =>
        TransformStyle(start, length, current => current.Overlay(style));

    /// <summary>Transform each formatting run in a range without flattening its other attributes.</summary>
    internal void TransformStyle(int start, int length, Func<RichTextStyle, RichTextStyle> transform)
    {
        if (length <= 0) return;

        start = Math.Clamp(start, 0, Text.Buffer.Length);
        int end = (int)Math.Clamp((long)start + length, start, Text.Buffer.Length);
        if (start >= end) return;

        var boundaries = new SortedSet<int> { start, end };
        foreach (RichTextSpan span in _spans)
        {
            if (span.End <= start || span.Start >= end) continue;
            boundaries.Add(Math.Max(start, span.Start));
            boundaries.Add(Math.Min(end, span.End));
        }

        int[] points = boundaries.ToArray();
        var replacement = new List<RichTextSpan>(points.Length);
        for (int i = 0; i + 1 < points.Length; i++)
        {
            int segmentStart = points[i];
            int segmentLength = points[i + 1] - segmentStart;
            if (segmentLength <= 0) continue;

            RichTextStyle current = GetStyleAt(segmentStart);
            replacement.Add(new RichTextSpan(segmentStart, segmentLength, transform(current)));
        }

        var next = new List<RichTextSpan>(_spans.Count + replacement.Count);
        foreach (RichTextSpan span in _spans)
        {
            if (span.End <= start || span.Start >= end)
            {
                next.Add(span);
                continue;
            }

            if (span.Start < start)
                next.Add(new RichTextSpan(span.Start, start - span.Start, span.Style));
            if (span.End > end)
                next.Add(new RichTextSpan(end, span.End - end, span.Style));
        }

        next.AddRange(replacement);
        next.Sort((a, b) => a.Start.CompareTo(b.Start));
        _spans.Clear();
        _spans.AddRange(MergeAdjacent(next));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public RichTextStyle GetStyleAt(int index)
    {
        foreach (RichTextSpan span in _spans)
        {
            if (index >= span.Start && index < span.End)
                return span.Style;
        }

        return RichTextStyle.Empty;
    }

    /// <summary>Build <see cref="TextRun"/>s for a slice of the document.</summary>
    public List<TextRun> BuildRuns(int start, int length, Font baseFont, Color baseColor)
    {
        var text = Text.Buffer;
        int end = Math.Min(start + length, text.Length);
        start = Math.Clamp(start, 0, text.Length);
        var runs = new List<TextRun>();

        if (start >= end)
            return runs;

        int cursor = start;

        while (cursor < end)
        {
            RichTextStyle style = GetStyleAt(cursor);
            int runEnd = cursor + 1;

            while (runEnd < end && GetStyleAt(runEnd).Equals(style))
                runEnd++;

            runs.Add(style.ToRun(text.Substring(cursor, runEnd - cursor), baseFont, baseColor));
            cursor = runEnd;
        }

        return runs;
    }

    // Resolve weak and neutral characters with the whole line in scope. Each
    // directional run is already in visual order. Within an odd level the last
    // style fragment is drawn first, but its characters stay in logical order.
    internal List<TextRun> VisualRuns(int start, int length, Font baseFont, Color baseColor,
        FlowDirection direction)
    {
        if (_spans.Count == 0)
            return BuildRuns(start, length, baseFont, baseColor);

        string text = Text.Buffer.Substring(start, length);
        var result = new List<TextRun>();
        if (text.Length == 0) return result;

        BidiParagraph paragraph = BidiParagraph.Analyze(text, direction);
        foreach (BidiRun run in paragraph.LineRuns(0, text.Length))
        {
            int first = result.Count;
            int cursor = run.Start;
            while (cursor < run.End)
            {
                RichTextStyle style = GetStyleAt(start + cursor);
                int end = cursor + 1;
                while (end < run.End && GetStyleAt(start + end).Equals(style)) end++;

                result.Add(style.ToRun(text[cursor..end], baseFont, baseColor) with
                {
                    LogicalStart = cursor,
                    ResolvedRtl = run.IsRightToLeft,
                });
                cursor = end;
            }

            if (run.IsRightToLeft) result.Reverse(first, result.Count - first);
        }
        return result;
    }

    // Splitting a directional run at a colour or decoration boundary can
    // change kerning or joining. Keep the shaped line intact in that case.
    private static bool CanShareLayout(List<TextRun> runs, Font baseFont)
    {
        if (runs.Count < 2) return false;
        Font font = runs[0].Font ?? baseFont;
        bool rtl = false;
        foreach (TextRun run in runs)
        {
            if (!font.Equals(run.Font ?? baseFont)) return false;
            rtl |= run.ResolvedRtl == true;
        }
        return rtl;
    }

    internal void DrawLine(Graphics graphics, int start, int length, Rectangle bounds,
        Font font, Color color, FlowDirection direction)
    {
        if (length == 0) return;
        var runs = VisualRuns(start, length, font, color, direction);
        if (!CanShareLayout(runs, font))
        {
            graphics.DrawRuns(runs, bounds, font, color, HorizontalContentAlignment.Left, VerticalContentAlignment.Top);
            return;
        }

        string text = Text.Buffer.Substring(start, length);
        var layout = TextMeasurer.LayOutLine(text, runs[0].Font ?? font, direction);
        foreach (TextRun run in runs)
        {
            foreach (var (left, right) in layout.SelectionBounds(run.LogicalStart, run.LogicalStart + run.Text.Length))
            {
                graphics.Save();
                graphics.ClipRect(new Rectangle(bounds.X + left, bounds.Y, right - left, bounds.Height));
                graphics.DrawRuns([run with { Text = text, ResolvedRtl = direction == FlowDirection.RightToLeft }],
                    bounds, font, color, HorizontalContentAlignment.Left, VerticalContentAlignment.Top);
                graphics.Restore();
            }
        }
    }

    /// <summary>Lay out a document slice using the font of each formatting span.</summary>
    internal TextLineLayout LayoutLine(int start, int length, Font baseFont, FlowDirection direction)
    {
        var text = Text.Buffer;
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        string slice = text.Substring(start, length);
        if (length == 0) return TextLineLayout.Empty(direction == FlowDirection.RightToLeft);
        if (_spans.Count == 0) return TextMeasurer.LayOutLine(slice, baseFont, direction);

        List<TextRun> runs = VisualRuns(start, length, baseFont, Colors.Black, direction);
        if (CanShareLayout(runs, baseFont))
            return TextMeasurer.LayOutLine(slice, runs[0].Font ?? baseFont, direction);

        var pieces = new List<(int Start, TextLineLayout Layout)>(runs.Count);
        foreach (TextRun run in runs)
        {
            FlowDirection flow = run.ResolvedRtl == true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            pieces.Add((run.LogicalStart, TextMeasurer.LayOutLine(run.Text, run.Font ?? baseFont, flow)));
        }
        return TextLineLayout.Combine(slice, direction == FlowDirection.RightToLeft, pieces);
    }

    /// <summary>
    /// Measures only the line height. A line with no styled span uses the base
    /// font's metrics directly; building TextRuns for plain text would allocate
    /// a list and a substring for every line during RichTextBox measurement.
    /// </summary>
    internal float MeasureLineHeight(int start, int length, Font baseFont)
    {
        if (length <= 0)
            return TextMeasurer.LineHeight(baseFont);

        var text = Text.Buffer;
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        if (length == 0)
            return TextMeasurer.LineHeight(baseFont);

        int end = start + length;
        foreach (RichTextSpan span in _spans)
        {
            if (span.Start >= end)
                break;

            if (span.End > start)
                return MeasureLine(start, length, baseFont).Height;
        }

        return TextMeasurer.LineHeight(baseFont);
    }

    /// <summary>Measures a document slice with the same per-run fonts used for drawing.</summary>
    internal Size MeasureLine(int start, int length, Font baseFont, FlowDirection direction = FlowDirection.LeftToRight)
    {
        var text = Text.Buffer;
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);

        if (length == 0)
            return new Size(0, TextMeasurer.LineHeight(baseFont));

        List<TextRun> runs = VisualRuns(start, length, baseFont, Colors.Black, direction);
        if (CanShareLayout(runs, baseFont))
            return TextMeasurer.Current.MeasureRuns(
                [runs[0] with { Text = text.Substring(start, length), ResolvedRtl = direction == FlowDirection.RightToLeft }], baseFont);

        return TextMeasurer.Current.MeasureRuns(runs, baseFont);
    }

    /// <summary>Measures the advance of a slice, including every span's font selection.</summary>
    internal float MeasureRangeWidth(int start, int length, Font baseFont, FlowDirection direction = FlowDirection.LeftToRight)
    {
        if (length <= 0) return 0;
        return MeasureLine(start, length, baseFont, direction).Width;
    }

    private void ApplyTextEdit(TextEdit? edit, int removed, int inserted, bool replay)
    {
        if (edit is null)
        {
            _spans.Clear();
            return;
        }

        // Swap only the removed fragments. A redo also recovers formatting
        // applied to the inserted text before the user chose Undo.
        List<RichTextSpan>? restore = edit.RemovedSpans;
        edit.RemovedSpans = null;
        int start = edit.Position;
        int end = start + removed;
        if (removed > 0)
        {
            foreach (RichTextSpan span in _spans)
            {
                if (span.Start >= end) break;
                if (span.End <= start) continue;
                int from = Math.Max(start, span.Start);
                int to = Math.Min(end, span.End);
                (edit.RemovedSpans ??= []).Add(new RichTextSpan(from, to - from, span.Style));
            }
        }

        if (!replay || inserted == 0)
        {
            NotifyEdit(start, removed, inserted);
            return;
        }

        // Preserve both sides of a crossing run without extending its style
        // into unformatted gaps in the restored range.
        if (_spans.Count == 0 && restore is null) return;
        var next = new List<RichTextSpan>(_spans.Count + (restore?.Count ?? 0));
        foreach (RichTextSpan span in _spans)
        {
            if (span.Start >= start) break;
            next.Add(new RichTextSpan(span.Start, Math.Min(start, span.End) - span.Start, span.Style));
        }
        if (restore is not null) next.AddRange(restore);
        foreach (RichTextSpan span in _spans)
        {
            if (span.End <= end) continue;
            int from = Math.Max(end, span.Start);
            next.Add(new RichTextSpan(from + inserted - removed, span.End - from, span.Style));
        }
        _spans.Clear();
        _spans.AddRange(MergeAdjacent(next));
    }

    /// <summary>Shift spans after an insertion or deletion at <paramref name="position"/>.</summary>
    public void NotifyEdit(int position, int removedLength, int insertedLength)
    {
        int delta = insertedLength - removedLength;
        int removeEnd = position + removedLength;

        for (int i = _spans.Count - 1; i >= 0; i--)
        {
            RichTextSpan span = _spans[i];

            if (span.End <= position)
                continue;

            if (span.Start >= removeEnd)
            {
                span.Start += delta;
                continue;
            }

            // overlaps the edit: trim or drop
            // Only a run beginning before the edit can extend over the
            // replacement. A surviving suffix starts after it.
            int newStart = span.Start < position ? span.Start : position + insertedLength;
            int newEnd = Math.Max(span.End - removedLength, position) + insertedLength;

            if (span.Start >= position && span.End <= removeEnd)
            {
                _spans.RemoveAt(i);
                continue;
            }

            span.Start = newStart;
            span.Length = Math.Max(0, newEnd - newStart);

            if (span.Length == 0)
                _spans.RemoveAt(i);
        }
    }

    public string ToPlainText() => Text.Text;

    /// <summary>A simple markup dump: <c>**bold**</c>, <c>*italic*</c>, not a full format.</summary>
    public string ToSimpleMarkup()
    {
        string text = Text.Text;
        if (_spans.Count == 0) return text;

        var sb = new StringBuilder(text.Length + 32);
        int cursor = 0;

        foreach (RichTextSpan span in _spans.OrderBy(s => s.Start))
        {
            if (span.Start > cursor)
                sb.Append(text, cursor, span.Start - cursor);

            string piece = text.Substring(span.Start, Math.Min(span.Length, text.Length - span.Start));
            if (span.Style.Bold) sb.Append("**");
            if (span.Style.Italic) sb.Append('*');
            sb.Append(piece);
            if (span.Style.Italic) sb.Append('*');
            if (span.Style.Bold) sb.Append("**");
            cursor = span.End;
        }

        if (cursor < text.Length)
            sb.Append(text, cursor, text.Length - cursor);

        return sb.ToString();
    }

    private static List<RichTextSpan> MergeAdjacent(List<RichTextSpan> spans)
    {
        if (spans.Count == 0) return spans;

        var merged = new List<RichTextSpan> { spans[0] };

        for (int i = 1; i < spans.Count; i++)
        {
            RichTextSpan last = merged[^1];
            RichTextSpan cur = spans[i];

            if (last.End == cur.Start && last.Style == cur.Style)
                last.Length += cur.Length;
            else
                merged.Add(cur);
        }

        return merged;
    }
}
