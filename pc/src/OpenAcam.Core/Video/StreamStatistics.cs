using System.Diagnostics;

namespace OpenAcam.Core.Video;

public readonly record struct StatisticsSnapshot(
    double ReceivedFps,
    double DecodedFps,
    double MegabitsPerSecond,
    double AverageDecodeMs,
    long DroppedFrames);

/// <summary>Thread-safe stream counters; <see cref="TakeSnapshot"/> returns rates since the previous call.</summary>
public sealed class StreamStatistics
{
    private readonly Lock gate = new();
    private long received;
    private long decoded;
    private long bytes;
    private long decodeTicks;
    private long dropped;
    private long windowStart = Stopwatch.GetTimestamp();

    public void OnReceived(int byteCount)
    {
        lock (gate)
        {
            received++;
            bytes += byteCount;
        }
    }

    public void OnDecoded(long elapsedTicks)
    {
        lock (gate)
        {
            decoded++;
            decodeTicks += elapsedTicks;
        }
    }

    public void OnDropped()
    {
        lock (gate) dropped++;
    }

    public StatisticsSnapshot TakeSnapshot()
    {
        lock (gate)
        {
            var now = Stopwatch.GetTimestamp();
            var seconds = Math.Max(Stopwatch.GetElapsedTime(windowStart, now).TotalSeconds, 1e-3);
            var snapshot = new StatisticsSnapshot(
                ReceivedFps: received / seconds,
                DecodedFps: decoded / seconds,
                MegabitsPerSecond: bytes * 8 / seconds / 1_000_000,
                AverageDecodeMs: decoded == 0 ? 0 : decodeTicks * 1000.0 / decoded / Stopwatch.Frequency,
                DroppedFrames: dropped);
            received = decoded = bytes = decodeTicks = dropped = 0;
            windowStart = now;
            return snapshot;
        }
    }
}
