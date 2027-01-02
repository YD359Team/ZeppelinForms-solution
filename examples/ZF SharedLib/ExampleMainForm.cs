using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Forms.Styling;
using ZF_SharedLib.Showcase;

namespace ZF_SharedLib;

/// <summary>
/// The showcase: every control of the framework, its styles and effects, one page
/// per subject, chosen in the menu of a <see cref="SplitView"/>.
/// </summary>
/// <remarks>
/// <para>
/// The pages are made when they are first opened, and kept: coming back to a page
/// finds it as it was left. Each lives in a file of its own under Showcase/ and is
/// self-contained — the place to copy a control's use from.
/// </para>
/// <para>
/// On a narrow window — a phone — the menu closes to its strip of icons and opens
/// over the pages; on a wide one it stays open beside them.
/// </para>
/// </remarks>
public partial class ExampleMainForm : Form
{
    /// <summary>Narrower than this, the menu lies over the pages rather than beside them.</summary>
    private const float NarrowWidth = 720f;

    private SplitView? _showcase;

    public ExampleMainForm() : this(false) { }

    public ExampleMainForm(bool showStartup)
    {
        Title = "ZeppelinForms";
        Size = new Size(1200, 800);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowDrop = true;

        // the cards and captions every page is made of
        Styles.Add(StyleSheet.Parse(Demo.Sheet, "showcase.zss"));

        ClientSizeChanged += (_, _) => FitToWidth();
        if (showStartup) ShowStartup();
        else OpenGallery();
    }

    private SplitView OpenGallery()
    {
        if (_showcase is not null) return _showcase;
        var view = CreateShowcase();
        _showcase = view;
        Content = view;
        FitToWidth();
        return view;
    }

    // Present the first frame before instantiating the navigation tree and home page.
    // A jump-list request can still go directly to a named page before that frame.
    private void ShowStartup()
    {
        var splash = new DrawingCanvas();
        var logo = ZeppelinForms.Assets.LogoImage(96);
        bool queued = false, closed = false;
        void Stop(object? sender, EventArgs e) => closed = true;
        splash.Paint += (_, e) =>
        {
            var colors = ZeppelinForms.App.Theme.Colors;
            var center = e.Bounds.Center;
            e.Graphics.DrawImage(new Rectangle(center.X - 48, center.Y - 86, 96, 96), logo);
            e.Graphics.DrawText("ZeppelinForms", new Rectangle(0, center.Y + 14, e.Bounds.Width, 36),
                colors.Text, splash.EffectiveFont.WithSize(24));
            e.Graphics.DrawText("Opening the showcase…", new Rectangle(0, center.Y + 56, e.Bounds.Width, 28),
                colors.Text, splash.EffectiveFont);
            if (queued) return;
            queued = true;
            Closed += Stop;
            BeginInvoke(() =>
            {
                Closed -= Stop;
                if (!closed && ReferenceEquals(Content, splash)) OpenGallery();
            });
        };
        Content = splash;
    }

