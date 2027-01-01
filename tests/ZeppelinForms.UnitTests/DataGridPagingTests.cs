using Xunit;
using ZeppelinForms.Accessibility;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.UnitTests;

[Collection("Platform")]
public class DataGridPagingTests
{
    private sealed record Entry(long Key)
    {
        public string Name { get; set; } = "";
    }

    private sealed class Source : IPagedGridSource
    {
        private bool _descending;
        public int Count { get; set; } = 1_000_003;
        public List<(int Start, int Count)> Reads { get; } = [];
        public Dictionary<long, string> Names { get; } = [];

        public void ApplySort(int columnIndex, bool descending) => _descending = columnIndex >= 0 && descending;
        public int KeyReads { get; private set; }

        public long GetRowKey(int row)
        {
            KeyReads++;
            return _descending ? Count - 1 - row : row;
        }
        public int IndexOfKey(long key) => key < 0 || key >= Count ? -1 : (int)GetRowKey((int)key);

        public IReadOnlyList<object> LoadPage(int start, int count)
        {
            Reads.Add((start, count));
            return Enumerable.Range(start, count).Select(row =>
            {
                long key = GetRowKey(row);
                return new Entry(key) { Name = Names.GetValueOrDefault(key, "Original") };
            }).ToArray();
        }
    }

    private static DataGridView Create(Source source)
    {
        var grid = new DataGridView
        {
            ReadOnly = false,
            Columns =
            {
                new DataGridViewColumn<Entry, string>(entry => entry.Name)
                {
                    Header = "Name",
                    Width = GridLength.Fixed(150),
                    SetValue = (entry, name) => source.Names[entry.Key] = entry.Name = name,
                },
            },
        };
        grid.SetPagedSource(source, pageSize: 32, cachedPages: 1);
        return grid;
    }

    [Fact]
    public void JumpAndSortKeepSelectionWithoutReadingInterveningPages()
    {
        var source = new Source();
        var grid = Create(source);
        Assert.Empty(grid.Items);
        Assert.Equal(source.Count, grid.RowCount);
        Assert.Empty(source.Reads);
        grid.SelectedIndex = 2;
        object first = grid.RowItem(2);
        Assert.Equal(1_000_002L, grid.RowItem<Entry>(1_000_002).Key);
        Assert.Equal((1_000_000, 3), source.Reads[^1]);
        Assert.NotSame(first, grid.RowItem(2));
        Assert.True(grid.IsRowSelected(2));

        grid.SortBy(0, descending: true);
        Assert.Equal(1_000_000, grid.SelectedIndex);
        Assert.Equal([1_000_000], grid.SelectedIndices);
        Assert.Equal(2L, Assert.IsType<Entry>(grid.SelectedItem).Key);
        grid.ClearSort();
        Assert.Equal(2, grid.SelectedIndex);
        Assert.InRange(source.Reads.Count, 3, 5);
    }

    [Fact]
    public void EditorSurvivesEvictionAndRefreshDropsRemovedKeys()
    {
        var source = new Source();
        var grid = Create(source);
        grid.SelectionUnit = DataGridViewSelectionUnit.Cell;
        var platform = new HeadlessPlatform();
        var form = new Form { Size = new Size(480, 300), Content = grid };
        platform.CreateWindow(form);
        form.UpdateLayout();
        var peer = grid.GetAccessibilityPeer()!;
        Assert.InRange(peer.Children.Count, 2, 32);
        grid.ScrollIntoView(900_000);
        Assert.InRange(peer.Children.Count, 2, 32);
        grid.ScrollIntoView(0);
        Assert.True(grid.BeginEdit(3, 0));
        Assert.IsAssignableFrom<TextBox>(grid.EditingControl).Text = "Updated";
        grid.RowItem(900_000);
        Assert.True(grid.EndEdit());
        Assert.Equal("Updated", grid.RowItem<Entry>(3).Name);
        Assert.Equal([new DataGridViewCellIndex(3, 0)], grid.SelectedCells);
        Assert.True(grid.BeginEdit(3, 0));
        source.Count = 2;
        grid.RefreshDataSource();
        platform.PumpAll();
        Assert.False(grid.IsEditing);
        Assert.Equal(-1, grid.SelectedIndex);
        Assert.Empty(grid.SelectedCells);
        Assert.Equal(2, grid.RowCount);
    }

    [Fact]
    public void BindingModesReleaseTheirSources()
    {
        var source = new Source();
        var grid = Create(source);
        Assert.Throws<InvalidOperationException>(() => grid.Items.Add(new Entry(0)));
        grid.DataSource = new[] { new Entry(42) };
        Assert.Single(grid.Items);
        Assert.Equal(42L, grid.RowItem<Entry>(0).Key);
        grid.SetPagedSource(source);
        Assert.Null(grid.DataSource);
        Assert.Empty(grid.Items);
        grid.SetPagedSource(null);
        grid.Items.Add(new Entry(7));
        Assert.Equal(7L, grid.RowItem<Entry>(0).Key);
    }

