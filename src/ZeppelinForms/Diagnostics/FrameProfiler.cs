using System.Diagnostics;
using ZeppelinForms.Drawing;
using ZeppelinForms.Drawing.Primitives;

namespace ZeppelinForms.Diagnostics;

/// <summary>Timing for one form or canvas on its drawing thread. Assign a
/// separate instance to each target. GPU execution and presentation are excluded.</summary>
public sealed class FrameProfiler
{
    private const int Capacity = 120;
    private readonly record struct Entry(float Milliseconds, long Bytes, int Generation);
    private readonly Entry[] _history = new Entry[Capacity];
    private readonly int[] _collections = new int[3];
    private int _next;
    private int _count;
    private long _windowStart;
    private string? _legend;
    private long _legendTime;

    /// <summary>Draw up to 120 completed frames. Cyan shows elapsed CPU time,
    /// green shows allocated bytes and orange markers indicate GC generations.</summary>
    public void DrawPanel(Graphics graphics, Rectangle bounds, Font font)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(font);
        if (bounds.Width < 30 || bounds.Height < 54) return;

        graphics.Save();
        try
        {
            graphics.ClipRect(bounds);
            graphics.FillRectangle(bounds, new Color(238, 18, 24, 35));
            float left = bounds.X + 8;
            float width = bounds.Width - 16;
            float height = (bounds.Height - 36) / 2;
            float mid = bounds.Y + 26 + height;
            float bottom = bounds.Bottom - 6;
            float step = width / Capacity;
            long peak = 1024;
            for (int i = 0; i < _count; i++) peak = Math.Max(peak, _history[i].Bytes);
            long now = Stopwatch.GetTimestamp();
            if (_legend is null || Stopwatch.GetElapsedTime(_legendTime, now).TotalMilliseconds >= 250)
            {
                _legendTime = now;
                _legend = $"{FramesPerSecond:F1} fps   {(LastLayoutTime + LastRenderTime).TotalMilliseconds:F2} ms   {LastAllocatedBytes} B   GC 0/1/2";
            }
            graphics.DrawText(_legend, new Point(left, bounds.Y + 4), Colors.White, font);
            graphics.DrawLine(new Point(left, mid - height / 2), new Point(left + width, mid - height / 2),
                new Color(76, 91, 110), 1);
            for (int i = 0; i < _count; i++)
            {
                Entry entry = _history[(_next - 1 - i + Capacity) % Capacity];
                float x = left + width - (i + 1) * step;
                float ms = height * Math.Min(1, entry.Milliseconds * 0.03f);
                float bytes = height * entry.Bytes / peak;
                if (ms > 0) graphics.FillRectangle(new Rectangle(x, mid - ms, step, ms), Colors.Cyan);
                if (bytes > 0) graphics.FillRectangle(new Rectangle(x, bottom - bytes, step, bytes), Colors.Lime);
                if (entry.Generation >= 0)
                    graphics.FillRectangle(new Rectangle(x, mid, step, 3 + entry.Generation * 4), Colors.DarkOrange);
            }
        }
        finally { graphics.Restore(); }
    }

    private int _intervals;

    public long FrameCount { get; private set; }
    public double FramesPerSecond { get; private set; }
    public TimeSpan LastLayoutTime { get; private set; }
    public TimeSpan LastRenderTime { get; private set; }
    public long LastAllocatedBytes { get; private set; }

    public void Reset()
    {
        _next = _count = 0;
        _legend = null;
        _windowStart = 0;
        _intervals = 0;
        FrameCount = 0;
        FramesPerSecond = 0;
        LastLayoutTime = TimeSpan.Zero;
        LastRenderTime = TimeSpan.Zero;
        LastAllocatedBytes = 0;
    }

    internal readonly struct Sample
    {
        private readonly long _bytes;
        private readonly long _start;

        internal Sample(long bytes)
        {
            _bytes = bytes;
            _start = Stopwatch.GetTimestamp();
        }

        internal void Complete(FrameProfiler profiler, long layoutEnd = 0)
        {
            long end = Stopwatch.GetTimestamp();
            profiler.LastAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - _bytes;
            profiler.LastLayoutTime = layoutEnd == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_start, layoutEnd);
            profiler.LastRenderTime = Stopwatch.GetElapsedTime(layoutEnd == 0 ? _start : layoutEnd, end);
            profiler.Record(end);
        }
    }

    internal static Sample Begin() => new(GC.GetAllocatedBytesForCurrentThread());

    internal void Record(long end)
    {
        int generation = -1;
        for (int i = 0; i <= Math.Min(2, GC.MaxGeneration); i++)
        {
            int count = GC.CollectionCount(i);
            if (FrameCount != 0 && _collections[i] != count) generation = i;
            _collections[i] = count;
        }
        _history[_next] = new Entry((float)(LastLayoutTime + LastRenderTime).TotalMilliseconds,
            LastAllocatedBytes, generation);
        _next = (_next + 1) % Capacity;
        _count = Math.Min(_count + 1, Capacity);
        if (FrameCount++ == 0)
        {
            _windowStart = end;
            return;
        }

        _intervals++;
        double seconds = Stopwatch.GetElapsedTime(_windowStart, end).TotalSeconds;
        if (seconds < 0.5) return;
        FramesPerSecond = _intervals / seconds;
        _windowStart = end;
        _intervals = 0;
    }
}
