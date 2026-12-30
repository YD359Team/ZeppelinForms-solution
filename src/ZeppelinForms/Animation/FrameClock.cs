using System.Buffers;
using System.Diagnostics;
using ZeppelinForms.Drawing.Primitives;
using ZeppelinForms.Forms;
using ZeppelinForms.Forms.Controls.Base;

namespace ZeppelinForms.Animation;

/// <summary>
/// The form's only clock: frame time, animations and deferred work.
/// </summary>
/// <remarks>
/// Three reasons why this is one object rather than three.
///
/// Time is monotonic and high-resolution. Environment.TickCount64 on
/// Windows ticks every 15.6 ms, and with a 16 ms frame the animation step
/// jumped between zero and thirty milliseconds — visible to the eye
/// even on a toggle switch.
///
/// Frames run only while there is something to move. An animation in
/// a hidden subtree does not advance — and no longer keeps frames coming:
/// a collapsed Loader woke the window sixty times a second for nothing.
/// The animation itself is not removed, though: the page will come back,
/// and it must come alive again. The same holds for an endless animation
/// scrolled out of view, and for every animation of a window that is out of
/// sight — minimized, hidden, on another virtual desktop.
///
/// Deferred work shares one timer. Previously the caret, the tooltip,
/// the toast and the long press each started their own System.Threading.Timer,
/// and each marshalled itself to the UI thread on its own. On top of that
/// the caret stored its state instead of computing it from time, and
/// a deferred tick that reached the queue after focus was lost
/// turned it back on.
/// </remarks>
internal sealed class FrameClock(Form form) : IDisposable
{
    /// <summary>Cap on the animation step. A frame may not have arrived for
    /// half a second — the window was being dragged by its corner, the
    /// application went to the background. Without the cap the very first
    /// frame after the pause brings every animation to its end, and
    /// a transition the viewer never saw simply collapses.</summary>
    private const double MaxFrameDeltaMs = 100;

    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    private readonly List<IAnimation> _animations = [];

    /// <summary>The same animations as a set: whether one is still running is asked of
    /// every animation on every frame, and a search of the list made a frame of A
    /// animations cost A² comparisons.</summary>
    private readonly HashSet<IAnimation> _live = new(ReferenceEqualityComparer.Instance);

    private readonly List<Wake> _wakes = [];
    private readonly List<Wake> _due = [];

    /// <summary>The element and its ancestors, root last, while <see cref="IsInView"/>
    /// walks them: one list for every question instead of one per question.</summary>
    private readonly List<UIElement> _chain = [];

    private System.Threading.Timer? _timer;
    private TimeSpan _lastFrame;
    private bool _suspended;

    private readonly Lock _locker = new();

    /// <summary>Monotonic time since the form was created.</summary>
    public TimeSpan Now => _stopwatch.Elapsed;

    /// <summary>Whether there is an animation that can be seen. An invisible
    /// one is not advanced, which means no frames are needed for it.</summary>
    private bool HasVisibleAnimation
    {
        get
        {
            foreach (IAnimation animation in _animations)
                if (Runs(animation))
                    return true;

            return false;
        }
    }

    /// <summary>Whether an animation is advanced on this frame and keeps frames coming.</summary>
    /// <remarks>
    /// <para>
    /// An animation in a hidden subtree is neither advanced nor redrawn. We don't remove
    /// it: the page will come back, and the animation must come alive again.
    /// </para>
    /// <para>
    /// An endless one — a spinner, a comet along a border, a scene rendered every
    /// frame — also stands while its element is out of view: scrolled past the edge of
    /// its panel, outside the window, under an opacity of zero. Until 0.21 a Loader in
    /// a row scrolled away kept the window at sixty frames a second, and so did a comet
    /// once started: it starts as its element is drawn, and nothing stopped it after.
    /// </para>
    /// <para>
    /// A finite one runs to its end wherever its element is. A page sliding out of its
    /// host leaves the view on its way, and its completion is what takes it off the
    /// stack: stood still out of view, it would have stayed there for good.
    /// </para>
    /// </remarks>
    private bool Runs(IAnimation animation)
    {
        if (animation.Target is not UIElement element) return true;

        if (!element.IsEffectivelyVisible) return false;

        return animation is not (LoopAnimation or FrameAnimation) || IsInView(element);
    }

