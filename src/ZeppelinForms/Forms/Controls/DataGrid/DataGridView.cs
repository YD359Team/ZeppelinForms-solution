using System.Collections.ObjectModel;
using System.Collections.Specialized;
using ZeppelinForms.Core.Text;
using ZeppelinForms.Data;
using ZeppelinForms.Core.Collections;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Forms.Styling;
using ZeppelinForms.Input.Gestures;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;

namespace ZeppelinForms.Forms.Controls.DataGrid;

/// <summary>A data table with row virtualization.</summary>
/// <remarks>
/// Cells are drawn rather than assembled from controls: twenty columns by thirty
/// visible rows would give six hundred elements going through measuring and layout
/// every frame. A control is materialized only for a cell being edited.
/// </remarks>
public partial class DataGridView : DecoratedControl, ITouchScrollTarget
{
    private const float ScrollBarThickness = 10f;

    /// <summary>A thumb shorter than this is hard to grab: a long table keeps it at
    /// this length, and the track's free part gets smaller instead.</summary>
    private const float MinThumbLength = 20f;

    /// <summary>How far the content must reach past the body before it scrolls.</summary>
    /// <remarks>
    /// Star columns share the width exactly, and their sum in floats comes out a
    /// hair over it — 803.60004 of 803.6. Compared exactly, that hair showed a
    /// horizontal bar whose thumb filled the track and could not move: a bar that
    /// did nothing, on every window whose width wasn't a round number.
    /// </remarks>
    private const float OverflowTolerance = 0.5f;

    private readonly List<float> _widths = [];

    private float _scrollX;
    private float _scrollY;

    /// <summary>Overscroll when scrolling with a finger. _scrollX and _scrollY don't
    /// include it — they are always within range — while rows and the header
    /// are drawn shifted by it.</summary>
    private Point _overscroll;

    private readonly TouchScroller _touch;

    /// <summary>The display order: row on screen → index in Items.
    /// null — as in the source. The collection itself is not touched: sorting
    /// a table is a way of looking at the data, not of changing it.</summary>
    private List<int>? _order;

    private int _resizingColumn = -1;
    private float _resizeStartX;
    private float _resizeStartWidth;

    /// <summary>The column's width definition before the drag: a cancelled
    /// resize puts it back.</summary>
    private GridLength _resizeStartDefinition;

    /// <summary>The press landed on a column boundary: that was a width drag,
    /// and turning it into a click on the header is not needed.</summary>
    private bool _suppressHeaderClick;

    /// <summary>The mouse on the scrollbars: the thumb dragged, the track paged and
    /// held. Made on the first press.</summary>
    private ScrollBarInteraction? _verticalBarInput;
    private ScrollBarInteraction? _horizontalBarInput;

    /// <summary>The press landed on a scrollbar: the click it ends in is not a click
    /// on a row or a header.</summary>
    private bool _suppressClick;

    private int _hoveredRow = -1;

    /// <summary>The sortable header cell under the cursor, or −1.</summary>
    private int _hoveredHeader = -1;

    /// <summary>The selected record itself. The selection follows it rather than
    /// the row index: when Items change, the index may start pointing at another
    /// record, and a stale sort order may point past the end of the collection.</summary>
    private object? _selectedRecord;

    /// <summary>The columns. A column added, removed or moved shows at once, and the
    /// sort, the current cell and the selection keep to their columns wherever they
    /// move: since 0.20 a <see cref="ZfCollection{T}"/>, see DataGridView.Columns.cs.</summary>
    public ZfCollection<DataGridViewColumn> Columns
    {
        get => _columns;
        init => ZfCollectionOwner.Replace(ref _columns, value, OnColumnsChanged);
    }

    private ZfCollection<DataGridViewColumn> _columns = [];

    /// <summary>Data rows. The type of the items is arbitrary — the columns know
    /// what to take out of them.</summary>
    /// <remarks>With <see cref="DataSource"/> set, a mirror of it that only the source
    /// changes: adding to it throws.</remarks>
    public ObservableCollection<object> Items { get; } = new ItemCollection();

    /// <summary>Whether the table scrolls with a finger and a pen. Never with the mouse:
    /// on the desktop dragging with the mouse selects, and scrolling belongs to the wheel.</summary>
    public bool PanToScroll { get; set; } = true;

