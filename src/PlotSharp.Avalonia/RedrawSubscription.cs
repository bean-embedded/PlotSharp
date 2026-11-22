using System.Diagnostics.Metrics;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

// 每次绑定各有一个门闩。即使旧数据源在解绑前已经取走事件委托，也不能唤醒新视图。
internal sealed class RedrawSubscription : IDisposable
{
    private static readonly Meter Meter = new("PlotSharp.Avalonia.Refresh");
    private static readonly Counter<long> Merged = Meter.CreateCounter<long>("plotsharp.refresh.coalesced");
    private const int Idle = 0, Queued = 1, Requested = 2, Disposed = 3;
    private readonly Action<Action> _unsubscribe;
    private readonly Action<Action> _post;
    private readonly Action _request, _dispatch;
    private int _state;

    public RedrawSubscription(IWaveformUpdateSource source, Action<Action> post, Action request)
        : this(handler => source.SamplesAppended += handler, handler => source.SamplesAppended -= handler, post, request) { }

    public RedrawSubscription(Action<Action> subscribe, Action<Action> unsubscribe, Action<Action> post, Action request)
    {
        _unsubscribe = unsubscribe; _post = post; _request = request;
        _dispatch = Dispatch; // 缓存回调，不为每次唤醒创建闭包。
        subscribe(Wake);
    }

    internal void Wake()
    {
        // 任意写入线程：同一屏还没开始绘制时，再多批次也只占一个 UI 队列项。
        int previous = Interlocked.CompareExchange(ref _state, Queued, Idle);
        if (previous == Idle) _post(_dispatch);
        else if (previous is Queued or Requested && Merged.Enabled) Merged.Add(1);
    }

    // 以下三个入口只从 UI 线程调用。直到 Render 开始才放行下一批，否则隐藏或繁忙的窗口会积累失效请求。
    private void Dispatch()
    {
        if (Interlocked.CompareExchange(ref _state, Requested, Queued) == Queued) _request();
    }

    // 在读取数据之前重新开放通知：本次 Render 中到达、但未被这次投影读到的尾批一定还能唤醒下一帧。
    public void BeginRender() => Interlocked.CompareExchange(ref _state, Idle, Requested);

    public void Dispose()
    {
        Interlocked.Exchange(ref _state, Disposed);
        _unsubscribe(Wake);
    }
}
