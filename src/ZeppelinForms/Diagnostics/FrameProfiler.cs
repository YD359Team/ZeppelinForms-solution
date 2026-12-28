using System.Diagnostics;

namespace ZeppelinForms.Diagnostics;

/// <summary>Timing for one form or canvas on its drawing thread. Assign a
/// separate instance to each target. GPU execution and presentation are excluded.</summary>
public sealed class FrameProfiler
{
    private long _windowStart;
    private int _intervals;

    public long FrameCount { get; private set; }
    public double FramesPerSecond { get; private set; }
    public TimeSpan LastLayoutTime { get; private set; }
    public TimeSpan LastRenderTime { get; private set; }
    public long LastAllocatedBytes { get; private set; }

    public void Reset()
    {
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
