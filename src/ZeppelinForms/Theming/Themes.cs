using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Helpers;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Controls.Charts;
using ZeppelinForms.Forms.Controls.DataGrid;
using ZeppelinForms.Forms.Controls.Docking;
using ZeppelinForms.Forms.Controls.Map;
using ZeppelinForms.Forms.Controls.Navigation;
using ZeppelinForms.Forms.Controls.Shapes;
using ZeppelinForms.Forms.Controls.Text;
using ZeppelinForms.Forms.Controls.Tree;

namespace ZeppelinForms.Theming;

public static partial class Themes
{
    public static Theme Light { get; } = Build(new ThemeColors
    {
        Background = new Color(255, 0xFA, 0xFA, 0xFA),
        Surface = Colors.White,
        SurfaceHover = new Color(255, 0xF0, 0xF0, 0xF0),
        SurfacePressed = new Color(255, 0xE4, 0xE4, 0xE4),

        Border = new Color(255, 0xCE, 0xCE, 0xCE),
        BorderFocused = new Color(255, 0x0D, 0x6E, 0xFD),

        Text = new Color(255, 0x21, 0x21, 0x21),
        TextSecondary = new Color(255, 0x6C, 0x75, 0x7D),
        TextDisabled = new Color(255, 0xA8, 0xA8, 0xA8),
        TextOnAccent = Colors.White,

        Accent = new Color(255, 0x0D, 0x6E, 0xFD),
        AccentHover = new Color(255, 0x0B, 0x5E, 0xD7),
        AccentPressed = new Color(255, 0x0A, 0x53, 0xBE),

        Selection = new Color(255, 0xAD, 0xD6, 0xFF),
        TextSelection = new Color(255, 0x21, 0x21, 0x21),

        Success = new Color(255, 0x19, 0x87, 0x54),
        Warning = new Color(255, 0xFF, 0xC1, 0x07),
        Error = new Color(255, 0xDC, 0x35, 0x45),

        ScrollTrack = new Color(40, 0, 0, 0),
        ScrollThumb = new Color(120, 0, 0, 0),
    }, "Light");

    public static Theme Dark { get; } = Build(new ThemeColors
    {
        Background = new Color(255, 0x1E, 0x1E, 0x1E),
        Surface = new Color(255, 0x2D, 0x2D, 0x30),
        SurfaceHover = new Color(255, 0x3E, 0x3E, 0x42),
        SurfacePressed = new Color(255, 0x50, 0x50, 0x55),

        Border = new Color(255, 0x3F, 0x3F, 0x46),
        BorderFocused = new Color(255, 0x3B, 0x8E, 0xEA),

        Text = new Color(255, 0xE8, 0xE8, 0xE8),
        TextSecondary = new Color(255, 0x9C, 0x9C, 0x9C),
        TextDisabled = new Color(255, 0x66, 0x66, 0x66),
        TextOnAccent = Colors.White,

        Accent = new Color(255, 0x3B, 0x8E, 0xEA),
        AccentHover = new Color(255, 0x4D, 0x9D, 0xF5),
        AccentPressed = new Color(255, 0x2C, 0x7A, 0xD0),

        Selection = new Color(255, 0x26, 0x4F, 0x78),
        TextSelection = new Color(255, 0xE8, 0xE8, 0xE8),

        Success = new Color(255, 0x4E, 0xC9, 0x5F),
        Warning = new Color(255, 0xE5, 0xB5, 0x3D),
        Error = new Color(255, 0xF1, 0x4C, 0x4C),

        ScrollTrack = new Color(48, 255, 255, 255),
        ScrollThumb = new Color(110, 255, 255, 255),
    }, "Dark");

