using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Xunit;
using ZeppelinForms.Core.Collections;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Controls.Tree;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

/// <summary>0.20: a tree with columns — the rows of a grid are the expanded nodes, the
/// tree's column indents its cells and holds the expander, a sort orders siblings.</summary>
[Collection("Platform")]
public class TreeDataGridTests
{
    private sealed class Entry(string name, long size)
    {
        public string Name { get; set; } = name;

        public long Size { get; } = size;

        public ObservableCollection<Entry> Children { get; } = [];
    }

    /// <summary>"src" (30) with "b.cs" (20) and "a.cs" (10); "readme" (5).</summary>
    private static ObservableCollection<Entry> Entries(out Entry src, out Entry b, out Entry a, out Entry readme)
    {
        b = new Entry("b.cs", 20);
        a = new Entry("a.cs", 10);
        src = new Entry("src", 30) { Children = { b, a } };
        readme = new Entry("readme", 5);

        return [src, readme];
    }

    private static (Form Form, TreeDataGrid Grid) Show(ObservableCollection<Entry> entries)
    {
        var grid = new TreeDataGrid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Columns =
            {
                new DataGridViewColumn<Entry, string>(e => e.Name) { Width = GridLength.Fixed(160) },
                new DataGridViewColumn<Entry, long>(e => e.Size) { Width = GridLength.Fixed(80) },
            },
            ItemsSource = TreeItemsSource.Create(entries, e => e.Children),
        };

        var form = new Form { Size = new Size(400, 300), Content = grid };
        new HeadlessPlatform().CreateWindow(form);
        form.UpdateLayout();

