using PlotSharp.Core;

namespace PlotSharp.Demo;

internal static class SimulatedAcquisition
{
    private const int Rate = 20_000, SpikePeriod = 2 * Rate;

    public static ScopeWindow CreateWindow()
    {
        var buffer = new WaveformBuffer(4 * Rate, Rate);
        var window = new ScopeWindow(buffer);
        var stop = new CancellationTokenSource();
        Task producer = Task.CompletedTask;
        window.Opened += (_, _) => producer = Task.Run(() => Produce(buffer, stop.Token));
        window.Closed += async (_, _) =>
        {
            stop.Cancel();
            try { await producer; } finally { stop.Dispose(); }
        };
        return window;
    }

    private static async Task Produce(WaveformBuffer target, CancellationToken ct)
    {
        // 每 20 ms 提交 400 个样本，模拟 20 kSa/s 的设备。用绝对序号生成信号，批次边界不打断相位。
        var chunk = new float[400]; long index = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                for (int i = 0; i < chunk.Length; i++, index++)
                    chunk[i] = index % SpikePeriod == Rate ? 1.8f :
                        (float)(0.10 + 0.42 * Math.Sin(index * (2 * Math.PI * 8 / Rate)) + 0.06 * Math.Sin(index * (2 * Math.PI * 75 / Rate)));
                target.Append(chunk);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