    /// <summary>Whether any of the element may be on the screen: the renderer's culling,
    /// done from the root down to the element as the renderer does it.</summary>
    /// <remarks>
    /// The same rules as ElementTreeRenderer's: an ancestor's content area narrows what
    /// is visible, a zero opacity draws nothing, and where offsets no longer add up —
    /// rotation, scale, a content transform of one's own — the subtree counts as
    /// visible, as the renderer draws it whole. Not "was it drawn in the last frame":
    /// with partial redraws an element on the screen isn't drawn in a frame that doesn't
    /// touch it, and an animation stood still for that would never be drawn again.
    /// </remarks>
    private bool IsInView(UIElement element)
    {
        for (UIElement? node = element; node is not null; node = node.Parent)
            _chain.Add(node);

        try
        {
            // the positions mid-transition, as they are drawn: a panel sliding in
            // shows its spinner before it is in its place
            using (UIElement.BeginPresentation())
            {
                var visible = new Rectangle(Point.Empty, form.ClientSize);
                Point origin = Point.Empty;

                for (int i = _chain.Count - 1; i >= 0; i--)
                {
                    UIElement node = _chain[i];

                    if (Math.Clamp(node.Opacity, 0f, 1f) <= 0f) return false;

                    if (!float.IsFinite(node.ActualSize.Width) || !float.IsFinite(node.ActualSize.Height))
                        return false;

                    var placed = new Point(origin.X + node.Position.X, origin.Y + node.Position.Y);

                    if (!node.LocalDirtyBounds.Offset(placed.X, placed.Y).IntersectsWith(visible))
                        return false;

                    if (i == 0) return true;

                    if (node.HasComplexTransform) return true;

                    var position = new Point(placed.X + node.TranslateX, placed.Y + node.TranslateY);

                    switch (node)
                    {
                        case WrapControl wrap:
                            if (wrap.TransformsChild) return true;

                            visible = visible.Intersect(wrap.ClipBounds.Offset(position.X, position.Y));
                            break;

                        case PanelControl panel:
                            visible = visible.Intersect(panel.ClipBounds.Offset(position.X, position.Y));
                            break;

                        // an element whose children the renderer doesn't walk draws them
                        // its own way: where they are is not ours to say
                        default:
                            return true;
                    }

                    origin = position;
                }

                return true;
            }
        }
        finally
        {
            // the list must not keep the elements alive
            _chain.Clear();
        }
    }

    // ===== animations =====

    public void Add(IAnimation animation)
    {
        // one animation per "object + property" pair.
        // The displaced one is removed with its completed invoked, otherwise
        // the state it was supposed to tidy up stays in the middle —
        // this is exactly why PageControl left pages hanging
        for (int i = _animations.Count - 1; i >= 0; i--)
        {
            IAnimation existing = _animations[i];

            if (!ReferenceEquals(existing.Target, animation.Target) ||
                existing.Key != animation.Key)
                continue;

            _animations.RemoveAt(i);
            _live.Remove(existing);

            // without bringing the value to the end: the new animation starts
            // from its own from, and a jump to the end would cause a flicker
            existing.Cancel(applyFinalValue: false);
        }

        _animations.Add(animation);
        _live.Add(animation);

        Review();
    }

    public void Remove(object target, string key)
    {
        for (int i = _animations.Count - 1; i >= 0; i--)
        {
            IAnimation existing = _animations[i];

            if (!ReferenceEquals(existing.Target, target) || existing.Key != key)
                continue;

            _animations.RemoveAt(i);
            _live.Remove(existing);
            existing.Cancel(applyFinalValue: false);
        }

        Review();
    }

    /// <summary>Whether an animation of the target runs under the key.</summary>
    public bool Has(object target, string key)
    {
        foreach (IAnimation existing in _animations)
            if (ReferenceEquals(existing.Target, target) && existing.Key == key)
                return true;

        return false;
    }

    /// <summary>Remove animations whose targets are leaving the tree.</summary>
    public void CancelIn(UIElement root)
    {
        for (int i = _animations.Count - 1; i >= 0; i--)
        {
            if (_animations[i].Target is not UIElement element || !IsInTree(root, element))
                continue;

            IAnimation animation = _animations[i];
            _animations.RemoveAt(i);
            _live.Remove(animation);

            // the target is leaving the tree: there is no need to bring
            // the value to the end — nothing will draw it anymore.
            // Completion is still up to the implementation: Animation<T>
            // calls completed anyway, because it tidies up state, not the picture
            animation.Cancel(applyFinalValue: false);
        }

        Review();
    }

