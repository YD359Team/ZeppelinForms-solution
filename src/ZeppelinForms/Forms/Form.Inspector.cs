using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Tools;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Forms;

/// <summary>The F12 inspector: the element under the pointer and its properties.</summary>
public partial class Form
{
    public bool IsInspectorEnabled { get; private set; }
    public UIElement? InspectedElement { get; private set; }

    private bool IsInsideInspector(Point point) =>
        (_inspectorGrid is not null && HitTester.HitTest(_inspectorGrid, point) is not null) ||
        (_inspectorActions is not null && HitTester.HitTest(_inspectorActions, point) is not null) ||
        (_inspectorTree is not null && HitTester.HitTest(_inspectorTree, point) is not null) ||
        IsInsideAudit(point);

    /// <summary>The width of the inspector's property grid at the right edge.</summary>
    private const float InspectorWidth = 410f;

    /// <summary>The room between the inspector's cards and the window's edges: they float
    /// over the form as cards, rather than being bolted to its side.</summary>
    private const float InspectorMargin = 8f;

    private PropertyGrid? _inspectorGrid;
    private StackPanel? _inspectorActions;
    private Button? _inspectParent;
    private bool _picking;

    private StackPanel CreateInspectorActions()
    {
        var pick = new Button { Text = "Pick", ToolTip = "Hide panels and pick an element. Esc cancels." };
        pick.Click += (_, _) => SetPicking(true);
        _inspectParent = new Button { Text = "Parent", ToolTip = "Inspect the parent element", IsEnabled = false };
        _inspectParent.Click += (_, _) =>
        {
            if (InspectedElement?.Parent is { } parent) Inspect(parent);
        };
        var tree = new Button { Text = "Tree", ToolTip = "Show or hide the visual tree" };
        tree.Click += (_, _) => ToggleInspectorTree();
        var refresh = new Button { Text = "Recheck", ToolTip = "Run the accessibility audit again" };
        refresh.Click += (_, _) => RefreshAudit();
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Spacing = 4,
            Children = { pick, tree, _inspectParent, refresh },
        };
    }

    private void Inspect(UIElement? element, bool fromAudit = false)
    {
        if (_inspectorGrid is null) return;
        InspectedElement = element;
        if (!fromAudit && _auditList is not null) _auditList.SelectedIndex = -1;
        if (_inspectParent is not null) _inspectParent.IsEnabled = element?.Parent is not null;
        _inspectorGrid.SelectedObject = element;
        if (_inspectorTree is not null) LayoutInspector();
        RevealInspectedElement();
        Invalidate();
    }

    // A card can cover the next target, especially on a phone. Keep its editors
    // and filter alive while the whole content area is available for picking.
    private void SetPicking(bool picking)
    {
        if (_inspectorGrid is null || _auditList is null || _inspectorActions is null) return;
        _picking = picking;
        _inspectorGrid.IsVisible = !picking && InspectedElement is not null;
        _auditList.IsVisible = !picking;
        LayoutInspector();
        Invalidate();
    }

    // Reserve room for the card shadows too. In a narrow window there may
    // be no exposed strip until Pick temporarily hides the panels.
    internal Size InspectorLabelArea => new(
        _inspectorGrid is { } grid && (grid.IsVisible || _inspectorTree is { IsVisible: true })
            ? Math.Max(0, grid.Position.X - InspectorMargin) : ClientSize.Width,
        _auditList is { IsVisible: true } audit ? Math.Max(0, audit.Position.Y - InspectorMargin) : ClientSize.Height);

    private void LayoutInspector()
    {
        if (_inspectorGrid is null || _auditList is null || _auditMarkers is null || _inspectorActions is null) return;

        _auditMarkers.Size = ClientSize;
        float gap = Math.Clamp(Math.Min(ClientSize.Width, ClientSize.Height) / 6f, 0, InspectorMargin);
        float width = Math.Max(0, ClientSize.Width - 2 * gap);
        float height = Math.Max(0, ClientSize.Height - 2 * gap);
        bool stacked = width < InspectorWidth + 200 + gap;
        float rowHeight = _auditIssues.Count == 0 ? 32 : 52;
        float requestedHeight = Math.Min(AuditListHeight, 12f + rowHeight * Math.Max(1, _auditIssues.Count));
        float auditHeight = Math.Min(requestedHeight, height * (stacked ? 0.26f : 0.4f));
        float gridWidth = Math.Min(InspectorWidth, width);
        float columnHeight = stacked ? Math.Max(0, height - auditHeight - gap) : height;
        float left = gap + width - gridWidth;
        bool showActions = gridWidth >= 180 && columnHeight >= 72;
        float actionHeight = showActions ? 32f + gap : 0;
        _inspectorActions.IsVisible = showActions && !_picking;
        _inspectorActions.Position = new Point(left, gap);
        _inspectorActions.Size = new Size(gridWidth, 32);
        foreach (UIElement action in _inspectorActions.Children)
        {
            action.Padding = new Thickness(2, 0);
            action.Size = new Size(Math.Max(0, (gridWidth - 12) / 4), 32);
        }

        float gridHeight = columnHeight - actionHeight;
        float top = gap + actionHeight;
        if (_inspectorTree is { } tree)
        {
            tree.Background = _inspectorGrid.Background;
            float rowsHeight = Math.Max(1, tree.VisibleNodeCount) * tree.ItemHeight + tree.Padding.Vertical;
            float limit = InspectedElement is null ? gridHeight : Math.Min(220, gridHeight * 0.36f);
            float treeHeight = Math.Min(rowsHeight, limit);
            tree.Position = new Point(left, top);
            tree.Size = new Size(gridWidth, treeHeight);
            tree.IsVisible = !_picking;
            top += treeHeight + gap;
            gridHeight = Math.Max(0, gridHeight - treeHeight - gap);
        }
        _inspectorGrid.Size = new Size(gridWidth, gridHeight);
        _inspectorGrid.Position = new Point(left, top);
        _inspectorGrid.ShowToolbar = gridHeight >= 150;
        _auditList.Position = new Point(gap, gap + height - auditHeight);
        _auditList.Size = new Size(stacked ? width : width - gridWidth - gap, auditHeight);
    }

    private void ToggleInspector()
    {
        IsInspectorEnabled = !IsInspectorEnabled;

        if (IsInspectorEnabled)
        {
            // the accessibility audit: its outlines go under the grid
            ShowAudit();

            // a card floating over the right edge, with the theme's shadow: the overlay
            // was a slab glued to the window's side, taller than it and without depth
            _inspectorGrid = new PropertyGrid
            {
                InspectorMode = true,
                NameColumnRatio = 0.48f,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                BoxShadow = Drawing.Primitives.BoxShadow.Large,
            };

            _inspectorActions = CreateInspectorActions();
            LayoutInspector();
            AttachOverlay(_inspectorGrid);
            AttachOverlay(_inspectorActions);
        }
        else CloseInspector();

        Invalidate();
    }

    private void CloseInspector()
    {
        IsInspectorEnabled = false;
        _picking = false;
        CloseInspectorTree();
        Inspect(null);
        if (_inspectorGrid is not null) DetachOverlay(_inspectorGrid);
        if (_inspectorActions is not null) DetachOverlay(_inspectorActions);
        _inspectorGrid = null;
        _inspectorActions = null;
        _inspectParent = null;
        HideAudit();
    }
}