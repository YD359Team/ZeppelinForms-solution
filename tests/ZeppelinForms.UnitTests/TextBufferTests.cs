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

    private sealed class DrawingEditor : CodeEdit
    {
        internal void DrawFrame() => DrawContent(new HeadlessGraphics());
    }
}
