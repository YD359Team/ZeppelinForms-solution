using Xunit;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Dialogs;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class MessageBoxLayoutTests
{
    [Theory]
    [InlineData(MessageBoxButtons.Ok, 1)]
    [InlineData(MessageBoxButtons.OkCancel, 2)]
    [InlineData(MessageBoxButtons.YesNoCancel, 3)]
    public void ButtonStrokesHaveRoomOnBothSidesOfTheClip(MessageBoxButtons buttons, int count)
    {
        var dialog = new MessageBoxForm("Save?", "Showcase", buttons, MessageBoxIcon.Question);
        dialog.ApplySizeToContent();
        var window = new HeadlessPlatform().CreateWindow(dialog);
        try
        {
            dialog.UpdateLayout();
            var root = Assert.IsType<DockPanel>(dialog.Content);
            var row = Assert.IsType<StackPanel>(root.Children[0]);
            Assert.Equal(count, row.Children.Count);
            var first = row.Children[0];
            var last = row.Children[^1];
            Assert.True(first.Position.X >= 1);
            Assert.True(last.Position.X + last.ActualSize.Width <= row.ActualSize.Width - 1);
        }
        finally { window.Close(); }
    }
}
