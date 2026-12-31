using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class InspectorTests
{
    [Fact]
    public void InspectorCardsFollowTheClientAreaAndClearSelectionOnClose()
    {
        var form = new Form { Size = new Size(800, 600), Content = new Button { Text = "Library", Docking = ZeppelinForms.Forms.Enums.Dock.Fill } };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            HeadlessInput.PressKey(form, Key.F12);
            form.UpdateLayout();
            HeadlessInput.Click(form, 20, 20);
            form.UpdateLayout();
            var grid = Assert.Single(form.Overlays.OfType<PropertyGrid>());
            var audit = Assert.Single(form.Overlays.OfType<ListBox>());
            Assert.Same(form.Content, form.InspectedElement);
            Assert.Empty(form.AccessibilityIssues);
            Assert.True(audit.Size.Height <= 48f);
            Assert.True(grid.Size.Width * grid.NameColumnRatio >= 180);
            Assert.True(audit.Position.X + audit.Size.Width < grid.Position.X);
            form.ClientSize = new Size(300, 240);
            form.UpdateLayout();
            Assert.True(grid.Position.X + grid.Size.Width <= 300);
            Assert.True(grid.Position.Y + grid.Size.Height < audit.Position.Y);
            Assert.True(audit.Position.Y + audit.Size.Height <= 240);
            HeadlessInput.PressKey(form, Key.F12);
            Assert.Null(form.InspectedElement);
            Assert.DoesNotContain(grid, form.Overlays);
        }
        finally { window.Close(); }
    }
}
