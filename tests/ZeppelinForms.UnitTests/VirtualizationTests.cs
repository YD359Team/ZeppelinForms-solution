using Xunit;
using ZeppelinForms.Animation;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Controls.Tree;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class VirtualizationTests
{
    /// <summary>The platform is created before the form, not after: its constructor
    /// registers the text measurer, and assigning Form.Content calls
    /// layout right away — measuring happens there already.</summary>
    private static (Form Form, VirtualizingStackPanel Panel) CreateList(int itemCount, Size formSize)
    {
        var platform = new HeadlessPlatform();

        var panel = new VirtualizingStackPanel
        {
            ItemHeight = 20,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        for (int i = 0; i < itemCount; i++)
            panel.ItemsSource.Add(i.ToString());

        var form = new Form { Size = formSize, Content = panel };
        platform.CreateWindow(form);

        return (form, panel);
    }

    private static IEnumerable<string> RealizedTexts(VirtualizingStackPanel panel) =>
        panel.Children.OfType<Label>().Select(label => label.Text)!;

    [Fact]
    public void AJumpInAMillionRowsSkipsIntermediatePagesEvenWithExitTransitions()
    {
        var (form, panel) = CreateList(0, new Size(400, 300));
        try
        {
            panel.ChildrenExitTransition = VisibilityTransition.Fade(200, Easing.Linear);
            List<int> offsets = [];
            panel.SetPagedSource(1_000_000, (start, count) =>
            {
                if (offsets.Count >= 8) throw new InvalidOperationException("The whole list was scanned.");
                offsets.Add(start);
                return Enumerable.Range(start, count).Select(i => (object)i.ToString()).ToArray();
            }, pageSize: 64, cachedPages: 2);
            form.UpdateLayout();
            Assert.Equal([0], offsets);
            panel.ScrollTo(0, 100_010 * 20);
            form.UpdateLayout();
            Assert.Contains("100010", RealizedTexts(panel));
            Assert.Equal([0, 99_968], offsets);
            panel.ScrollTo(0, 0);
            form.UpdateLayout();
            Assert.Equal(2, offsets.Count);
            panel.Refresh();
            form.UpdateLayout();
            Assert.Equal([0, 99_968, 0], offsets);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void PageHitsKeepRecentlyUsedRowsAndTheLastRequestIsShort()
    {
        var panel = new VirtualizingStackPanel();
        List<(int Start, int Count)> requests = [];
        panel.SetPagedSource(10, (start, count) =>
        {
            requests.Add((start, count));
            return Enumerable.Range(start, count).Cast<object>().ToArray();
        }, pageSize: 4, cachedPages: 2);

        var rows = panel.ItemsSource;
        Assert.Empty(requests);
        Assert.Equal(0, rows[0]);
        Assert.Equal(4, rows[4]);
        Assert.Equal(3, rows[3]);
        Assert.Equal(9, rows[9]);
        Assert.Equal(1, rows[1]);
        Assert.Equal(5, rows[5]);
        Assert.Equal([(0, 4), (4, 4), (8, 2), (4, 4)], requests);
        Assert.Throws<NotSupportedException>(() => rows.Add("extra"));
        Assert.Throws<ArgumentOutOfRangeException>(() => rows[10]);
    }

    [Fact]
    public void AnIncompletePageCanBeRetriedWithoutEvictingThePreviousPage()
    {
        var panel = new VirtualizingStackPanel();
        int calls = 0;
        panel.SetPagedSource(2, (start, _) => ++calls == 2 ? [] : [start], pageSize: 1, cachedPages: 1);
        Assert.Equal(0, panel.ItemsSource[0]);
        Assert.Throws<InvalidOperationException>(() => panel.ItemsSource[1]);
        Assert.Equal(0, panel.ItemsSource[0]);
        Assert.Equal(1, panel.ItemsSource[1]);
        Assert.Equal(3, calls);
    }

    private static object Placeholder(int row, Exception? error) => error is null ? $"wait {row}" : $"error {row}";

    [Fact]
    public void ScrollingCancelsAnUnfinishedPageAndIgnoresItsLateResult()
    {
        var (form, panel) = CreateList(0, new Size(400, 300));
        var platform = (HeadlessPlatform)form.Platform!;
        try
        {
            var pending = new TaskCompletionSource<IReadOnlyList<object>>();
            CancellationToken first = default;
            List<int> starts = [];
            panel.SetAsyncPagedSource(1000, (start, count, token) =>
            {
                starts.Add(start);
                if (start == 0)
                {
                    first = token;
                    return pending.Task;
                }
                return Task.FromResult<IReadOnlyList<object>>(Enumerable.Range(start, count).Cast<object>().ToArray());
            }, Placeholder, pageSize: 64, cachedPages: 1);
            form.UpdateLayout();
            Assert.Contains("wait 0", RealizedTexts(panel));
            Assert.Empty(starts);
            platform.PumpAll();
            Assert.Equal([0], starts);
            panel.ScrollTo(0, 20 * 270);
            form.UpdateLayout();
            Assert.True(first.IsCancellationRequested);
            platform.PumpAll();
            form.UpdateLayout();
            Assert.Equal([0, 256], starts);
            Assert.Contains("270", RealizedTexts(panel));
            pending.SetResult(Enumerable.Repeat<object>("obsolete", 64).ToArray());
            platform.PumpAll();
            form.UpdateLayout();
            Assert.Equal("wait 0", panel.ItemsSource[0]);
            Assert.Contains("270", RealizedTexts(panel));
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RefreshRejectsACompletionAlreadyInTheUiQueue()
    {
        var (form, panel) = CreateList(0, new Size(400, 300));
        var platform = (HeadlessPlatform)form.Platform!;
        try
        {
            int calls = 0;
            panel.SetAsyncPagedSource(1, (_, _, _) =>
                Task.FromResult<IReadOnlyList<object>>([++calls]), Placeholder);
            form.UpdateLayout();
            while (calls == 0 && platform.Pump()) { }
            Assert.Equal(1, calls);
            panel.Refresh();
            form.UpdateLayout();
            platform.PumpAll();
            form.UpdateLayout();
            Assert.Equal(2, calls);
            Assert.Equal(2, panel.ItemsSource[0]);
            Assert.Contains("2", RealizedTexts(panel));
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void AnAsyncPageFailureWaitsForRefreshAndVisiblePagesStayPinned()
    {
        var (form, panel) = CreateList(0, new Size(400, 300));
        var platform = (HeadlessPlatform)form.Platform!;
        try
        {
            int calls = 0;
            panel.SetAsyncPagedSource(6, (start, count, _) =>
            {
                calls++;
                if (calls == 1) throw new InvalidOperationException("offline");
                return Task.FromResult<IReadOnlyList<object>>(Enumerable.Range(start, count).Cast<object>().ToArray());
            }, Placeholder, pageSize: 2, cachedPages: 1);
            form.UpdateLayout();
            platform.PumpAll();
            form.UpdateLayout();
            Assert.Equal("error 0", panel.ItemsSource[0]);
            Assert.Equal(5, panel.ItemsSource[5]);
            platform.PumpAll();
            Assert.Equal(3, calls);
            panel.Refresh();
            form.UpdateLayout();
            platform.PumpAll();
            form.UpdateLayout();
            Assert.Equal(6, calls);
            Assert.Equal(0, panel.ItemsSource[0]);
            Assert.Equal(5, panel.ItemsSource[5]);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void ReplacementDetachAndCloseCancelOutstandingLoads()
    {
        var (form, panel) = CreateList(0, new Size(400, 300));
        var platform = (HeadlessPlatform)form.Platform!;
        var window = form.PlatformWindow!;
        List<CancellationToken> requests = [];
        var pending = new TaskCompletionSource<IReadOnlyList<object>>();
        void Bind()
        {
            panel.SetAsyncPagedSource(1, (_, _, token) =>
            {
                requests.Add(token);
                return pending.Task;
            }, Placeholder);
            form.UpdateLayout();
            platform.PumpAll();
        }

        try
        {
            Bind();
            panel.ItemsSource = ["replacement"];
            Assert.True(Assert.Single(requests).IsCancellationRequested);
            Bind();
            form.Content = null;
            Assert.True(requests[1].IsCancellationRequested);
            form.Content = panel;
            form.UpdateLayout();
            platform.PumpAll();
            window.Close();
            Assert.True(requests[2].IsCancellationRequested);
        }
        finally
        {
            pending.SetResult(["late"]);
            window.Close();
        }
    }

    [Fact]
    public void ScrollRealizesRowsInsideViewport()
    {
        var (form, panel) = CreateList(1000, new Size(400, 300));

        // 5000 / 20 = row 250 — the first visible after scrolling
        panel.ScrollTo(0, 5000);
        form.UpdateLayout();

        string[] texts = [.. RealizedTexts(panel)];

        Assert.Contains("250", texts);
        Assert.Contains("260", texts);
        Assert.DoesNotContain("0", texts);
    }

    [Fact]
    public void TallViewportIsFilledCompletely()
    {
        // the measure used to take twenty rows instead of the window height,
        // and the lower half of a tall window stayed empty
        var (_, panel) = CreateList(1000, new Size(400, 1000));

        string[] texts = [.. RealizedTexts(panel)];

        Assert.Contains("49", texts);
    }

    [Fact]
    public void CollapsingWhileScrolledKeepsRowsVisible()
    {
        var (form, panel) = CreateList(1000, new Size(400, 300));

        panel.ScrollTo(0, 19000);

        // the list shrinks under the current scroll
        while (panel.ItemsSource.Count > 10)
            panel.ItemsSource.RemoveAt(panel.ItemsSource.Count - 1);

        panel.Refresh();
        form.UpdateLayout();

        string[] texts = [.. RealizedTexts(panel)];

        Assert.Equal(10, texts.Length);
        Assert.Contains("0", texts);
    }

    [Fact]
    public void LayoutIsDeferredUntilRequested()
    {
        var (form, panel) = CreateList(1000, new Size(400, 300));

        int realizedBefore = panel.Children.Count;

        // scrolling only marks the layout stale: there are no new rows
        // before the pass, however many times it is called
        panel.ScrollTo(0, 5000);
        panel.ScrollTo(0, 6000);
        panel.ScrollTo(0, 7000);

        Assert.Equal(realizedBefore, panel.Children.Count);
        Assert.DoesNotContain("350", RealizedTexts(panel));

        form.UpdateLayout();

        Assert.Contains("350", RealizedTexts(panel));
    }

    [Fact]
    public void ExpandingNodeKeepsExistingRows()
    {
        var platform = new HeadlessPlatform();

        var tree = new TreeView
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        for (int i = 0; i < 100; i++)
        {
            var node = new TreeNode($"node {i}");
            node.Children.Add(new TreeNode($"child {i}"));
            tree.Nodes.Add(node);
        }

        var form = new Form { Size = new Size(400, 300), Content = tree };
        platform.CreateWindow(form);

        var panel = tree.Children.OfType<VirtualizingStackPanel>().Single();

        TreeViewItem RowOf(TreeNode node) =>
            panel.Children.OfType<TreeViewItem>().Single(row => ReferenceEquals(row.Node, node));

        TreeViewItem before = RowOf(tree.Nodes[1]);

        tree.Nodes[0].IsExpanded = true;
        form.UpdateLayout();

        // the neighbouring node's row is the same object, only one position lower
        Assert.Same(before, RowOf(tree.Nodes[1]));

        // and the expanded node got a row for its child
        Assert.Contains(panel.Children.OfType<TreeViewItem>(), row => ReferenceEquals(row.Node, tree.Nodes[0].Children[0]));

        // no row shows a node twice
        Assert.Equal(
            panel.Children.Count,
            panel.Children.OfType<TreeViewItem>().Select(row => row.Node).Distinct().Count());
    }
}