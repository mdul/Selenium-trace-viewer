using System.Diagnostics;

namespace SeleniumTraceViewer.Capture;

internal class Clock
{
    private static readonly long _startTick = Stopwatch.GetTimestamp();
    private static readonly DateTimeOffset _startWall = DateTimeOffset.UtcNow;

    public static double MonotonicMs()
    {
        var elapsed = Stopwatch.GetTimestamp() - _startTick;
        return elapsed * 1000.0 / Stopwatch.Frequency;
    }

    public static double WallToMonotonicMs(double wallMs) => wallMs - _startWall.ToUnixTimeMilliseconds();

    public static long WallTimeMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static DateTimeOffset UtcNow() => DateTimeOffset.UtcNow;
}
