using Avalonia;
using Avalonia.Threading;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

public sealed partial class PlotView
{
    /// <summary><see cref="IsFollowing"/> 的 Avalonia 属性标识。</summary>
    public static readonly DirectProperty<PlotView, bool> IsFollowingProperty =
        AvaloniaProperty.RegisterDirect<PlotView, bool>(nameof(IsFollowing), view => view.IsFollowing);
    private ILiveXySource[] _streams = [];
    private RedrawSubscription? _streamRefresh;
    private bool _following;
    private double _followSpan;

    /// <summary>此图当前是否自动跟随可见实时源的最新 X。</summary>
    public bool IsFollowing => _following;

    /// <summary>让本图的 X 右端跟随所有可见实时源中最大的最新坐标，保留当前 Y 范围。</summary>
    public void FollowLatest(double xSpan)
    {
        if (!double.IsFinite(xSpan) || xSpan <= 0) throw new ArgumentOutOfRangeException(nameof(xSpan));
        _followSpan = xSpan;
        SetAndRaise(IsFollowingProperty, ref _following, true);
        // 宿主可在窗口显示前设定视口，此时还没有活动的订阅集合。
        if (_collection == null)
            ApplyLatest(Series.Where(line => line.IsVisible).Select(line => line.Source).OfType<ILiveXySource>().Where(source => source.IsLive).ToArray());
        else UpdateFollow();
    }

    /// <summary>固定本图的视口。数据仍继续接收；需独立保存历史时调用数据源的 CaptureRange。</summary>
    public void PauseFollowing() => SetAndRaise(IsFollowingProperty, ref _following, false);

    private void RebindStreams()
    {
        BindUniformSources(_observed);
        _streamRefresh?.Dispose();
        _streamRefresh = null;
        var streams = _observed.Where(line => line.IsVisible).Select(line => line.Source)
            .OfType<ILiveXySource>().Where(source => source.IsLive).Distinct().ToArray();
        _streams = streams;
        if (streams.Length == 0) return;
        // 一个视图共用一次重绘请求。闭包使用这一代的源集合，旧的在途通知可安全丢弃。
        _streamRefresh = new(
            wake => { foreach (var source in streams) source.Updated += wake; },
            wake => { foreach (var source in streams) source.Updated -= wake; },
            static action => Dispatcher.UIThread.Post(action, DispatcherPriority.Render), RequestStreamRedraw);
        UpdateFollow();
    }

    private void RequestStreamRedraw()
    {
        if (_surface is { } surface) surface.RequestBatch();
        else { UpdateFollow(); InvalidateVisual(); }
    }

    private AxisRange? LatestRange(ReadOnlySpan<ILiveXySource> streams)
    {
        double latest = double.NegativeInfinity;
        foreach (var source in streams)
            if (source.LatestX is double x) latest = Math.Max(latest, x);
        double left = latest - _followSpan;
        return AxisRange.IsValid(left, latest) ? new(left, latest) : null;
    }

    private void UpdateFollow()
    {
        if (_following) ApplyLatest(_streams);
    }

    private void ApplyLatest(ReadOnlySpan<ILiveXySource> streams)
    {
        if (LatestRange(streams) is { } x) Change(new(x, ViewRange.Y), ViewRangeChangeReason.Follow);
    }

    private void BeginStreamRender()
    {
        _streamRefresh?.BeginRender();
        // 重新开放写入唤醒后再排读数，覆盖暂停跟随时落在上一次请求与本次绘制之间的尾批。
        if (_streams.Length > 0) _cursorOverlay?.RequestRead();
        // 上一次调度和实际绘制间仍可能收到最后一批。补一次唤醒，让用户的视口事件在 Render 外执行。
        if (_following && LatestRange(_streams) is { } latest && latest != ViewRange.X) _streamRefresh?.Wake();
    }
}
