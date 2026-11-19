using System.Diagnostics;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;

// 只用于单窗口 PointerSweep。正式控件和 Demo 不订阅批次，也不因探针请求动画帧。
internal sealed class CompositionProbe(Compositor compositor, bool renderThreadCpu)
{
    private sealed class BatchStamp(int id, long recordQpc)
    {
        public readonly int Id = id;
        public readonly long RecordQpc = recordQpc;
        public long Processed, Rendered;
    }

    private readonly RenderThreadCpuProbe? _cpu = renderThreadCpu ? new() : null;
    private CompositionBatch? _lastBatch;
    private readonly List<BatchStamp> _batches = new(2048);
    private readonly List<RequestState> _requests = new(1024);
    private readonly List<RenderPass> _passes = new(2048);
    private readonly record struct RequestState(long requestQpc, int? batchId, bool? processed, bool? rendered);
    private readonly record struct RenderPass(long endQpc, double durationMs, RenderThreadCpuProbe.Delta? cpu);

    public void OnUiRecord(long now)
    {
        // 12.1.4 的 UpdateCore 已请求当前批，ui.render.time 在它返回后、CommitCore 序列化前同步触发。
        // 只在这里取“已有”的批；在鼠标事件中调用这个 API 可能创建新批，反而会改变所测的调度。
        var batch = compositor.RequestCompositionBatchCommitAsync();
        if (ReferenceEquals(batch, _lastBatch)) return;
        _lastBatch = batch;
        var stamp = new BatchStamp(_batches.Count + 1, now);
        _batches.Add(stamp);
        // 回调仅写一个时钟值，不切回 UI 线程；这是完成通知的观测时刻，不是显示器扫描时刻。
        _ = batch.Processed.ContinueWith(static (_, s) => { Interlocked.Exchange(ref ((BatchStamp)s!).Processed, Stopwatch.GetTimestamp()); },
            stamp, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _ = batch.Rendered.ContinueWith(static (_, s) => { Interlocked.Exchange(ref ((BatchStamp)s!).Rendered, Stopwatch.GetTimestamp()); },
            stamp, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public void OnRequest(long tick) => _requests.Add(new(tick, _lastBatch is null ? null : _batches.Count,
        _lastBatch?.Processed.IsCompleted, _lastBatch?.Rendered.IsCompleted));

    public void OnTargetUpdate() => _cpu?.OnUpdateEnd();

    public void OnRenderPass(double durationMs)
    {
        // 渲染线程写、UI 线程在结束后取快照。该计时不包含创建和释放目标绘图上下文。
        long end = Stopwatch.GetTimestamp();
        var pass = new RenderPass(end, durationMs, _cpu?.OnRenderEnd(end));
        lock (_passes) _passes.Add(pass);
    }

    public object Snapshot()
    {
        static long? Observed(ref long slot)
        {
            long t = Interlocked.Read(ref slot);
            return t == 0 ? null : t;
        }
        lock (_passes)
            return new { requests = _requests.ToArray(), renderPasses = _passes.ToArray(),
                batches = _batches.Select(b => new { id = b.Id, recordQpc = b.RecordQpc,
                    processedObservedQpc = Observed(ref b.Processed), renderedObservedQpc = Observed(ref b.Rendered) }).ToArray() };
    }
}
