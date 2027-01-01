using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Core.Text.Syntax;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public sealed class TextBufferTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TwoDistantEditsShareTheSourceUntilBothAreUndone(bool rightFirst)
    {
        string source = new('a', 2_000_000);
        var document = new TextDocument { Text = source };
        long before = GC.GetAllocatedBytesForCurrentThread();
        document.SetCaret(rightFirst ? source.Length - 1 : 1);
        document.Insert("x");
        document.SetCaret(rightFirst ? 1 : document.Buffer.Length - 1);
        document.Insert("y");
        string left = document.Buffer.Slice(0, 3).ToString();
        string right = document.Buffer.Slice(document.Buffer.Length - 3, 3).ToString();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 85_000, $"Two edits allocated {allocated} bytes.");
        Assert.Equal(rightFirst ? "aya" : "axa", left);
        Assert.Equal(rightFirst ? "axa" : "aya", right);
        string snapshot = document.Text;
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.Same(source, document.Text);
        Assert.True(document.Redo());
        Assert.True(document.Redo());
        Assert.Equal(snapshot, document.Text);
    }

    [Fact]
    public void AlternatingEditsKeepBothRangesAndTheSourceBetweenThemReadable()
    {
        string expected = new string('a', 50_000) + "\nabc\ndef\nghi\n" + new string('z', 50_000);
        var buffer = new GapTextBuffer(expected);
        void Change(int start, int removed, string insertion)
        {
            buffer.Replace(start, removed, insertion);
            expected = expected.Remove(start, removed).Insert(start, insertion);
            Assert.Equal(expected.Length, buffer.Length);
            Assert.Equal(expected.Count(c => c == '\n'), buffer.BreakCount);
            Assert.Equal(expected.Substring(49_998, 27), buffer.Slice(49_998, 27).ToString());
            for (int i = 49_999; i < 50_020; i++)
            {
                Assert.Equal(expected[i], buffer[i]);
                Assert.Equal(expected.IndexOf('\n', i), buffer.IndexOf('\n', i));
                Assert.Equal(expected.LastIndexOf('\n', i), buffer.LastBreakBefore(i + 1));
            }
            Assert.Equal(expected, buffer.Snapshot);
        }

        Change(50_009, 3, "👍🏽\n");
        Change(50_001, 3, "");
        Change(50_001, 0, "X\nY\n");
        Change(50_010, 4, "!");
        Change(50_002, 10, "\n");
    }

    [Fact]
    public void UndoRestoresTheSourceAndLetsTheNextEditMoveToTheOtherEnd()
    {
        string source = new('a', 100_000);
        var document = new TextDocument { Text = source };
        document.SetCaret(1);
        document.SetCaret(4, extendSelection: true);
        document.Insert("new");
        string changed = document.Text;
        document.Undo();
        Assert.Same(source, document.Text);
        Assert.Equal("anewa", changed[..5]);

        document.SetCaret(source.Length - 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Insert("!");
        document.Backspace();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < 85_000, $"Moving after undo allocated {bytes} bytes.");
        Assert.Same(source, document.Text);
    }

    [Fact]
    public void LocalTypingAndReadingAcrossAnEditDoNotCopyTheWholeDocument()
    {
        string source = new('a', 2_000_000);
        var document = new TextDocument { Text = source };
        document.SetCaret(1_000_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Insert("x");
        document.Insert("y");
        document.Backspace();
        string word = document.Buffer.Slice(999_998, 5).ToString();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("aaxaa", word);
        Assert.True(allocated < 85_000, $"Local edits allocated {allocated} bytes.");
        Assert.Equal(source.Insert(1_000_000, "x"), document.Text);
    }

    [Fact]
    public void ReplacingAcrossBothEdgesKeepsBreaksAndSnapshotsUntilADistantEdit()
    {
        const int center = 50_000;
        string source = new string('a', center) + "\nold\n" + new string('b', center);
        var buffer = new GapTextBuffer(source);
        buffer.Replace(center + 1, 3, "x\ny");
        string first = buffer.Snapshot;
        Assert.Same(first, buffer.Snapshot);
        buffer.Replace(center + 2, 1, "👍🏽");
        Assert.Equal(center, buffer.Previous(center + 1));
        Assert.Equal(center + 2, buffer.Previous(center + 6));
        Assert.Equal(center + 6, buffer.Next(center + 2));
        Assert.Equal("\nx👍🏽y\n", buffer.Substring(center, 8));
        Assert.Equal(2, buffer.BreakCount);
        Assert.Equal(center + 7, buffer.IndexOf('\n', center + 1));
        Assert.Equal(center, buffer.LastBreakBefore(center + 7));

        buffer.Replace(center - 1, 10, "p\nq");
        Assert.Equal(1, buffer.BreakCount);
        Assert.Equal(center, buffer.IndexOf('\n'));
        Assert.Equal(center, buffer.LastBreakBefore(buffer.Length));
        Assert.Equal("ap\nqb", buffer.Slice(center - 2, 5).ToString());
        buffer.Replace(1, 1, "start");
        buffer.Replace(buffer.Length - 1, 1, "end");
        Assert.Equal("astart" + new string('a', center - 3) + "p\nq" + new string('b', center - 2) + "end",
            buffer.Snapshot);
        Assert.Equal(source.Replace("old", "x\ny", StringComparison.Ordinal), first);
    }

    [Fact]
    public void LocalEditsMatchAStringWhenTheEditOutgrowsItsBuffer()
    {
        var random = new Random(57);
        string expected = new('a', 100_000);
        var buffer = new GapTextBuffer(expected);
        int position = 50_000;
        for (int i = 0; i < 400; i++)
        {
            int start = position - random.Next(4);
            int removed = random.Next(4);
            string insertion = i % 3 == 0 ? "\nabc\n" : "123456";
            buffer.Replace(start, removed, insertion);
            expected = expected.Remove(start, removed).Insert(start, insertion);
            position = start + insertion.Length;
            Assert.Equal(expected.Length, buffer.Length);
            Assert.Equal(expected.Substring(start - 10, 25), buffer.Slice(start - 10, 25).ToString());
            Assert.Equal(expected.IndexOf('\n', start), buffer.IndexOf('\n', start));
            Assert.Equal(expected.LastIndexOf('\n', position - 1), buffer.LastBreakBefore(position));
            Assert.Equal(expected[position], buffer[position]);
        }
        Assert.Equal(expected, buffer.Snapshot);
    }

    [Fact]
    public void SplittingAndJoiningALargeDocumentReusesTheLineIndex()
    {
        var document = new TextDocument { IsMultiline = true, Text = string.Concat(Enumerable.Repeat("abc\n", 50_000)) };
        document.SetCaret(document.FromPosition(25_000, 2));
        document.Insert("\n");
        document.Backspace();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
        {
            document.Insert("\n");
            _ = document.FromPosition(49_999, 1);
            document.Backspace();
            _ = document.ToPosition(document.CaretIndex);
            document.ClearHistory();
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(bytes < 100_000, $"64 line splits and joins allocated {bytes} bytes.");
        Assert.Equal(50_001, document.LineCount);
        Assert.Equal((25_000, 2), document.ToPosition(document.CaretIndex));
    }

    [Fact]
    public void MovingTheLineGapPreservesLazyShiftsAcrossUndoAndRedo()
    {
        var random = new Random(230);
        string text = string.Concat(Enumerable.Repeat("abc\n", 1200));
        var document = new TextDocument { IsMultiline = true, Text = text, MergeWindow = TimeSpan.MinValue };
        Assert.Equal(1201, document.LineCount);
        string[] pieces = ["\n", "\n\n", "a", "abc\ndef", "", "\r\n", "🚀"];
        for (int i = 0; i < 400; i++)
        {
            int start = random.Next(text.Length);
            int length = Math.Min(text.Length - start, random.Next(1, 7));
            string piece = pieces[random.Next(pieces.Length)];
            document.SetCaret(start);
            document.SetCaret(start + length, extendSelection: true);
            document.Insert(piece);
            string next = text.Remove(start, length).Insert(start, piece);
            Check(next);
            Assert.True(document.Undo());
            Check(text);
            Assert.True(document.Redo());
            Check(next);
            text = next;
        }

        void Check(string expected)
        {
            int[] starts = [0, .. Enumerable.Range(0, expected.Length).Where(i => expected[i] == '\n').Select(i => i + 1)];
            Assert.Equal(starts.Length, document.LineCount);
            foreach (int line in new[] { 0, random.Next(starts.Length), starts.Length - 1 })
            {
                int offset = starts[line];
                Assert.Equal(offset, document.FromPosition(line, 0));
                Assert.Equal((line, 0), document.ToPosition(offset));
                int end = line + 1 == starts.Length ? expected.Length : starts[line + 1] - 1;
                Assert.Equal((line, end - offset), document.ToPosition(end));
            }
        }
    }

    [Fact]
    public void RandomEditsKeepLinesAndSnapshotsConsistent()
    {
        var random = new Random(57);
        string expected = new('a', 5000);
        var document = new TextDocument { Text = expected, IsMultiline = true };
        string[] pieces = ["abc", "\r\n", "👍🏽", "x\u0301", "", "\n", new string('b', 400)];

        for (int i = 0; i < 500; i++)
        {
            string before = document.Text;
            int start = random.Next(expected.Length + 1);
            int end = random.Next(start, expected.Length + 1);
            string piece = pieces[random.Next(pieces.Length)];
            document.SetCaret(start);
            document.SetCaret(end, extendSelection: true);
            Assert.Equal(expected[start..end], document.SelectedText);
            document.Insert(piece);
            Assert.Equal(expected, before);
            expected = expected[..start] + piece + expected[end..];
            string[] lines = expected.Split('\n');
            Assert.Equal(lines.Length, document.LineCount);
            for (int line = 0; line < lines.Length; line++)
                Assert.Equal(lines[line], document.GetLineText(line));
            Assert.Equal(expected, document.Text);
            Assert.Same(document.Text, document.Text);
        }
    }

    [Fact]
    public void BackspaceRemovesTheWholeClusterAcrossTheGap()
    {
        string cluster = "e" + new string('\u0301', 64);
        var document = new TextDocument { Text = cluster + "\r\nZ", IsMultiline = true };
        document.SetCaret(12);
        document.Insert("\u0301");
        document.SetCaret(cluster.Length + 1);
        document.Backspace();
        Assert.Equal("\r\nZ", document.Text);
        document.Undo();
        Assert.Equal(cluster + "\u0301\r\nZ", document.Text);
        document.Redo();
        document.SetCaret(2);
        document.Backspace();
        Assert.Equal("Z", document.Text);
        document.MaxLength = 2;
        document.Insert("👍🏽a");
        Assert.Equal("👍🏽Z", document.Text);
    }

    [Fact]
    public void IncrementalHighlightingMatchesAFreshScan()
    {
        var rules = SyntaxRuleSet.CSharp();
        var incremental = new SyntaxTokenizer(rules);
        var fresh = new SyntaxTokenizer(rules);
        var document = new TextDocument { Text = "xif (true)\n/* comment\n*/ return 42;\nint y;", IsMultiline = true };
        incremental.Retokenize(document.Text);
        document.EditApplied += (start, removed, inserted) =>
        {
            incremental.ApplyBufferEdit(document.Buffer, start, removed, inserted);
            fresh.Retokenize(document.Text);
            Assert.Equal(fresh.Tokens.ToArray(), incremental.Tokens.ToArray());
        };
        document.Delete();
        document.SetCaret(document.FromPosition(2, 0));
        document.Delete();
        document.Undo();
        document.Redo();
        document.Insert("*");
        document.SetCaret(0);
        document.Insert("//\n");
        document.Text = "/* open\n";
        document.SetCaret(document.Text.Length);
        document.Insert("return 42;");
        document.Insert(" */ int value;");
        document.Undo();
    }

    [Fact]
    public void UnboundCodeEditDoesNotCopyTheDocumentOnEveryKey()
    {
        var editor = new CodeEdit { Text = string.Concat(Enumerable.Repeat("int value = 1;\n", 5000)) };
        var document = editor.Document;
        document.SetCaret(document.FromPosition(2500, 5));
        document.Insert("x");
        document.Backspace();
        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Insert("x");
        document.Backspace();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 100_000, $"Allocated {allocated} bytes for two local edits.");
        Assert.Equal("int value = 1;", document.GetLineText(2500));
    }

    [Fact]
    public void TokenOffsetsMatchFullScansAfterDistantEdits()
    {
        var rules = SyntaxRuleSet.CSharp();
        var tokenizer = new SyntaxTokenizer(rules);
        var reference = new SyntaxTokenizer(rules);
        var document = new TextDocument
        {
            Text = string.Concat(Enumerable.Repeat("int number = 42; // comment\n", 100)),
            IsMultiline = true,
        };
        tokenizer.Retokenize(document.Text);
        document.EditApplied += (start, removed, inserted) =>
        {
            tokenizer.ApplyBufferEdit(document.Buffer, start, removed, inserted);
            reference.Retokenize(document.Text);
            Assert.Equal(reference.Tokens.ToArray(), tokenizer.Tokens.ToArray());
            foreach (SyntaxToken token in reference.Tokens)
                Assert.Same(token.Style, tokenizer.StyleAt(token.Start));
        };

        for (int i = 0; i < 20; i++)
        {
            document.SetCaret(document.FromPosition(i % 2 == 0 ? 1 : 90, 4));
            document.Insert("long");
            document.Undo();
            document.Redo();
            document.Undo();
        }
    }

    [Fact]
    public void FoldIndexCountsNestedHiddenLinesOnce()
    {
        var editor = new CodeEdit { Text = "{\n{\ninside\n}\n}\nafter\n{\nlast\n}\nend" };
        editor.ToggleFold(1);
        editor.ToggleFold(0);
        editor.ToggleFold(6);

        Assert.Equal(4, editor.VisibleLinesBefore(10));
        Assert.Equal(new[] { 0, 5, 6, 9 }, Enumerable.Range(0, 4).Select(editor.VisualToDocumentLine).ToArray());
        Assert.True(editor.IsLineHidden(1));
        Assert.True(editor.IsLineHidden(8));
        Assert.False(editor.IsLineHidden(6));

        editor.ToggleFold(0);
        Assert.Equal(new[] { 0, 1, 4, 5, 6, 9 }, Enumerable.Range(0, 6).Select(editor.VisualToDocumentLine).ToArray());
        editor.IsFoldingEnabled = false;
        Assert.Equal(10, editor.VisibleLinesBefore(10));
        Assert.Equal(8, editor.VisualToDocumentLine(8));
        editor.IsFoldingEnabled = true;
        editor.Document.SetCaret(0);
        editor.Document.Insert("prefix\n");
        Assert.True(editor.IsLineHidden(3));
        Assert.Contains(2, editor.FoldedLineStarts);
        editor.ExpandAllFolds();
        Assert.Equal(11, editor.VisibleLinesBefore(11));
    }

    [Fact]
    public void ReplacingOneCharacterDoesNotCopyTheFoldingSuffix()
    {
        var editor = new CodeEdit
        {
            SyntaxRules = null,
            Text = string.Concat(Enumerable.Repeat("class X {\nint value;\n}\n", 12_000)),
        };
        var document = editor.Document;
        document.SetCaret(6);
        document.SetCaret(7, extendSelection: true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        document.Insert("Y");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 200_000, $"A single replacement allocated {allocated} bytes.");
        Assert.InRange(editor.FoldLastScannedCharacters, 1, 25);
        Assert.Equal(12_000, editor.FoldRegions.Count);
    }

    [Fact]
    public void ANewFirstLineAndAnUnterminatedCommentMatchFreshFolding()
    {
        var editor = new CodeEdit { Text = "{\n{\n}\n}\n{\n}\n" };
        var fresh = new CodeEdit();
        foreach (string change in new[] { "\n", "/*", "*/", "{\n}\n", "x" })
        {
            editor.Document.Insert(change);
            fresh.Text = editor.Text;
            Assert.Equal(fresh.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
            editor.Document.Undo();
            fresh.Text = editor.Text;
            Assert.Equal(fresh.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
            editor.Document.Redo();
        }
    }

    [Fact]
    public void ReusedNestedBraceStacksMatchFullParsingAfterOffsetChanges()
    {
        var editor = new CodeEdit
        {
            Text = "class C {\n" + string.Concat(Enumerable.Repeat(
                "void M() {\nif (true) {\nint value;\n}\n}\n", 100)) + "}",
        };
        var document = editor.Document;
        var fresh = new CodeEdit();
        for (int i = 0; i < 12; i++)
        {
            document.SetCaret(document.FromPosition(i % 2 == 0 ? 8 : 403, 6));
            document.Insert(i % 3 == 0 ? "x\n" : "x");
            fresh.Text = document.Text;
            Assert.Equal(fresh.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
            document.Undo();
            fresh.Text = document.Text;
            Assert.Equal(fresh.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
            document.Redo();
            fresh.Text = document.Text;
            Assert.Equal(fresh.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
        }
    }

    [Fact]
    public void TypingInsideAWordDefersOffsetsUntilTheNextStructuralEdit()
    {
        var editor = new CodeEdit { Text = "class ABC {\nvoid Method() {\nwork();\n}\n}" };
        var document = editor.Document;
        editor.ToggleFold(1);
        document.SetCaret(7);
        foreach (char c in "prefix")
        {
            document.Insert(c.ToString());
            Assert.Equal(0, editor.FoldLastScannedCharacters);
        }
        document.Backspace();
        Assert.Equal(0, editor.FoldLastScannedCharacters);
        document.Insert("\n");
        Assert.Contains(2, editor.FoldedLineStarts);
        Assert.Equal(new CodeEdit { Text = document.Text }.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
        document.SetCaret(document.FromPosition(2, 8));
        document.Delete();
        document.Delete();
        document.SetCaret(document.FromPosition(3, 0));
        document.Insert("/*");
        Assert.Equal(new CodeEdit { Text = document.Text }.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
        document.Undo();
        Assert.Equal(new CodeEdit { Text = document.Text }.FoldRegions.ToArray(), editor.FoldRegions.ToArray());
    }

    [Fact]
    public void DrawingNearEndOfLargeFoldedDocumentVisitsOnlyViewportRows()
    {
        var editor = new DrawingEditor
        {
            Text = string.Concat(Enumerable.Repeat("{\nint x;\n}\n", 10_000)),
        };
        editor.Measure(new Size(400, 240));
        editor.Arrange(new Rectangle(0, 0, 400, 240));
        editor.CollapseAllFolds();
        editor.Document.SetCaret(editor.Document.Buffer.Length);
        editor.DrawFrame();
        Assert.InRange(editor.LastDrawnLineCount, 1, 40);
        Assert.Equal(30_000, editor.VisualToDocumentLine(10_000));
    }

    private sealed class Highlights(Color brush) : HeadlessGraphics
    {
        public int Count { get; set; }
        public override void FillRectangle(Rectangle rect, Color color)
        {
            if (color == brush) Count++;
        }
    }

    [Fact]
    public void ClearingAWordSelectionRestoresOnlyAnExplicitSearch()
    {
        var editor = new DrawingEditor { Text = "one one two" };
        editor.Measure(new Size(400, 240));
        editor.Arrange(new Rectangle(0, 0, 400, 240));
        var highlights = new Highlights(editor.OccurrenceBrush);
        editor.Document.SetCaret(0);
        editor.Document.SetCaret(3, extendSelection: true);
        editor.DrawFrame(highlights);
        Assert.Equal(1, highlights.Count);
        highlights.Count = 0;
        editor.Document.SetCaret(5);
        editor.DrawFrame(highlights);
        Assert.Equal(0, highlights.Count);
        editor.HighlightOccurrences("two");
        editor.Document.SetCaret(0);
        editor.Document.SetCaret(3, extendSelection: true);
        editor.Document.SetCaret(5);
        editor.DrawFrame(highlights);
        Assert.Equal(1, highlights.Count);
    }

    private sealed class DrawingEditor : CodeEdit
    {
        internal void DrawFrame(HeadlessGraphics? graphics = null) => DrawContent(graphics ?? new HeadlessGraphics());
    }
}
