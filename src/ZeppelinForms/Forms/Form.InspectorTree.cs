using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Tree;
using ZeppelinForms.Forms.Enums;

namespace ZeppelinForms.Forms;

public partial class Form
{
    private TreeView? _inspectorTree;
    private bool _treeDirty;
    private bool _syncingTree;

    private void ToggleInspectorTree()
    {
        if (_inspectorTree is not null)
        {
            CloseInspectorTree();
        }
        else
        {
            var tree = new TreeView
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                BoxShadow = BoxShadow.Large,
                Padding = new Thickness(4),
                ItemText = static node =>
                {
                    if (node.Content is not UIElement element) return string.Empty;
                    string name = string.IsNullOrEmpty(element.Name) ? "" : $"  #{element.Name}";
                    string state = !element.IsEffectivelyVisible ? "  (hidden)" :
                        !element.IsEffectivelyEnabled ? "  (disabled)" : "";
                    return element.GetType().Name + name + state;
                },
            };
            tree.NodeExpanding += static (_, node) => PopulateBranch(node);
            tree.SelectionChanged += (_, node) =>
            {
                if (!_syncingTree && node?.Content is UIElement element &&
                    Content is { } root && IsInTree(root, element))
                    Inspect(element);
            };
            _inspectorTree = tree;
            _treeDirty = true;
            AttachOverlay(tree);
        }

        LayoutInspector();
        Invalidate();
    }

    private void CloseInspectorTree()
    {
        if (_inspectorTree is not { } tree) return;
        _inspectorTree = null;
        _treeDirty = false;
        DetachOverlay(tree);
        tree.Nodes.Clear();
    }

    // Follow the same children as Form.Walk, including hidden controls. Never
    // expand the inspector's own overlays or force virtual lists to realize rows.
    private static TreeNode InspectNode(UIElement element) => new(element)
    {
        HasUnrealizedChildren = element is WrapControl { Child: not null } or PanelControl { Children.Count: > 0 },
    };

    private static void PopulateBranch(TreeNode node)
    {
        if (!node.HasUnrealizedChildren) return;
        node.HasUnrealizedChildren = false;
        switch (node.Content)
        {
            case WrapControl { Child: { } child }:
                node.Children.Add(InspectNode(child));
                break;
            case PanelControl panel:
                foreach (UIElement item in panel.Children)
                    node.Children.Add(InspectNode(item));
                break;
        }
    }

    private static void RestoreBranches(TreeNode node, HashSet<UIElement> expanded)
    {
        if (node.Content is not UIElement element || !expanded.Contains(element)) return;
        PopulateBranch(node);
        node.IsExpanded = true;
        foreach (TreeNode child in node.Children) RestoreBranches(child, expanded);
    }

    private static void RememberBranches(TreeNode node, HashSet<UIElement> expanded)
    {
        if (!node.IsExpanded || node.Content is not UIElement element) return;
        expanded.Add(element);
        foreach (TreeNode child in node.Children) RememberBranches(child, expanded);
    }

    // Reconcile after layout. Collection notifications can arrive in the middle
    // of a move, before the new parent has been installed.
    private void RefreshInspectorTree()
    {
        if (!_treeDirty || _inspectorTree is not { } tree) return;
        _treeDirty = false;
        _syncingTree = true;
        tree.BeginUpdate();
        try
        {
            var expanded = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
            foreach (TreeNode node in tree.Nodes) RememberBranches(node, expanded);
            bool newRoot = tree.Nodes.Count == 0 || !ReferenceEquals(tree.Nodes[0].Content, Content);
            tree.ClearSelection();
            tree.Nodes.Clear();
            if (Content is { } root)
            {
                if (newRoot) expanded.Add(root);
                var node = InspectNode(root);
                RestoreBranches(node, expanded);
                tree.Nodes.Add(node);
            }
        }
        finally
        {
            tree.EndUpdate();
            _syncingTree = false;
        }
        RevealInspectedElement();
    }

    private void RevealInspectedElement()
    {
        if (_inspectorTree is not { } tree || _treeDirty || _syncingTree) return;
        if (InspectedElement is null)
        {
            tree.ClearSelection();
            return;
        }
        if (ReferenceEquals(tree.SelectedNode?.Content, InspectedElement)) return;
        var path = new Stack<UIElement>();
        for (UIElement? item = InspectedElement; item is not null; item = item.Parent)
            path.Push(item);

        _syncingTree = true;
        try
        {
            IList<TreeNode> nodes = tree.Nodes;
            while (path.TryPop(out var item))
            {
                var node = nodes.FirstOrDefault(candidate => ReferenceEquals(candidate.Content, item));
                if (node is null) break;
                if (path.Count == 0)
                {
                    tree.SelectedNode = node;
                    return;
                }
                node.Expand();
                nodes = node.Children;
            }
            tree.ClearSelection();
        }
        finally { _syncingTree = false; }
    }
}
