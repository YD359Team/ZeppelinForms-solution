using System.Collections.Specialized;
using ZeppelinForms.Data;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Controls.Tools;
using ZeppelinForms.Forms.Styling;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.Forms.Controls.Tree;

/// <summary>
/// A tree with columns: the rows of a <see cref="DataGridView"/> are the expanded nodes of
/// a tree, and the tree's column — the first by default — indents its cells by depth and
/// gives them an expander.
/// </summary>
/// <remarks>
/// <para>Everything of the grid stays: the column types, editing, selection by rows or
/// cells, resizing, virtualization. A row's record — what the columns read — is its
/// node's <see cref="TreeNode.Content"/>, so a typed column reads the items of
/// <see cref="ItemsSource"/> as they are.</para>
/// <para>A sort orders the children of each node, not the rows: a child stays under its
/// parent. <see cref="DataGridView.Items"/> is the tree's: the visible rows' records,
/// changed only by the nodes; a <see cref="DataGridView.DataSource"/> is not taken.</para>
/// </remarks>
/// <example>
/// <code>
/// var grid = new TreeDataGrid
/// {
///     Columns =
///     {
///         new DataGridViewColumn&lt;Entry, string&gt;(e =&gt; e.Name),
///         new DataGridViewColumn&lt;Entry, long&gt;(e =&gt; e.Size),
///     },
///     ItemsSource = TreeItemsSource.Create(entries, e =&gt; e.Children),
/// };
/// </code>
/// </example>
public partial class TreeDataGrid : DataGridView, ITreeHost
{
    private const float ExpanderWidth = 18f;

    /// <summary>The service root, as the tree view has one: one subscription to the
    /// changes of all the nodes.</summary>
    private readonly TreeNode _root = new();

    /// <summary>The nodes of the rows, in the order they are on screen.</summary>
    private readonly List<TreeNode> _rows = [];

    private int _updateDepth;
    private bool _rebuildPending;
    private TreeNode? _expanding;

    /// <summary>The rows are being written: the grid asking for the order back is the
    /// tree's own write coming round, not a sort.</summary>
    private bool _flattening;

    private TreeItemsSource? _itemsSource;

    public TreeDataGrid()
    {
        _root.Changed += OnTreeChanged;
        _root.Expanding += OnNodeExpanding;
        _root.ExpansionChanged += OnExpansionChanged;
        _root.LevelChanged += OnLevelChanged;

        // the records are the tree's: a write from outside throws, as with a data source
        ((ItemCollection)Items).IsBound = true;
    }

    /// <summary>The top-level nodes. With <see cref="ItemsSource"/> set, the source's.</summary>
    public IList<TreeNode> Nodes => _root.Children;

    /// <summary>The data the tree is made from, as <see cref="TreeView.ItemsSource"/> is.</summary>
    public TreeItemsSource? ItemsSource
    {
        get => _itemsSource;
        set
        {
            if (ReferenceEquals(_itemsSource, value)) return;

            _itemsSource?.Detach();
            _root.Children.Clear();
            _itemsSource = value;

            if (value is null) return;

            if (FindOwner() is not null) value.Attach(this);
            else value.Fill(this);
        }
    }