    private SplitView CreateShowcase()
    {
        var view = new SplitView
        {
            DisplayMode = SplitViewDisplayMode.CompactInline,
            PaneTitle = "ZeppelinForms",
            IsBackButtonVisible = true,
            OpenPaneLength = 248,
            IsPaneOpen = true,
        };

        view.Items.Add(new SplitViewItem("Home", Icons.Home, () => HomePage.Create()));

        view.Items.Add(SplitViewItem.Header("Input"));
        view.Items.Add(new SplitViewItem("Buttons", Icons.Button, ButtonsPage.Create));
        view.Items.Add(new SplitViewItem("Choices", Icons.Check, ChoicesPage.Create));
        view.Items.Add(new SplitViewItem("Text input", Icons.Text, TextInputPage.Create));
        view.Items.Add(new SplitViewItem("Editors", Icons.Font, EditorsPage.Create));
        view.Items.Add(new SplitViewItem("Date and color", Icons.Calendar, PickersPage.Create));
        view.Items.Add(new SplitViewItem("Ranges and progress", Icons.Slider, RangesPage.Create));

        view.Items.Add(SplitViewItem.Header("Collections"));
        view.Items.Add(new SplitViewItem("Lists", Icons.List, ListsPage.Create));
        view.Items.Add(new SplitViewItem("Grids and tables", Icons.Table, DataPage.Create));
        view.Items.Add(new SplitViewItem("Tree", Icons.Tree, TreePage.Create));
        view.Items.Add(new SplitViewItem("Gallery", Icons.Image, GalleryPage.Create));
        view.Items.Add(new SplitViewItem("Drag and drop", Icons.Drag, DragDropPage.Create));

        view.Items.Add(SplitViewItem.Header("Layout"));
        view.Items.Add(new SplitViewItem("Panels", Icons.Panels, PanelsPage.Create));
        view.Items.Add(new SplitViewItem("Splitters and adaptive", Icons.Split, SplittersPage.Create));
        view.Items.Add(new SplitViewItem("Docking", Icons.Dock, DockingPage.Create));
        view.Items.Add(new SplitViewItem("Containers", Icons.Box, ContainersPage.Create));
        view.Items.Add(new SplitViewItem("Navigation", Icons.Tabs, NavigationPage.Create));
        view.Items.Add(new SplitViewItem("Mobile", Icons.Phone, MobilePage.Create));

        view.Items.Add(SplitViewItem.Header("Text and graphics"));
        view.Items.Add(new SplitViewItem("Text", Icons.Font, TextPage.Create));
        view.Items.Add(new SplitViewItem("Icons and shapes", Icons.Shapes, GraphicsPage.Create));
        view.Items.Add(new SplitViewItem("Charts", Icons.Chart, ChartsPage.Create));
        view.Items.Add(new SplitViewItem("Map", Icons.Map, MapPage.Create));
        view.Items.Add(new SplitViewItem("Drawing canvas", Icons.Shapes, DrawingCanvasPage.Create));
        view.Items.Add(new SplitViewItem("Vector canvas", Icons.Shapes, VectorCanvasPage.Create));
        view.Items.Add(new SplitViewItem("3D scene", Icons.Axes, ScenePage.Create));

        view.Items.Add(SplitViewItem.Header("Look and feel"));
        view.Items.Add(new SplitViewItem("Styles", Icons.Brush, StylesPage.Create));
        view.Items.Add(new SplitViewItem("Effects", Icons.Sparkle, EffectsPage.Create));
        view.Items.Add(new SplitViewItem("Animation", Icons.Motion, AnimationPage.Create));
        view.Items.Add(new SplitViewItem("Markup", Icons.Text, () => MarkupPage.Create(this)));

        view.Items.Add(SplitViewItem.Header("Interaction"));
        view.Items.Add(new SplitViewItem("Dialogs and overlays", Icons.Window, () => OverlaysPage.Create(this)));
        view.Items.Add(new SplitViewItem("Native controls", Icons.Plug, NativePage.Create));
        view.Items.Add(new SplitViewItem("Gestures", Icons.Hand, GesturesPage.Create));
        view.Items.Add(new SplitViewItem("Calculator", Icons.Calculator, CalculatorPage.Create));

        view.FooterItems.Add(new SplitViewItem("Settings", Icons.Gear, () => SettingsPage.Create(this)));

        return view;
    }

    /// <summary>Hot Reload. The pages need nothing here: they come from the menu's
    /// factories, and the split view makes the chosen one again after any edit of this
    /// assembly. An edit of this file builds the menu itself again — a new entry shows
    /// at once — keeping the page that was chosen.</summary>
    protected override void OnHotReload(HotReloadEventArgs e)
    {
        if (!e.Changed(typeof(ExampleMainForm))) return;

        string? chosen = _showcase?.SelectedItem?.Text;

        _showcase = CreateShowcase();

        if (_showcase.Items.Concat(_showcase.FooterItems).FirstOrDefault(i => i.Text == chosen) is { } item)
            _showcase.SelectedItem = item;

        Content = _showcase;
        FitToWidth();
    }

    /// <summary>Open the page of the menu with this name — "Docking", "Settings" —, as a
    /// task of the Windows jump list asks. False — there is none.</summary>
    public bool ShowPage(string name)
    {
        var gallery = OpenGallery();
        if (gallery.Items.Concat(gallery.FooterItems)
                .FirstOrDefault(i => string.Equals(i.Text, name, StringComparison.OrdinalIgnoreCase)) is not { } item)
            return false;

        gallery.SelectedItem = item;
        return true;
    }

    /// <summary>A phone gets a menu over the pages, closed until it is wanted; a desktop
    /// window keeps it open beside them.</summary>
    private void FitToWidth()
    {
        if (_showcase is null) return;
        bool narrow = ClientSize.Width > 0 && ClientSize.Width < NarrowWidth;

        SplitViewDisplayMode mode = narrow ? SplitViewDisplayMode.CompactOverlay : SplitViewDisplayMode.CompactInline;

        if (_showcase.DisplayMode == mode) return;

        _showcase.DisplayMode = mode;
        _showcase.IsPaneOpen = !narrow;
    }
}
