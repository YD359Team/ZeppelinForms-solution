using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

/// <summary>Input methods: the text they compose is shown underlined at the caret and
/// isn't in the text until committed; the field tells the window where its caret is.</summary>
[Collection("Platform")]
public class TextCompositionTests
{
    private sealed class Recorder : HeadlessGraphics
    {
        public List<string> Lines { get; } = [];

        public List<Rectangle> Fills { get; } = [];

        public override void FillRectangle(Rectangle rect, Color color)
        {
            Fills.Add(rect);
            base.FillRectangle(rect, color);
        }

        public override void DrawTextLine(
            string text, Rectangle rect, Color color, Font font,
            HorizontalContentAlignment hAlign = HorizontalContentAlignment.Left,
            VerticalContentAlignment vAlign = VerticalContentAlignment.Center)
        {
            Lines.Add(text);
            base.DrawTextLine(text, rect, color, font, hAlign, vAlign);
        }
    }

    private static (Form Form, HeadlessWindow Window, TextBox Box, Button Other) Show(string text = "")
    {
        var box = new TextBox { Text = text, Font = Font.Default.WithSize(10), Size = new Size(300, 30) };
        var other = new Button { Text = "Other" };

        var form = new Form
        {
            Size = new Size(400, 200),
            Content = new StackPanel { Orientation = Orientation.Vertical, Children = { box, other } },
        };

        var window = (HeadlessWindow)new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();

        Point abs = box.GetAbsolutePosition();
        HeadlessInput.Click(form, abs.X + box.ContentBounds.X + 1, abs.Y + box.ContentBounds.Y + 5);

        return (form, window, box, other);
    }

    private static Recorder Render(Form form)
    {
        var recorder = new Recorder();
        form.UpdateLayout();
        ElementTreeRenderer.Draw(form.Content!, recorder);
        return recorder;
    }

    [Fact]
    public void WindowFocusLossDropsThePreviewWithoutChangingTheSelection()
    {
        var (form, _, box, _) = Show("abc");
        box.Select(1, 1);
        HeadlessInput.Compose(form, "ka");
        Assert.Contains("akac", Render(form).Lines);

        form.OnWindowFocusLost();

        Assert.Contains("abc", Render(form).Lines);
        Assert.Equal("b", box.SelectedText);
        Assert.False(box.CanUndo);
    }

