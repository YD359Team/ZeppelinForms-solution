using Xunit;
using ZeppelinForms.Core.Text;

namespace ZeppelinForms.UnitTests;

public class WordDeletionTests
{
    [Fact]
    public void FormattingToTheEndClampsAnOversizedRange()
    {
        var document = new RichTextDocument { Content = "abc" };
        document.ApplyStyle(1, int.MaxValue, new RichTextStyle { Bold = true });
        var span = Assert.Single(document.Spans);
        Assert.Equal(1, span.Start);
        Assert.Equal(2, span.Length);
    }

    [Theory]
    [InlineData(true, 7, "one  three")]
    [InlineData(false, 4, "one three")]
    public void DeletingAWordIsOneUndoStep(bool backward, int caret, string expected)
    {
        var document = new TextDocument { Text = "one two three" };
        document.SetCaret(caret);
        document.DeleteWord(backward);
        Assert.Equal(expected, document.Text);
        Assert.True(document.Undo());
        Assert.Equal("one two three", document.Text);
        Assert.Equal(caret, document.CaretIndex);
    }

    [Fact]
    public void WordDeletionRespectsAnExistingSelection()
    {
        var document = new TextDocument { Text = "a🚀b" };
        document.SetCaret(1);
        document.SetCaret(3, extendSelection: true);
        document.DeleteWord(backward: true);
        Assert.Equal("ab", document.Text);
    }
}
