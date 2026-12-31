using ZeppelinForms.Accessibility;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Forms;

/// <summary>The accessibility audit of the F12 inspector: the issues of the form
/// listed at the bottom and outlined in place.</summary>
/// <remarks>
/// Run when the inspector opens or the user requests a new check. Choosing an issue shows its element in the property
/// grid, where the fix usually is: AccessibleName, a color, a size.
/// </remarks>
public partial class Form
{
    private const float AuditListHeight = 160f;

    private ListBox? _auditList;
    private AuditMarkers? _auditMarkers;
    private IReadOnlyList<AccessibilityIssue> _auditIssues = [];

    /// <summary>The current inspector report. Closing the inspector releases its element references.</summary>
    public IReadOnlyList<AccessibilityIssue> AccessibilityIssues => _auditIssues;

    private void ShowAudit()
    {
        // the outlines first: overlays are drawn in the order they come, and the
        // list and the grid must stay readable over them
        _auditMarkers = new AuditMarkers()
        {
            Position = Point.Empty,
            Size = ClientSize,
            IsHitTestVisible = false,
            IsAccessibilityHidden = true,
        };

        AttachOverlay(_auditMarkers);

        // a card beside the grid's, with the same margins and shadow
        _auditList = new ListBox
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadow.Large,
        };

        _auditList.ItemTemplate = item => new Label
        {
            Text = item.ToString(),
            ToolTip = item.ToString(),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.WordEllipsis,
            MaxLines = 2,
            Padding = new Thickness(8, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlign = HorizontalContentAlignment.Left,
            VerticalContentAlign = VerticalContentAlignment.Center,
        };

        _auditList.SelectionChanged += (_, _) =>
        {
            int index = _auditList.SelectedIndex;

            if (index < 0 || index >= _auditIssues.Count) return;

            UIElement element = _auditIssues[index].Element;

            if (ReferenceEquals(element.FindOwner(), this)) Inspect(element, fromAudit: true);
            else RefreshAudit();
        };

        RefreshAudit();
        AttachOverlay(_auditList);
    }

    private void RefreshAudit()
    {
        if (_auditList is null || _auditMarkers is null) return;
        if (_inspectorTree is not null) _treeDirty = true;
        _auditList.SelectedIndex = -1;
        _auditList.Items.Clear();
        _auditIssues = AccessibilityAudit.Run(this);
        _auditMarkers.Issues = _auditIssues;
        if (_auditIssues.Count == 0)
            _auditList.Items.Add("No accessibility issues found");
        foreach (AccessibilityIssue issue in _auditIssues)
            _auditList.Items.Add(issue.Message);
        LayoutInspector();
        Invalidate();
    }

    private void HideAudit()
    {
        if (_auditList is not null) DetachOverlay(_auditList);
        if (_auditMarkers is not null) DetachOverlay(_auditMarkers);

        _auditList = null;
        _auditMarkers = null;
        _auditIssues = [];
    }

    private bool IsInsideAudit(Point point) =>
        _auditList is not null && Controls.Tools.HitTester.HitTest(_auditList, point) is not null;

    /// <summary>The outlines of the elements with issues, over the whole form.</summary>
    private sealed class AuditMarkers : DecoratedControl
    {
        internal IReadOnlyList<AccessibilityIssue> Issues { get; set; } = [];

        protected override void DrawContent(Graphics g)
        {
            Point origin = GetAbsolutePosition();

            foreach (AccessibilityIssue issue in Issues)
            {
                UIElement element = issue.Element;

                if (!element.IsEffectivelyVisible || element.FindOwner() is null) continue;

                Point position = element.GetAbsolutePosition();

                g.DrawRectangle(
                    new Rectangle(
                        new Point(position.X - origin.X - 1f, position.Y - origin.Y - 1f),
                        new Size(element.ActualSize.Width + 2f, element.ActualSize.Height + 2f)),
                    App.Theme.Colors.Error,
                    2f);
            }
        }

        protected override Size MeasureOverride(Size availableSize) => ResolveSize(Size, availableSize);
    }
}