    private static Entry Placeholder(int row, Exception? error) =>
        new(row) { Name = error is null ? "Pending" : "Failed" };

    [Fact]
    public void ScrollingAndSortingCancelOldRequestsEvenAtTheSameOffset()
    {
        var source = new Source();
        var grid = Create(source);
        var platform = new HeadlessPlatform();
        var form = new Form { Size = new Size(480, 300), Content = grid };
        platform.CreateWindow(form);
        try
        {
            var pending = new TaskCompletionSource<IReadOnlyList<object>>();
            var tokens = new List<CancellationToken>();
            grid.SetAsyncPagedSource(source, (start, count, token) =>
            {
                tokens.Add(token);
                return tokens.Count <= 2 ? pending.Task : Task.FromResult(source.LoadPage(start, count));
            }, Placeholder, pageSize: 64, cachedPages: 1);
            form.UpdateLayout();
            grid.ScrollTo(0, 0);
            platform.PumpAll();
            Assert.Single(tokens);
            grid.SelectedIndex = 0;
            Assert.Equal("Pending", grid.CellText(0, 0));
            Assert.False(grid.BeginEdit(0, 0));
            Assert.False(grid.SetCellValue(0, 0, "Invalid"));
            Assert.Empty(grid.GetSelectionText());
            grid.ScrollTo(0, grid.RowHeight * 256);
            Assert.True(tokens[0].IsCancellationRequested);
            platform.PumpAll();
            Assert.Equal(2, tokens.Count);
            grid.SortBy(0, descending: true);
            Assert.True(tokens[1].IsCancellationRequested);
            grid.ScrollTo(0, grid.RowHeight * 256);
            platform.PumpAll();
            pending.SetResult(source.LoadPage(0, 64));
            platform.PumpAll();
            Assert.True(grid.IsRowLoaded(256));
            Assert.Equal(source.GetRowKey(256), grid.RowItem<Entry>(256).Key);
            Assert.Equal(source.Count - 1, grid.SelectedIndex);
            Assert.False(grid.IsRowLoaded(0));
            Assert.Equal(3, tokens.Count);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RetryOnlyReloadsFailedVisiblePagesAndRebindingCancelsPendingWork()
    {
        var source = new Source { Count = 6 };
        var grid = Create(source);
        var platform = new HeadlessPlatform();
        var form = new Form { Size = new Size(480, 300), Content = grid };
        platform.CreateWindow(form);
        try
        {
            var pending = new TaskCompletionSource<IReadOnlyList<object>>();
            CancellationToken last = default;
            var starts = new List<int>();
            grid.SetAsyncPagedSource(source, (start, count, token) =>
            {
                starts.Add(start);
                if (start == 0 && starts.Count == 1) throw new InvalidOperationException();
                if (start != 4) return Task.FromResult(source.LoadPage(start, count));
                last = token;
                return pending.Task;
            }, Placeholder, pageSize: 2, cachedPages: 1);
            form.UpdateLayout();
            grid.ScrollTo(0, 0);
            platform.PumpAll();
            Assert.Equal("Failed", grid.CellText(0, 0));
            Assert.True(grid.IsRowLoaded(2));
            Assert.False(grid.IsRowLoaded(4));
            grid.RetryFailedPages();
            grid.RetryFailedPages();
            platform.PumpAll();
            Assert.Equal([0, 2, 4, 0], starts);
            Assert.True(grid.IsRowLoaded(0));
            Assert.True(grid.IsCellEditable(0, 0));
            Assert.False(last.IsCancellationRequested);
            grid.SetPagedSource(null);
            Assert.True(last.IsCancellationRequested);
            pending.SetResult(source.LoadPage(4, 2));
            platform.PumpAll();
            Assert.Equal(0, grid.RowCount);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void SelectAllStoresOnlyExceptionsAndSnapshotsTheirPositions()
    {
        var source = new Source();
        var grid = Create(source);
        grid.SelectionMode = SelectionMode.Extended;
        grid.SelectAll();
        var all = grid.SelectedIndices;
        Assert.Equal(source.Count, all.Count);
        Assert.Equal(source.Count - 1, all[^1]);
        Assert.Equal(0, source.KeyReads);
        Assert.Empty(source.Reads);

        grid.SetRowSelected(0, false);
        grid.SetRowSelected(1, false);
        grid.SetRowSelected(3, false);
        grid.SetRowSelected(source.Count - 1, false);
        var snapshot = grid.SelectedIndices;
        Assert.Equal(source.Count - 4, snapshot.Count);
        Assert.Equal([2, 4, 5], snapshot.Take(3));
        Assert.Equal(2, snapshot[0]);
        Assert.Equal(4, snapshot[1]);
        Assert.Equal(source.Count - 2, snapshot[^1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot[snapshot.Count]);
        grid.SortBy(0, descending: true);
        Assert.False(grid.IsRowSelected(source.Count - 4));
        Assert.True(grid.IsRowSelected(3));
        Assert.Equal(1, grid.SelectedIndices[0]);
        Assert.Equal(2, snapshot[0]);
        Assert.InRange(source.KeyReads, 1, 40);
        Assert.Empty(source.Reads);

        grid.SetRowSelected(0, true);
        Assert.True(grid.IsRowSelected(0));
        grid.SelectionMode = SelectionMode.Single;
        Assert.Equal([0], grid.SelectedIndices);
        grid.ClearSelection();
        Assert.Empty(grid.SelectedIndices);
    }

    [Fact]
    public void PagedCellExceptionsRespectClipboardAndColumnRemoval()
    {
        var source = new Source { Count = 3 };
        var grid = Create(source);
        grid.Columns.Add(new DataGridViewColumn<Entry, long>(entry => entry.Key));
        grid.SelectionMode = SelectionMode.Extended;
        grid.SelectionUnit = DataGridViewSelectionUnit.Cell;
        grid.SelectAll();
        Assert.Equal(0, source.KeyReads);
        grid.SetCellSelected(1, 0, false);
        grid.SetCellSelected(1, 1, false);
        grid.SetCellSelected(0, 0, false);
        grid.SetCellSelected(2, 0, false);
        Assert.Equal([0, 2], grid.SelectedIndices);
        Assert.Equal([new DataGridViewCellIndex(0, 1), new DataGridViewCellIndex(2, 1)], grid.SelectedCells);
        Assert.Equal("0" + Environment.NewLine + "2", grid.GetSelectionText());
        grid.SetCellSelected(0, 0, true);
        grid.Columns.RemoveAt(1);
        Assert.Equal([0], grid.SelectedIndices);
        grid.SetCellSelected(0, 0, false);
        Assert.Empty(grid.SelectedCells);
        Assert.Empty(grid.GetSelectionText());
    }

    [Fact]
    public void WholeGridKeyboardRangesFollowRefreshAndReleaseOnRebinding()
    {
        var source = new Source();
        var grid = Create(source);
        grid.SelectionMode = SelectionMode.Extended;
        var platform = new HeadlessPlatform();
        var form = new Form { Size = new Size(480, 300), Content = grid };
        platform.CreateWindow(form);
        try
        {
            form.UpdateLayout();
            form.FocusElement(grid);
            grid.SelectedIndex = 0;
            HeadlessInput.PressKey(form, Key.End, KeyModifiers.Shift);
            Assert.Equal(source.Count, grid.SelectedIndices.Count);
            Assert.InRange(source.KeyReads, 1, 100);
            grid.ClearSelection();
            HeadlessInput.PressKey(form, Key.A, KeyModifiers.Control);
            grid.SetRowSelected(1, false);
            grid.SetRowSelected(20, false);
            source.Count = 4;
            grid.Refresh();
            platform.PumpAll();
            Assert.Equal([0, 2, 3], grid.SelectedIndices);
            source.Count = 21;
            grid.Refresh();
            platform.PumpAll();
            Assert.False(grid.IsRowSelected(1));
            Assert.True(grid.IsRowSelected(20));
            grid.SetPagedSource(new Source());
            Assert.Empty(grid.SelectedIndices);
        }
        finally { form.PlatformWindow!.Close(); }
    }

    [Fact]
    public void RepeatingAPartialShiftRangeReusesItsStorageAndFollowsKeys()
    {
        var source = new Source { Count = 30_000 };
        var grid = Create(source);
        grid.SelectionMode = SelectionMode.Extended;
        var form = new Form { Size = new Size(480, 300), Content = grid };
        new HeadlessPlatform().CreateWindow(form);
        try
        {
            form.UpdateLayout();
            form.FocusElement(grid);
            void SelectRange()
            {
                grid.SelectedIndex = 10_000;
                HeadlessInput.PressKey(form, Key.End, KeyModifiers.Shift);
            }

            SelectRange();
            SelectRange();
            long before = GC.GetAllocatedBytesForCurrentThread();
            SelectRange();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

            // Leave room for keyboard input and focus events. One object per
            // key alone would cost at least 320 KB on the desktop runners.
            Assert.InRange(bytes, 0L, 64L * 1024);
            Assert.Equal(20_000, grid.SelectedIndices.Count);
            Assert.False(grid.IsRowSelected(9_999));
            grid.SortBy(0, descending: true);
            Assert.True(grid.IsRowSelected(0));
            Assert.True(grid.IsRowSelected(19_999));
            Assert.False(grid.IsRowSelected(20_000));
            Assert.Equal(19_999, grid.SelectedIndices[^1]);
            grid.SetRowSelected(0, false);
            Assert.Equal(1, grid.SelectedIndices[0]);
        }
        finally { form.PlatformWindow!.Close(); }
    }
}