        return (form, grid);
    }

    private static List<string> Rows(TreeDataGrid grid) =>
        [.. Enumerable.Range(0, grid.Items.Count).Select(row => ((Entry)grid.RowItem(row)).Name)];

    /// <summary>A point in a cell of a row, <paramref name="x"/> from the column's left edge.</summary>
    private static Point At(TreeDataGrid grid, int row, float x)
    {
        Point origin = grid.GetAbsolutePosition();

        return new Point(origin.X + grid.Padding.Left + x,
            origin.Y + grid.Padding.Top + grid.HeaderHeight + row * grid.RowHeight + grid.RowHeight / 2f);
    }

    [Fact]
    public void EqualSiblingsKeepSourceOrderAcrossBothSortDirections()
    {
        var parent = new Entry("parent", 1);
        parent.Children.Add(new Entry("z", 3));
        parent.Children.Add(new Entry("a", 3));
        parent.Children.Add(new Entry("b", 2));
        var (form, grid) = Show([parent]);
        try
        {
            grid.ExpandAll();
            grid.SortBy(1);
            Assert.Equal(["parent", "b", "z", "a"], Rows(grid));
            grid.SortBy(1, descending: true);
            Assert.Equal(["parent", "z", "a", "b"], Rows(grid));
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void TheRowsAreTheExpandedNodes()
    {
        var (_, grid) = Show(Entries(out Entry src, out _, out _, out _));

        Assert.Equal(["src", "readme"], Rows(grid));

        grid.NodeAt(0)!.Expand();
        Assert.Equal(["src", "b.cs", "a.cs", "readme"], Rows(grid));

        // the typed columns read the items themselves
        Assert.Same(src, grid.RowItem(0));

        grid.NodeAt(0)!.Collapse();
        Assert.Equal(["src", "readme"], Rows(grid));
    }

    [Fact]
    public void ASortOrdersSiblingsNotRows()
    {
        var (_, grid) = Show(Entries(out _, out _, out _, out _));
        grid.ExpandAll();

        grid.SortBy(1);

        // by size: readme (5) before src (30) — and src's children under it, a.cs first
        Assert.Equal(["readme", "src", "a.cs", "b.cs"], Rows(grid));

        grid.SortBy(1, descending: true);
        Assert.Equal(["src", "b.cs", "a.cs", "readme"], Rows(grid));

        grid.ClearSort();
        Assert.Equal(["src", "b.cs", "a.cs", "readme"], Rows(grid));
    }

    [Fact]
    public void TheExpanderTakesTheClickAndTheRestSelects()
    {
        var (form, grid) = Show(Entries(out Entry src, out _, out _, out _));

        // the padding, then the expander of a top-level node
        Point expander = At(grid, 0, grid.CellPadding.Left + 9f);
        HeadlessInput.Click(form, expander.X, expander.Y);

        Assert.True(grid.NodeAt(0)!.IsExpanded);
        Assert.Equal(-1, grid.SelectedIndex);

        Point caption = At(grid, 0, grid.CellPadding.Left + 60f);
        HeadlessInput.Click(form, caption.X, caption.Y);

        Assert.Same(src, grid.SelectedItem);
        Assert.True(grid.NodeAt(0)!.IsExpanded);
    }

    [Fact]
    public void TheSelectionStaysWithItsRecord()
    {
        var (_, grid) = Show(Entries(out _, out _, out _, out Entry readme));

        grid.SelectedIndex = 1;
        Assert.Same(readme, grid.SelectedItem);

        // rows come above it: it is still the one selected
        grid.NodeAt(0)!.Expand();

        Assert.Equal(3, grid.SelectedIndex);
        Assert.Same(readme, grid.SelectedItem);
    }

    [Fact]
    public void AutomaticTreeWidthReservesTheChildIndent()
    {
        var (form, grid) = Show(Entries(out _, out _, out _, out _));
        try
        {
            grid.Columns[0].Width = GridLength.Auto;
            grid.Indent = 500;
            grid.ExpandAll();
            form.UpdateLayout();
            Assert.True(grid.ScrollState.HorizontalBar);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ReplacingNodeContentRefreshesTheSortedRows()
    {
        var grid = new TreeDataGrid
        {
            Columns = { new DataGridViewColumn<Entry, long>(e => e.Size) }
        };
        var first = new TreeNode(new Entry("old", 1));
        grid.Nodes.Add(first);
        grid.Nodes.Add(new TreeNode(new Entry("other", 2)));
        grid.SortBy(0, descending: false);
        var replacement = new Entry("new", 3);
        first.Content = replacement;
        Assert.Same(first, grid.NodeAt(1));
        Assert.Same(replacement, grid.RowItem(1));
    }

    [Fact]
    public void RightFollowsTheFirstVisibleChildAfterSorting()
    {
        var (form, grid) = Show(Entries(out Entry src, out _, out Entry a, out _));
        try
        {
            grid.ExpandAll();
            grid.SortBy(1, descending: false);
            grid.Focus();
            grid.SelectedNode = grid.NodeAt(1);
            Assert.Same(src, grid.SelectedItem);
            HeadlessInput.PressKey(form, Key.Right);
            Assert.Same(a, grid.SelectedItem);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RightAndLeftOpenAndCloseTheTree()
    {
        var (form, grid) = Show(Entries(out Entry src, out Entry b, out _, out _));
        grid.Focus();
        grid.SelectedIndex = 0;

        HeadlessInput.PressKey(form, Key.Right);
        Assert.True(grid.NodeAt(0)!.IsExpanded);

        HeadlessInput.PressKey(form, Key.Right);
        Assert.Same(b, grid.SelectedItem);

        HeadlessInput.PressKey(form, Key.Left);
        Assert.Same(src, grid.SelectedItem);

        HeadlessInput.PressKey(form, Key.Left);
        Assert.False(grid.NodeAt(0)!.IsExpanded);
    }

    [Fact]
    public void OpeningAndClosingASortedBranchPublishesOnlyItsVisibleRange()
    {
        var (form, grid) = Show(Entries(out _, out _, out _, out Entry readme));
        try
        {
            grid.SortBy(1, descending: true);
            grid.SelectedIndex = 1;
            var parent = grid.NodeAt(0)!;
            List<NotifyCollectionChangedEventArgs> changes = [];
            grid.Items.CollectionChanged += (_, e) => changes.Add(e);

            parent.Expand();
            var added = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Add, added.Action);
            Assert.Equal(1, added.NewStartingIndex);
            Assert.Equal(2, added.NewItems!.Count);
            Assert.Equal(["src", "b.cs", "a.cs", "readme"], Rows(grid));
            Assert.Same(readme, grid.SelectedItem);
            Assert.Equal(3, grid.SelectedIndex);

            changes.Clear();
            parent.Collapse();
            var removed = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Remove, removed.Action);
            Assert.Equal(1, removed.OldStartingIndex);
            Assert.Equal(2, removed.OldItems!.Count);
            Assert.Equal(["src", "readme"], Rows(grid));
            Assert.Same(readme, grid.SelectedItem);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ExpandingAHiddenBranchDoesNotPublishRowsUntilItsParentOpens()
    {
        var grid = new TreeDataGrid();
        var parent = new TreeNode("parent");
        var child = new TreeNode("child");
        child.Children.Add(new TreeNode("grandchild"));
        parent.Children.Add(child);
        grid.Nodes.Add(parent);
        grid.Nodes.Add(new TreeNode("tail"));
        int notifications = 0;
        grid.Items.CollectionChanged += (_, _) => notifications++;

        child.Expand();
        Assert.Equal(0, notifications);
        parent.Expand();
        Assert.Equal(["parent", "child", "grandchild", "tail"], grid.Items.Cast<string>());
        parent.Collapse();
        Assert.Equal(["parent", "tail"], grid.Items.Cast<string>());
        Assert.Equal(2, notifications);
    }

    [Fact]
    public void CancelingExpansionDuringRealizationKeepsTheNextSibling()
    {
        var grid = new TreeDataGrid();
        var parent = new TreeNode("parent") { HasUnrealizedChildren = true };
        grid.Nodes.Add(parent);
        grid.Nodes.Add(new TreeNode("tail"));
        grid.NodeExpanding += (_, node) =>
        {
            node.Children.Add(new TreeNode("child"));
            node.Collapse();
        };
        parent.Expand();
        Assert.Equal(["parent", "tail"], grid.Items.Cast<string>());
        Assert.False(parent.IsExpanded);
    }

    [Fact]
    public void AppendingAPageReadsOnlyNewModelsAndPublishesOneRange()
    {
        ZfCollection<Entry> roots = new(Enumerable.Range(0, 10_000).Select(i => new Entry("old", i)));
        int reads = 0;
        var grid = new TreeDataGrid
        {
            ItemsSource = TreeItemsSource.Create(roots, item =>
            {
                reads++;
                return item.Children;
            }),
        };
        var form = new Form { Size = new Size(400, 300), Content = grid };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            grid.SelectedIndex = 9999;
            var selected = grid.SelectedNode;
            var page = Enumerable.Range(0, 256).Select(i => new Entry("new", i)).ToArray();
            page[0].Children.Add(new Entry("lazy", 0));
            List<NotifyCollectionChangedEventArgs> changes = [];
            grid.Items.CollectionChanged += (_, e) => changes.Add(e);
            reads = 0;
            roots.AddRange(page);

            Assert.Equal(page.Length, reads);
            var change = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Add, change.Action);
            Assert.Equal(10_000, change.NewStartingIndex);
            Assert.Equal(page.Length, change.NewItems!.Count);
            Assert.Same(page[^1], grid.RowItem(10_255));
            Assert.Same(selected, grid.SelectedNode);
            var parent = grid.NodeAt(10_000)!;
            Assert.True(parent.HasUnrealizedChildren);
            Assert.Empty(parent.Children);
            parent.Expand();
            Assert.Same(page[0].Children[0], grid.RowItem(10_001));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void AppendedSubtreesStayBeforeTheNextRoot()
    {
        var grid = new TreeDataGrid();
        var parent = new TreeNode("parent") { IsExpanded = true };
        var first = new TreeNode("first") { IsExpanded = true, Children = { new TreeNode("leaf") } };
        parent.Children.Add(first);
        grid.Nodes.Add(parent);
        grid.Nodes.Add(new TreeNode("tail"));
        grid.SelectedIndex = 3;
        List<NotifyCollectionChangedEventArgs> changes = [];
        grid.Items.CollectionChanged += (_, e) => changes.Add(e);
        parent.Children.AddRange([
            new TreeNode("second") { IsExpanded = true, Children = { new TreeNode("nested") } },
            new TreeNode("third"),
        ]);
        var range = Assert.Single(changes);
        Assert.Equal(3, range.NewStartingIndex);
        Assert.Equal(3, range.NewItems!.Count);
        Assert.Equal(["parent", "first", "leaf", "second", "nested", "third", "tail"], grid.Items.Cast<string>());
        Assert.Equal(6, grid.SelectedIndex);
    }

    [Fact]
    public void SortedPagesCanLandOnBothSidesOfAnExistingRecord()
    {
        var original = new Entry("middle", 2);
        ZfCollection<Entry> roots = [original];
        var (form, grid) = Show(roots);
        try
        {
            grid.SortBy(1, descending: false);
            grid.SelectedIndex = 0;
            roots.AddRange([new Entry("last", 3), new Entry("first", 1), new Entry("equal", 2)]);
            Assert.Equal(["first", "middle", "equal", "last"], Rows(grid));
            Assert.Same(original, grid.SelectedItem);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void AttachingTheSameRootsRefreshesUnrealizedChildCounts()
    {
        var gained = new Entry("gained", 1);
        var lost = new Entry("lost", 2);
        lost.Children.Add(new Entry("old", 3));
        ObservableCollection<Entry> roots = [gained, lost];
        var grid = new TreeDataGrid { ItemsSource = TreeItemsSource.Create(roots, item => item.Children) };
        var kept = grid.NodeAt(0)!;
        gained.Children.Add(new Entry("new", 4));
        lost.Children.Clear();
        var form = new Form { Size = new Size(400, 300), Content = grid };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            Assert.Same(kept, grid.NodeAt(0));
            Assert.True(kept.HasChildren);
            Assert.Empty(kept.Children);
            Assert.False(grid.NodeAt(1)!.HasChildren);
            kept.Expand();
            Assert.Equal(["gained", "new", "lost"], Rows(grid));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void AChangeAmongTenThousandRootsReadsOnlyTheNewModelsChildren()
    {
        ObservableCollection<Entry> roots = new(Enumerable.Range(0, 10_000).Select(i => new Entry("row", i)));
        int reads = 0;
        var grid = new TreeDataGrid
        {
            ItemsSource = TreeItemsSource.Create(roots, item =>
            {
                reads++;
                return item.Children;
            }),
        };
        var form = new Form { Size = new Size(400, 300), Content = grid };
        var window = new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            var tail = grid.NodeAt(9_999);
            grid.SelectedIndex = 9_999;
            List<NotifyCollectionChangedEventArgs> changes = [];
            grid.Items.CollectionChanged += (_, e) => changes.Add(e);
            reads = 0;
            roots.Insert(5000, new Entry("inserted", 0));
            Assert.Equal(1, reads);
            Assert.Equal(10_000, grid.SelectedIndex);
            Assert.Same(tail, grid.SelectedNode);
            var add = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Add, add.Action);
            Assert.Equal(5000, add.NewStartingIndex);

            changes.Clear();
            roots.RemoveAt(5000);
            Assert.Equal(1, reads);
            Assert.Same(tail, grid.SelectedNode);
            var remove = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Remove, remove.Action);
            Assert.Equal(5000, remove.OldStartingIndex);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InsertingAnEqualSiblingSkipsThePreviousSiblingsExpandedRows(bool descending)
    {
        var folder = new Entry("folder", 3);
        folder.Children.Add(new Entry("leaf", 1));
        ObservableCollection<Entry> roots = [folder, new Entry("tail", 3)];
        var (form, grid) = Show(roots);
        try
        {
            grid.SortBy(1, descending);
            grid.NodeAt(0)!.Expand();
            grid.SelectedIndex = 2;
            var tail = grid.SelectedNode;
            List<NotifyCollectionChangedEventArgs> changes = [];
            grid.Items.CollectionChanged += (_, e) => changes.Add(e);

            roots.Insert(1, new Entry("middle", 3));
            Assert.Equal(["folder", "leaf", "middle", "tail"], Rows(grid));
            Assert.Equal(2, Assert.Single(changes).NewStartingIndex);
            Assert.Same(tail, grid.SelectedNode);

            changes.Clear();
            roots.RemoveAt(0);
            Assert.Equal(["middle", "tail"], Rows(grid));
            var removed = Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Remove, removed.Action);
            Assert.Equal(2, removed.OldItems!.Count);
            Assert.Same(tail, grid.SelectedNode);
            folder.Children.Clear();
            Assert.Single(changes);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ChangesUnderACollapsedParentWaitUntilItReopens()
    {
        var (form, grid) = Show(Entries(out var src, out _, out _, out _));
        try
        {
            var parent = grid.NodeAt(0)!;
            parent.Expand();
            parent.Collapse();
            List<NotifyCollectionChangedEventArgs> changes = [];
            grid.Items.CollectionChanged += (_, e) => changes.Add(e);
            src.Children.RemoveAt(0);
            src.Children.Add(new Entry("new", 7));
            Assert.Empty(changes);
            parent.Expand();
            Assert.Equal(["src", "a.cs", "new", "readme"], Rows(grid));
            Assert.Equal(2, Assert.Single(changes).NewItems!.Count);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void TheLeadFollowsTheSelectedOccurrenceThroughRangeChanges()
    {
        var folder = new Entry("folder", 3);
        folder.Children.Add(new Entry("one", 1));
        folder.Children.Add(new Entry("two", 2));
        var shared = new Entry("shared", 4);
        var (form, grid) = Show([shared, folder, shared, new Entry("tail", 5)]);
        try
        {
            grid.SelectionMode = SelectionMode.Extended;
            grid.Focus();
            var selected = grid.NodeAt(2)!;
            grid.SelectedNode = selected;
            var branch = grid.NodeAt(1)!;
            branch.Expand();
            Assert.Equal(4, grid.SelectedIndex);
            Assert.Same(selected, grid.SelectedNode);
            branch.Collapse();
            Assert.Equal(2, grid.SelectedIndex);
            Assert.Same(selected, grid.SelectedNode);

            HeadlessInput.PressKey(form, Key.Down, KeyModifiers.Shift);
            Assert.True(grid.IsRowSelected(3));
            Assert.False(grid.IsRowSelected(1));
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RemovingADuplicateModelKeepsTheOtherOccurrenceAndItsExpansion()
    {
        var folder = new Entry("folder", 1);
        folder.Children.Add(new Entry("leaf", 2));
        ObservableCollection<Entry> roots = [folder, folder];
        var (form, grid) = Show(roots);
        try
        {
            var kept = grid.NodeAt(1)!;
            kept.Expand();
            roots.RemoveAt(0);
            Assert.Same(kept, grid.NodeAt(0));
            Assert.Equal(["folder", "leaf"], Rows(grid));
            folder.Children.Add(new Entry("next", 3));
            Assert.Equal(["folder", "leaf", "next"], Rows(grid));
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void TheDataFollowsTheSource()
    {
        ObservableCollection<Entry> entries = Entries(out Entry src, out _, out _, out _);
        var (_, grid) = Show(entries);
        grid.NodeAt(0)!.Expand();

        src.Children.Add(new Entry("c.cs", 1));
        entries.Add(new Entry("license", 2));

        Assert.Equal(["src", "b.cs", "a.cs", "c.cs", "readme", "license"], Rows(grid));
    }

    [Fact]
    public void TheRowsAreTheTreesOnly()
    {
        var (_, grid) = Show(Entries(out _, out _, out _, out _));

        Assert.Throws<InvalidOperationException>(() => grid.Items.Add(new Entry("x", 0)));
        Assert.Throws<InvalidOperationException>(() => grid.DataSource = new List<Entry>());
    }

    private sealed class TextRecorder : HeadlessGraphics
    {
        public List<(string Text, Rectangle Rect)> Texts { get; } = [];

        public override void DrawText(string text, Rectangle rect, Color color, Font font,
            HorizontalContentAlignment horizontal, VerticalContentAlignment vertical) => Texts.Add((text, rect));
    }

    [Fact]
    public void TheTreesColumnIsIndentedByDepth()
    {
        var (_, grid) = Show(Entries(out _, out _, out _, out _));
        grid.NodeAt(0)!.Expand();

        var g = new TextRecorder();
        grid.Draw(g);

        float top = g.Texts.Single(t => t.Text == "src").Rect.X;
        float child = g.Texts.Single(t => t.Text == "b.cs").Rect.X;
        float size = g.Texts.Single(t => t.Text == "20").Rect.X;
        float otherSize = g.Texts.Single(t => t.Text == "30").Rect.X;

        Assert.Equal(top + grid.Indent, child, 0.5f);

        // the other columns stand where they do in any grid
        Assert.Equal(otherSize, size, 0.5f);
    }
}
