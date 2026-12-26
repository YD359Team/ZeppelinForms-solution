using SkiaSharp;
using Xunit;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Gles.Text;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Skia;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public sealed class EditorReleaseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StyleBoundariesPreserveMixedLineOrder(bool gles)
    {
        ITextMeasurer saved = TextMeasurer.Current;
        try
        {
            TextMeasurer.Current = gles ? new GlesTextMeasurer() : new SkiaTextMeasurer();
            const string text = "אבגד (code) דהו";
            var document = new RichTextDocument { Content = text };
            Font font = Font.Default;
            const FlowDirection rtl = FlowDirection.RightToLeft;
            TextLineLayout plain = document.LayoutLine(0, text.Length, font, rtl);

            document.ApplyStyle(1, 2, new RichTextStyle { Underline = true });
            document.ApplyStyle(5, 3, new RichTextStyle { Foreground = Colors.Black });
            document.ApplyStyle(8, 5, new RichTextStyle { Strikethrough = true });
            TextLineLayout styled = document.LayoutLine(0, text.Length, font, rtl);
            Assert.True(styled.Width > 0);
            for (int i = 0; i < text.Length; i++)
            {
                Assert.Equal(plain.IsCharacterRightToLeft(i), styled.IsCharacterRightToLeft(i));
                Assert.Equal(plain.CaretX(i), styled.CaretX(i), 2);
                var (left, right) = plain.GetCharacterBounds(i);
                var bounds = styled.GetCharacterBounds(i);
                Assert.Equal(left, bounds.Left, 2);
                Assert.Equal(right, bounds.Right, 2);
                float x = left + (right - left) * 0.25f;
                Assert.Equal(plain.IndexAt(x), styled.IndexAt(x));
            }
            Assert.Equal(plain.SelectionBounds(2, 10).Count, styled.SelectionBounds(2, 10).Count);

            document.ApplyStyle(2, 6, new RichTextStyle { FontSize = font.Size * 1.5f });
            var resized = document.LayoutLine(0, text.Length, font, rtl);
            Assert.Equal(resized.Width, document.MeasureLine(0, text.Length, font, rtl).Width, 2);
            Assert.True(resized.CaretX(0) > resized.CaretX(3));
            Assert.True(resized.CaretX(6) < resized.CaretX(9));
        }
        finally
        {
            TextMeasurer.Current = saved;
        }
    }

    [Fact]
    public void ContextMenuHonoursReadOnlyAndUpdatesAfterUndo()
    {
        var editor = new TestEditor { Text = "abc" };
        editor.Document.SetCaret(3);
        editor.Document.Insert("d");
        editor.Document.SelectAll();
        editor.IsReadOnly = true;
        var menu = editor.Commands();
        Assert.False(menu[0].IsEnabled);
        Assert.False(menu[3].IsEnabled);
        Assert.True(menu[4].IsEnabled);
        Assert.False(menu[5].IsEnabled);
        Assert.True(menu[6].IsSeparator);
        Assert.False(menu[3].Invoke());
        Assert.Equal("abcd", editor.Text);

        editor.IsReadOnly = false;
        Assert.True(editor.Commands()[0].Invoke());
        Assert.Equal("abc", editor.Text);
        Assert.True(editor.Commands()[1].Invoke());
        Assert.Equal("abcd", editor.Text);
        Assert.True(editor.Commands()[7].Invoke());
        Assert.Equal("abcd", editor.SelectedText);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void FoldMarkerAndHitTargetShareScaledCoordinates(float scale)
    {
        var editor = new TestEditor { Text = "heading\n{\nbody\n}\nend", ShowLineNumbers = false };
        editor.Measure(new Size(400, 240));
        editor.Arrange(new Rectangle(0, 0, 400, 240));
        using var bitmap = new SKBitmap((int)(400 * scale), (int)(240 * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale);
        editor.Paint(new SkiaGraphics(canvas));
        int x = (int)(8 * scale);
        int y = (int)(editor.MarkerY * scale);
        Assert.NotEqual(bitmap.GetPixel((int)(16 * scale), y), bitmap.GetPixel(x, y));
        editor.ClickMarker(new Point(x / scale, y / scale));
        Assert.Contains(1, editor.FoldedLineStarts);
        Assert.Equal(4, editor.VisualToDocumentLine(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OversizedLinesLeaveNormalLayoutsCached(bool gles)
    {
        ITextMeasurer measurer = gles ? new GlesTextMeasurer() : new SkiaTextMeasurer();
        string normal = new('a', TextLineLayout.MaxCachedLength);
        string large = normal + "b";
        var direction = FlowDirection.LeftToRight;
        var font = Font.Default;
        var cached = measurer.LayOutLine(normal, font, direction);
        var transient = measurer.LayOutLine(large, font, direction);
        Assert.Equal(large, transient.Text);
        Assert.True(transient.Width > cached.Width);
        Assert.NotSame(transient, measurer.LayOutLine(large, font, direction));
        Assert.Same(cached, measurer.LayOutLine(normal, font, direction));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullLengthLinesExhaustTheTextBudgetBeforeTheEntryLimit(bool gles)
    {
        ITextMeasurer measurer = gles ? new GlesTextMeasurer() : new SkiaTextMeasurer();
        const int length = TextLineLayout.MaxCachedLength;
        const int capacity = TextLineLayout.MaxCachedCodeUnits / length;
        TextLineLayout Layout(int index) => measurer.LayOutLine(
            index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture).PadRight(length, 'x'),
            Font.Default, FlowDirection.LeftToRight);

        var first = Layout(0);
        for (int i = 1; i < capacity; i++) Layout(i);
        var latest = Layout(capacity);

        Assert.Same(latest, Layout(capacity));
        if (!gles)
        {
            // Touch one more line than a full hot generation can hold.
            // A cold hit must not let the next rotation keep 65 old lines.
            for (int i = capacity; i >= capacity / 2; i--)
                Layout(i);
            Layout(capacity + 1);
            Assert.InRange(SkiaDiagnostics.LineEntries, 1, capacity / 2 + 1);
        }

        Assert.NotSame(first, Layout(0));
        Assert.Equal(length, first.Text.Length);
    }

    [Fact]
    public void HitTestingASingleMeasuredRunDoesNotCopyItsCoordinateArrays()
    {
        var measurer = new GlesTextMeasurer();
        var font = Font.Default;
        const FlowDirection direction = FlowDirection.LeftToRight;
        measurer.LayOutLine("warm up", font, direction);
        string text = new('w', 4096);
        float width = measurer.MeasureText(text, font).Width;

        long before = GC.GetAllocatedBytesForCurrentThread();
        var layout = measurer.LayOutLine(text, font, direction);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Single(layout.Runs);
        Assert.Equal(width, layout.Width);
        Assert.Equal(width, layout.CaretX(text.Length));
        // Direction flags and headers fit below the size of one float array.
        Assert.True(allocated < text.Length * sizeof(float), $"Layout allocated {allocated} bytes.");
    }

    private sealed class TestEditor : CodeEdit
    {
        internal List<MenuItem> Commands() => GetDefaultContextMenu()!;
        internal float MarkerY => Padding.Top + TextMeasurer.LineHeight(EffectiveFont) * 1.5f;
        internal void Paint(SkiaGraphics graphics) => DrawContent(graphics);
        internal void ClickMarker(Point point) =>
            OnMouseDown(new MouseButtonEventArgs(MouseButton.Left, MouseButtonState.Down, point));
    }
}
