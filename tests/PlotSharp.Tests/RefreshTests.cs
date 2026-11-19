using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class RefreshTests
{
    [Fact]
    public void BurstQueuesOnceUntilRenderAndDisposingCancelsAnInFlightWake()
    {
        var source = new WaveformBuffer(32, 1);
        var queue = new ConcurrentQueue<Action>(); int requests = 0;
        var subscription = new RedrawSubscription(source, queue.Enqueue, () => requests++);
        Parallel.For(0, 500, _ => source.Append([1]));
        var dispatch = Assert.Single(queue); queue.Clear();
        subscription.BeginRender(); // 无关的布局提前绘制，不能消耗尚未执行的投递。
        dispatch(); Assert.Equal(1, requests);
        source.Append([2]); Assert.Empty(queue); // 已失效但未开始取点：本帧能读到最新批次。
        subscription.BeginRender();
        source.Append([3]); dispatch = Assert.Single(queue); queue.Clear();
        subscription.Dispose(); dispatch(); // 解绑后旧回调不得唤醒新数据源。
        source.Append([4]); Assert.Empty(queue); Assert.Equal(1, requests);
    }

    [Fact]
    public void OnlyCommittedNonEmptyGroupsNotifyAndAllChannelsAreReadable()
    {
        var source = new SynchronizedWaveformBuffer(2, 8, 1);
        int count = 0;
        source.SamplesAppended += () =>
        {
            count++;
            var pair = new float[2]; Assert.True(source.TryReadFrame(1, pair)); Assert.Equal(new float[] { 3, 4 }, pair);
        };
        source.AppendInterleaved([]);
        Assert.Throws<ArgumentException>(() => source.AppendInterleaved([1]));
        Assert.Equal(0, count);
        source.AppendInterleaved([1, 2, 3, 4]); Assert.Equal(1, count);
    }

    [AvaloniaFact]
    public void ViewBindsOnlyWhileAttachedAndSwitchingSourcesRemovesOldListener()
    {
        var first = new CountingSource(); var second = new CountingSource();
        var view = new WaveformView { Source = first };
        Assert.Equal(0, first.Listeners);
        var window = new Window { Content = view };
        try
        {
            window.Show(); Assert.Equal(1, first.Listeners);
            first.Notify(); // 回调尚在队列中时切换。
            view.Source = second; Assert.Equal(0, first.Listeners); Assert.Equal(1, second.Listeners);
            window.Content = null; Assert.Equal(0, second.Listeners);
            window.Content = view; Assert.Equal(1, second.Listeners);
            view.Source = new WaveformBuffer(8, 1).Freeze(); Assert.Equal(0, second.Listeners);
        }
        finally { window.Close(); }
    }

    private sealed class CountingSource : IWaveformUpdateSource
    {
        private Action? _changed;
        public int Listeners => _changed?.GetInvocationList().Length ?? 0;
        public event Action? SamplesAppended { add => _changed += value; remove => _changed -= value; }
        public void Notify() => _changed?.Invoke();
        public SampleWindow Available => default;
        public double SampleRate => 1;
        public bool TryRead(long index, out float value) { value = default; return false; }
        public SampleWindow Project(long? start, int count, int pixelWidth, List<TracePoint> destination)
        { destination.Clear(); return default; }
    }
}
