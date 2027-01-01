using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Forms.Controls.Text;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class EditorHistoryLimitTests
{
    [Fact]
    public void WrapAroundAndANewBranchKeepOnlyReachableEdits()
    {
        var document = new TextDocument { UndoLimit = 3, MergeWindow = TimeSpan.MinValue };
        foreach (char c in "0123456789") document.Insert(c.ToString());
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        document.Insert("x");
        Assert.False(document.CanRedo);
        Assert.True(document.Undo());
        Assert.True(document.Undo());
        Assert.False(document.CanUndo);
        Assert.Equal("0123456", document.Text);
        Assert.True(document.Redo());
        Assert.True(document.Redo());
        Assert.Equal("01234567x", document.Text);
    }

    [Fact]
    public void LoweringTheLimitKeepsTheNearestRedoSteps()
    {
        var document = new TextDocument { MergeWindow = TimeSpan.MinValue };
        foreach (char c in "abcde") document.Insert(c.ToString());
        while (document.Undo()) { }
        document.UndoLimit = 2;
        Assert.True(document.Redo());
        Assert.True(document.Redo());
        Assert.False(document.CanRedo);
        Assert.Equal("ab", document.Text);
        document.UndoTextByteLimit = 2;
        Assert.True(document.Undo());
        Assert.False(document.CanUndo);
        Assert.Equal("a", document.Text);
    }

    [Fact]
    public void MergedTypingAndRemovedTextCountAgainstTheSameByteBudget()
    {
        var document = new TextDocument { UndoTextByteLimit = 6, MergeWindow = TimeSpan.FromDays(1) };
        document.Insert("a");
        document.Insert("🚀");
        Assert.True(document.Undo());
        Assert.Equal(string.Empty, document.Text);
        Assert.True(document.Redo());
        document.SelectAll();
        document.Insert("q");
        Assert.False(document.CanUndo);
        Assert.False(document.CanRedo);
        Assert.Equal("q", document.Text);
        document.Insert("z");
        Assert.True(document.Undo());
        Assert.Equal("q", document.Text);
    }

    [Fact]
    public void AZeroLimitClearsBothDirectionsAndStillUpdatesFormatting()
    {
        var rich = new RichTextDocument { Content = "xyz" };
        rich.ApplyStyle(0, 3, new RichTextStyle { Bold = true });
        rich.Text.SetCaret(3);
        rich.Text.Backspace();
        rich.Text.Backspace();
        Assert.True(rich.Text.Undo());
        rich.Text.UndoLimit = 0;
        rich.Text.Backspace();
        Assert.False(rich.Text.CanUndo);
        Assert.False(rich.Text.CanRedo);
        Assert.Equal("x", rich.Content);
        Assert.Equal(1, Assert.Single(rich.Spans).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => rich.Text.UndoLimit = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => rich.Text.UndoTextByteLimit = -1);
    }

    [Fact]
    public void EditorsForwardTheirLimitsToTheDocument()
    {
        var code = new CodeEdit { UndoLimit = 7 };
        var rich = new RichTextBox { UndoTextByteLimit = 100 };
        var pages = new DocumentEdit { UndoLimit = 8 };
        var field = new TextBox { UndoLimit = 0 };
        Assert.Equal(7, code.Document.UndoLimit);
        Assert.Equal(100L, rich.Document.Text.UndoTextByteLimit);
        Assert.Equal(8, pages.Document.Text.UndoLimit);
        Assert.Equal(0, field.UndoLimit);
    }
}
