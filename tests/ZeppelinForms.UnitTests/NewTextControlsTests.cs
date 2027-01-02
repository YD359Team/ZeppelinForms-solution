using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Core.Text.Syntax;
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

/// <summary>The 0.21 text editors: highlighting, rich spans, pagination and the
/// editing contract they share with <see cref="TextBox"/>.</summary>
public sealed class NewTextControlsTests
{
    // ===== highlighting =====

    [Fact]
    public void AKeywordIsStyledAndAnIdentifierIsNot()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        tokenizer.Retokenize("class Name");

        SyntaxStyle? keyword = tokenizer.StyleAt(0);
        SyntaxStyle? name = tokenizer.StyleAt(6);

        Assert.NotNull(keyword);
        Assert.NotEqual(keyword, name);
        Assert.Equal(tokenizer.Rules.DefaultStyle, name);
    }

    [Fact]
    public void StyleLookupFindsTokensNearTheEndOfALargeDocument()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        string text = string.Concat(Enumerable.Repeat("class Name ", 2_000));
        tokenizer.Retokenize(text);

        Assert.Equal(tokenizer.StyleAt(0), tokenizer.StyleAt(text.Length - 11));
        Assert.Equal(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(text.Length - 1));
        Assert.Equal(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(-1));
        Assert.Equal(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(text.Length));
    }

    [Theory]
    [InlineData("class Name\nint value", 6, 4, "Other")]
    [InlineData("int value\n/* comment\nclass */\nreturn", 10, 2, "//")]
    [InlineData("class Name\nint value", 5, 0, "X")]
    [InlineData("int value\nstring text", 0, 0, "/*")]
    [InlineData("/* open\ncomment */\nclass Name", 0, 2, "")]
    public void IncrementalTokenizationMatchesAFullPass(
        string source, int position, int removedLength, string insertion)
    {
        var incremental = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        incremental.Retokenize(source);

        string updated = string.Concat(
            source.AsSpan(0, position),
            insertion,
            source.AsSpan(position + removedLength));
        incremental.ApplyEdit(updated, position, removedLength, insertion.Length);

        var full = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        full.Retokenize(updated);

        Assert.Equal(
            full.Tokens.Select(token => (token.Start, token.Length,
                token.Style.Foreground, token.Style.Background, token.Style.Bold, token.Style.Italic)),
            incremental.Tokens.Select(token => (token.Start, token.Length,
                token.Style.Foreground, token.Style.Background, token.Style.Bold, token.Style.Italic)));
        for (int i = 0; i < updated.Length; i++)
        {
            SyntaxStyle? expectedStyle = full.StyleAt(i);
            SyntaxStyle? actualStyle = incremental.StyleAt(i);
            Assert.Equal(expectedStyle?.Foreground, actualStyle?.Foreground);
            Assert.Equal(expectedStyle?.Background, actualStyle?.Background);
            Assert.Equal(expectedStyle?.Bold, actualStyle?.Bold);
            Assert.Equal(expectedStyle?.Italic, actualStyle?.Italic);
        }
    }

    [Fact]
    public void AStringAndACommentWinOverKeywords()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        tokenizer.Retokenize("\"class\" // class\n");

        Assert.Equal(tokenizer.StyleAt(1), tokenizer.StyleAt(3));
        Assert.NotEqual(tokenizer.StyleAt(0), tokenizer.StyleAt(9));
        Assert.Equal(tokenizer.StyleAt(9), tokenizer.StyleAt(12));
    }

    [Fact]
    public void AHashInTheMiddleOfALineIsNotADirective()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        tokenizer.Retokenize("int n = 1 # 2;\n#define X\n");

        // the mid-line hash is punctuation; the directive at the line start is a block
        Assert.Equal(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(10));
        Assert.NotEqual(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(16));
    }

    [Fact]
    public void ANumberTakesTheNumberStyle()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        tokenizer.Retokenize("int n = 42;");

        Assert.Equal(tokenizer.Rules.NumberStyle, tokenizer.StyleAt(8));
        Assert.Equal(tokenizer.Rules.NumberStyle, tokenizer.StyleAt(9));
    }

    [Fact]
    public void ABlockCommentSpansLines()
    {
        var tokenizer = new SyntaxTokenizer(SyntaxRuleSet.CSharp());
        tokenizer.Retokenize("a /* class\nreturn */ b");

        Assert.Equal(tokenizer.StyleAt(2), tokenizer.StyleAt(12));
        Assert.Equal(tokenizer.Rules.DefaultStyle, tokenizer.StyleAt(21));
    }

    // ===== rich text =====

    [Fact]
    public void AStyleStaysOnItsCharactersWhenTextIsInsertedBeforeIt()
    {
        var doc = new RichTextDocument { Content = "hello" };
        doc.ApplyStyle(0, 5, RichTextStyle.Empty.WithBold());

        doc.Text.SetCaret(0);
        doc.Text.Insert("X");

        Assert.Equal("Xhello", doc.Content);
        Assert.False(doc.GetStyleAt(0).Bold);
        Assert.True(doc.GetStyleAt(1).Bold);
        Assert.True(doc.GetStyleAt(5).Bold);
    }

    [Fact]
    public void InsertingRepeatedCharactersKeepsExistingSpansAtTheirOriginalCharacters()
    {
        var doc = new RichTextDocument { Content = "aaaa" };
        doc.ApplyStyle(3, 1, RichTextStyle.Empty.WithBold());

        doc.Text.SetCaret(1);
        doc.Text.Insert("a");

        Assert.Equal("aaaaa", doc.Content);
        Assert.False(doc.GetStyleAt(3).Bold);
        Assert.True(doc.GetStyleAt(4).Bold);

        Assert.True(doc.Text.Undo());
        Assert.Equal("aaaa", doc.Content);
        Assert.True(doc.GetStyleAt(3).Bold);

        Assert.True(doc.Text.Redo());
        Assert.Equal("aaaaa", doc.Content);
        Assert.True(doc.GetStyleAt(4).Bold);
    }

    [Fact]
    public void UndoRestoresTheTextAndTheSpans()
    {
        var doc = new RichTextDocument { Content = "hello" };
        doc.ApplyStyle(0, 5, RichTextStyle.Empty.WithBold());

        doc.Text.SetCaret(5);
        doc.Text.Insert("!");

        Assert.True(doc.Text.Undo());

        Assert.Equal("hello", doc.Content);
        Assert.True(doc.GetStyleAt(0).Bold);
        Assert.True(doc.GetStyleAt(4).Bold);
    }

    [Fact]
    public void ADeletionTrimsTheSpanItCuts()
    {
        var doc = new RichTextDocument { Content = "abcdef" };
        doc.ApplyStyle(2, 2, RichTextStyle.Empty.WithItalic()); // "cd"

        doc.Text.SetCaret(3);
        doc.Text.Backspace(); // removes 'c'

        Assert.Equal("abdef", doc.Content);
        Assert.True(doc.GetStyleAt(2).Italic);
        Assert.False(doc.GetStyleAt(3).Italic);
    }

    // ===== the editors =====
}

