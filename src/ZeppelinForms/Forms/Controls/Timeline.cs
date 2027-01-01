using ZeppelinForms.Core.Collections;
using ZeppelinForms.Core.Globalization;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms.Controls.Base;
using ZeppelinForms.Forms.Enums;
using ZeppelinForms.Forms.Styling;
using ZeppelinForms.Input.Keyboard;
using ZeppelinForms.Input.Mouse;
using ZeppelinForms.Input.Pointer;

namespace ZeppelinForms.Forms.Controls;

/// <summary>A time ruler for scrubbing a clip. The application owns the playback clock.</summary>
public partial class Timeline : InteractiveControl
{
    private TimeSpan? _beforeDrag;
    private TimeSpan[]? _ordered;
    private TimeSpan _requested;

    public Timeline()
    {
        SetControlDefault(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        SetControlDefault(VerticalAlignmentProperty, VerticalAlignment.Center);
        Markers.CollectionChanged += (_, _) =>
        {
            _ordered = null;
            InvalidateVisual();
        };
    }

    /// <summary>Length of the clip. Zero represents an empty clip.</summary>
    public TimeSpan Duration
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            if (field == value) return;
            TimeSpan before = Playhead;
            field = value;
            RefreshPosition(before);
        }
    }

    /// <summary>Current time, constrained to the clip even when assigned before Duration.</summary>
    public TimeSpan Playhead
    {
        get => _requested > Duration ? Duration : _requested;
        set
        {
            TimeSpan before = Playhead;
            _requested = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            if (before != Playhead) RefreshPosition(before);
        }
    }

    /// <summary>The time moved by one arrow press. Defaults to one frame at 25 fps.</summary>
    public TimeSpan Step
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromMilliseconds(40);

    /// <summary>Key times in any order. Times outside the clip are ignored.</summary>
    public ZfCollection<TimeSpan> Markers { get; } = new();

    /// <summary>Raised for a time change, including the rollback of an interrupted drag.</summary>
    public event EventHandler? PlayheadChanged;

    [Styled(Category = "Timeline")]
    public partial Color RulerColor { get; set; }
    private static Color RulerColorDefault => new(255, 90, 90, 90);

    [Styled(Category = "Timeline")]
    public partial Color PlayheadColor { get; set; }
    private static Color PlayheadColorDefault => new(255, 13, 110, 253);

    private void RefreshPosition(TimeSpan before)
    {
        InvalidateVisual();
        if (before != Playhead) PlayheadChanged?.Invoke(this, EventArgs.Empty);
    }

    private TimeSpan[] Ordered => _ordered ??= Markers.Distinct().Order().ToArray();

    private TimeSpan Adjacent(bool forward)
    {
        int index = Array.BinarySearch(Ordered, Playhead);
        if (index < 0) index = ~index - (forward ? 0 : 1);
        else index += forward ? 1 : -1;
        if (index >= 0 && index < Ordered.Length && Ordered[index] >= TimeSpan.Zero && Ordered[index] <= Duration)
            return Ordered[index];

        return forward ? Duration : TimeSpan.Zero;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool jump = e.Modifiers.HasFlag(KeyModifiers.Control);
        switch (e.Key)
        {
            case Key.Left:
                Playhead = jump ? Adjacent(false) : Playhead < Step ? TimeSpan.Zero : Playhead - Step;
                break;
            case Key.Right:
                Playhead = jump ? Adjacent(true) : Duration - Playhead < Step ? Duration : Playhead + Step;
                break;
            case Key.Home:
                Playhead = TimeSpan.Zero;
                break;
            case Key.End:
                Playhead = Duration;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private float Travel => Math.Max(0, ActualSize.Width - 8);

    private void Seek(Point location)
    {
        if (Travel <= 0) return;
        float fraction = Math.Clamp((location.X - GetAbsolutePosition().X - 4) / Travel, 0, 1);
        Playhead = TimeSpan.FromTicks((long)Math.Round((decimal)fraction * Duration.Ticks));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.Button != MouseButton.Left || _beforeDrag.HasValue || Duration == TimeSpan.Zero || Travel <= 0) return;
        _beforeDrag = _requested;
        CaptureMouse();
        Seek(e.Location);
    }

    protected override void OnMouseMove(MouseMoveEventArgs e)
    {
        if (_beforeDrag.HasValue) Seek(e.Location);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.Button != MouseButton.Left || !_beforeDrag.HasValue) return;
        _beforeDrag = null;
        ReleaseMouseCapture();
        Seek(e.Location);
    }

    protected override void OnPointerCanceled(PointerCancelEventArgs e)
    {
        if (_beforeDrag is not { } before) return;
        _beforeDrag = null;
        Playhead = before;
    }

    protected override Size MeasureOverride(Size availableSize)
        => ResolveSize(new Size(320, 52), availableSize);

    private float X(TimeSpan time) => 4 + Travel * (float)(time.Ticks / (double)Duration.Ticks);

    protected override void DrawContent(Graphics g)
    {
        float height = ActualSize.Height;
        if (Travel <= 0 || height < 8) return;
        float baseline = height - 12;
        if (baseline < 4) baseline = height / 2;
        g.DrawLine(new Point(4, baseline), new Point(4 + Travel, baseline), RulerColor, 1);
        if (Duration == TimeSpan.Zero) return;

        int divisions = Math.Clamp((int)(Travel / 124), 1, 100);
        for (int i = 0; i <= divisions * 5; i++)
        {
            float x = 4 + Travel * (i / (divisions * 5f));
            bool major = i % 5 == 0;
            g.DrawLine(new Point(x, baseline), new Point(x, Math.Max(0, baseline - (major ? 10 : 5))), RulerColor, 1);
            if (!major || height < 44 || Travel < 156) continue;

            double seconds = Duration.TotalSeconds * i / (divisions * 5);
            string label = seconds.ToString("0.###", Localization.Culture);
            float left = Math.Clamp(x - 40, 0, ActualSize.Width - 80);
            g.DrawTextLine(label, new Rectangle(new Point(left, 0), new Size(80, baseline - 10)),
                RulerColor, EffectiveFont, i == 0 ? HorizontalContentAlignment.Left :
                    i == divisions * 5 ? HorizontalContentAlignment.Right : HorizontalContentAlignment.Center);
        }

        // Dense keyframes in the same pixel share a stroke.
        int last = -1;
        foreach (TimeSpan marker in Ordered)
        {
            if (marker < TimeSpan.Zero) continue;
            if (marker > Duration) break;
            int pixel = (int)X(marker);
            if (pixel == last) continue;
            last = pixel;
            g.DrawLine(new Point(pixel, baseline + 1), new Point(pixel, height - 1), RulerColor, 3);
        }

        float head = X(Playhead);
        g.DrawLine(new Point(head, 0), new Point(head, height), PlayheadColor, IsFocusVisible ? 3 : 2);
        g.FillRectangle(new Rectangle(new Point(head - 4, 0), new Size(8, 5)), PlayheadColor);
    }
}