    /// <summary>The column whose cells are indented and have the expander. −1 — none: the
    /// rows are then a flat list of the expanded nodes.</summary>
    public int TreeColumnIndex
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            InvalidateVisual();
        }
    }

    /// <summary>The indent per level of depth.</summary>
    public float Indent
    {
        get;
        set
        {
            if (field == value) return;

            field = value;
            InvalidateVisual();
        }
    } = 16f;

    /// <summary>The expander's chevron.</summary>
    [Styled(Category = "Tree")]
    public partial Color GlyphColor { get; set; }
    private static Color GlyphColorDefault => new(255, 90, 90, 90);

    /// <summary>A node is being expanded: the place to make its children, as
    /// <see cref="TreeView.NodeExpanding"/> is.</summary>
    public event EventHandler<TreeNode>? NodeExpanding;

    /// <summary>The node of a row on screen; null — no such row.</summary>
    public TreeNode? NodeAt(int row) => row >= 0 && row < _rows.Count ? _rows[row] : null;

    /// <summary>The row of a node on screen; −1 — it is under a collapsed ancestor or not
    /// in the tree.</summary>
    public int RowOf(TreeNode node) => _rows.IndexOf(node);

    /// <summary>The lead row's node. Setting it expands its ancestors, selects its row and
    /// brings it into sight.</summary>
    public TreeNode? SelectedNode
    {
        get => NodeAt(SelectedIndex);
        set
        {
            if (value is null)
            {
                SelectedIndex = -1;
                return;
            }

            value.ExpandAncestors();

            int row = RowOf(value);

            SelectedIndex = row;

            if (row >= 0) ScrollIntoView(row);
        }
    }

    public void ExpandAll() => SetExpandedAll(true);

    public void CollapseAll() => SetExpandedAll(false);

    private void SetExpandedAll(bool expanded)
    {
        BeginUpdate();

        try
        {
            Stack<TreeNode> pending = new(_root.Children);

            while (pending.Count > 0)
            {
                TreeNode node = pending.Pop();

                if (node.HasChildren) node.IsExpanded = expanded;

                foreach (TreeNode child in node.Children)
                    pending.Push(child);
            }
        }
        finally
        {
            EndUpdate();
        }
    }

    /// <summary>Stop making the rows again on every change until <see cref="EndUpdate"/>.
    /// The calls nest.</summary>
    public void BeginUpdate() => _updateDepth++;

    public void EndUpdate()
    {
        if (_updateDepth == 0) return;

        if (--_updateDepth > 0 || !_rebuildPending) return;

        _rebuildPending = false;
        Flatten();
    }

    // ===== the rows from the nodes =====

    private void OnTreeChanged(TreeNode node, TreeChangeKind kind)
    {
        if (kind == TreeChangeKind.Content)
        {
            int row = RowOf(node);
            if (row < 0 || (row < Items.Count && ReferenceEquals(RowItem(row), node.Content ?? node)))
            {
                InvalidateVisual();
                return;
            }
            // A replacement record can also change the order of siblings.
        }

        if (_updateDepth > 0)
        {
            _rebuildPending = true;
            return;
        }

        Flatten();
    }

    private void OnLevelChanged(TreeNode parent, NotifyCollectionChangedEventArgs change)
    {
        // Children realized by this expansion are not in the visible list yet.
        // OnExpansionChanged publishes them together in their final order.
        if (ReferenceEquals(parent, _expanding)) return;
        for (TreeNode? ancestor = parent; ancestor is not null && ancestor != _root; ancestor = ancestor.Parent)
        {
            if (ancestor.IsExpanded) continue;
            // A collapsed node can gain or lose its expander.
            InvalidateVisual();
            return;
        }

        if (_updateDepth > 0)
        {
            _rebuildPending = true;
            return;
        }

        if (change.Action == NotifyCollectionChangedAction.Add && change.NewItems is { Count: > 0 } batch &&
            change.NewStartingIndex >= 0 && (batch.Count == 1 || SortColumnIndex < 0))
        {
            // A sorted batch can land in several disjoint runs. Let Flatten
            // publish that case atomically, preserving equal-key order.
            int start = InsertionRow(parent, change.NewStartingIndex, batch.Count);
            if (start >= 0)
            {
                List<TreeNode> added = new(batch.Count);
                foreach (TreeNode node in batch)
                {
                    added.Add(node);
                    if (node.IsExpanded) AppendDescendants(node, added);
                }
                InsertVisible(start, added);
                return;
            }
        }
        else if (change.Action == NotifyCollectionChangedAction.Remove && change.OldItems is { Count: 1 } old &&
            old[0] is TreeNode removed)
        {
            int start = RowOf(removed);
            if (start >= 0)
            {
                RemoveVisible(start, 1);
                return;
            }
        }

        Flatten();
    }

    private int InsertionRow(TreeNode parent, int index, int count)
    {
        var siblings = parent.Children;
        int previous = index - 1;
        if (SiblingOrder() is { } order)
        {
            // Find the predecessor in the stable sort without sorting unrelated branches.
            previous = -1;
            for (int i = 0; i < siblings.Count; i++)
            {
                if (i == index) continue;
                int comparison = order.Compare(siblings[i], siblings[index]);
                if (comparison > 0 || (comparison == 0 && i > index)) continue;
                if (previous < 0 || order.Compare(siblings[i], siblings[previous]) >= 0) previous = i;
            }
        }
        else if (parent == _root && index + count == siblings.Count)
            return _rows.Count;
        else if (index + count < siblings.Count)
            return RowOf(siblings[index + count]);

        if (previous < 0)
        {
            if (parent == _root) return 0;
            int row = RowOf(parent);
            return row < 0 ? -1 : row + 1;
        }

        int before = RowOf(siblings[previous]);
        return before < 0 ? -1 : AfterBranches(before, 1);
    }

    private void OnExpansionChanged(TreeNode node)
    {
        if (_updateDepth > 0)
        {
            _rebuildPending = true;
            return;
        }

        int row = RowOf(node);
        if (row < 0) return;

        int start = row + 1;
        InvalidateVisual();
        if (node.IsExpanded)
        {
            // A lazy loader can have rebuilt the rows in EndUpdate already.
            if (start < _rows.Count && ReferenceEquals(_rows[start].Parent, node)) return;
            List<TreeNode> added = [];
            AppendDescendants(node, added);
            if (added.Count > 0) InsertVisible(start, added);
        }
        else
        {
            // An expanding handler can collapse the node before any children
            // have reached the grid. The next visible row is then a sibling.
            if (start >= _rows.Count || !ReferenceEquals(_rows[start].Parent, node)) return;
            RemoveVisible(start, node.Children.Count);
        }
    }

    // The old rows are in preorder. Count pending children instead
    // of walking the parent chain for every row in a deep branch.
    private int AfterBranches(int start, int remaining)
    {
        int end = start;
        while (remaining > 0 && end < _rows.Count)
        {
            TreeNode child = _rows[end++];
            remaining--;
            if (child.IsExpanded) remaining += child.Children.Count;
        }
        return end;
    }

    private void InsertVisible(int start, List<TreeNode> added)
    {
        _rows.InsertRange(start, added);
        object[] records = new object[added.Count];
        for (int i = 0; i < records.Length; i++)
            records[i] = added[i].Content ?? added[i];

        bool previous = _flattening;
        _flattening = true;
        try { ((ItemCollection)Items).InsertRows(start, records); }
        finally { _flattening = previous; }
    }

    private void RemoveVisible(int start, int branches)
    {
        int count = AfterBranches(start, branches) - start;
        if (count == 0) return;
        _rows.RemoveRange(start, count);
        bool previous = _flattening;
        _flattening = true;
        try { ((ItemCollection)Items).RemoveRows(start, count); }
        finally { _flattening = previous; }
    }

    private void OnNodeExpanding(TreeNode node)
    {
        if (NodeExpanding is null && _itemsSource is null) return;

        BeginUpdate();
        var previous = _expanding;
        _expanding = node;

        try
        {
            _itemsSource?.Realize(node);
            NodeExpanding?.Invoke(this, node);
        }
        finally
        {
            _expanding = previous;
            EndUpdate();
        }
    }

    /// <summary>The expanded nodes into rows, each level in the sort's order, and their
    /// records into the grid as one change: the grid keeps the selection by record.</summary>
    private void Flatten()
    {
        _rows.Clear();
        AppendDescendants(_root, _rows);

        object[] records = new object[_rows.Count];

        for (int i = 0; i < records.Length; i++)
            records[i] = _rows[i].Content ?? _rows[i];

        _flattening = true;

        try
        {
            ((IItemsSink)Items).ResetTo(records);
        }
        finally
        {
            _flattening = false;
        }
    }

    private void AppendDescendants(TreeNode parent, List<TreeNode> rows)
    {
        Comparer<TreeNode>? order = SiblingOrder();
        Stack<TreeNode> pending = new();
        PushChildren(parent, pending, order);
        while (pending.Count > 0)
        {
            TreeNode node = pending.Pop();
            rows.Add(node);
            if (node.IsExpanded) PushChildren(node, pending, order);
        }
    }

    /// <summary>A node's children onto the walk's stack: backwards, so they come off it in order.</summary>
    private static void PushChildren(TreeNode node, Stack<TreeNode> pending, Comparer<TreeNode>? order)
    {
        if (order is null)
        {
            for (int i = node.Children.Count - 1; i >= 0; i--)
                pending.Push(node.Children[i]);

            return;
        }

        if (node.Children.Count <= 1)
        {
            if (node.Children.Count == 1) pending.Push(node.Children[0]);
            return;
        }

        // Order is stable. Reuse the same comparer across the entire walk.
        TreeNode[] sorted = node.Children.Order(order).ToArray();

        for (int i = sorted.Length - 1; i >= 0; i--)
            pending.Push(sorted[i]);
    }

    /// <summary>The order of siblings by the sort column; null — the nodes' own.</summary>
    private Comparer<TreeNode>? SiblingOrder()
    {
        if (SortColumnIndex < 0 || SortColumnIndex >= Columns.Count) return null;

        DataGridViewColumn column = Columns[SortColumnIndex];
        bool descending = SortDescending;

        return Comparer<TreeNode>.Create((left, right) =>
        {
            int result = column.CompareRows(left.Content ?? left, right.Content ?? right);

            return descending ? -Math.Sign(result) : result;
        });
    }

    private protected override bool SortsByOrder => false;

    /// <summary>The sort changed — or the rows did: the rows are made again in the new
    /// order, unless this is the tree's own write coming round.</summary>
    private protected override void OnSortOrderChanged()
    {
        if (_flattening) return;

        Flatten();
    }

    private protected override bool AcceptsDataSource => false;

    // ===== the tree's column =====

    private float IndentOf(TreeNode node) => Math.Max(0, node.Level - 1) * Indent;

    private protected override float CellIndent(int row, int column) =>
        column == TreeColumnIndex && NodeAt(row) is { } node ? IndentOf(node) + ExpanderWidth : 0f;

    private protected override void DrawCellAdornment(Graphics g, int row, int column, Rectangle cell)
    {
        if (NodeAt(row) is not { HasChildren: true } node) return;

        Glyphs.DrawChevron(
            g,
            new Point(cell.X + IndentOf(node) + ExpanderWidth / 2f, cell.Y + cell.Height / 2f),
            4f,
            node.IsExpanded,
            GlyphColor);
    }

    private protected override bool OnCellAdornmentClick(int row, int column, float x)
    {
        if (NodeAt(row) is not { HasChildren: true } node) return false;

        float start = IndentOf(node);

        // the indent itself is the row's: a click there selects
        if (x < start || x >= start + ExpanderWidth) return false;

        node.IsExpanded = !node.IsExpanded;
        return true;
    }

    // ===== keyboard =====

    /// <summary>Right expands the lead row's node, or goes to its first child; Left
    /// collapses it, or goes to its parent — on rows, or in the tree's column when
    /// selecting cells. The other keys are the grid's.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool onTree = SelectionUnit == DataGridViewSelectionUnit.FullRow || CurrentColumnIndex == TreeColumnIndex;

        if (onTree && e.Modifiers == KeyModifiers.None && SelectedNode is { } node)
        {
            switch (e.Key)
            {
                case Key.Right when node.HasChildren && !node.IsExpanded:
                    node.Expand();
                    e.Handled = true;
                    return;

                case Key.Right when node.IsExpanded && node.Children.Count > 0:
                    SelectedNode = NodeAt(SelectedIndex + 1);
                    e.Handled = true;
                    return;

                case Key.Left when node.IsExpanded && node.HasChildren:
                    node.Collapse();
                    e.Handled = true;
                    return;

                case Key.Left when node.Parent is { } parent && !ReferenceEquals(parent, _root):
                    SelectedNode = parent;
                    e.Handled = true;
                    return;
            }
        }

        base.OnKeyDown(e);
    }

    // ===== the source's life =====

    protected override void OnAttached()
    {
        base.OnAttached();

        _itemsSource?.Attach(this);
    }

    protected override void OnDetached()
    {
        _itemsSource?.Detach();

        base.OnDetached();
    }
}
