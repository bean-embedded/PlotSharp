using System.Diagnostics;
using PlotSharp.Core;
using PlotSharp.Samples;

namespace PlotSharp.Demo.Stress;

internal readonly record struct Batch(long Start, long End, long Due, long Ready, long Written);
internal sealed record Feed(long Begin, long Finish, List<Batch> Batches);

// 此处是压测用的模拟设备，不改变普通 Demo 的模拟采集或控件默认配置。
internal sealed class StressFeed
{
    internal const int Rate = 1_000_000, Capacity = 10 * Rate, BatchSize = 20_000, BatchesPerSecond = Rate / BatchSize;
    internal readonly SynchronizedWaveformBuffer Buffer = new(ScopeSignal.Channels, Capacity, Rate);
    private readonly float[] _chunk = new float[BatchSize * ScopeSignal.Channels];
    private long _end;

    internal void Prefill(CancellationToken ct)
    {
        // 分批填满 10 秒历史，不再为初始数据分配另一份 160 MB 的临时数组。
        while (_end < Capacity) { ct.ThrowIfCancellationRequested(); Write(0); }
    }

    internal async Task<Feed> Run(int seconds, CancellationToken ct)
    {
        int count = seconds * BatchesPerSecond;
        var batches = new List<Batch>(count);
        long begin = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            // 用绝对截止时间而不是每次写完再睡 20 ms。落后时不伪造吞吐量：实际耗时和调度滞后都进报告。
            long due = begin + (long)i * Stopwatch.Frequency / BatchesPerSecond;
            await WaitUntil(due, ct).ConfigureAwait(false);
            batches.Add(Write(due));
        }
        await WaitUntil(begin + (long)seconds * Stopwatch.Frequency, ct).ConfigureAwait(false);
        return new(begin, Stopwatch.GetTimestamp(), batches);
    }

    private Batch Write(long due)
    {
        long start = _end;
        ScopeSignal.Fill(_chunk, start, Rate);
        long ready = Stopwatch.GetTimestamp(); // 样本已经生成，尚未等待写锁。
        Buffer.AppendInterleaved(_chunk);
        _end += BatchSize;
        return new(start, _end, due, ready, Stopwatch.GetTimestamp());
    }

    private static async Task WaitUntil(long due, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        while (Stopwatch.GetTimestamp() < due)
            await Task.Delay(Math.Max(1, (int)Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), due).TotalMilliseconds), ct).ConfigureAwait(false);
    }
}
