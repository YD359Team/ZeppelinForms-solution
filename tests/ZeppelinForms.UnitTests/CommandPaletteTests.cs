using Xunit;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Commands;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class CommandPaletteTests
{
    private static Form Create()
    {
        var field = new TextBox { Text = "draft" };
        var form = new Form { Size = new Size(640, 480), Content = field };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();
        form.FocusElement(field);
        return form;
    }

    private static ListBox Results(Form form)
    {
        form.UpdateLayout();
        var surface = Assert.IsType<FlyoutPresenter>(Assert.Single(form.Overlays));
        var panel = Assert.IsType<StackPanel>(surface.Child);
        return Assert.Single(panel.Children.OfType<ListBox>());
    }

    [Fact]
    public void FilterMatchesGroupAndShortcutAndRestoresFocusBeforeExecution()
    {
        var form = Create();
        try
        {
            object? argument = null;
            var group = new MenuItem { Text = "&File" };
            var save = new MenuItem
            {
                Text = "&Save as",
                CommandParameter = 42,
                Command = new Command(value =>
                {
                    Assert.Empty(form.Overlays);
                    Assert.Same(form.Content, form.FocusedElement);
                    argument = value;
                }) { Gesture = new KeyGesture(Key.S, KeyModifiers.Control) },
            };
            group.Items.Add(save);
            form.ShowCommandPalette([new MenuItem { Text = "Save profile" }, MenuItem.Separator, group]);
            Assert.Equal(2, Results(form).Items.Count);
            HeadlessInput.TypeText(form, "ctrl file AS");
            Assert.Single(Results(form).Items);
            HeadlessInput.PressKey(form, Key.Enter);
            Assert.Equal(42, argument);
            Assert.Equal("draft", Assert.IsType<TextBox>(form.Content).Text);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ArrowsSkipDisabledItemsAndEnterRechecksAvailability()
    {
        var form = Create();
        try
        {
            bool enabled = true;
            int calls = 0;
            var last = new MenuItem { Text = "Last", Command = new Command(() => calls++, () => enabled) };
            var group = new MenuItem { Text = "Tools", Items = { new MenuItem { Text = "Hidden" } } };
            group.Opening += (_, _) => group.IsEnabled = false;
            form.ShowCommandPalette([new MenuItem { Text = "First" }, group, last]);
            var results = Results(form);
            HeadlessInput.PressKey(form, Key.Down);
            Assert.Equal(2, results.SelectedIndex);
            HeadlessInput.PressKey(form, Key.Down);
            Assert.Equal(0, results.SelectedIndex);
            HeadlessInput.PressKey(form, Key.Up);
            Assert.Equal(2, results.SelectedIndex);
            enabled = false;
            HeadlessInput.PressKey(form, Key.Enter);
            Assert.Equal(0, calls);
            Assert.Single(form.Overlays);
            HeadlessInput.TypeText(form, "none");
            Assert.Empty(Results(form).Items);
            HeadlessInput.PressKey(form, Key.Enter);
            Assert.Single(form.Overlays);
            HeadlessInput.PressKey(form, Key.Escape);
            Assert.Empty(form.Overlays);
            Assert.Same(form.Content, form.FocusedElement);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ClickingARowExecutesOnceAndOutsideDismissalRestoresTheEditor()
    {
        var form = Create();
        try
        {
            int calls = 0;
            var command = new MenuItem { Text = "Duplicate", Command = new Command(() => calls++) };
            form.ShowCommandPalette([command]);
            var row = Results(form).ContainerFromIndex(0);
            Assert.NotNull(row);
            Point at = row.GetAbsolutePosition();
            HeadlessInput.Click(form, at.X + 12, at.Y + 10);
            Assert.Equal(1, calls);
            Assert.Empty(form.Overlays);
            form.ShowCommandPalette([command]);
            form.UpdateLayout();
            HeadlessInput.Click(form, 2, 2);
            Assert.Empty(form.Overlays);
            Assert.Same(form.Content, form.FocusedElement);
            Assert.Equal(1, calls);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void LargeListsScrollAndShrinkToTheWindow()
    {
        var form = Create();
        try
        {
            int selected = -1;
            var items = Enumerable.Range(0, 1000).Select(index => new MenuItem
            {
                Text = $"Action {index}",
                Command = new Command(() => selected = index),
            });
            form.ShowCommandPalette(items);
            var results = Results(form);
            Assert.InRange(results.Children.Count, 1, 32);
            form.ClientSize = new Size(320, 260);
            form.UpdateLayout();
            var surface = Assert.Single(form.Overlays);
            Assert.True(surface.ActualSize.Width <= 320);
            Assert.True(surface.ActualSize.Height <= 260);
            HeadlessInput.PressKey(form, Key.Up);
            form.UpdateLayout();
            Assert.Equal(999, results.SelectedIndex);
            Assert.NotNull(results.ContainerFromIndex(999));
            HeadlessInput.PressKey(form, Key.Enter);
            Assert.Equal(999, selected);
        }
        finally { form.PlatformWindow!.Close(); }
    }
}
