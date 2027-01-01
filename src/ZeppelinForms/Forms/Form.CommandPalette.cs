using ZeppelinForms.Core.Globalization;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Input.Keyboard;

namespace ZeppelinForms.Forms;

public partial class Form
{
    /// <summary>Search a menu tree and invoke a leaf by name, group or shortcut.
    /// Escape or clicking outside dismisses the palette.</summary>
    /// <remarks>Pass the menu bar's items or a separate set of commands.
    /// Groups raise Opening once when the palette is built. Commands are checked
    /// again on invocation. The application chooses the shortcut that opens it.</remarks>
    public void ShowCommandPalette(IEnumerable<MenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CloseAllFlyouts();
        new CommandPaletteSession(this).Open(items);
    }

    private sealed class CommandPaletteSession(Form form)
    {
        private sealed record Entry(MenuItem Item, MenuItem[] Parents, string Caption)
        {
            public bool Matches(string[] words)
            {
                foreach (string word in words)
                    if (!Caption.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }

            public bool Enabled => Item.IsEffectivelyEnabled && Array.TrueForAll(Parents, static parent => parent.IsEffectivelyEnabled);
        }

        private readonly UIElement? _previous = form.FocusedElement;
        private readonly List<Entry> _entries = [];
        private readonly TextBox _search = new()
        {
            Watermark = Localization.Get(ZfText.SearchCommands),
            AccessibleName = Localization.Get(ZfText.SearchCommands),
        };
        private readonly ListBox _results = new() { ItemHeight = 36, OverflowY = Overflow.Auto };
        private readonly Label _empty = new() { Text = Localization.Get(ZfText.NoCommands) };
        private readonly FlyoutPresenter _surface = new();

        internal void Open(IEnumerable<MenuItem> items)
        {
            Collect(items, [], "");
            _results.ItemTemplate = CreateRow;
            _search.TextChanged += (_, _) => Filter();
            _surface.Child = new StackPanel
            {
                Orientation = Orientation.Vertical,
                CrossAxisAlignment = CrossAxisAlignment.Stretch,
                Padding = new Thickness(8),
                Spacing = 6,
                Children = { _search, _results, _empty },
            };
            _surface.PreviewKeyDown += OnKey;
            form.AttachOverlay(_surface);
            form._flyouts.Add(_surface);
            form.ClientSizeChanged += Resize;
            form.SafeAreaInsetsChanged += Resize;
            form.FlyoutClosed += OnClosed;
            form.Closed += OnFormClosed;
            Filter();
            form.FocusElement(_search);
        }

        private void Collect(IEnumerable<MenuItem> items, MenuItem[] parents, string prefix)
        {
            foreach (var item in items.ToArray())
            {
                if (item.IsSeparator || Array.IndexOf(parents, item) >= 0) continue;
                string caption = prefix + Mnemonic.Strip(item.Text);
                if (item.Items.Count != 0)
                {
                    item.RaiseOpening();
                    Collect(item.Items, [.. parents, item], caption + "  ›  ");
                    continue;
                }

                if (item.GestureText is { Length: > 0 } gesture) caption += "    " + gesture;
                _entries.Add(new Entry(item, parents, caption));
            }
        }

        private Label CreateRow(object model)
        {
            var entry = (Entry)model;
            var row = new Label
            {
                Text = entry.Caption,
                AccessibleName = entry.Caption,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlign = HorizontalContentAlignment.Left,
                VerticalContentAlign = VerticalContentAlignment.Center,
                Padding = new Thickness(8, 3),
                IsEnabled = entry.Enabled,
            };
            row.Click += (_, _) => Invoke(entry);
            return row;
        }

        private void Filter()
        {
            string[] words = (_search.Text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            _results.Items.Clear();
            foreach (var entry in _entries)
                if (entry.Matches(words))
                    _results.Items.Add(entry);

            _empty.IsVisible = _results.Items.Count == 0;
            _results.IsVisible = !_empty.IsVisible;
            _results.SelectedIndex = -1;
            Resize(null, EventArgs.Empty);
            Move(1);
        }

        private void Resize(object? sender, EventArgs args)
        {
            var safe = form.SafeAreaInsets;
            float width = Math.Max(0, form.ClientSize.Width - safe.Horizontal);
            float height = Math.Max(0, form.ClientSize.Height - safe.Vertical);
            float panel = Math.Min(540, Math.Max(0, width - 16));
            float rows = Math.Min(8, _results.Items.Count) * _results.ItemHeight;
            _results.Size = new Size(float.NaN, Math.Min(rows, Math.Max(0, height - 90)));
            _surface.Size = new Size(panel, float.NaN);
            _surface.Measure(new Size(panel, height));
            _surface.Position = new Point(safe.Left + (width - panel) / 2,
                safe.Top + Math.Clamp((height - _surface.DesiredSize.Height) / 3, 0, 72));
            form.Invalidate();
        }

        private void Move(int direction)
        {
            int count = _results.Items.Count;
            int index = _results.SelectedIndex;
            if (index < 0 && direction < 0) index = count;
            for (int i = 0; i < count; i++)
            {
                index = (index + direction + count) % count;
                if (_results.Items[index] is not Entry { Enabled: true }) continue;
                _results.SelectedIndex = index;
                _results.ScrollIntoView(index);
                return;
            }

            _results.SelectedIndex = -1;
        }

        private void OnKey(object? sender, KeyEventArgs args)
        {
            switch (args.Key)
            {
                case Key.Up: Move(-1); break;
                case Key.Down: Move(1); break;
                case Key.Enter:
                    if (_results.SelectedItem is Entry entry) Invoke(entry);
                    break;
                case Key.Escape: form.CloseFlyout(_surface); break;
                case Key.Tab: form.FocusElement(_search); break;
                default: return;
            }
            args.Handled = true;
        }

        private void Invoke(Entry entry)
        {
            if (!entry.Enabled)
            {
                Filter();
                return;
            }

            // A command may open another flyout, or operate on the focused editor.
            form.CloseFlyout(_surface);
            if (entry.Enabled) entry.Item.Invoke();
        }

        private void OnClosed(object? sender, UIElement content)
        {
            if (!ReferenceEquals(content, _surface)) return;
            Unsubscribe();
            if (_previous is not null) form.FocusElement(_previous);
        }

        private void OnFormClosed(object? sender, EventArgs args) => Unsubscribe();

        private void Unsubscribe()
        {
            form.ClientSizeChanged -= Resize;
            form.SafeAreaInsetsChanged -= Resize;
            form.FlyoutClosed -= OnClosed;
            form.Closed -= OnFormClosed;
        }
    }
}