    private static bool IsInTree(UIElement root, UIElement candidate)
    {
        for (UIElement? current = candidate; current is not null; current = current.Parent)
            if (ReferenceEquals(current, root))
                return true;

        return false;
    }

    /// <summary>A frame from the platform.</summary>
    public void Tick()
    {
        lock (_locker) 
        {
            TimeSpan now = _stopwatch.Elapsed;
            double deltaMs = (now - _lastFrame).TotalMilliseconds;
            _lastFrame = now;

            Advance(TimeSpan.FromMilliseconds(Math.Clamp(deltaMs, 0, MaxFrameDeltaMs)));
        }
    }

    /// <summary>Advance animations by the given time. Separate from Tick
    /// for the sake of tests: there time must move on command,
    /// not by the stopwatch.</summary>
    internal void Advance(TimeSpan elapsed)
    {
        bool wholeWindow = false;

        // over a snapshot rather than the live list: Advance calls completed
        // right inside itself, and that may both remove animations and add
        // new ones — a page transition does exactly this. With that going on,
        // the indices drift out from under you. The snapshot is a rented array,
        // not a new one every frame; rented, not one of our own, so that a
        // completed that leads to another Advance gets an array of its own
        int count = _animations.Count;
        IAnimation[] running = ArrayPool<IAnimation>.Shared.Rent(Math.Max(count, 1));
        _animations.CopyTo(running);

        try
        {
            AdvanceAll(running.AsSpan(0, count), elapsed, ref wholeWindow);
        }
        finally
        {
            // the pool must not keep the animations alive
            Array.Clear(running, 0, count);
            ArrayPool<IAnimation>.Shared.Return(running);
        }

        Review();

        if (wholeWindow) form.InvalidateVisual();
    }

    private void AdvanceAll(ReadOnlySpan<IAnimation> running, TimeSpan elapsed, ref bool wholeWindow)
    {
        foreach (IAnimation animation in running)
        {
            // may have been removed by a neighbouring animation's completed
            if (!_live.Contains(animation)) continue;

            // an animation in a hidden subtree is neither advanced nor redrawn.
            // We don't remove it: the page will come back, and the animation
            // must come alive again. PageControl hides pages without detaching
            // them, so Detached cannot be relied on here. An endless one out of
            // view stands the same way, see Runs
            if (!Runs(animation))
                continue;

            // Skip the automatic visual invalidation too on a throttled tick.
            if (animation is FrameAnimation frame && !frame.IsDue(elapsed))
                continue;

            bool alive;

            try
            {
                alive = animation.Advance(elapsed);
            }
            catch (Exception exception) when (App.HasUnhandledExceptionHandler)
            {
                // the failed animation goes: it would fail again on every frame and
                // call the handler sixty times a second, while its neighbours run on
                _animations.Remove(animation);
                _live.Remove(animation);

                if (!App.OfferUnhandledException(exception)) throw;

                continue;
            }

            // redraw the target whether or not the animation survives
            // to the next frame: its last frame must be shown too
            switch (animation.Target)
            {
                // an animation of the form itself — the theme-change ripple,
                // for example — goes beyond the bounds of any single element
                case Form: wholeWindow = true; break;
                case UIElement element: element.InvalidateVisual(); break;
            }

            if (!alive)
            {
                _animations.Remove(animation);
                _live.Remove(animation);
            }
        }
    }

    // ===== frame delivery =====

    /// <summary>Reconsider whether frames are needed right now. Called after
    /// any change in the set of animations and from Form.Invalidate:
    /// visibility is a layout property, and a change of it always
    /// passes through there. And after every frame drawn: a scroll moves
    /// elements into view without a layout pass.</summary>
    public void Review()
    {
        lock (_locker)
        {
            if (form.PlatformWindow?.Frames is not { } frames) return;

            // a window out of sight shows no frame, whatever moves in it: a minimized
            // window used to tick on, and every running animation with it
            if (_suspended || form.IsWindowOutOfSight || !HasVisibleAnimation)
            {
                if (frames.IsRunning) frames.Stop();
                return;
            }

            if (frames.IsRunning) return;

            // an unknown amount of time has passed between stop and start:
            // the first step is counted from this moment, not from a long-gone frame
            _lastFrame = _stopwatch.Elapsed;
            frames.Start(form.FrameIntervalMs);
        }
    }