    /// <summary>The rules shared by every built-in theme. The Fluent, Material and
    /// Cupertino themes start from them and replace the rules of the types they draw
    /// differently.</summary>
    private static Theme Build(
        ThemeColors colors,
        string name,
        ThemeMetrics? metrics = null,
        Font? baseFont = null,
        Func<ThemeColors, AccentPalette, ThemeColors>? accentRule = null,
        TypeRamp? typeRamp = null)
    {
        return new Theme
        {
            Name = name,
            Colors = colors,
            Metrics = metrics ?? ThemeMetrics.Default,
            BaseFont = baseFont ?? Font.Default,
            AccentRule = accentRule ?? Theme.ClassicAccent,
            TypeRamp = typeRamp ?? TypeRamp.Default,
        }

            // text color is inherited, so it is set once at the root:
            // specific controls override it only where the color differs
            .For<UIElement>((element, c) => element.TextColor = c.Text)

            .For<InteractiveControl>((control, c) =>
            {
                control.BorderColor = c.Border;
                control.FocusBorderColor = c.BorderFocused;
                control.HoverBorderColor = c.TextSecondary;
            })

            // shared by every decorated panel — scrollbar colors.
            // The window background is not set here: the Panel rule does that
            .For<DecoratedPanel>((panel, c) =>
            {
                panel.ScrollTrackColor = c.ScrollTrack;
                panel.ScrollThumbColor = c.ScrollThumb;
            })

            // a property grid as a card of the theme: one thin border, the theme's corners,
            // category bands a shade off the surface, hairlines between the rows, names in
            // the secondary text and the accent for what was set by hand. The 2 px border
            // and the full-strength stripes made it look bolted on from another toolkit
            .For<PropertyGrid>((panel, t) =>
            {
                ThemeColors c = t.Colors;

                panel.Background = c.Surface;
                panel.BorderColor = c.Border;
                panel.BorderWidth = t.Metrics.StrokeThickness;
                panel.CornerRadius = t.Metrics.OverlayCornerRadius;
                panel.Padding = new Thickness(6);

                panel.AlternateRowColor = new Color(8, c.Text.R, c.Text.G, c.Text.B);
                panel.CategoryColor = c.SurfaceHover;
                panel.CategoryTextColor = c.Text;
                panel.SeparatorColor = c.Border.WithA((byte)(c.Border.A * 2 / 5));
                panel.RowHoverColor = new Color(14, c.Text.R, c.Text.G, c.Text.B);
                panel.NameColor = c.TextSecondary;
                panel.MarkerColor = c.Accent;
            })

            // base — a neutral button when the type is not more specific
            .For<ButtonBase>((button, c) =>
            {
                button.BackgroundColor = c.Surface;
                button.HoverBackgroundColor = c.SurfaceHover;
                button.PressedBackgroundColor = c.SurfacePressed;
                button.CheckedBackgroundColor = c.Accent;
                button.DisabledBackgroundColor = c.SurfacePressed;
                button.DisabledTextColor = c.TextDisabled;
                button.FocusRingColor = c.Accent;

                // the ripple takes the content color, as in Material: on a light
                // surface it darkens, on a dark one it lightens — the same way the
                // press does. A white ripple on the light theme's surface washed out
                // the pressed shade for as long as it spread
                button.RippleColor = new Color(50, c.Text.R, c.Text.G, c.Text.B);
            })

            .For<PrimaryButton>((button, c) =>
            {
                button.BackgroundColor = c.Accent;
                button.HoverBackgroundColor = c.AccentHover;
                button.PressedBackgroundColor = c.AccentPressed;
                button.CheckedBackgroundColor = c.AccentPressed;
                button.DisabledBackgroundColor = c.SurfacePressed;
                button.TextColor = c.TextOnAccent;
                button.DisabledTextColor = c.TextDisabled;
                button.BorderColor = c.Accent;
                button.FocusRingColor = c.TextOnAccent;
                button.RippleColor = new Color(70, c.TextOnAccent.R, c.TextOnAccent.G, c.TextOnAccent.B);
            })

            .For<SecondaryButton>((button, c) =>
            {
                // outlined: no fill, the accent provides the color
                button.BackgroundColor = Colors.Transparent;
                button.HoverBackgroundColor = c.SurfaceHover;
                button.PressedBackgroundColor = c.SurfacePressed;
                button.CheckedBackgroundColor = c.Accent;
                button.DisabledBackgroundColor = Colors.Transparent;
                button.TextColor = c.Accent;
                button.DisabledTextColor = c.TextDisabled;
                button.BorderColor = c.Accent;
                button.FocusRingColor = c.Accent;
                button.RippleColor = new Color(50, c.Accent.R, c.Accent.G, c.Accent.B);
            })

            .For<DangerButton>((button, c) =>
            {
                button.BackgroundColor = c.Error;
                button.HoverBackgroundColor = c.Error.Lighten(0.12f);
                button.PressedBackgroundColor = c.Error.Darken(0.15f);
                button.CheckedBackgroundColor = c.Error.Darken(0.2f);
                button.DisabledBackgroundColor = c.SurfacePressed;
                button.TextColor = c.TextOnAccent;
                button.DisabledTextColor = c.TextDisabled;
                button.BorderColor = c.Error;
                button.FocusRingColor = c.TextOnAccent;
                button.RippleColor = new Color(70, c.TextOnAccent.R, c.TextOnAccent.G, c.TextOnAccent.B);
            })

            .For<ToggleButton>((button, c) =>
            {
                button.BackgroundColor = c.Surface;
                button.HoverBackgroundColor = c.SurfaceHover;
                button.PressedBackgroundColor = c.SurfacePressed;

                button.CheckedBackgroundColor = c.Accent;
                button.CheckedHoverBackgroundColor = c.AccentHover;
                button.CheckedPressedBackgroundColor = c.AccentPressed;

                button.DisabledBackgroundColor = c.SurfacePressed;
                button.TextColor = c.Text;
                button.CheckedTextColor = c.TextOnAccent;
                button.DisabledTextColor = c.TextDisabled;
                button.FocusRingColor = c.Accent;
            })

            .For<CheckBox>((box, c) =>
            {
                box.BoxBackground = c.Surface;
                box.BoxBorderColor = c.Border;
                box.CheckColor = c.Accent;

                // the glyph lies on the accent, so it takes the text-on-accent color:
                // a fixed white matched it only while the accent was dark enough
                box.CheckGlyphColor = c.TextOnAccent;
            })

            .For<RadioButton>((radio, c) =>
            {
                radio.CircleBackground = c.Surface;
                radio.CircleBorderColor = c.Border;
                radio.CheckColor = c.Accent;
            })

            // DataGridView had no rule at all: its header and background stayed
            // light in the dark theme, under the theme's light text
            .For<DataGridView>((grid, c) =>
            {
                grid.Background = c.Surface;
                grid.HeaderColor = c.SurfaceHover;
                grid.HeaderHoverColor = c.SurfacePressed;
                grid.HeaderTextColor = c.Text;
                grid.SelectionColor = c.Selection;

                // a check box column's boxes, as a CheckBox's
                grid.CheckColor = c.Accent;
                grid.CheckGlyphColor = c.TextOnAccent;
            })

            // the expander of a tree grid as a tree view's rows have it; the grid's own
            // colors come from the rule of DataGridView above
            .For<TreeDataGrid>((grid, c) => grid.GlyphColor = c.TextSecondary)

            .For<TextBox>((box, c) =>
            {
                box.Background = c.Surface;
                box.CaretColor = c.Text;
                box.SelectionColor = c.Selection;
            })

            // CodeEdit keeps a dark canvas (the control default). The UIElement rule
            // would set TextColor to c.Text — near black in the light theme — and
            // identifiers and punctuation would vanish on that canvas.
            .For<CodeEdit>((edit, c) =>
            {
                edit.Background = new Color(255, 30, 30, 30);
                edit.TextColor = new Color(255, 212, 212, 212);
                edit.LineNumberColor = new Color(255, 128, 128, 128);
                edit.GutterBackground = new Color(255, 37, 37, 38);
                edit.SelectionBrush = c.Selection.WithA(140);
                edit.OccurrenceBrush = new Color(80, 255, 200, 40);
            })

            .For<ComboBox>((combo, c) =>
            {
                combo.Background = c.Surface;
                combo.PlaceholderColor = c.TextSecondary;
            })

            // controls that set a white background as their own default and had
            // no rule here: in the dark theme they stayed white while their text
            // took the theme's light color and became unreadable
            .For<DateTimePicker>((picker, c) => picker.Background = c.Surface)
            .For<TimePicker>((picker, c) => picker.Background = c.Surface)
            .For<ColorPicker>((picker, c) => picker.Background = c.Surface)
            .For<CheckedComboBox>((combo, c) => combo.Background = c.Surface)

            .For<MaskedTextBox>((box, c) =>
            {
                box.Background = c.Surface;
                box.CaretColor = c.Text;
            })

            .For<CheckedListBox>((list, c) =>
            {
                list.BoxBackground = c.Surface;
                list.BoxBorderColor = c.Border;
                list.CheckColor = c.Accent;
            })

            .For<ListBox>((list, c) =>
            {
                list.Background = c.Surface;
                list.SelectionColor = c.Accent;
                list.HoverColor = new Color(24, c.Text.R, c.Text.G, c.Text.B);
                list.BorderColor = c.Border;
                list.BorderWidth = 1f;
            })

            // TreeViewItem had no rule: the light-blue selection and the dark glyph
            // stayed the same in the dark theme. The hover is tinted by the text color,
            // so it reads on both backgrounds
            .For<TreeViewItem>((item, c) =>
            {
                item.SelectionColor = c.Selection;
                item.HoverColor = new Color(24, c.Text.R, c.Text.G, c.Text.B);
                item.GlyphColor = c.TextSecondary;
                // the node check boxes as the check box control has them: the accent
                // with its own text color on it
                item.CheckColor = c.Accent;
                item.CheckGlyphColor = c.TextOnAccent;
            })

            .For<Table>((table, c) =>
            {
                table.Background = c.Surface;
                table.BorderColor = c.Border;
                table.BorderWidth = 1f;
                table.HeaderColor = c.SurfaceHover;
                table.HeaderTextColor = c.Text;
            })

            .For<Panel>((panel, c) =>
            {
                panel.Background = c.Background;
            })

            .For<Border>((border, c) =>
            {
                border.Background = c.Surface;
            })

            .For<GradientBorder>((border, c) => border.Background = c.Surface)

            .For<GroupBox>((box, c) =>
            {
                box.Background = Colors.Transparent;
                box.HeaderColor = c.TextSecondary;
            })

            .For<GripBox>((grip, c) =>
            {
                grip.HandleColor = c.Background;
                grip.HandleBorderColor = c.Accent;
                grip.OutlineColor = c.Accent;
            })

            .For<Spoiler>((spoiler, c) =>
            {
                spoiler.HeaderColor = c.Surface;
                spoiler.HeaderHoverColor = c.SurfaceHover;
                spoiler.HeaderTextColor = c.Text;
            })

            .For<TabControl>((tabs, c) =>
            {
                tabs.HeaderColor = c.Surface;
                tabs.HeaderHoverColor = c.SurfaceHover;
                tabs.SelectedHeaderColor = c.Background;
                tabs.DisabledTextColor = c.TextDisabled;
                tabs.AccentColor = c.Accent;
            })

            .For<MenuBar>((menu, c) =>
            {
                menu.Background = c.Surface;
                menu.HoverColor = c.SurfaceHover;
                menu.OpenColor = c.SurfacePressed;
            })

                        .For<TabStrip>((strip, c) =>
                        {
                            strip.StripColor = c.Surface;
                            strip.TabHoverColor = c.SurfaceHover;
                            strip.SelectedTabColor = c.Background;
                            strip.DisabledTextColor = c.TextDisabled;
                            strip.AccentColor = c.Accent;
                        })

            .For<DockHost>((dock, c) =>
            {
                dock.SplitterColor = c.Surface;
                dock.SplitterHoverColor = c.SurfacePressed;
                dock.PanelBorderColor = c.Border;
                dock.PanelBackgroundColor = c.Background;
                dock.AccentColor = c.Accent;
                dock.HeaderColor = c.Surface;
                dock.ActiveHeaderColor = c.Selection;
                dock.ButtonHoverColor = c.SurfaceHover;
                dock.PreviewColor = c.Accent.WithA(56);
                dock.CompassColor = c.Surface;
            })

            .For<MenuList>((menu, c) =>
            {
                menu.Background = c.Surface;
                menu.DisabledColor = c.TextDisabled;
                menu.HoverColor = c.SurfaceHover;
                menu.SeparatorColor = c.Border;
            })

            .For<NumericUpDown>((numeric, c) =>
            {
                numeric.Background = c.Surface;
                numeric.ButtonColor = c.SurfaceHover;
                numeric.ButtonHoverColor = c.SurfacePressed;
                numeric.ArrowColor = c.Text;
            })

            .For<ProgressBar>((bar, c) =>
            {
                bar.FillColor = c.Accent;
                bar.TrackColor = c.SurfaceHover;
            })

            .For<Loader>((loader, c) =>
            {
                loader.Color = c.Accent;
                loader.TrackColor = c.Border;
            })

            .For<TrackBar>((bar, c) =>
            {
                bar.TrackColor = c.SurfaceHover;
                bar.FillColor = c.Accent;
                bar.ThumbColor = c.Surface;
                bar.ThumbBorderColor = c.Border;
            })

            .For<Timeline>((timeline, c) =>
            {
                timeline.RulerColor = c.Text;
                timeline.PlayheadColor = c.Accent;
            })

                        .For<RangeSlider>((slider, c) =>
                        {
                            slider.TrackColor = c.SurfaceHover;
                            slider.FillColor = c.Accent;
                            slider.ThumbColor = c.Surface;
                            slider.ThumbBorderColor = c.Border;
                        })

            .For<ToggleSwitch>((toggle, c) =>
            {
                toggle.OnColor = c.Accent;
                toggle.OffColor = c.SurfacePressed;
                toggle.ThumbColor = c.Surface;
            })

            .For<Calendar>((calendar, c) =>
            {
                calendar.Background = c.Surface;
                calendar.MutedColor = c.TextSecondary;
                calendar.SelectionColor = c.Accent;
                calendar.TodayColor = c.SurfaceHover;
                calendar.HoverColor = c.SurfaceHover;
                calendar.HeaderHoverColor = c.SurfacePressed;

                // the days between the ends of a range: the selection's tint, quieter
                // than the accent of the ends
                calendar.RangeColor = c.Selection;
                calendar.RangeTextColor = c.TextSelection;
            })

            .For<Shape>((shape, c) =>
            {
                if (shape.Stroke.A == 0) shape.Stroke = c.Border;
            })

            .For<SplitContainer>((split, c) =>
            {
                split.SplitterColor = c.Border;
                split.SplitterHoverColor = c.SurfaceHover;
            })


            // the pane is a surface over the page; the scrim darkens the content
            // a little more on a dark theme, where a light tint would glow
            .For<SplitView>((view, c) =>
            {
                view.PaneBackground = c.Surface;
                view.PaneBorderColor = c.Border;
                view.ScrimColor = c.IsDark ? new Color(77, 0, 0, 0) : new Color(51, 0, 0, 0);
                // the menu: entries tinted as the surface's buttons are, the selected
                // one marked with the accent
                view.ItemHoverColor = c.SurfaceHover;
                view.ItemPressedColor = c.SurfacePressed;
                view.SelectedItemColor = c.SurfaceHover;
                view.SelectionIndicatorColor = c.Accent;
                view.HeaderTextColor = c.TextSecondary;
                view.SeparatorColor = c.Border;
                view.DisabledTextColor = c.TextDisabled;
                view.BadgeColor = c.Accent;
                view.BadgeTextColor = c.TextOnAccent;
            })

            .For<RefreshContainer>((refresh, c) =>
            {
                refresh.IndicatorColor = c.Accent;
                refresh.IndicatorBackground = c.Surface;
                refresh.IndicatorBorderColor = c.Border;
            })


            // the viewer keeps its own colors: its buttons and caption lie over
            // a photo on a dark backdrop, whatever the theme
            .For<ImageGallery>((gallery, c) =>
            {
                gallery.PlaceholderColor = c.SurfaceHover;
                gallery.HoverColor = new Color(c.IsDark ? (byte)40 : (byte)28, c.Text.R, c.Text.G, c.Text.B);
                gallery.SelectionColor = c.Accent;
                gallery.CheckColor = c.TextOnAccent;
                gallery.FocusColor = c.Text;
                gallery.TitleColor = c.Text;
                gallery.GlyphColor = c.TextSecondary;
            })


            // code and table shades are the text laid thinly over the page, so they
            // show on a light page and a dark one alike
            .For<MarkdownViewer>((viewer, c) =>
            {
                viewer.LinkColor = c.Accent;
                viewer.LinkHoverColor = c.AccentHover;
                viewer.FocusColor = c.Text;
                viewer.CodeBackground = Color.Lerp(c.Background, c.Text, 0.09f);
                viewer.CodeBlockBackground = Color.Lerp(c.Background, c.Text, 0.05f);
                viewer.QuoteBarColor = c.Border;
                viewer.QuoteTextColor = c.TextSecondary;
                viewer.RuleColor = c.Border;
                viewer.TableBorderColor = c.Border;
                viewer.TableHeaderBackground = Color.Lerp(c.Background, c.Text, 0.05f);
                viewer.TableStripeColor = Color.Lerp(c.Background, c.Text, 0.025f);
                viewer.TaskColor = c.Accent;
                viewer.TaskCheckColor = c.TextOnAccent;
            })

            // the default separator is translucent white, made for an accent
            // button; on the theme's neutral button it disappeared
            .For<SplitButton>((button, c) => button.SeparatorColor = c.Border)

            .For<GridSplitter>((splitter, c) =>
            {
                splitter.LineColor = c.Border;
                splitter.HoverColor = c.SurfaceHover;
            })

            .For<PageIndicator>((indicator, c) =>
            {
                indicator.ActiveColor = c.Accent;
                indicator.InactiveColor = c.Border;
                indicator.HoverColor = c.TextSecondary;
            })

            .For<DragList>((list, c) =>
            {
                list.Background = c.Surface;
                list.BorderColor = c.Border;
                list.BorderWidth = 1f;
                list.DropIndicatorColor = c.Accent;
                list.DragPreviewBackground = c.Surface;
            })

            // chart colors used to be fixed for the light theme: a black title
            // vanished on a dark page. The grid and the hover band are tinted by
            // the text color, so they read on either background
            .For<ChartBase>((chart, c) =>
            {
                chart.TitleColor = c.Text;
                chart.LabelColor = c.TextSecondary;
                chart.HoverColor = new Color(24, c.Text.R, c.Text.G, c.Text.B);
                chart.ReadoutBackground = new Color(230, c.Surface.R, c.Surface.G, c.Surface.B);
            })

            .For<CartesianChartBase>((chart, c) =>
            {
                chart.AxisColor = c.TextSecondary;
                chart.GridColor = new Color(28, c.Text.R, c.Text.G, c.Text.B);
            })

            .For<RadarChart>((chart, c) =>
            {
                chart.GridColor = new Color(28, c.Text.R, c.Text.G, c.Text.B);
                chart.AxisColor = new Color(60, c.Text.R, c.Text.G, c.Text.B);
            })

            // the map's labels take the theme's text color, so their backing must
            // follow the theme too: a fixed white left light text on a light patch
            .For<MapControl>((map, c) =>
                map.TextBackground = new Color(200, c.Surface.R, c.Surface.G, c.Surface.B))

            // what floats over the content: a surface of its own, a hairline edge and a
            // shadow, rounded as the theme rounds its overlays — Fluent more than its controls
            .For<FlyoutPresenter>((presenter, t) =>
            {
                ThemeColors c = t.Colors;

                presenter.Background = c.Surface;
                presenter.BorderColor = c.Border;
                presenter.BorderWidth = 1f;
                presenter.CornerRadius = t.Metrics.OverlayCornerRadius;
                presenter.BoxShadow = BoxShadow.Medium;
            })

            // a tooltip is a small overlay: the same surface and edge as a flyout, the
            // overlay rounding, and a lighter shadow — it is a hint, not a panel to work in.
            // The text is the theme's text, not black on a pale yellow: in a dark theme
            // the old fixed colors stayed light
            .For<ToolTip>((tip, t) =>
            {
                ThemeColors c = t.Colors;

                tip.Background = c.Surface;
                tip.BorderColor = c.Border;
                tip.BorderWidth = t.Metrics.StrokeThickness;
                tip.CornerRadius = t.Metrics.OverlayCornerRadius;
                tip.BoxShadow = BoxShadow.Small;
            })

            // ===== the mobile frame =====

            // the bars are surfaces of the page's own: the app bar over the content, the
            // navigation bar under it, each with a hairline toward the content
            .For<AppBar>((bar, c) =>
            {
                bar.Background = c.Surface;
                bar.DividerColor = c.Border;
            })

            // round, flat, tinted on hover and press as a surface's buttons are
            .For<AppBarButton>((button, c) =>
            {
                button.BackgroundColor = Colors.Transparent;
                button.HoverBackgroundColor = c.SurfaceHover;
                button.PressedBackgroundColor = c.SurfacePressed;
                button.TextColor = c.Text;
                button.DisabledTextColor = c.TextDisabled;
                button.BorderWidth = 0f;
                button.FocusRingColor = c.Accent;
            })

            // the chosen destination: the accent, and a pill of the accent laid thinly over
            // the bar — readable on a light bar and a dark one
            .For<NavigationBar>((bar, c) =>
            {
                bar.Background = c.Surface;
                bar.DividerColor = c.Border;
                bar.SelectedColor = c.Accent;
                bar.IndicatorColor = new Color(c.IsDark ? (byte)70 : (byte)40, c.Accent.R, c.Accent.G, c.Accent.B);
                bar.ItemColor = c.TextSecondary;
                bar.DisabledColor = c.TextDisabled;
                bar.BadgeColor = c.Error;
                bar.BadgeTextColor = Colors.White;
            })

            // a sheet is a surface lifted over the page: rounded at its top as the theme
            // rounds its overlays, at least as a phone's sheet is
            .For<BottomSheet>((sheet, t) =>
            {
                ThemeColors c = t.Colors;

                sheet.Background = c.Surface;
                sheet.BoxShadow = BoxShadow.Medium;
                sheet.ScrimColor = c.IsDark ? new Color(110, 0, 0, 0) : new Color(82, 0, 0, 0);
                sheet.HandleColor = new Color(110, c.TextSecondary.R, c.TextSecondary.G, c.TextSecondary.B);
                sheet.CornerRadius = new CornerRadius(
                    Math.Max(16f, t.Metrics.OverlayCornerRadius.TopLeft), Math.Max(16f, t.Metrics.OverlayCornerRadius.TopRight), 0f, 0f);
            })

            .For<SwipeView>((swipe, c) =>
            {
                swipe.ItemBackground = c.TextSecondary;
                swipe.ItemForeground = c.IsDark ? c.Background : Colors.White;
            })

            // inverted: the text's color as the background, the page's as the text — it
            // stands out of the page whatever the page is
            .For<Snackbar>((bar, t) =>
            {
                ThemeColors c = t.Colors;

                bar.Background = c.Text;
                bar.MessageColor = c.Background;
                bar.ActionColor = Color.Lerp(c.Accent, c.Background, c.IsDark ? 0f : 0.35f);
                bar.CornerRadius = t.Metrics.ControlCornerRadius;
                bar.BoxShadow = BoxShadow.Small;
            });
    }
}