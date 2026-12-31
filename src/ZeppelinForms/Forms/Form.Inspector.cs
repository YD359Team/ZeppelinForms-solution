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
        IsInsideAudit(point);

    /// <summary>The width of the inspector's property grid at the right edge.</summary>
    private const float InspectorWidth = 410f;

    /// <summary>The room between the inspector's cards and the window's edges: they float
    /// over the form as cards, rather than being bolted to its side.</summary>
    private const float InspectorMargin = 8f;

    private PropertyGrid? _inspectorGrid;

    private void LayoutInspector()
    {
        if (_inspectorGrid is null || _auditList is null || _auditMarkers is null) return;

        _auditMarkers.Size = ClientSize;
        float gap = Math.Min(InspectorMargin, Math.Min(ClientSize.Width, ClientSize.Height) / 6f);
        float width = Math.Max(0, ClientSize.Width - 2 * gap);
        float height = Math.Max(0, ClientSize.Height - 2 * gap);
        bool stacked = width < InspectorWidth + 200 + gap;
        float requestedHeight = Math.Min(AuditListHeight, 12f + 32f * Math.Max(1, _auditIssues.Count));
        float auditHeight = Math.Min(requestedHeight, height * (stacked ? 0.26f : 0.4f));
        float gridWidth = Math.Min(InspectorWidth, width);
        float gridHeight = stacked ? Math.Max(0, height - auditHeight - gap) : height;
        _inspectorGrid.Size = new Size(gridWidth, gridHeight);
        _inspectorGrid.Position = new Point(gap + width - gridWidth, gap);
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
                NameColumnRatio = 0.48f,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                BoxShadow = Drawing.Primitives.BoxShadow.Large,
            };

            LayoutInspector();
            AttachOverlay(_inspectorGrid);
        }
        else if (_inspectorGrid is not null)
        {
            DetachOverlay(_inspectorGrid);
            _inspectorGrid = null;

            InspectedElement = null;
            HideAudit();
        }

        Invalidate();
    }
}