    /// <summary>The application went to the background. A window minimized or hidden
    /// is the form's own, see Form.IsWindowOutOfSight.</summary>
    public void Suspend()
    {
        _suspended = true;
        form.PlatformWindow?.Frames.Stop();
    }

    public void Resume()
    {
        _suspended = false;
        Review();
    }

    /// <summary>The window is gone: the frame timer lived in it,
    /// and deferred work has nowhere to return to.</summary>
    public void Stop()
    {
        form.PlatformWindow?.Frames.Stop();
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    // ===== deferred work =====

    /// <summary>Run an action on the UI thread after a delay.</summary>
    /// <returns>Cancellation: dispose the result to prevent the call.</returns>
    /// <remarks>
    /// Cancellation and firing are a race: the wake-up may already have gone
    /// into the UI queue by the time it is cancelled. So the invoked code
    /// must check for itself whether it is still relevant, rather than
    /// rely on cancellation.
    /// </remarks>
    public IDisposable Schedule(TimeSpan delay, Action action)
    {
        var wake = new Wake(_stopwatch.Elapsed + delay, action);

        _wakes.Add(wake);
        Rearm();

        return wake;
    }

    private void Rearm()
    {
        TimeSpan? earliest = null;

        for (int i = _wakes.Count - 1; i >= 0; i--)
        {
            Wake wake = _wakes[i];

            if (wake.Action is null)
            {
                _wakes.RemoveAt(i);
                continue;
            }

            if (earliest is null || wake.Due < earliest) earliest = wake.Due;
        }

        if (earliest is null)
        {
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        _timer ??= new System.Threading.Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);

        double delayMs = Math.Max(0, (earliest.Value - _stopwatch.Elapsed).TotalMilliseconds);

        _timer.Change((long)delayMs, Timeout.Infinite);
    }

    // ticks on a pool thread — marshal it, everything after this is on the UI thread
    private void OnTimer(object? state) => form.BeginInvoke(RunDue);

    private void RunDue() => RunDue(_stopwatch.Elapsed);

    internal void RunDue(TimeSpan now)
    {
        // A modal loop can deliver another timer while an outer job is still
        // running. Each invocation owns only the tail it adds to the list.
        int start = _due.Count;

        // first take it off the list, then invoke: a job may schedule
        // a new deferred job — this is exactly how the caret re-arms itself
        for (int i = _wakes.Count - 1; i >= 0; i--)
        {
            Wake wake = _wakes[i];

            if (wake.Action is not null && wake.Due > now) continue;

            _wakes.RemoveAt(i);

            if (wake.Action is not null) _due.Add(wake);
        }

        try
        {
            // each job on its own: one that threw used to take the rest of the batch
            // with it — the finally below cleared them unrun, and a caret or a tooltip
            // due in the same tick never came back
            for (int i = start; i < _due.Count; i++)
            {
                Wake wake = _due[i];
                if (wake.Action is not { } action) continue;
                wake.Dispose();
                App.RunGuarded(action);
            }
        }
        finally
        {
            // An unhandled exception may have skipped some jobs. Their
            // cancellation handles must not keep the callbacks alive either.
            for (int i = start; i < _due.Count; i++) _due[i].Dispose();
            _due.RemoveRange(start, _due.Count - start);
            Rearm();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;

        // Closing the window inside a callback also cancels the rest of the
        // batch. Leave its slots for the active RunDue calls to unwind.
        foreach (Wake wake in _due) wake.Dispose();
        foreach (Wake wake in _wakes) wake.Dispose();
        _wakes.Clear();
        _animations.Clear();
        _live.Clear();
    }

    private sealed class Wake(TimeSpan due, Action action) : IDisposable
    {
        public TimeSpan Due { get; } = due;

        /// <summary>null — the job was cancelled. The nearest Rearm takes it off
        /// the list: removing it from the middle right now would mean fighting
        /// with RunDue, which may be running at this very moment.</summary>
        public Action? Action { get; private set; } = action;

        public void Dispose() => Action = null;
    }
}