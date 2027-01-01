using Xunit;
using ZeppelinForms.Accessibility;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Forms.Controls.Text;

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
        public long GetRowKey(int row) => _descending ? Count - 1 - row : row;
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
}