    public DataGridView()
    {
        Items.CollectionChanged += OnItemsChanged;
        _columns.CollectionChanged += OnColumnsChanged;

        // the grid scrolls by itself, bypassing PanelControl, so it needs
        // a scroll gesture of its own — but the physics is the same, shared
        _touch = TouchScroller.Attach(this);

        // the table takes the allotted space entirely: the centering inherited
        // from UnitControl would leave it a narrow strip in the middle of the page.
        // Both axes — a view onto content, see UnitControl. Only the width used to
        // be stretched, and in a DockPanel or a SplitView the grid stood as a strip
        // of ten rows in the middle of the room until Dock.Fill was set
        SetControlDefault(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        SetControlDefault(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }

    /// <remarks>See <see cref="RestoreSelection"/>: the selection follows its records.</remarks>
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // the records that tell about their changes are listened to while they are here,
        // see DataGridView.Records
        ObserveRecords(e);

        // the display order was built for the previous contents: it holds
        // indices that no longer exist
        if (SortColumnIndex >= 0) BuildOrder();
        else _order = null;

        // the selected records may have moved or disappeared together with the data
        RestoreSelection(e);

        // the record being edited went with them: there is nothing to write into
        if (_editRecord is not null && DisplayIndexOf(_editIdentity) < 0) CancelEdit();

        // EnsureLayout will clamp the offset, calling for layout is enough here
        Invalidate();
    }

    public float WheelStep { get; set; } = 48f;

    [Styled(Category = "DataGrid", AffectsLayout = true)]
    public partial float RowHeight { get; set; }
    private static float RowHeightDefault => 26f;

    [Styled(Category = "DataGrid", AffectsLayout = true)]
    public partial float HeaderHeight { get; set; }
    private static float HeaderHeightDefault => 30f;

    [Styled(Category = "DataGrid", AffectsLayout = true)]
    public partial Thickness CellPadding { get; set; }
    private static Thickness CellPaddingDefault => new(8, 4);

    [Styled(Category = "DataGrid")]
    public partial Color HeaderColor { get; set; }
    private static Color HeaderColorDefault => new(255, 244, 244, 244);

    [Styled(Category = "DataGrid")]
    public partial Color HeaderTextColor { get; set; }
    private static Color HeaderTextColorDefault => Colors.Black;

    [Styled(Category = "DataGrid")]
    public partial Color GridLineColor { get; set; }
    private static Color GridLineColorDefault => new(40, 0, 0, 0);

    [Styled(Category = "DataGrid")]
    public partial Color SelectionColor { get; set; }
    private static Color SelectionColorDefault => new(255, 205, 226, 252);

    /// <summary>The text of the selected row. Transparent — the ordinary text
    /// color; a contrast theme pairs its own with the selection fill.</summary>
    [Styled(Category = "DataGrid")]
    public partial Color SelectedTextColor { get; set; }
    private static Color SelectedTextColorDefault => Colors.Transparent;

    [Styled(Category = "DataGrid")]
    public partial Color RowHoverColor { get; set; }
    private static Color RowHoverColorDefault => new(20, 0, 0, 0);

    /// <summary>Stripe every other row, as <see cref="Table"/> does: the eye keeps
    /// to its row across a wide table. Off by default; a style sheet turns it on with
    /// <c>DataGridView { ShowAlternateRows: true; }</c>.</summary>
    [Styled(Category = "DataGrid")]
    public partial bool ShowAlternateRows { get; set; }

    /// <summary>The stripe of every other row. Transparent — a shade of the text
    /// color, which reads on a light theme and on a dark one alike.</summary>
    [Styled(Category = "DataGrid")]
    public partial Color AlternateRowColor { get; set; }
    private static Color AlternateRowColorDefault => Colors.Transparent;

    /// <summary>The look of a row by its record: a process that stopped answering in
    /// red, a total in bold. Called for the visible rows as they are drawn; null — no
    /// row looks different, as does a null returned for a record.</summary>
    /// <remarks>
    /// Over the stripes and under the hover, which still shows; the selection takes
    /// the row's fill and, where the theme pairs one with it, its text color. Return
    /// shared instances rather than new ones: the call comes on every frame.
    /// </remarks>
    public Func<object, DataGridViewRowStyle?>? RowStyle
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            InvalidateVisual();
        }
    }

    /// <summary>The header cell under the cursor, when a click on it sorts.</summary>
    [Styled(Category = "DataGrid")]
    public partial Color HeaderHoverColor { get; set; }
    private static Color HeaderHoverColorDefault => new(255, 232, 232, 232);

    /// <summary>The fill of a checked box in a check box column.</summary>
    [Styled(Category = "DataGrid")]
    public partial Color CheckColor { get; set; }
    private static Color CheckColorDefault => new(255, 0x0D, 0x6E, 0xFD);

    /// <summary>The check mark on <see cref="CheckColor"/>.</summary>
    [Styled(Category = "DataGrid")]
    public partial Color CheckGlyphColor { get; set; }
    private static Color CheckGlyphColorDefault => Colors.White;

    [Styled(Category = "Scrolling")]
    public partial Color ScrollTrackColor { get; set; }
    private static Color ScrollTrackColorDefault => new(40, 0, 0, 0);

    [Styled(Category = "Scrolling")]
    public partial Color ScrollThumbColor { get; set; }
    private static Color ScrollThumbColorDefault => new(120, 0, 0, 0);

    /// <summary>The data of a row by its place on screen. With sorting this
    /// is not the same as Items[row].</summary>
    public object RowItem(int row) => _pagedRows is { } pages ? pages[row] : Items[_order is null ? row : _order[row]];

    // ===== sorting =====

    /// <summary>The column the table is sorted by. −1 — the source's order.</summary>
    public int SortColumnIndex { get; private set; } = -1;

    public bool SortDescending { get; private set; }

    /// <summary>Allow sorting by a click on the header. A column itself
    /// may refuse through CanSort.</summary>
    public bool CanSortByHeaderClick { get; set; } = true;

    public event EventHandler? SortChanged;

    /// <summary>Sort by a column. Without an explicit direction, a repeated call
    /// for the same column reverses the order — that is how a click on the header behaves.</summary>
    public void SortBy(int columnIndex, bool? descending = null)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count)
        {
            ClearSort();
            return;
        }

        SortDescending = descending ?? (SortColumnIndex == columnIndex && !SortDescending);
        SortColumnIndex = columnIndex;

        ApplySort();

        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Return to the source's order.</summary>
    public void ClearSort()
    {
        if (SortColumnIndex < 0) return;

        SortColumnIndex = -1;
        SortDescending = false;

        ApplySort();

        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplySort()
    {
        BuildOrder();

        // the selection holds on to the data record, not to its place on screen:
        // after sorting the same record must stay selected
        RestoreSelection(null);

        InvalidateVisual();
    }

    /// <summary>Build the display order for the current contents and sort column.</summary>
    private void BuildOrder()
    {
        if (_pagedSource is { } source)
        {
            if (_pagedRows is AsyncPagedItems previous) previous.Detach();
            source.ApplySort(SortColumnIndex, SortDescending);
            _pagedRows = _createPages!(source.Count);
            return;
        }

        // a grid that orders its rows itself — a tree sorts siblings, not rows
        if (!SortsByOrder)
        {
            _order = null;
            OnSortOrderChanged();
            return;
        }

        if (SortColumnIndex < 0 || SortColumnIndex >= Columns.Count)
        {
            _order = null;
            return;
        }

        // the column compares: a typed one without boxing its values
        DataGridViewColumn column = Columns[SortColumnIndex];

        var order = new List<int>(RowCount);

        for (int i = 0; i < RowCount; i++) order.Add(i);

        order.Sort((left, right) =>
        {
            int result;

            try
            {
                result = column.CompareRows(Items[left], Items[right]);
            }
            catch (Exception exception) when (exception is not CellFailedException)
            {
                throw CellFailed(SortColumnIndex, Items[left], exception);
            }

            // List.Sort is unstable: without this, equal values swap places
            // from call to call, and rows jump before the eyes
            if (result == 0) return left.CompareTo(right);

            return SortDescending ? -Math.Sign(result) : result;
        });

        _order = order;
    }

    /// <summary>A column's delegate threw on a record: the exception says which column
    /// and which kind of record, rather than a bare InvalidCastException from the middle
    /// of a frame — a cast in an untyped column to the wrong record type is the usual one.</summary>
    private sealed class CellFailedException(string message, Exception inner)
        : InvalidOperationException(message, inner);

    private CellFailedException CellFailed(int column, object item, Exception exception)
    {
        string name = Columns[column].Header is { Length: > 0 } header ? $"\"{header}\"" : $"#{column}";

        return new CellFailedException(
            $"The column {name} of the DataGridView failed on a record of type {item.GetType().Name}: {exception.Message}",
            exception);
    }

    // ===== geometry =====

    private bool _verticalBar;
    private bool _horizontalBar;
    private int _visibleFirst;
    private int _visibleLast = -1;

    /// <summary>The rows area: the content minus the header and the bars.</summary>
    private Rectangle BodyBounds
    {
        get
        {
            Rectangle content = this.ContentBounds;

            return new Rectangle(
                new Point(content.X, content.Y + HeaderHeight),
                new Size(
                    Math.Max(0, content.Width - (_verticalBar ? ScrollBarThickness : 0)),
                    Math.Max(0, content.Height - HeaderHeight - (_horizontalBar ? ScrollBarThickness : 0))));
        }
    }

    private float TotalWidth
    {
        get
        {
            float total = 0;

            foreach (float width in _widths) total += width;

            return total;
        }
    }

    private float TotalHeight => RowCount * RowHeight;

    private float MaxScrollX => Overflow(TotalWidth, BodyBounds.Width);

    private float MaxScrollY => Overflow(TotalHeight, BodyBounds.Height) + PastEndExtent;

    /// <summary>Scroll on past the last row, as an editor scrolls past its last line:
    /// down until the last row stands under the header. False by default.</summary>
    public bool ScrollPastEnd
    {
        get;
        set
        {
            if (field == value) return;

            field = value;

            // turned off at a scroll past the old end: back within the rows
            ScrollTo(_scrollX, _scrollY);
        }
    }

    /// <summary>How far past the last row the grid scrolls: the body's height but a row.</summary>
    private float PastEndExtent => ScrollPastEnd ? Math.Max(0, BodyBounds.Height - RowHeight) : 0;

    /// <summary>How far the content reaches past the room it has; a hair of float
    /// error is none — see <see cref="OverflowTolerance"/>.</summary>
    private static float Overflow(float content, float room) =>
        content - room > OverflowTolerance ? content - room : 0;

    /// <summary>Recompute the visible range, the bars and the column widths.</summary>
    /// <remarks>
    /// Called from everywhere the geometry is needed, not only from drawing:
    /// otherwise hit testing and ScrollTo would work on the previous frame's data,
    /// and before the first frame — on empty data.
    ///
    /// Three quantities depend on each other in a circle: Auto widths need the
    /// visible range, the decision about the horizontal bar needs the widths, the
    /// body height needs the bar, and the visible range needs the body height.
    /// Measure auto columns over the largest possible viewport. After deciding
    /// on the bars and clamping scroll, use the actual body for painting.
    /// </remarks>
    private void EnsureLayout()
    {
        Rectangle content = this.ContentBounds;

        float bodyHeightGuess = Math.Max(0, content.Height - HeaderHeight);
        float offset = Math.Min(_scrollY, Math.Max(0, TotalHeight - RowHeight));
        int first = RowHeight <= 0 ? 0 : Math.Max(0, (int)(offset / RowHeight));
        int last = RowHeight <= 0 ? -1 : Math.Min(RowCount - 1, (int)((offset + bodyHeightGuess) / RowHeight));

        // two passes: the bars take space from each other, and one isn't enough
        _verticalBar = TotalHeight > content.Height - HeaderHeight + OverflowTolerance;

        float available = content.Width - (_verticalBar ? ScrollBarThickness : 0);

        ResolveWidths(available, first, last);

        _horizontalBar = TotalWidth > available + OverflowTolerance;

        if (_horizontalBar && !_verticalBar)
        {
            _verticalBar = TotalHeight > content.Height - HeaderHeight - ScrollBarThickness + OverflowTolerance;

            if (_verticalBar)
                ResolveWidths(content.Width - ScrollBarThickness, first, last);
        }

        // the content may have shrunk — the offset must stay within range
        _scrollX = Math.Clamp(_scrollX, 0, MaxScrollX);
        _scrollY = Math.Clamp(_scrollY, 0, MaxScrollY);

        UpdateVisibleRows();
    }

    private void UpdateVisibleRows()
    {
        float top = _scrollY + _overscroll.Y;
        _visibleFirst = RowHeight <= 0 ? 0 : Math.Max(0, (int)MathF.Floor(top / RowHeight));
        _visibleLast = RowHeight <= 0 ? -1 :
            Math.Min(RowCount - 1, (int)MathF.Ceiling((top + BodyBounds.Height) / RowHeight) - 1);

        if (_pagedRows is AsyncPagedItems pages && _form is { } owner)
            pages.SetRange(_visibleFirst, Math.Max(0, _visibleLast - _visibleFirst + 1), owner);
    }

    /// <summary>Distributes the widths: first fixed and Auto,
    /// the remainder is shared among the star columns.
    /// </summary>
    /// <remarks>A star column gets at least <see cref="MinColumnWidth"/>: in a narrow
    /// grid the columns used to shrink to slivers of clipped text, with nothing to
    /// scroll. Now they stop at their minimum and the grid scrolls sideways.</remarks>
    private void ResolveWidths(float available, int firstRow, int lastRow)
    {
        _widths.Clear();

        float taken = 0;
        float starWeight = 0;

        foreach (DataGridViewColumn column in Columns)
        {
            if (column.Width.IsStar)
            {
                starWeight += column.Width.Value;
                _widths.Add(0);
                continue;
            }

            float width = column.Width.IsAuto
                ? MeasureAuto(column, _widths.Count, firstRow, lastRow)
                : column.Width.Value;

            _widths.Add(width);
            taken += width;
        }

        if (starWeight <= 0) return;

        float rest = Math.Max(0, available - taken);

        for (int i = 0; i < Columns.Count; i++)
        {
            if (!Columns[i].Width.IsStar) continue;

            _widths[i] = Math.Max(MinColumnWidth, rest * (Columns[i].Width.Value / starWeight));
        }
    }

    /// <summary>The width by the header and the visible rows — not by all of them.</summary>
    private float MeasureAuto(DataGridViewColumn column, int columnIndex, int firstRow, int lastRow)
    {
        Font font = this.EffectiveFont;

        float width = string.IsNullOrEmpty(column.Header)
            ? 0
            : TextMeasurer.Current.MeasureText(column.Header, font).Width;

        for (int i = firstRow; i <= lastRow && i < RowCount; i++)
        {
            float cell = TextMeasurer.Current.MeasureText(column.TextOf(RowItem(i)), font).Width + CellIndent(i, columnIndex);

            if (cell > width) width = cell;
        }

        return width + CellPadding.Horizontal;
    }

    // ===== scrolling =====

    public void ScrollTo(float x, float y)
    {
        // an explicit scroll from code or the wheel takes priority over fling inertia
        _touch.Stop();

        EnsureLayout();

        float clampedX = Math.Clamp(x, 0, MaxScrollX);
        float clampedY = Math.Clamp(y, 0, MaxScrollY);

        if (clampedX == _scrollX && clampedY == _scrollY) return;

        _scrollX = clampedX;
        _scrollY = clampedY;
        if (_pagedRows is AsyncPagedItems) UpdateVisibleRows();

        // the cell being edited moved with the rows: its editor goes with it
        PlaceEditor();

        InvalidateVisual();
    }

    /// <summary>A row's band in the form's coordinates, scrolled as drawn — for the
    /// accessibility peer, whose rows are not elements. Outside the visible part the
    /// band lies outside the body too; the caller clips it.</summary>
    internal Rectangle RowBounds(int rowIndex)
    {
        // asked before the first frame, the bars aren't decided yet: the body
        // would come out as wide as the whole grid
        EnsureLayout();

        Rectangle body = BodyBounds;
        Point origin = GetAbsolutePosition();

        return new Rectangle(
            new Point(origin.X + body.X, origin.Y + body.Y + rowIndex * RowHeight - _scrollY),
            new Size(body.Width, RowHeight));
    }

    /// <summary>How far the rows are scrolled, and whether the horizontal bar is shown —
    /// for the tests, which can't see the drawing.</summary>
    internal (Point Offset, bool HorizontalBar) ScrollState
    {
        get
        {
            EnsureLayout();
            return (new Point(_scrollX, _scrollY), _horizontalBar);
        }
    }
    /// <summary>The body in the form's coordinates: what is visible of the rows.</summary>
    internal Rectangle VisibleBodyBounds
    {
        get
        {
            EnsureLayout();

            Rectangle body = BodyBounds;
            Point origin = GetAbsolutePosition();

            return new Rectangle(new Point(origin.X + body.X, origin.Y + body.Y), body.Size);
        }
    }

    /// <summary>Bring a row into the visible part.</summary>
    public void ScrollIntoView(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= RowCount) return;

        float top = rowIndex * RowHeight;
        float bottom = top + RowHeight;

        if (top < _scrollY) ScrollTo(_scrollX, top);
        else if (bottom > _scrollY + BodyBounds.Height) ScrollTo(_scrollX, bottom - BodyBounds.Height);
    }

    /// <summary>Bring a cell into the visible part: its row, and its column sideways.
    /// A row of −1 scrolls only sideways.</summary>
    public void ScrollIntoView(int rowIndex, int columnIndex)
    {
        ScrollIntoView(rowIndex);

        if (columnIndex < 0 || columnIndex >= Columns.Count) return;

        EnsureLayout();

        float left = ColumnLeft(columnIndex);
        float right = left + _widths[columnIndex];
        float room = BodyBounds.Width;

        // a column wider than the body shows its start
        if (left < _scrollX || right - left > room) ScrollTo(left, _scrollY);
        else if (right > _scrollX + room) ScrollTo(right - room, _scrollY);
    }

    /// <summary>Where a column starts, counted from the first one, unscrolled.</summary>
    private float ColumnLeft(int columnIndex)
    {
        float left = 0;

        for (int col = 0; col < columnIndex && col < _widths.Count; col++)
            left += _widths[col];

        return left;
    }

    UIElement ITouchScrollTarget.Element => this;

    bool ITouchScrollTarget.CanPanHorizontally
    {
        get
        {
            EnsureLayout();

            return PanToScroll && MaxScrollX > 0;
        }
    }

    bool ITouchScrollTarget.CanPanVertically
    {
        get
        {
            EnsureLayout();

            return PanToScroll && MaxScrollY > 0;
        }
    }

    Size ITouchScrollTarget.PanViewport => BodyBounds.Size;

    Point ITouchScrollTarget.PanScroll => new(_scrollX, _scrollY);

    Point ITouchScrollTarget.PanMaxScroll => new(MaxScrollX, MaxScrollY);

    void ITouchScrollTarget.ApplyPanScroll(Point scroll, Point overscroll)
    {
        _scrollX = scroll.X;
        _scrollY = scroll.Y;
        _overscroll = overscroll;

        // the visible row range is computed from _scrollY, so recomputing the
        // geometry is mandatory — otherwise a fling would leave empty strips at the bottom
        EnsureLayout();
        PlaceEditor();

        InvalidateVisual();
    }

    protected override void OnPointerDown(PointerEventArgs e)
    {
        if (e.Kind != PointerKind.Mouse) _touch.StopFling();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // the form delivers the wheel to disabled elements too
        if (!IsEnabled) return;

        float beforeX = _scrollX;
        float beforeY = _scrollY;

        // a tilt of the wheel or a touchpad's sideways swipe; Shift turns the wheel
        // sideways, as in browsers and Explorer. The grid scrolled only up and down,
        // and a table wider than the window could be scrolled by the thumb alone
        if (e.HorizontalDelta != 0)
            ScrollTo(_scrollX - e.HorizontalDelta / 120f * WheelStep, _scrollY);
        else if (Keyboard.IsShiftDown)
            ScrollTo(_scrollX - e.Delta / 120f * WheelStep, _scrollY);
        else
            ScrollTo(_scrollX, _scrollY - (e.Delta / 120f * WheelStep));

        // the event is marked handled only if we actually moved: otherwise a grid
        // scrolled to the end would eat the wheel from its parent
        if (_scrollX != beforeX || _scrollY != beforeY) e.Handled = true;
    }

    // ===== input =====

    /// <summary>The row under a point in the form's coordinates — those of the mouse
    /// events; -1 — the header, the empty space under the rows, or a scroll bar.</summary>
    /// <remarks>The row as it is on screen: with sorting, its record is
    /// <see cref="RowItem(int)"/>, not <c>Items[row]</c>.</remarks>
    public int RowAt(Point location)
    {
        EnsureLayout();

        Point abs = GetAbsolutePosition();
        float localX = location.X - abs.X - Padding.Left;
        float localY = location.Y - abs.Y - Padding.Top;

        Rectangle body = BodyBounds;
        float bodyTop = HeaderHeight;

        if (localY < bodyTop || localY > bodyTop + body.Height) return -1;

        // the vertical bar lies over the right edge of the rows: a press on it is
        // not a press on the row behind it
        if (localX < 0 || localX > body.Width) return -1;

        int index = (int)((localY - bodyTop + _scrollY + _overscroll.Y) / RowHeight);

        return index >= 0 && index < RowCount ? index : -1;
    }

    /// <summary>Whether column boundaries can be dragged with the mouse.</summary>
    public bool CanResizeColumns { get; set; } = true;

    /// <summary>A column can't be made narrower than this: otherwise it is easy
    /// to lose it completely, and there would be nothing to grab to bring it back.</summary>
    public float MinColumnWidth { get; set; } = 32f;

    /// <summary>How close to a boundary the cursor must be to grab it.
    /// Nobody hits exactly on the line.</summary>
    private const float ResizeGrip = 4f;

    /// <summary>A point in the control's own coordinates, without the padding.</summary>
    private Point ToLocal(Point location)
    {
        Point abs = GetAbsolutePosition();

        return new Point(location.X - abs.X - Padding.Left, location.Y - abs.Y - Padding.Top);
    }

    private bool IsOverHeader(Point local) => local.Y >= 0 && local.Y < HeaderHeight;

    /// <summary>The column whose right boundary the cursor holds, or −1.</summary>
    private int ColumnEdgeAt(Point local)
    {
        if (!CanResizeColumns || !IsOverHeader(local)) return -1;

        EnsureLayout();

        // the header moves horizontally together with the body, so the
        // boundaries are counted from the same offset it is drawn with
        float x = -_scrollX - _overscroll.X;

        for (int col = 0; col < _widths.Count; col++)
        {
            x += _widths[col];

            if (MathF.Abs(local.X - x) <= ResizeGrip) return col;
        }

        return -1;
    }

    private int ColumnAt(Point local)
    {
        EnsureLayout();

        float x = -_scrollX - _overscroll.X;

        for (int col = 0; col < _widths.Count; col++)
        {
            if (local.X >= x && local.X < x + _widths[col]) return col;

            x += _widths[col];
        }

        return -1;
    }

    /// <summary>The column under the point if clicking its header sorts, otherwise −1.
    /// The same conditions as in OnClick, so the highlight never promises
    /// a sort that won't happen.</summary>
    private int SortableColumnAt(Point local)
    {
        // selecting columns, a click on a header selects it instead
        if (!CanSortByHeaderClick || SelectionUnit == DataGridViewSelectionUnit.FullColumn) return -1;

        int column = ColumnAt(local);

        return column >= 0 && Columns[column].CanSort ? column : -1;
    }

    /// <summary>The column whose header does something on a click — sorts, or is
    /// selected; −1 — none.</summary>
    private int ActionableColumnAt(Point local) =>
        SelectionUnit == DataGridViewSelectionUnit.FullColumn ? ColumnAt(local) : SortableColumnAt(local);

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        _suppressHeaderClick = false;
        _suppressClick = false;

        // only the left button resizes and scrolls: the right one belongs to the context menu
        if (e.Button != MouseButton.Left) return;

        if (BeginScrollBarPress(e.Location))
        {
            _suppressClick = true;
            return;
        }

        int edge = ColumnEdgeAt(ToLocal(e.Location));
        if (edge < 0) return;

        _resizingColumn = edge;
        _resizeStartX = e.Location.X;
        _resizeStartWidth = _widths[edge];
        _resizeStartDefinition = Columns[edge].Width;
        _suppressHeaderClick = true;

        // without capture the drag breaks off as soon as the cursor leaves the window
        CaptureMouse();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (EndThumbDrag()) return;

        if (_resizingColumn < 0) return;

        _resizingColumn = -1;
        ReleaseMouseCapture();
    }

    /// <summary>The interaction was cut off — the system took the capture away.
    /// Previously _resizingColumn stayed set, and after that simply moving the mouse
    /// with no button pressed kept resizing the column. Nothing was committed,
    /// so the column gets back the width it had before the press.</summary>
    protected override void OnPointerCanceled(PointerCancelEventArgs e)
    {
        // there will be no release after a cancel: without a reset the next mouse
        // move with no button pressed would keep dragging the thumb
        if (EndThumbDrag()) return;

        if (_resizingColumn < 0) return;

        if (_resizingColumn < Columns.Count)
            Columns[_resizingColumn].Width = _resizeStartDefinition;

        _resizingColumn = -1;
        Invalidate();
    }

    protected override void OnClick(MouseClickEventArgs e)
    {
        // the press paged or dragged a scrollbar
        if (_suppressClick) return;

        Point local = ToLocal(e.Location);

        if (IsOverHeader(local))
        {
            // the click that dragged a boundary doesn't count as sorting
            if (_suppressHeaderClick) return;

            if (SelectionUnit == DataGridViewSelectionUnit.FullColumn)
            {
                int selected = ColumnAt(local);

                if (selected >= 0)
                {
                    SelectAt(SelectedIndex, selected, GestureOfClick());
                    e.Handled = true;
                }

                return;
            }

            int column = SortableColumnAt(local);

            if (column >= 0)
            {
                SortBy(column);
                e.Handled = true;
            }

            return;
        }

        int row = RowAt(e.Location);
        if (row < 0) return;

        int cellColumn = ColumnAt(local);

        // the part of the cell before its content — a tree's expander — takes the click
        if (cellColumn >= 0 && CellIndent(row, cellColumn) > 0f &&
            OnCellAdornmentClick(row, cellColumn, local.X - (ColumnLeft(cellColumn) - _scrollX - _overscroll.X) - CellPadding.Left))
        {
            e.Handled = true;
            return;
        }

        // past the last column there is a row, but no cell and no column
        if (cellColumn < 0 && SelectionUnit != DataGridViewSelectionUnit.FullRow) return;

        SelectAt(row, cellColumn >= 0 ? cellColumn : CurrentColumnIndex, GestureOfClick());

        // a check box is toggled by the click that selects its row: one click, not two
        if (cellColumn >= 0) ActivateCell(row, cellColumn);

        e.Handled = true;
    }

    /// <summary>A double click on a cell edits it.</summary>
    protected override void OnDoubleClick(MouseClickEventArgs e)
    {
        if (_suppressClick) return;

        Point local = ToLocal(e.Location);

        if (IsOverHeader(local)) return;

        int row = RowAt(e.Location);
        int column = ColumnAt(local);

        // a double click on an expander is two clicks on it, not an edit
        if (row >= 0 && column >= 0 && IsOnCellAdornment(row, column, local))
        {
            e.Handled = true;
            return;
        }

        if (row >= 0 && column >= 0 && BeginEdit(row, column))
            e.Handled = true;
    }

    // ===== what a derived grid adds to a cell: TreeDataGrid =====

    /// <summary>How much of a cell, from its left, is given to something before its
    /// content — the indent and the expander of a tree's column. The content, its
    /// editor included, stands after it.</summary>
    private protected virtual float CellIndent(int row, int column) => 0f;

    /// <summary>Draw what stands before a cell's content, in the cell as the padding
    /// leaves it. Called only for a cell with an indent.</summary>
    private protected virtual void DrawCellAdornment(Graphics g, int row, int column, Rectangle cell)
    {
    }

    /// <summary>A click in a cell with an indent, <paramref name="x"/> from where its
    /// padding ends. True — the click was the adornment's: it doesn't select.</summary>
    private protected virtual bool OnCellAdornmentClick(int row, int column, float x) => false;

    /// <summary>Whether a point of the control's own is on a cell's adornment.</summary>
    private bool IsOnCellAdornment(int row, int column, Point local)
    {
        float indent = CellIndent(row, column);

        if (indent <= 0f) return false;

        float x = local.X - (ColumnLeft(column) - _scrollX - _overscroll.X) - CellPadding.Left;

        return x >= 0f && x < indent;
    }

    /// <summary>The grid orders its rows by <see cref="SortColumnIndex"/> itself: false —
    /// a derived grid does, in <see cref="OnSortOrderChanged"/>.</summary>
    private protected virtual bool SortsByOrder => true;

    /// <summary>The sort or the rows changed, for a grid that orders its rows itself.</summary>
    private protected virtual void OnSortOrderChanged()
    {
    }

    /// <summary>How a click changes the selection: by the mode, and by Shift and Ctrl
    /// held — the click carries no modifiers of its own.</summary>
    private SelectGesture GestureOfClick() => SelectionMode switch
    {
        SelectionMode.Multiple => SelectGesture.Toggle,
        SelectionMode.Extended when Keyboard.IsShiftDown => SelectGesture.Range,
        SelectionMode.Extended when Keyboard.IsControlDown => SelectGesture.Toggle,
        _ => SelectGesture.Only,
    };

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (DragThumb(e.Location)) return;

        if (_resizingColumn >= 0)
        {
            // the width is set as fixed: dragging a star or an Auto makes
            // no sense — the very next recompute would bring the old one back
            Columns[_resizingColumn].Width = GridLength.Fixed(
                Math.Max(MinColumnWidth, _resizeStartWidth + (e.Location.X - _resizeStartX)));

            Invalidate();
            return;
        }

        Point local = ToLocal(e.Location);
        bool onEdge = ColumnEdgeAt(local) >= 0;

        Cursor = onEdge ? CursorKind.SizeWestEast : CursorKind.Default;

        // a header cell lights up only when a click on it would sort: the highlight
        // promises an action, and a column that can't sort has none. Not on
        // a resize edge either — a click there resizes rather than sorts
        int header = !onEdge && IsOverHeader(local) ? ActionableColumnAt(local) : -1;
        int row = RowAt(e.Location);

        if (row == _hoveredRow && header == _hoveredHeader) return;

        _hoveredRow = row;
        _hoveredHeader = header;
        InvalidateVisual();
    }

    protected override void OnMouseExit(MouseMoveEventArgs e)
    {
        if (_hoveredRow < 0 && _hoveredHeader < 0) return;

        _hoveredRow = -1;
        _hoveredHeader = -1;
        InvalidateVisual();
    }

    // ===== scrollbar input =====

    /// <summary>The vertical track in the element's own coordinates: along the
    /// rows, at the right edge.</summary>
    private Rectangle VerticalTrack
    {
        get
        {
            Rectangle content = this.ContentBounds;
            Rectangle body = BodyBounds;

            return new Rectangle(
                new Point(content.X + content.Width - ScrollBarThickness, body.Y),
                new Size(ScrollBarThickness, body.Height));
        }
    }

    /// <summary>The horizontal track: under the rows, as wide as they are.</summary>
    private Rectangle HorizontalTrack
    {
        get
        {
            Rectangle content = this.ContentBounds;

            return new Rectangle(
                new Point(content.X, content.Y + content.Height - ScrollBarThickness),
                new Size(BodyBounds.Width, ScrollBarThickness));
        }
    }

    /// <summary>The thumb along the vertical track. One computation for drawing and
    /// for hit testing: otherwise the thumb is drawn in one place and grabbed in another.</summary>
    private (float Position, float Length) VerticalThumb => Thumb(VerticalTrack.Height, TotalHeight + PastEndExtent, _scrollY, MaxScrollY);

    private (float Position, float Length) HorizontalThumb => Thumb(HorizontalTrack.Width, TotalWidth, _scrollX, MaxScrollX);

    private static (float Position, float Length) Thumb(float track, float total, float scroll, float maxScroll)
    {
        float length = total <= 0 ? track : Math.Min(track, Math.Max(MinThumbLength, track * (track / total)));
        float position = maxScroll <= 0 ? 0 : (track - length) * (scroll / maxScroll);

        return (position, length);
    }

    /// <summary>A point of the form in the element's own coordinates, the padding
    /// included: where the tracks are, unlike <see cref="ToLocal"/>, which is inside
    /// the padding.</summary>
    private Point ToElement(Point location)
    {
        Point abs = GetAbsolutePosition();

        return new Point(location.X - abs.X, location.Y - abs.Y);
    }

    private ScrollBarInteraction VerticalBarInput => _verticalBarInput ??= new(
    this,
    Orientation.Vertical,
    () => VerticalTrack,
    () => VerticalThumb,
    () => _scrollY,
    () => MaxScrollY,
    () => BodyBounds.Height,
    y => ScrollTo(_scrollX, y));

    private ScrollBarInteraction HorizontalBarInput => _horizontalBarInput ??= new(
        this,
        Orientation.Horizontal,
        () => HorizontalTrack,
        () => HorizontalThumb,
        () => _scrollX,
        () => MaxScrollX,
        () => BodyBounds.Width,
        x => ScrollTo(x, _scrollY));

    /// <summary>A press on a scrollbar: the thumb is grabbed, the track around it
    /// pages, and keeps paging while held. False — the press is not on a bar.</summary>
    /// <remarks>
    /// The bars used to be drawn only: a press on the vertical one went to the
    /// row behind it and selected that row, and the thumb could not be dragged.
    /// </remarks>
    private bool BeginScrollBarPress(Point location)
    {
        EnsureLayout();

        Point local = ToElement(location);

        if (_verticalBar && VerticalBarInput.Press(local)) return true;

        return _horizontalBar && HorizontalBarInput.Press(local);
    }

    /// <summary>Move the held thumb after the cursor, or follow it while paging.
    /// False — no bar holds the press.</summary>
    private bool DragThumb(Point location)
    {
        if (_verticalBarInput is not { IsActive: true } && _horizontalBarInput is not { IsActive: true }) return false;

        EnsureLayout();

        Point local = ToElement(location);

        return _verticalBarInput?.Move(local) == true || _horizontalBarInput?.Move(local) == true;
    }

    /// <summary>Let the thumb or the track go. False — no bar held the press.</summary>
    private bool EndThumbDrag()
    {
        bool vertical = _verticalBarInput?.Release() == true;
        bool horizontal = _horizontalBarInput?.Release() == true;

        return vertical || horizontal;
    }

    // ===== drawing =====

    protected override void DrawContent(Graphics g)
    {
        EnsureLayout();

        Rectangle content = this.ContentBounds;
        Rectangle body = BodyBounds;
        Font font = this.EffectiveFont;

        DrawRows(g, body, _visibleFirst, _visibleLast, font);
        DrawHeader(g, content, font);
        DrawScrollBars(g);

        // the grid may have moved in its window — a resize, a scrolled parent —
        // and the editor over its cell is an overlay that doesn't move with it
        PlaceEditor();
    }

    private void DrawRows(Graphics g, Rectangle body, int first, int last, Font font)
    {
        bool byRow = SelectionUnit == DataGridViewSelectionUnit.FullRow;

        g.Save();
        g.ClipRect(body);

        float rowWidth = TotalWidth;
        for (int row = first; row <= last; row++)
        {
            float top = body.Y + (row * RowHeight) - _scrollY - _overscroll.Y;
            var rowRect = new Rectangle(new Point(body.X, top), new Size(rowWidth, RowHeight));

            object item = RowItem(row);

            // the row's own look: its record's style, over the stripe of every other row
            DataGridViewRowStyle? style = RowStyle?.Invoke(item);

            // selecting rows, the row is the selection; selecting cells or columns,
            // the row is drawn as any other, and the selected cells over it
            bool rowSelected = byRow && (IsPaged ? IsRowSelected(row) : _selectedRows.Contains(item));

            if (rowSelected)
            {
                g.FillRectangle(rowRect, SelectionColor);
            }
            else
            {
                if (ShowAlternateRows && row % 2 == 1)
                    g.FillRectangle(rowRect, AlternateRowColor.A > 0 ? AlternateRowColor : TextColor.WithA(12));

                if (style is { Background.A: > 0 })
                    g.FillRectangle(rowRect, style.Background);

                if (row == _hoveredRow) g.FillRectangle(rowRect, RowHoverColor);
            }

            Font rowFont = style?.Font ?? font;

            // the keyboard's row: an outline inside the band, over the selection
            // fill, while focus is visible. Selecting cells — around the lead cell,
            // drawn with the cells below
            if (byRow && row == SelectedIndex && IsFocusVisible)
            {
                var outline = new Rectangle(
                    new Point(body.X + 1f, top + 1f),
                    new Size(Math.Max(0, body.Width - 2f), Math.Max(0, RowHeight - 2f)));

                g.DrawRectangle(outline, TextColor, 1f);
            }

            // the selected row's text in its own color where the theme pairs one
            // with the selection fill — high contrast does
            Color text =
                rowSelected && SelectedTextColor.A > 0 ? SelectedTextColor :
                style is { TextColor.A: > 0 } ? style.TextColor :
                TextColor;

            float x = body.X - _scrollX - _overscroll.X;

            for (int col = 0; col < Columns.Count; col++)
            {
                float width = _widths[col];

                // only the columns in sight: a wide grid used to read and format every
                // cell of every visible row, the ones scrolled off sideways included
                if (x + width <= body.X)
                {
                    x += width;
                    continue;
                }

                if (x >= body.X + body.Width) break;

                var cell = new Rectangle(
                    new Point(x + CellPadding.Left, top + CellPadding.Top),
                    new Size(
                        Math.Max(0, width - CellPadding.Horizontal),
                        Math.Max(0, RowHeight - CellPadding.Vertical)));

                // a cell may give part of itself to something before its content: the
                // indent and the expander of a tree's column
                float indent = CellIndent(row, col);

                if (indent > 0f)
                {
                    DrawCellAdornment(g, row, col, cell);

                    cell = new Rectangle(
                        new Point(cell.X + indent, cell.Y),
                        new Size(Math.Max(0, cell.Width - indent), cell.Height));
                }

                Color cellText = text;

                if (!byRow)
                {
                    var band = new Rectangle(new Point(x, top), new Size(width, RowHeight));

                    if (IsCellSelected(row, col))
                    {
                        g.FillRectangle(band, SelectionColor);

                        if (SelectedTextColor.A > 0) cellText = SelectedTextColor;
                    }

                    // the keyboard's cell: an outline inside it while focus is visible
                    if (row == SelectedIndex && col == CurrentColumnIndex && IsFocusVisible)
                    {
                        g.DrawRectangle(
                            new Rectangle(
                                new Point(x + 1f, top + 1f),
                                new Size(Math.Max(0, width - 2f), Math.Max(0, RowHeight - 2f))),
                            TextColor, 1f);
                    }
                }

                // the column draws its cell: text, a check box, a picture
                try
                {
                    Columns[col].DrawCell(g, cell, item,
                        new DataGridViewCellPaint(this, cellText, rowFont, rowSelected || (!byRow && IsCellSelected(row, col))));
                }
                catch (Exception exception) when (exception is not CellFailedException)
                {
                    throw CellFailed(col, item, exception);
                }

                x += width;
            }

            g.DrawLine(
                new Point(body.X, top + RowHeight),
                new Point(body.X + body.Width, top + RowHeight),
                GridLineColor, 1f);
        }

        g.Restore();
    }

    private void DrawHeader(Graphics g, Rectangle content, Font font)
    {
        var headerRect = new Rectangle(
            new Point(content.X, content.Y), new Size(content.Width, HeaderHeight));

        g.FillRectangle(headerRect, HeaderColor);

        // the header moves horizontally together with the body, but not vertically —
        // that is why the grid keeps the offsets itself rather than inheriting PanelControl
        g.Save();
        g.ClipRect(headerRect);

        float x = content.X - _scrollX - _overscroll.X;

        for (int col = 0; col < Columns.Count; col++)
        {
            // only the headers in sight, as the cells below them
            if (x + _widths[col] <= content.X)
            {
                x += _widths[col];
                continue;
            }

            if (x >= content.X + content.Width) break;

            var cell = new Rectangle(
                new Point(x + CellPadding.Left, content.Y),
                new Size(Math.Max(0, _widths[col] - CellPadding.Horizontal), HeaderHeight));

            var headerCell = new Rectangle(new Point(x, content.Y), new Size(_widths[col], HeaderHeight));

            // the whole column width, not the padded cell: the click area is the column
            if (col == _hoveredHeader)
                g.FillRectangle(headerCell, HeaderHoverColor);

            // a selected column is marked in its header too: its cells may all be
            // scrolled out of sight
            if (IsColumnSelected(col))
                g.FillRectangle(headerCell, SelectionColor);

            // selecting columns with no lead row, the keyboard is on a header
            if (SelectionUnit == DataGridViewSelectionUnit.FullColumn && SelectedIndex < 0 &&
                col == CurrentColumnIndex && IsFocusVisible)
            {
                g.DrawRectangle(
                    new Rectangle(
                        new Point(x + 1f, content.Y + 1f),
                        new Size(Math.Max(0, _widths[col] - 2f), Math.Max(0, HeaderHeight - 2f))),
                    HeaderTextColor, 1f);
            }

            if (col == SortColumnIndex) DrawSortMarker(g, cell);

            g.DrawText(Columns[col].Header ?? string.Empty, cell, HeaderTextColor, font,
                Columns[col].Align, VerticalContentAlignment.Center);

            x += _widths[col];
        }

        g.Restore();

        g.DrawLine(
            new Point(content.X, content.Y + HeaderHeight),
            new Point(content.X + content.Width, content.Y + HeaderHeight),
            GridLineColor, 1f);
    }

    /// <summary>The sort direction triangle at the right edge of the header cell.
    /// No space is reserved for it: there are usually few columns, and taking
    /// width from all of them for the sake of one is worse than occasionally
    /// overlaying the mark on a long header.</summary>
    private void DrawSortMarker(Graphics g, Rectangle cell)
    {
        const float half = 4f;

        float centerX = cell.X + cell.Width - half;
        float centerY = cell.Y + cell.Height / 2f;
        float direction = SortDescending ? 1f : -1f;

        Span<Point> triangle =
        [
            new Point(centerX - half, centerY - half / 2f * direction),
            new Point(centerX + half, centerY - half / 2f * direction),
            new Point(centerX, centerY + half * direction),
        ];

        g.FillPolygon(triangle, HeaderTextColor);
    }

    private void DrawScrollBars(Graphics g)
    {
        if (_verticalBar)
        {
            Rectangle track = VerticalTrack;
            var (position, length) = VerticalThumb;

            g.FillRoundRectangle(track, new CornerRadius(ScrollBarThickness / 2f), ScrollTrackColor);
            g.FillRoundRectangle(
                new Rectangle(
                    new Point(track.X + 2, track.Y + position),
                    new Size(ScrollBarThickness - 4, length)),
                new CornerRadius((ScrollBarThickness - 4) / 2f), ScrollThumbColor);
        }

        if (!_horizontalBar) return;

        Rectangle trackH = HorizontalTrack;
        var (positionH, lengthH) = HorizontalThumb;

        g.FillRoundRectangle(trackH, new CornerRadius(ScrollBarThickness / 2f), ScrollTrackColor);
        g.FillRoundRectangle(
            new Rectangle(
                new Point(trackH.X + positionH, trackH.Y + 2),
                new Size(lengthH, ScrollBarThickness - 4)),
            new CornerRadius((ScrollBarThickness - 4) / 2f), ScrollThumbColor);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        ResolveSize(
            new Size(
                Columns.Count * 100f,
                HeaderHeight + (Math.Min(RowCount, 10) * RowHeight)),
            availableSize);
}