    [Fact]
    public void ReturningToTheSameFieldCannotReviveAnOldInputBatch()
    {
        var (form, _, box, other) = Show();
        int version = form.TextInputVersion;
        Assert.True(other.Focus());
        Assert.True(box.Focus());
        form.DeliverText("stale", version);
        Assert.Equal(string.Empty, box.Text);

        HeadlessInput.CommitComposition(form, "東京");
        Assert.Equal("東京", box.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACommitCannotFollowFocusIntoAnotherField(bool moveBeforeInsertion)
    {
        var first = new TextBox();
        var second = new TextBox { Text = "keep" };
        var form = new Form
        {
            Size = new Size(480, 200),
            Content = new StackPanel { Children = { first, second } },
        };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();
        Assert.True(first.Focus());
        if (moveBeforeInsertion)
            form.TextInput += (_, _) => second.Focus();
        else
            first.TextChanged += (_, _) => second.Focus();

        HeadlessInput.Compose(form, "tokyo");
        HeadlessInput.CommitComposition(form, "東京");

        Assert.True(second.IsFocused);
        Assert.Equal(moveBeforeInsertion ? string.Empty : "東", first.Text);
        Assert.Equal("keep", second.Text);
    }

    [Fact]
    public void TheCompositionIsShownButNotInTheText()
    {
        var (form, _, box, _) = Show("ab");
        box.Select(1, 0);

        HeadlessInput.Compose(form, "ni");

        Assert.Equal("ab", box.Text);
        Assert.Contains("anib", Render(form).Lines);
    }

    [Fact]
    public void ACommitGoesInAsTyped()
    {
        var (form, _, box, _) = Show("ab");
        box.Select(1, 0);

        HeadlessInput.Compose(form, "ni");
        HeadlessInput.CommitComposition(form, "你");

        Assert.Equal("a你b", box.Text);
        Assert.Equal(2, box.CaretIndex);
        Assert.Contains("a你b", Render(form).Lines);
    }

    [Fact]
    public void TheCompositionIsUnderlined()
    {
        var (form, _, box, _) = Show();
        HeadlessInput.Compose(form, "ka");

        Rectangle content = box.ContentBounds;

        // a thin line under the two letters: 12 pixels at size 10
        Assert.Contains(Render(form).Fills, r => Math.Abs(r.X - content.X) < 0.5f && Math.Abs(r.Width - 12) < 0.5f && r.Height <= 2);
    }

    [Fact]
    public void ACancelledCompositionLeavesNothing()
    {
        var (form, _, box, _) = Show("x");

        HeadlessInput.Compose(form, "ka");
        HeadlessInput.Compose(form, string.Empty);

        Assert.Equal("x", box.Text);
        Assert.Contains("x", Render(form).Lines);
    }

    [Fact]
    public void OnlyThePreviewReplacesTheSelectionUntilCommit()
    {
        var (form, _, box, other) = Show("abcd");
        box.Select(1, 2);
        HeadlessInput.Compose(form, "ka");

        Assert.Contains("akad", Render(form).Lines);
        Assert.Equal("abcd", box.Text);
        Assert.Equal("bc", box.SelectedText);
        Assert.False(box.CanUndo);

        Assert.True(other.Focus());
        Assert.Contains("abcd", Render(form).Lines);
        Assert.True(box.Focus());
        box.Select(1, 2);
        HeadlessInput.Compose(form, "ki");
        HeadlessInput.CommitComposition(form, "木");
        Assert.Equal("a木d", box.Text);
        box.Undo();
        Assert.Equal("abcd", box.Text);
    }

    [Fact]
    public void VirtualSpaceBecomesTextOnlyOnCommit()
    {
        var (form, _, box, _) = Show("a");
        box.IsMultiline = true;
        box.WordWrap = false;
        box.AllowCaretPastLineEnd = true;
        box.Select(1, 0);
        HeadlessInput.PressKey(form, Key.Right);
        HeadlessInput.Compose(form, "ka");
        Assert.Contains("a ka", Render(form).Lines);
        HeadlessInput.Compose(form, string.Empty);
        Assert.Equal("a", box.Text);
        Assert.Equal(1, box.VirtualSpaces);
        HeadlessInput.CommitComposition(form, "か");
        Assert.Equal("a か", box.Text);
        box.Undo();
        Assert.Equal("a", box.Text);
    }

    [Fact]
    public void CommittingAnEmojiInsertsBothHalvesTogether()
    {
        var (form, _, box, _) = Show("ab");
        box.Select(1, 0);
        HeadlessInput.CommitComposition(form, "🚀");
        Assert.Equal("a🚀b", box.Text);
        box.Undo();
        Assert.Equal("ab", box.Text);
    }

    [Fact]
    public void CodeCompositionLeavesTheSelectionUntilCommit()
    {
        var editor = new CodeEdit { Text = "abcd" };
        CheckComposition(editor, editor.Document);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoAfterCompositionRestoresTheSelectedStyle(bool paged)
    {
        TextInputControl editor = paged ? new DocumentEdit() : new RichTextBox();
        RichTextDocument rich = editor is DocumentEdit page ? page.Document : ((RichTextBox)editor).Document;
        rich.Content = "abcd";
        rich.ApplyStyle(1, 2, RichTextStyle.Empty.WithBold());

        CheckComposition(editor, rich.Text);

        Assert.False(rich.GetStyleAt(0).Bold);
        Assert.True(rich.GetStyleAt(1).Bold);
        Assert.True(rich.GetStyleAt(2).Bold);
        Assert.False(rich.GetStyleAt(3).Bold);
    }

    [Fact]
    public void ReplayingAReplacementKeepsTheUnstyledGapAndBothEdges()
    {
        var rich = new RichTextDocument { Content = "abcdef" };
        rich.ApplyStyle(0, 2, RichTextStyle.Empty.WithBold());
        rich.ApplyStyle(4, 2, RichTextStyle.Empty.WithItalic());
        rich.Text.SetCaret(1);
        rich.Text.SetCaret(5, extendSelection: true);
        rich.Text.Insert("X");
        rich.ApplyStyle(1, 1, new RichTextStyle { Underline = true });

        for (int i = 0; i < 2; i++)
        {
            Assert.True(rich.Text.Undo());
            Assert.Equal("abcdef", rich.Content);
            Assert.True(rich.GetStyleAt(1).Bold);
            Assert.Equal(RichTextStyle.Empty, rich.GetStyleAt(2));
            Assert.Equal(RichTextStyle.Empty, rich.GetStyleAt(3));
            Assert.True(rich.GetStyleAt(4).Italic);
            Assert.True(rich.Text.Redo());
            Assert.Equal("aXf", rich.Content);
            Assert.True(rich.GetStyleAt(0).Bold);
            Assert.True(rich.GetStyleAt(1).Underline);
            Assert.True(rich.GetStyleAt(2).Italic);
        }
    }

    private static void CheckComposition(TextInputControl editor, TextDocument document)
    {
        var other = new Button();
        editor.Size = new Size(480, 300);
        var form = new Form
        {
            Size = new Size(640, 480),
            Content = new StackPanel { Orientation = Orientation.Vertical, Children = { editor, other } },
        };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();
        Assert.True(editor.Focus());
        document.SetCaret(3);
        document.SetCaret(1, extendSelection: true);
        int changes = 0;
        document.Changed += (_, _) => changes++;

        HeadlessInput.Compose(form, "k");
        HeadlessInput.Compose(form, "ka");
        HeadlessInput.PressKey(form, Key.Backspace);
        HeadlessInput.Compose(form, string.Empty);
        Assert.Equal("bc", document.SelectedText);
        Assert.Equal(1, document.CaretIndex);

        HeadlessInput.Compose(form, "ka");
        Assert.True(other.Focus());
        Assert.Equal("abcd", document.Text);
        Assert.Equal(0, changes);
        Assert.True(editor.Focus());
        Assert.Equal("bc", document.SelectedText);

        HeadlessInput.Compose(form, "ki");
        HeadlessInput.CommitComposition(form, "木");
        Assert.Equal("a木d", document.Text);
        Assert.Equal(1, changes);
        Assert.True(document.Undo());
        Assert.Equal("abcd", document.Text);
    }

    [Fact]
    public void KeysBelongToTheInputMethodWhileItComposes()
    {
        var (form, _, box, _) = Show("abc");
        box.Select(1, 0);

        HeadlessInput.Compose(form, "ka");
        HeadlessInput.PressKey(form, Key.Backspace);
        HeadlessInput.PressKey(form, Key.Left);

        Assert.Equal("abc", box.Text);
        Assert.Equal(1, box.CaretIndex);
    }

    [Fact]
    public void APasswordFieldTakesOnlyCommittedText()
    {
        var (form, _, box, _) = Show();
        box.PasswordChar = '*';

        HeadlessInput.Compose(form, "ka");
        Assert.DoesNotContain(Render(form).Lines, l => l.Length > 0);

        HeadlessInput.CommitComposition(form, "ka");
        Assert.Equal("ka", box.Text);
    }

    [Fact]
    public void TheWindowLearnsWhereTheCaretIs()
    {
        var (form, window, box, other) = Show("abc");
        box.Select(3, 0);
        Render(form);

        Point abs = box.GetAbsolutePosition();
        Assert.NotNull(window.TextInputArea);
        Assert.Equal(abs.X + box.ContentBounds.X + 18, window.TextInputArea!.Value.X, 0.5f);

        // focus on a button: no text is being typed anywhere
        HeadlessInput.PressKey(form, Key.Tab);
        Assert.True(other.IsFocused);
        Assert.Null(window.TextInputArea);
    }

    [Fact]
    public void AClickDropsTheComposition()
    {
        var (form, _, box, _) = Show("abc");

        HeadlessInput.Compose(form, "ka");

        Point abs = box.GetAbsolutePosition();
        HeadlessInput.Click(form, abs.X + box.ContentBounds.X + 1, abs.Y + box.ContentBounds.Y + 5);

        Assert.Equal("abc", box.Text);
        Assert.Contains("abc", Render(form).Lines);
    }
}