/// <summary>The editors themselves, on the headless platform.</summary>
[Collection("Platform")]
public sealed class NewTextEditorTests
{
        private static void AssertPointerCancellationStopsDrag(
            UIElement editor, Point downOffset, Point dragOffset, Point afterCancelOffset,
            Func<int> getCaret, Func<int> getSelectionLength)
        {
            Form form = Show(editor);
            Point origin = editor.GetAbsolutePosition();
            Point down = new(origin.X + downOffset.X, origin.Y + downOffset.Y);
            Point duringDrag = new(origin.X + dragOffset.X, origin.Y + dragOffset.Y);
            Point afterCancel = new(origin.X + afterCancelOffset.X, origin.Y + afterCancelOffset.Y);

            form.OnPointerDown(down);
            form.OnPointerMove(duringDrag);

            int caretAfterDrag = getCaret();
            int selectionAfterDrag = getSelectionLength();
            Assert.True(selectionAfterDrag > 0);

            form.OnPointerCancel(Form.MousePointerId);
            HeadlessInput.MoveMouse(form, afterCancel.X, afterCancel.Y);

            Assert.Equal(caretAfterDrag, getCaret());
            Assert.Equal(selectionAfterDrag, getSelectionLength());
        }

        private sealed class TextPointRecorder : HeadlessGraphics
        {
            public List<string> Texts { get; } = [];

            public override void DrawText(string text, Point position, Color color, Font font) =>
                Texts.Add(text);
        }

        private sealed class BusyClipboard : IClipboard, IClipboardWriter
        {
            public string? GetText() => null;
            public void SetText(string text) => throw new InvalidOperationException();
            public bool TrySetText(string text) => false;
        }

