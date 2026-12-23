using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Core.Text.Syntax;
using ZeppelinForms.Forms.Controls.Text;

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
}
