using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Headless;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Skia;

namespace ZeppelinForms.Benchmarks;

internal static class PagedGridBenchmarks
{
    private const int Million = 1_000_000;

    internal static IEnumerable<Benchmark> All()
    {
        yield return Measure("all-1k", "Select all and read the last selected index", 1000, SelectAll);
        yield return Measure("all-1m", "Select all and read the last selected index", Million, SelectAll);
        yield return Measure("except-1m", "Select all, exclude ten rows and index the snapshot", Million, state =>
        {
            state.Grid.SelectAll();
            for (int i = 0; i < 10; i++) state.Grid.SetRowSelected(i * 1000, false);
            var indices = state.Grid.SelectedIndices;
            if (indices.Count != Million - 10 || indices[0] != 1 || indices[^1] != Million - 1)
                throw new InvalidOperationException("The exclusions were lost.");
        });
        yield return Measure("shift-100k", "Select the last 100,000 rows with Shift+End", Million, state =>
        {
            state.Grid.SelectedIndex = Million - 100_000;
            HeadlessInput.PressKey(state.Form, Key.End, KeyModifiers.Shift);
            if (!state.Grid.IsRowSelected(Million - 1) || state.Grid.IsRowSelected(Million - 100_001))
                throw new InvalidOperationException("The range did not follow the keyboard.");
        }, iterations: 40);
        yield return Measure("cached", "Scroll one row inside a cached page and render with Skia",
            Million, state => state.Draw(jump: false));
        yield return Measure("jump", "Jump to a fresh page and render with Skia",
            Million, state => state.Draw(jump: true));
    }

    private static void SelectAll(State state)
    {
        state.Grid.SelectAll();
        if (state.Grid.SelectedIndices[^1] != state.Grid.RowCount - 1)
            throw new InvalidOperationException("The last row was not selected.");
    }

    private static Benchmark Measure(string name, string description, int count, Action<State> action,
        int iterations = 200) => new()
    {
        Name = "grid.paged." + name,
        Description = description,
        Setup = () => new State(count),
        Body = value => action((State)value),
        Iterations = iterations,
        WarmupIterations = 10,
        Report = value => ((State)value).Finish(),
    };

    private sealed record Row(int Number);

    private sealed class Source(int count) : IPagedGridSource
    {
        public int Count => count;
        public int Loads { get; private set; }
        public int Keys { get; private set; }
        public long GetRowKey(int row) { Keys++; return row; }
        public int IndexOfKey(long key) => key >= 0 && key < count ? (int)key : -1;
        public void ApplySort(int columnIndex, bool descending)
        {
            if (columnIndex >= 0) throw new NotSupportedException();
        }

        public IReadOnlyList<object> LoadPage(int start, int length)
        {
            Loads++;
            var rows = new object[length];
            for (int i = 0; i < length; i++) rows[i] = new Row(start + i);
            return rows;
        }
    }

    private sealed class State
    {
        private readonly Source _source;
        private readonly SkiaSharp.SKSurface _surface;
        private int _row;

        internal DataGridView Grid { get; }
        internal Form Form { get; }

        internal State(int count)
        {
            Scenes.EnsureServices();
            _source = new Source(count);
            Grid = new DataGridView
            {
                SelectionMode = SelectionMode.Extended,
                RowHeight = 24,
                Columns = { new DataGridViewColumn<Row, int>(row => row.Number) { Header = "Number", Width = GridLength.Fixed(240) } },
            };
            Grid.SetPagedSource(_source, pageSize: 128, cachedPages: 8);
            Form = new Form { Size = new Size(800, 480), Content = Grid };
            new HeadlessPlatform(registerServices: false).CreateWindow(Form);
            Form.UpdateLayout();
            Form.FocusElement(Grid);
            _surface = Scenes.CreateSurface(800, 480);
        }

        internal void Draw(bool jump)
        {
            _row = jump ? (_row + 128) % (Million / 128 * 128) : (_row + 1) % 96;
            Grid.ScrollTo(0, _row * Grid.RowHeight);
            Form.UpdateLayout();
            SkiaRenderer.Render(Form, _surface.Canvas);
            _surface.Canvas.Flush();
        }

        internal string Finish()
        {
            Form.PlatformWindow!.Close();
            _surface.Dispose();
            return $"Including warmup: page loads = {_source.Loads}, row key reads = {_source.Keys}";
        }
    }
}