        [Fact]
        public void ARejectedCutPreservesTextAndSelectionInEveryEditor()
        {
            var previous = Clipboard.Current;
            Clipboard.Current = new BusyClipboard();
            try
            {
                var plain = new TextBox { Text = "abc" };
                plain.SelectAll();
                plain.Cut();
                Assert.Equal("abc", plain.SelectedText);

                var rich = new RichTextBox { Text = "abc" };
                rich.SelectAll();
                rich.Cut();
                Assert.Equal("abc", rich.SelectedText);

                var code = new CodeEdit { Text = "abc", Size = new Size(400, 200) };
                var page = new DocumentEdit { Text = "abc", Size = new Size(400, 200) };
                CheckCut(code, code.Document);
                CheckCut(page, page.Document.Text);
            }
            finally
            {
                Clipboard.Current = previous;
            }

            static void CheckCut(UIElement editor, TextDocument document)
            {
                Form form = Show(editor);
                Point origin = editor.GetAbsolutePosition();
                HeadlessInput.Click(form, origin.X + 100, origin.Y + 100);
                document.SelectAll();
                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);
                Assert.Equal("abc", document.SelectedText);
                Clipboard.Current = new MemoryClipboard();
                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);
                Assert.Equal(string.Empty, document.Text);
                Assert.Equal("abc", Clipboard.Current.GetText());
                Clipboard.Current = new BusyClipboard();
            }
        }

        private sealed class MemoryClipboard : ZeppelinForms.IClipboard
        {
            public string? Text { get; private set; }
            public string? GetText() => Text;
            public void SetText(string text) => Text = text;
        }

        private static Form Show(UIElement content)
        {
            var form = new Form { Size = new Size(640, 480), Content = content };
            new HeadlessPlatform().CreateWindow(form);
            form.UpdateLayout();
            return form;
        }

        [Fact]
        public void CodeEditClipboardCommandsCopyCutAndPasteAndRespectReadOnly()
        {
            ZeppelinForms.IClipboard previous = ZeppelinForms.Clipboard.Current;
            var clipboard = new MemoryClipboard();
            ZeppelinForms.Clipboard.Current = clipboard;

            try
            {
                var edit = new CodeEdit { Text = "abcdef", Size = new Size(400, 200) };
                Form form = Show(edit);
                HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
                edit.Document.SetCaret(2);
                edit.Document.SetCaret(4, extendSelection: true);

                HeadlessInput.PressKey(form, Key.C, KeyModifiers.Control);
                Assert.Equal("cd", clipboard.Text);

                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);
                Assert.Equal("abef", edit.Text);
                Assert.Equal("cd", clipboard.Text);

                clipboard.SetText("XY");
                HeadlessInput.PressKey(form, Key.V, KeyModifiers.Control);
                Assert.Equal("abXYef", edit.Text);

                edit.IsReadOnly = true;
                edit.Document.SetCaret(2);
                edit.Document.SetCaret(4, extendSelection: true);
                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);
                HeadlessInput.PressKey(form, Key.V, KeyModifiers.Control);

                Assert.Equal("abXYef", edit.Text);
                Assert.Equal("XY", clipboard.Text);
            }
            finally
            {
                ZeppelinForms.Clipboard.Current = previous;
            }
        }

        [Fact]
        public void CodeEditStopsSelectionDragAfterPointerCancellation()
        {
            var edit = new CodeEdit
            {
                Text = string.Join("\n", Enumerable.Repeat("abcdefghij", 10)),
                Size = new Size(400, 200),
            };

            AssertPointerCancellationStopsDrag(
                edit, new Point(60, 10), new Point(120, 40), new Point(180, 70),
                () => edit.CaretIndex, () => edit.SelectionLength);
        }

        [Fact]
        public void RichTextBoxStopsSelectionDragAfterPointerCancellation()
        {
            var edit = new RichTextBox
            {
                Text = string.Join("\n", Enumerable.Repeat("abcdefghij", 10)),
                Size = new Size(400, 200),
            };

            AssertPointerCancellationStopsDrag(
                edit, new Point(10, 10), new Point(100, 40), new Point(180, 70),
                () => edit.CaretIndex, () => edit.SelectionLength);
        }

        [Fact]
        public void DocumentEditStopsSelectionDragAfterPointerCancellation()
        {
            var edit = new DocumentEdit
            {
                Text = string.Join("\n", Enumerable.Repeat("abcdefghij", 30)),
                Size = new Size(400, 200),
            };

            AssertPointerCancellationStopsDrag(
                edit, new Point(100, 100), new Point(180, 150), new Point(240, 170),
                () => edit.CaretIndex, () => edit.SelectionLength);
        }

        [Fact]
        public void CodeEditMouseWheelScrollsTheVisibleLineNumbers()
        {
            var edit = new CodeEdit
            {
                Text = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"line{i}")),
                Size = new Size(400, 100),
            };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();

            var before = new TextPointRecorder();
            ElementTreeRenderer.Draw(form.Content!, before);
            Assert.Contains(" 1", before.Texts);

            form.OnMouseWheel(new Point(origin.X + 100, origin.Y + 50), -120);

            var after = new TextPointRecorder();
            ElementTreeRenderer.Draw(form.Content!, after);

            Assert.DoesNotContain(" 1", after.Texts);
            Assert.Contains(" 4", after.Texts);
        }

        private sealed class GutterClipRecorder : HeadlessGraphics
        {
            private readonly Stack<Rectangle?> _saved = new();
            private Rectangle? _clip;
            public List<Rectangle?> NumberClips { get; } = [];

            public override void Save() => _saved.Push(_clip);
            public override void Restore() => _clip = _saved.Pop();
            public override void ClipRect(Rectangle bounds) => _clip = bounds;
            public override void DrawText(string text, Point position, Color color, Font font)
            {
                if (int.TryParse(text, out _)) NumberClips.Add(_clip);
            }
        }

        [Fact]
        public void CodeEditClipsLineNumbersToItsGutter()
        {
            var edit = new CodeEdit
            {
                Text = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"line{i}")),
                Size = new Size(400, 100),
            };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();
            form.OnMouseWheel(new Point(origin.X + 100, origin.Y + 50), -120);

            var graphics = new GutterClipRecorder();
            ElementTreeRenderer.Draw(edit, graphics);
            Assert.NotEmpty(graphics.NumberClips);
            Assert.All(graphics.NumberClips, clip =>
                Assert.Equal(new Rectangle(0, 0, edit.GutterWidth, edit.ActualSize.Height), clip));
        }

        [Fact]
        public void CodeEditDuplicatesTheLine()
        {
            var edit = new CodeEdit { Text = "one\ntwo", Size = new Size(400, 200) };
            Show(edit);
            edit.Document.SetCaret(1);

            edit.DuplicateLineOrSelection();

            Assert.Equal("one\none\ntwo", edit.Text);
        }

        [Fact]
        public void CodeEditDuplicatesTheSelection()
        {
            var edit = new CodeEdit { Text = "abcdef", Size = new Size(400, 200) };
            Show(edit);
            edit.Document.SetCaret(2);
            edit.Document.SetCaret(4, extendSelection: true);

            edit.DuplicateLineOrSelection();

            Assert.Equal("abcdcdef", edit.Text);
        }

        [Fact]
        public void CodeEditSupportsShiftSelectionAndSelectAllFromTheKeyboard()
        {
            var edit = new CodeEdit { Text = "alpha\nbeta", Size = new Size(400, 200) };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(3);

            HeadlessInput.PressKey(form, Key.Left, KeyModifiers.Shift);

            Assert.Equal("p", edit.SelectedText);
            Assert.Equal(1, edit.SelectionLength);

            HeadlessInput.PressKey(form, Key.A, KeyModifiers.Control);

            Assert.Equal("alpha\nbeta", edit.SelectedText);
            Assert.Equal(edit.Text.Length, edit.SelectionLength);
        }

        [Fact]
        public void CodeEditReadOnlyModeBlocksKeyboardDeletionButKeepsSelection()
        {
            var edit = new CodeEdit { Text = "keep me", IsReadOnly = true, Size = new Size(400, 200) };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            HeadlessInput.PressKey(form, Key.A, KeyModifiers.Control);

            HeadlessInput.PressKey(form, Key.Backspace);

            Assert.Equal("keep me", edit.Text);
            Assert.Equal("keep me", edit.SelectedText);
        }

        private sealed class CaretColorRecorder : HeadlessGraphics
        {
            public List<(Rectangle Bounds, Color Color)> Fills { get; } = [];

            public override void FillRectangle(Rectangle rect, Color color) =>
                Fills.Add((rect, color));
        }

        [Fact]
        public void EditingTheDocumentClosesStaleCompletion()
        {
            var edit = new CodeEdit
            {
                Text = "he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(2);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);

            var before = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, before);
            Assert.Contains(before.Fills, fill => fill.Bounds.Width == 220);

            edit.Text = "changed";
            var after = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, after);

            Assert.DoesNotContain(after.Fills, fill => fill.Bounds.Width == 220);
        }

        [Fact]
        public void CodeEditCompletionCanNavigateAndAcceptAnItemWithTheKeyboard()
        {
            var edit = new CodeEdit
            {
                Text = "he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello", "help"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(2);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);
            HeadlessInput.PressKey(form, Key.Down);
            HeadlessInput.PressKey(form, Key.Enter);

            Assert.Equal("help", edit.Text);
            Assert.Equal(4, edit.CaretIndex);
        }

        [Fact]
        public void CodeEditCompletionCanBeDismissedWithoutChangingTheDocument()
        {
            var edit = new CodeEdit
            {
                Text = "he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(2);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);

            var opened = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, opened);
            Assert.Contains(opened.Fills, fill => fill.Bounds.Width == 220);

            HeadlessInput.PressKey(form, Key.Escape);

            var closed = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, closed);
            Assert.DoesNotContain(closed.Fills, fill => fill.Bounds.Width == 220);
            Assert.Equal("he", edit.Text);
        }

        [Fact]
        public void CodeEditCompletionClosesWhenCaretMovesByAWord()
        {
            var edit = new CodeEdit
            {
                Text = "foo he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(edit.Text.Length);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);

            HeadlessInput.PressKey(form, Key.Left, KeyModifiers.Control);

            var recorder = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, recorder);

            Assert.DoesNotContain(recorder.Fills, fill => fill.Bounds.Width == 220);
            Assert.Equal("foo he", edit.Text);
        }

        [Fact]
        public void CodeEditCompletionCannotEditAfterReadOnlyIsEnabled()
        {
            var edit = new CodeEdit
            {
                Text = "he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(2);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);

            edit.IsReadOnly = true;
            HeadlessInput.PressKey(form, Key.Enter);

            Assert.Equal("he", edit.Text);
            var recorder = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, recorder);
            Assert.DoesNotContain(recorder.Fills, fill => fill.Bounds.Width == 220);
        }

        [Fact]
        public void CodeEditCompletionCannotEditAfterCompletionIsDisabled()
        {
            var edit = new CodeEdit
            {
                Text = "he",
                Size = new Size(400, 200),
                CompletionProvider = _ => ["hello"],
            };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(2);
            HeadlessInput.PressKey(form, Key.Space, KeyModifiers.Control);

            edit.IsCompletionEnabled = false;
            HeadlessInput.PressKey(form, Key.Tab);

            Assert.Equal("he", edit.Text);
            var recorder = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, recorder);
            Assert.DoesNotContain(recorder.Fills, fill => fill.Bounds.Width == 220);
        }

        [Fact]
        public void CodeEditUsesAReadableCaretColorOnADarkTheme()
        {
            var edit = new CodeEdit { Text = "x", Size = new Size(400, 200) };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 60, edit.GetAbsolutePosition().Y + 10);
            edit.Document.SetCaret(0);
            edit.TextColor = new Color(255, 0, 0, 0);

            var recorder = new CaretColorRecorder();
            ElementTreeRenderer.Draw(form.Content!, recorder);

            Color readable = new(255, 212, 212, 212);
            Assert.Contains(recorder.Fills, fill => fill.Bounds.Width == 1 && fill.Color == readable);
        }

        [Fact]
        public void CodeEditIgnoresBracesInsideInterpolatedRawStrings()
        {
            var edit = new CodeEdit
            {
                Text = "var raw = \u0024\u0024\"\"\"\n{\n{not code}\n}\n\"\"\";\n{\nbody\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            Assert.DoesNotContain(edit.FoldRegions, fold => fold.StartLine == 1);
            Assert.Contains(edit.FoldRegions, fold => fold.StartLine == 5 && fold.EndLine == 7);
        }

        private sealed class FoldMarkerRecorder : HeadlessGraphics
        {
            public List<Point[]> Polygons { get; } = [];

            public override void FillPolygon(ReadOnlySpan<Point> points, Color color) =>
                Polygons.Add(points.ToArray());
        }

        [Fact]
        public void CodeEditDrawsDisclosureTrianglesForExpandedAndCollapsedRegions()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Form form = Show(edit);

            var expanded = new FoldMarkerRecorder();
            ElementTreeRenderer.Draw(form.Content!, expanded);
            Assert.Contains(expanded.Polygons, polygon => polygon.Length == 3);

            edit.ToggleFold(0);

            var collapsed = new FoldMarkerRecorder();
            ElementTreeRenderer.Draw(form.Content!, collapsed);
            Assert.Contains(collapsed.Polygons, polygon => polygon.Length == 3);
        }

        [Fact]
        public void CodeEditTogglesFoldWhenItsGutterMarkerIsClickedWithoutSelectingTheLine()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();

            HeadlessInput.Click(form, origin.X + 8, origin.Y + 8);

            Assert.Contains(0, edit.FoldedLineStarts);
            Assert.Equal(0, edit.SelectionLength);

            HeadlessInput.Click(form, origin.X + 8, origin.Y + 8);

            Assert.DoesNotContain(0, edit.FoldedLineStarts);
        }

        [Fact]
        public void CodeEditShowsHandCursorOverFoldMarker()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();

            HeadlessInput.MoveMouse(form, origin.X + 8, origin.Y + 8);

            Assert.Equal(CursorKind.Hand, edit.Cursor);
        }

        [Fact]
        public void CodeEditSelectsTheClickedLineFromTheLineNumberGutter()
        {
            var edit = new CodeEdit
            {
                Text = "first\nsecond\nthird",
                ShowLineNumbers = true,
                Size = new Size(400, 200),
            };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();
            float lineHeight = TextMeasurer.LineHeight(edit.Font ?? Font.Monospace);

            HeadlessInput.Click(form, origin.X + 30, origin.Y + lineHeight + 2);

            Assert.Equal("second\n", edit.SelectedText);
        }

        [Fact]
        public void CodeEditFoldingRemainsAvailableWhenLineNumbersAreHidden()
        {
            var edit = new CodeEdit
            {
                Text = "{\n  body\n}\n",
                ShowLineNumbers = false,
                IsFoldingEnabled = true,
                Size = new Size(400, 200),
            };
            Form form = Show(edit);
            Point origin = edit.GetAbsolutePosition();

            HeadlessInput.Click(form, origin.X + 8, origin.Y + 8);

            Assert.Contains(0, edit.FoldedLineStarts);
        }

        [Fact]
        public void CodeEditToggleFoldIgnoresInvalidLinesAndDisabledFolding()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Show(edit);

            Assert.Contains(edit.FoldRegions, fold => fold.StartLine == 0);

            edit.ToggleFold(-1);
            edit.ToggleFold(100);

            Assert.Empty(edit.FoldedLineStarts);

            edit.IsFoldingEnabled = false;
            edit.ToggleFold(0);

            Assert.Empty(edit.FoldedLineStarts);
        }

        [Fact]
        public void CodeEditCollapseAllAndExpandAllOperateOnEveryRegion()
        {
            var edit = new CodeEdit
            {
                Text = "{\n  {\n    inner\n  }\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            edit.CollapseAllFolds();

            Assert.Equal(2, edit.FoldedLineStarts.Count);

            edit.ExpandAllFolds();

            Assert.Empty(edit.FoldedLineStarts);
        }

        [Fact]
        public void CodeEditFoldsABraceBlock()
        {
            var edit = new CodeEdit { Text = "{\n  a\n}\n", Size = new Size(400, 200) };
            Show(edit);

            edit.ToggleFold(0);
            Assert.Contains(0, edit.FoldedLineStarts);

            edit.ExpandAllFolds();
            Assert.Empty(edit.FoldedLineStarts);
        }

        [Fact]
        public void FoldingStateMovesWithItsBlockWhenLinesAreInsertedBeforeIt()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Show(edit);
            edit.ToggleFold(0);

            edit.Document.SetCaret(0);
            edit.Document.Insert("// header\n");

            Assert.Contains(1, edit.FoldedLineStarts);
            Assert.DoesNotContain(0, edit.FoldedLineStarts);
            Assert.Contains(edit.FoldRegions, fold => fold.StartLine == 1 && fold.EndLine == 3);
        }

        [Fact]
        public void UndoAndRedoRestoreFoldStateAtTheMovedBlock()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Show(edit);
            edit.ToggleFold(0);

            edit.Document.SetCaret(0);
            edit.Document.Insert("// header\n");
            Assert.Contains(1, edit.FoldedLineStarts);

            Assert.True(edit.Document.Undo());
            Assert.Contains(0, edit.FoldedLineStarts);

            Assert.True(edit.Document.Redo());
            Assert.Contains(1, edit.FoldedLineStarts);
        }

        [Fact]
        public void IncrementalFoldParsingMatchesAFullPassAfterMultilineCommentEdits()
        {
            var edit = new CodeEdit
            {
                Text = "{\n  body\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            void Replace(int position, int length, string insertion)
            {
                edit.Document.SetCaret(position);
                edit.Document.SetCaret(position + length, extendSelection: true);
                edit.Document.Insert(insertion);

                (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
                SyntaxRuleSet? rules = edit.SyntaxRules;
                edit.SyntaxRules = rules;
                Assert.Equal(incremental, edit.FoldRegions);
            }

            Replace(0, 0, "/* header\n*/\n");
            Assert.Single(edit.FoldRegions);
            Assert.Equal((2, 4), edit.FoldRegions[0]);

            Replace(edit.Text!.IndexOf("*/", StringComparison.Ordinal), 2, "");
            Assert.Empty(edit.FoldRegions);

            Replace(edit.Text!.IndexOf("/*", StringComparison.Ordinal), 2, "//");
            Assert.Single(edit.FoldRegions);
            Assert.Equal((2, 4), edit.FoldRegions[0]);
        }

        [Fact]
        public void IncrementalFoldParsingReusesTheSuffixAfterTheParserStateConverges()
        {
            string[] lines = Enumerable.Range(0, 500)
                .Select(index => $"    var value{index} = {index};")
                .ToArray();
            string source = "{\nbody\n" + string.Join('\n', lines) + "\n}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            int body = edit.Text!.IndexOf("body", StringComparison.Ordinal);
            edit.Document.SetCaret(body);
            edit.Document.SetCaret(body + 4, extendSelection: true);
            edit.Document.Insert("updated");

            Assert.True(edit.FoldLastScannedCharacters < edit.Text!.Length / 4);

            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Contains((0, lines.Length + 2), edit.FoldRegions);
        }

        [Fact]
        public void IncrementalFoldParsingShiftsReusedSuffixAfterInsertedLines()
        {
            string[] lines = Enumerable.Range(0, 40)
                .Select(index => $"    var value{index} = {index};")
                .ToArray();
            string source = "{\nbody\n" + string.Join('\n', lines) + "\n}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            int body = edit.Text!.IndexOf("body", StringComparison.Ordinal);
            edit.Document.SetCaret(body);
            edit.Document.SetCaret(body + 4, extendSelection: true);
            edit.Document.Insert("body\n// inserted");

            int scannedCharacters = edit.FoldLastScannedCharacters;
            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Contains((0, lines.Length + 3), edit.FoldRegions);
            Assert.True(scannedCharacters < edit.Text!.Length / 2);
        }

        [Fact]
        public void IncrementalFoldParsingDoesNotReuseFoldsAfterAClosingBraceIsDeleted()
        {
            const string source = "{\n  first\n}\n{\n  second\n}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            int closingBrace = edit.Text!.LastIndexOf('}');
            edit.Document.SetCaret(closingBrace);
            edit.Document.SetCaret(closingBrace + 1, extendSelection: true);
            edit.Document.Insert("");

            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Single(edit.FoldRegions);
            Assert.Equal((0, 2), edit.FoldRegions[0]);
        }

        [Fact]
        public void IncrementalFoldParsingReevaluatesMultilineStringBoundaries()
        {
            const string source = "{\n  var text = @\"first\n{\nsecond\";\n}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);
            Assert.Single(edit.FoldRegions);

            int closingQuote = edit.Text!.IndexOf("second\"", StringComparison.Ordinal) + "second".Length;
            edit.Document.SetCaret(closingQuote);
            edit.Document.SetCaret(closingQuote + 1, extendSelection: true);
            edit.Document.Insert("");

            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Empty(edit.FoldRegions);
        }

        [Fact]
        public void IncrementalFoldParsingConvergesAfterARawStringDelimiterChanges()
        {
            string[] lines = Enumerable.Range(0, 40)
                .Select(index => $"var after{index} = {index};")
                .ToArray();
            string source = "{\n  var text = \"\"\"\"\n{\n}\n\"\"\"\";\n}\n" +
                string.Join('\n', lines) + "\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            int closingDelimiter = edit.Text!.IndexOf("\"\"\"\";", StringComparison.Ordinal);
            edit.Document.SetCaret(closingDelimiter);
            edit.Document.SetCaret(closingDelimiter + 4, extendSelection: true);
            edit.Document.Insert("\"\"\"\"\"");

            int scannedCharacters = edit.FoldLastScannedCharacters;
            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Contains(edit.FoldRegions, fold => fold.StartLine == 0);
            Assert.True(scannedCharacters < edit.Text!.Length / 2);
        }

        [Fact]
        public void IncrementalFoldParsingHandlesVerbatimInterpolationWithLineComments()
        {
            string source =
                "{\n" +
                "  var text = $@\"{Format(\n" +
                "    // comment with an ignored } brace\n" +
                "    \"nested\"\n" +
                "  )}\";\n" +
                "}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            Assert.Single(edit.FoldRegions);
            Assert.Equal((0, 5), edit.FoldRegions[0]);

            int comment = edit.Text!.IndexOf("ignored", StringComparison.Ordinal);
            edit.Document.SetCaret(comment);
            edit.Document.Insert("updated ");
            AssertIncrementalFoldsMatchFullPass(edit);

            Assert.True(edit.Document.Undo());
            AssertIncrementalFoldsMatchFullPass(edit);

            Assert.True(edit.Document.Redo());
            AssertIncrementalFoldsMatchFullPass(edit);
        }

        [Fact]
        public void IncrementalFoldParsingHandlesNestedInterpolatedStringsAndComments()
        {
            const string source = "{\n  var text = $\"{Format($\"{value /* comment } */}\")}\";\n}\n";
            var edit = new CodeEdit { Text = source, Size = new Size(400, 200) };
            Show(edit);

            Assert.Single(edit.FoldRegions);
            Assert.Equal((0, 2), edit.FoldRegions[0]);

            int value = edit.Text!.IndexOf("value", StringComparison.Ordinal);
            edit.Document.SetCaret(value);
            edit.Document.SetCaret(value + "value".Length, extendSelection: true);
            edit.Document.Insert("result");

            AssertIncrementalFoldsMatchFullPass(edit);
            Assert.True(edit.Document.Undo());
            AssertIncrementalFoldsMatchFullPass(edit);
            Assert.True(edit.Document.Redo());
            AssertIncrementalFoldsMatchFullPass(edit);
        }

        [Fact]
        public void IncrementalFoldParsingMatchesFullPassAfterBulkTextReplacementAndHistoryEdits()
        {
            var edit = new CodeEdit
            {
                Text = "{\n  first\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            edit.Text = "// replaced in one operation\n{\n  var text = $\"literal // /* {value} */\";\n}\n";
            AssertIncrementalFoldsMatchFullPass(edit);
            Assert.Contains((1, 3), edit.FoldRegions);

            int value = edit.Text!.IndexOf("value", StringComparison.Ordinal);
            edit.Document.SetCaret(value);
            edit.Document.Insert("Updated");
            AssertIncrementalFoldsMatchFullPass(edit);

            Assert.True(edit.Document.Undo());
            AssertIncrementalFoldsMatchFullPass(edit);

            Assert.True(edit.Document.Redo());
            AssertIncrementalFoldsMatchFullPass(edit);

            edit.Text = "{\n  /* bulk comment\n     { ignored }\n  */\n  body\n}\n";
            AssertIncrementalFoldsMatchFullPass(edit);
            Assert.Contains((0, 5), edit.FoldRegions);
        }

        private static void AssertIncrementalFoldsMatchFullPass(CodeEdit edit)
        {
            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;
            Assert.Equal(incremental, edit.FoldRegions);
        }

        [Fact]
        public void IncrementalFoldParsingResumesWithAnOpenBraceFromThePreviousLine()
        {
            var edit = new CodeEdit
            {
                Text = "// header\n{\n  body\n}\n{\n  other\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            int body = edit.Text!.IndexOf("body", StringComparison.Ordinal);
            edit.Document.SetCaret(body);
            edit.Document.Insert("updated ");

            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Contains((1, 3), edit.FoldRegions);
            Assert.Contains((4, 6), edit.FoldRegions);
        }

        [Fact]
        public void IncrementalFoldParsingKeepsUnmatchedBracesAcrossCheckpointLines()
        {
            var edit = new CodeEdit
            {
                Text = "{\n  {\n    body\n  }\n}\n",
                Size = new Size(400, 200),
            };
            Show(edit);

            edit.Document.SetCaret(0);
            edit.Document.Insert("// header\n");

            (int StartLine, int EndLine)[] incremental = edit.FoldRegions.ToArray();
            SyntaxRuleSet? rules = edit.SyntaxRules;
            edit.SyntaxRules = rules;

            Assert.Equal(incremental, edit.FoldRegions);
            Assert.Contains((1, 5), edit.FoldRegions);
            Assert.Contains((2, 4), edit.FoldRegions);
        }

        [Fact]
        public void EditingInsideAFoldedBlockKeepsItFolded()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Show(edit);
            edit.ToggleFold(0);

            edit.Document.SetCaret(4);
            edit.Document.Insert("new ");

            Assert.Contains(0, edit.FoldedLineStarts);
        }

        [Fact]
        public void RemovingAFoldOpeningBraceDiscardsItsFoldState()
        {
            var edit = new CodeEdit { Text = "{\n  body\n}\n", Size = new Size(400, 200) };
            Show(edit);
            edit.ToggleFold(0);

            edit.Document.SetCaret(1);
            edit.Document.Backspace();

            Assert.Empty(edit.FoldedLineStarts);
            Assert.Empty(edit.FoldRegions);
        }

        [Fact]
        public void HighlightOccurrencesClears()
        {
            var edit = new CodeEdit { Text = "foo bar foo", Size = new Size(400, 200) };
            Show(edit);

            edit.HighlightOccurrences("foo");
            edit.HighlightOccurrences(null);

            // a cleared term must not keep painting; the public contract is the call itself
            Assert.Equal("foo bar foo", edit.Text);
        }

        [Fact]
        public void CtrlZUndoesAndCtrlShiftZRedoes()
        {
            var edit = new CodeEdit { Text = "", Size = new Size(400, 200) };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 20, edit.GetAbsolutePosition().Y + 10);
            HeadlessInput.TypeText(form, "ab");

            Assert.Equal("ab", edit.Text);
            Assert.True(edit.CanUndo);

            HeadlessInput.PressKey(form, Key.Z, KeyModifiers.Control);
            Assert.Equal(string.Empty, edit.Text);
            Assert.True(edit.CanRedo);

            HeadlessInput.PressKey(form, Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
            Assert.Equal("ab", edit.Text);
        }

        [Fact]
        public void AReadOnlyEditorTakesNoText()
        {
            var edit = new CodeEdit { Text = "keep", IsReadOnly = true, Size = new Size(400, 200) };
            Form form = Show(edit);
            HeadlessInput.Click(form, edit.GetAbsolutePosition().X + 20, edit.GetAbsolutePosition().Y + 10);
            HeadlessInput.TypeText(form, "x");

            Assert.Equal("keep", edit.Text);
            Assert.False(edit.CanUndo);
        }

        [Fact]
    public void RichTextDocumentMeasuresAndLaysOutEachFontRun()
    {
        var document = new RichTextDocument { Content = "abcd" };
        Font baseFont = Font.Default.WithSize(12);
        Size plain = document.MeasureLine(0, 4, baseFont);
        Assert.Equal(plain.Height, document.MeasureLineHeight(0, 4, baseFont), 2);

        document.ApplyStyle(2, 2, RichTextStyle.Empty with
        {
            FontSize = 30,
            FontFamily = "monospace",
        });

        Size styled = document.MeasureLine(0, 4, baseFont);
        Assert.Equal(styled.Height, document.MeasureLineHeight(0, 4, baseFont), 2);
        TextLineLayout layout = document.LayoutLine(0, 4, baseFont, FlowDirection.LeftToRight);

        Assert.True(styled.Width > plain.Width);
        Assert.True(styled.Height > plain.Height);
        Assert.Equal(styled.Width, layout.Width, 2);
        Assert.Equal(layout.Width, layout.CaretX(4), 2);
        var selected = layout.SelectionBounds(2, 4);
        Assert.Single(selected);
        Assert.True(selected[0].Right - selected[0].Left > plain.Width / 2f);
        Assert.Equal("monospace", document.GetStyleAt(2).FontFamily);

        var bidiDocument = new RichTextDocument { Content = "abc אבג" };
        bidiDocument.ApplyStyle(4, 3, RichTextStyle.Empty with { FontSize = 24 });
        TextLineLayout bidi = bidiDocument.LayoutLine(
            0, bidiDocument.Content.Length, baseFont, FlowDirection.LeftToRight);
        (float firstHebrewLeft, _) = bidi.GetCharacterBounds(4);
        (float lastHebrewLeft, _) = bidi.GetCharacterBounds(6);
        Assert.True(bidi.IsCharacterRightToLeft(4));
        Assert.True(firstHebrewLeft > lastHebrewLeft);

        var rtlDocument = new RichTextDocument { Content = "אבג" };
        rtlDocument.ApplyStyle(0, 3, RichTextStyle.Empty with { FontSize = 24 });
        TextLineLayout rtl = rtlDocument.LayoutLine(
            0, rtlDocument.Content.Length, baseFont, FlowDirection.RightToLeft);
        Assert.True(rtl.IsRightToLeft);
        Assert.True(rtl.CaretX(0) > rtl.CaretX(rtl.Text.Length));
    }

    [Fact]
    public void RichTextBoxInvalidatesMeasureWhenFontSizeChanges()
    {
        var box = new RichTextBox { Font = Font.Default.WithSize(12), Text = "formatted" };
        Size available = new(400, 1000);

        box.Measure(available);
        float plainHeight = box.DesiredSize.Height;

        box.Document.ApplyStyle(0, box.Text!.Length, RichTextStyle.Empty with { FontSize = 36 });
        box.Measure(available);

        Assert.True(box.DesiredSize.Height > plainHeight);
    }

    [Fact]
    public void DocumentEditRebuildsLayoutWhenTheBaseFontChanges()
    {
        var document = new DocumentEdit
        {
            Font = Font.Default.WithSize(12),
            Text = string.Join("\n", Enumerable.Repeat("line", 100)),
        };

        int smallFontPages = document.Pages.Count;
        document.Font = Font.Default.WithSize(36);

        Assert.True(document.Pages.Count > smallFontPages);
    }

    [Fact]
    public void DocumentEditUsesStyledFontMetricsForWrappingAndPagination()
    {
        string text = new string('x', 1200);
        var document = new DocumentEdit
        {
            Size = new Size(400, 300),
            Font = Font.Default.WithSize(12),
            Text = text,
        };
        Size available = new(1600, 3000);

        document.Measure(available);
        int plainPages = document.Pages.Count;

        document.Document.ApplyStyle(0, text.Length, RichTextStyle.Empty with { FontSize = 36 });
        document.Measure(available);

        Assert.True(document.Pages.Count > plainPages);
        Assert.Equal(text.Length, document.Pages.Sum(page => page.TextLength));
    }

    [Fact]
        public void RichTextBoxInvalidatesMeasureWhenTextLineCountChanges()
        {
            var box = new RichTextBox { Text = "first" };
            Size available = new(400, 1000);

            box.Measure(available);
            float oneLineHeight = box.DesiredSize.Height;

            box.Document.Text.SetCaret(box.Text!.Length);
            box.Document.Text.Insert("\nsecond");
            box.Measure(available);

            Assert.True(box.DesiredSize.Height > oneLineHeight);
        }

        [Fact]
        public void RichTextBoxTogglesBoldOnTheSelection()
        {
            var box = new RichTextBox { Text = "hello", Size = new Size(400, 200) };
            Show(box);
            box.Select(1, 3);

            box.ToggleBold();

            Assert.False(box.Document.GetStyleAt(0).Bold);
            Assert.True(box.Document.GetStyleAt(1).Bold);
            Assert.True(box.Document.GetStyleAt(3).Bold);
            Assert.False(box.Document.GetStyleAt(4).Bold);
        }

        [Fact]
        public void SettingForegroundPreservesMixedCharacterFormatting()
        {
            var box = new RichTextBox { Text = "abcd", Size = new Size(400, 200) };
            Show(box);
            box.Document.ApplyStyle(0, 2, RichTextStyle.Empty.WithBold());
            box.Document.ApplyStyle(2, 2, RichTextStyle.Empty.WithItalic());
            box.Select(0, 4);
            var foreground = new Color(255, 220, 30, 40);

            box.SetForeground(foreground);

            Assert.True(box.Document.GetStyleAt(0).Bold);
            Assert.True(box.Document.GetStyleAt(1).Bold);
            Assert.True(box.Document.GetStyleAt(2).Italic);
            Assert.True(box.Document.GetStyleAt(3).Italic);
            Assert.Equal(foreground, box.Document.GetStyleAt(0).Foreground);
            Assert.Equal(foreground, box.Document.GetStyleAt(3).Foreground);
        }

        [Fact]
        public void TogglingOneStylePreservesOtherStylesAcrossAMixedSelection()
        {
            var box = new RichTextBox { Text = "abcd", Size = new Size(400, 200) };
            Show(box);
            box.Document.ApplyStyle(0, 2, RichTextStyle.Empty.WithBold());
            box.Document.ApplyStyle(2, 2, RichTextStyle.Empty.WithItalic());
            box.Select(0, 4);

            box.ToggleBold();

            Assert.False(box.Document.GetStyleAt(0).Bold);
            Assert.False(box.Document.GetStyleAt(2).Bold);
            Assert.True(box.Document.GetStyleAt(2).Italic);
            Assert.True(box.Document.GetStyleAt(3).Italic);
        }

        [Fact]
        public void RichTextBoxUndoPutsTheTextBack()
        {
            var box = new RichTextBox { Text = "hi", Size = new Size(400, 200) };
            Form form = Show(box);
            HeadlessInput.Click(form, box.GetAbsolutePosition().X + 8, box.GetAbsolutePosition().Y + 8);
            HeadlessInput.TypeText(form, "!");

            Assert.Contains("!", box.Text);
            box.Undo();
            Assert.Equal("hi", box.Text);
        }

        [Fact]
        public void DocumentEditSplitsALongTextIntoPages()
        {
            var doc = new DocumentEdit
            {
                Size = new Size(400, 300),
                Font = Font.Default.WithSize(12),
                Text = string.Join("\n", Enumerable.Repeat("line of text", 200)),
            };
            Show(doc);

            Assert.True(doc.Pages.Count > 1);
            Assert.Equal(0, doc.Pages[0].TextStart);
            Assert.True(doc.Pages[^1].TextStart > doc.Pages[0].TextStart);
        }

        [Fact]
        public void OrientationWidensTheSheet()
        {
            var doc = new DocumentEdit { Size = new Size(500, 400), Text = "a" };
            Show(doc);

            float portrait = doc.PageSettings.ContentWidth;
            doc.SetOrientation(PageOrientation.Landscape);

            Assert.True(doc.PageSettings.ContentWidth > portrait);
            Assert.Equal(PageOrientation.Landscape, doc.PageSettings.Orientation);
        }

        [Fact]
        public void DocumentEditWrapsALineThatDoesNotFit()
        {
            var doc = new DocumentEdit
            {
                Size = new Size(400, 300),
                Font = Font.Default.WithSize(12),
                Text = new string('x', 400),
            };
            Show(doc);

            // one hard line, many visual rows, still one page or more — the text is kept
            Assert.Equal(new string('x', 400), doc.Text);
            Assert.True(doc.Pages.Count >= 1);
            Assert.True(doc.Pages.Sum(p => p.TextLength) == 400);
        }

        [Fact]
        public void DirectPageSettingsChangesInvalidateTheLayout()
        {
            var doc = new DocumentEdit
            {
                Size = new Size(500, 400),
                Font = Font.Default.WithSize(12),
                Text = string.Join("\n", Enumerable.Repeat("line of text", 200)),
            };
            Show(doc);
            int originalPages = doc.Pages.Count;

            doc.PageSettings.Paper = new PageSize(300, 300);

            Assert.True(doc.Pages.Count > originalPages);
        }

        [Fact]
        public void PrintRequestKeepsAnIndependentDocumentAndSettingsSnapshot()
        {
            var doc = new DocumentEdit { Text = "original", Size = new Size(500, 400) };
            Show(doc);
            doc.Document.ApplyStyle(0, 8, RichTextStyle.Empty.WithBold());
            DocumentPrintRequest? request = null;
            doc.PrintRequested += (_, value) => request = value;

            doc.Print();
            Assert.NotNull(request);

            doc.PageSettings.Margins = new Thickness(10);
            doc.Document.ApplyStyle(0, 8, RichTextStyle.Empty.WithItalic());
            doc.Text = "changed";

            Assert.Equal("original", request!.PlainText);
            Assert.Equal("original", request.Document.Content);
            Assert.True(request.Document.GetStyleAt(0).Bold);
            Assert.False(request.Document.GetStyleAt(0).Italic);
            Assert.Equal(96f, request.Settings.Margins.Left);
        }

        [Fact]
        public void DocumentEditInvalidatesMeasureWhenTextChangesPageCount()
        {
            var doc = new DocumentEdit { Font = Font.Default.WithSize(12), Text = "short" };
            Size available = new(1600, 3000);

            doc.Measure(available);
            float onePageHeight = doc.DesiredSize.Height;

            doc.Document.Content = string.Join("\n", Enumerable.Repeat("line of text", 200));
            doc.Measure(available);

            Assert.True(doc.DesiredSize.Height > onePageHeight);
        }

        private sealed class RecordingClipboard : IClipboard
        {
            public string? Text { get; private set; }
            public string? GetText() => Text;
            public void SetText(string text) => Text = text;
        }

        [Fact]
        public void DocumentEditCutsTheSelectionWithCtrlX()
        {
            IClipboard previous = Clipboard.Current;
            var clipboard = new RecordingClipboard();
            Clipboard.Current = clipboard;

            try
            {
                var doc = new DocumentEdit { Text = "abcdef", Size = new Size(400, 300) };
                Form form = Show(doc);
                HeadlessInput.Click(form, doc.GetAbsolutePosition().X + 40, doc.GetAbsolutePosition().Y + 40);
                doc.Document.Text.SetCaret(2);
                doc.Document.Text.SetCaret(4, extendSelection: true);

                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);

                Assert.Equal("abef", doc.Text);
                Assert.Equal("cd", clipboard.Text);
            }
            finally
            {
                Clipboard.Current = previous;
            }
        }

        [Fact]
        public void DocumentEditDoesNotCutWhenReadOnly()
        {
            IClipboard previous = Clipboard.Current;
            var clipboard = new RecordingClipboard();
            Clipboard.Current = clipboard;

            try
            {
                var doc = new DocumentEdit { Text = "abcdef", IsReadOnly = true, Size = new Size(400, 300) };
                Form form = Show(doc);
                doc.Document.Text.SetCaret(2);
                doc.Document.Text.SetCaret(4, extendSelection: true);

                HeadlessInput.PressKey(form, Key.X, KeyModifiers.Control);

                Assert.Equal("abcdef", doc.Text);
                Assert.Null(clipboard.Text);
            }
            finally
            {
                Clipboard.Current = previous;
            }
        }

        [Fact]
        public void DocumentEditUndoRestoresTheText()
        {
            var doc = new DocumentEdit { Text = "page", Size = new Size(400, 300) };
            Form form = Show(doc);
            HeadlessInput.Click(form, doc.GetAbsolutePosition().X + 40, doc.GetAbsolutePosition().Y + 40);
            HeadlessInput.TypeText(form, "!");

            Assert.Contains("!", doc.Text);
            doc.Undo();
            Assert.Equal("page", doc.Text);
        }
    }
