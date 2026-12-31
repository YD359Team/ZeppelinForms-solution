using Xunit;
using SkiaSharp;
using ZeppelinForms.Skia;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Theming;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Tree;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class InspectorTests
{
    private static void ActionButton(Form form, string caption)
    {
        form.UpdateLayout();
        var actions = Assert.Single(form.Overlays.OfType<StackPanel>());
        var button = Assert.Single(actions.Children.OfType<Button>(), b => b.Text == caption);
        var origin = button.GetAbsolutePosition();
        HeadlessInput.Click(form, origin.X + button.ActualSize.Width / 2, origin.Y + button.ActualSize.Height / 2);
        form.UpdateLayout();
    }

    [Fact]
    public void TreeExpandsOnlyThePickedPathAndDropsRemovedBranches()
    {
        var child = new Button { Docking = Dock.Fill, Text = "Save", Name = "save" };
        var branch = new DockPanel { Docking = Dock.Fill, Children = { child } };
        var hidden = new StackPanel { IsVisible = false, Children = { new Button() } };
        var root = new DockPanel { Docking = Dock.Fill, Children = { hidden, branch } };
        var form = new Form { Size = new Size(840, 620), Content = root };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            HeadlessInput.PressKey(form, Key.F12);
            ActionButton(form, "Tree");
            var tree = Assert.Single(form.Overlays.OfType<TreeView>());
            var grid = Assert.Single(form.Overlays.OfType<PropertyGrid>());
            var node = Assert.Single(tree.Nodes);
            Assert.Same(root, node.Content);
            Assert.Empty(node.Children[1].Children);
            Assert.Contains("hidden", tree.GetItemText(node.Children[0]));
            HeadlessInput.Click(form, 32, 90);
            form.UpdateLayout();
            Assert.Same(child, tree.SelectedNode?.Content);
            Assert.Contains("#save", tree.GetItemText(tree.SelectedNode!));
            Assert.Empty(node.Children[0].Children);
            Assert.True(tree.Position.Y + tree.Size.Height < grid.Position.Y);
            Assert.Equal(grid.Background, tree.Background);
            Assert.True(tree.Background.A > 0);
            Assert.Equal(4 * tree.ItemHeight + tree.Padding.Vertical, tree.Size.Height);
            node.Children[0].Expand();
            form.UpdateLayout();
            Assert.Equal(5 * tree.ItemHeight + tree.Padding.Vertical, tree.Size.Height);

            tree.SelectedNode = node.Children[1];
            Assert.Same(branch, grid.SelectedObject);
            ActionButton(form, "Parent");
            Assert.Same(root, tree.SelectedNode?.Content);
            tree.SelectedNode = node.Children[1];
            root.Children.Remove(branch);
            form.UpdateLayout();
            Assert.Null(tree.SelectedNode);
            Assert.Null(grid.SelectedObject);
            Assert.Same(hidden, Assert.Single(Assert.Single(tree.Nodes).Children).Content);
            ActionButton(form, "Tree");
            Assert.DoesNotContain(tree, form.Overlays);
            Assert.Empty(tree.Nodes);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void SourceFilterCombinesWithANameAndStaysInsideTheInspector()
    {
        var child = new Button { Padding = new Thickness(7), Background = Colors.Black };
        var grid = new PropertyGrid { InspectorMode = true, SelectedObject = child };
        grid.Filter = "@LOCAL pad";
        var row = Assert.Single(Assert.Single(grid.Children.OfType<StackPanel>()).Children.OfType<PropertyGridRow>());
        Assert.Equal("Padding", row.Property.Name);
        Assert.Contains("UIElement.Padding", row.GetToolTip(row.GetAbsolutePosition()));
        grid.Filter = "@local Background";
        var background = Assert.Single(Assert.Single(grid.Children.OfType<StackPanel>()).Children.OfType<PropertyGridRow>());
        Assert.Equal("Background", background.Property.Name);
        grid.Filter = "@theme Padding";
        Assert.Empty(Assert.Single(grid.Children.OfType<StackPanel>()).Children);
        grid.Filter = "Padding";
        Assert.NotEmpty(Assert.Single(grid.Children.OfType<StackPanel>()).Children);
        var ordinary = new PropertyGrid { SelectedObject = child, Filter = "@local Padding" };
        Assert.Empty(Assert.Single(ordinary.Children.OfType<StackPanel>()).Children);
    }

    [Fact]
    public void GeometryReadoutTracksResizeWithoutReselectingTheControl()
    {
        var child = new Button { Docking = Dock.Fill, Text = "Open" };
        var form = new Form { Size = new Size(800, 600), Content = child };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            HeadlessInput.PressKey(form, Key.F12);
            HeadlessInput.Click(form, 40, 100);
            foreach (var size in new[] { new Size(800, 600), new Size(920, 480) })
            {
                form.ClientSize = size;
                var recorder = new Recorder();
                FormRenderer.Render(form, recorder);
                Assert.Contains(recorder.Lines, line => line.StartsWith("Desired ", StringComparison.Ordinal) &&
                    line.Contains($"Actual {child.ActualSize.Width:0.#}×{child.ActualSize.Height:0.#}", StringComparison.Ordinal));
                Assert.Contains(recorder.Lines, line => line.StartsWith("On form", StringComparison.Ordinal));
            }
        }
        finally { window.Close(); }
    }

    [Fact]
    public void PickingThroughCardsKeepsTheFilterAndCanBeCancelled()
    {
        var child = new Button { Docking = Dock.Fill, Text = "Inside" };
        var panel = new DockPanel { Docking = Dock.Fill, Children = { child } };
        var form = new Form { Size = new Size(320, 320), Content = panel };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            HeadlessInput.PressKey(form, Key.F12);
            HeadlessInput.Click(form, 120, 120);
            var grid = Assert.Single(form.Overlays.OfType<PropertyGrid>());
            grid.Filter = "Width";
            Assert.Same(child, grid.SelectedObject);
            ActionButton(form, "Parent");
            Assert.Same(panel, form.InspectedElement);
            ActionButton(form, "Pick");
            Assert.False(grid.IsVisible);
            HeadlessInput.PressKey(form, Key.Escape);
            Assert.True(grid.IsVisible);
            Assert.Same(panel, grid.SelectedObject);
            ActionButton(form, "Pick");
            HeadlessInput.Click(form, 120, 120);
            Assert.Same(child, grid.SelectedObject);
            Assert.Equal("Width", grid.Filter);
            form.Content = null;
            Assert.Null(grid.SelectedObject);
            Assert.Null(form.InspectedElement);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void RecheckRemovesFixedIssuesAndClosingReleasesTargets()
    {
        var child = new Button { Docking = Dock.Fill };
        var form = new Form { Size = new Size(720, 340), Content = child };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            HeadlessInput.PressKey(form, Key.F12);
            var list = Assert.Single(form.Overlays.OfType<ListBox>());
            var grid = Assert.Single(form.Overlays.OfType<PropertyGrid>());
            Assert.NotEmpty(form.AccessibilityIssues);
            list.SelectedIndex = 0;
            Assert.Same(child, grid.SelectedObject);
            child.Text = "Open";
            ActionButton(form, "Recheck");
            Assert.Empty(form.AccessibilityIssues);
            Assert.Same(child, grid.SelectedObject);
            child.Text = "";
            ActionButton(form, "Recheck");
            Assert.NotEmpty(form.AccessibilityIssues);
            form.OnKeyDown(Key.F12, KeyModifiers.None, true);
            Assert.True(form.IsInspectorEnabled);
            HeadlessInput.PressKey(form, Key.F12);
            Assert.Null(grid.SelectedObject);
            Assert.Empty(form.AccessibilityIssues);
        }
        finally { window.Close(); }
    }

    private sealed class Recorder : HeadlessGraphics
    {
        internal List<string> Lines { get; } = [];
        internal Rectangle Chip { get; private set; }
        internal string? Caption { get; private set; }
        public override void DrawText(string text, Rectangle rect, Color color, Font font,
            HorizontalContentAlignment hAlign, VerticalContentAlignment vAlign)
        {
            Lines.Add(text);
            if (!text.Contains(" × ", StringComparison.Ordinal)) return;
            Chip = rect;
            Caption = text;
        }

        internal List<Color> Fills { get; } = [];
        internal List<Color> Outlines { get; } = [];
        public override void FillRectangle(Rectangle rect, Color color) => Fills.Add(color);
        public override void DrawRectangle(Rectangle rect, Color color, float width) => Outlines.Add(color);
    }

    [Fact]
    public void OpenInspectorUsesTheCurrentThemeForItsMarkersAndSpacing()
    {
        var previous = App.RequestedTheme;
        var child = new Button { Docking = Dock.Fill, Margin = new Thickness(4), Padding = new Thickness(8) };
        var form = new Form { Size = new Size(800, 360), Content = child };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            HeadlessInput.PressKey(form, Key.F12);
            HeadlessInput.Click(form, 40, 100);
            foreach (var theme in new[] { Themes.Light, Themes.Dark })
            {
                App.Theme = theme;
                var recorder = new Recorder();
                FormRenderer.Render(form, recorder);
                Assert.Contains(App.Theme.Colors.Error, recorder.Outlines);
                Assert.Contains(App.Theme.Colors.Warning.WithA(70), recorder.Fills);
                Assert.Contains(App.Theme.Colors.Success.WithA(70), recorder.Fills);
            }
        }
        finally
        {
            window.Close();
            App.Theme = previous;
        }
        Assert.False(form.IsInspectorEnabled);
        Assert.Null(form.InspectedElement);
        Assert.Empty(form.AccessibilityIssues);
    }

    [Fact]
    public void LongSelectionCaptionFitsBesideTheCardsAndKeepsItsDimensions()
    {
        var previous = App.RequestedTheme;
        var previousMeasurer = TextMeasurer.Current;
        var child = new Button { Docking = Dock.Fill, Text = "Open", Name = new string('W', 150) };
        var form = new Form { Size = new Size(720, 340), Content = child };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            // The headless measurer estimates glyph widths. Use the same
            // shaped text for the recorded geometry and the pixel assertions.
            SkiaTextMeasurer.Register();
            form.UpdateLayout();
            HeadlessInput.PressKey(form, Key.F12);
            HeadlessInput.Click(form, 32, 90);
            var grid = Assert.Single(form.Overlays.OfType<PropertyGrid>());
            var audit = Assert.Single(form.Overlays.OfType<ListBox>());
            foreach (var theme in new[] { Themes.Light, Themes.Dark })
            {
                App.Theme = theme;
                var recorder = new Recorder();
                FormRenderer.Render(form, recorder);
                Assert.NotNull(recorder.Caption);
                Assert.StartsWith("Button", recorder.Caption);
                Assert.EndsWith($"{child.ActualSize.Width:0} × {child.ActualSize.Height:0}", recorder.Caption);
                Assert.True(recorder.Chip.Right < grid.Position.X);
                Assert.True(recorder.Chip.Bottom < audit.Position.Y);

                using var bitmap = new SKBitmap(720, 340);
                using var canvas = new SKCanvas(bitmap);
                FormRenderer.Render(form, new SkiaGraphics(canvas));
                canvas.Flush();
                Color accent = App.Theme.Colors.Accent;
                // The left inset is inside the rounded fill and clear of glyphs.
                Assert.Equal(new SKColor(accent.R, accent.G, accent.B, accent.A),
                    bitmap.GetPixel((int)recorder.Chip.X + 4, (int)recorder.Chip.Center.Y));
            }
        }
        finally
        {
            TextMeasurer.Current = previousMeasurer;
            window.Close();
            App.Theme = previous;
        }
    }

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
