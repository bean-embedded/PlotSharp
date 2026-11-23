using PlotSharp.Core;

namespace PlotSharp.Avalonia;

public sealed partial class PlotView
{
    private readonly Dictionary<UniformChannelSource, List<XySample>> _uniformTraces = [];
    private IGrouping<WaveformGroup, UniformChannelSource>[] _uniformGroups = [];

    private readonly Dictionary<UniformChannelSource, RollingEnvelope> _rolling = [];

    private void BindUniformSources(IEnumerable<LineSeries> lines)
    {
        _uniformTraces.Clear();
        _rolling.Clear();
        _uniformGroups = lines.Where(line => line.IsVisible).Select(line => line.Source)
            .OfType<UniformChannelSource>().Distinct().GroupBy(source => source.Group).ToArray();
        foreach (var group in _uniformGroups)
            foreach (var source in group) _uniformTraces.Add(source, []);
    }

    internal void ProjectUniformGroups(AxisRange x, int columns) => ProjectUniformGroups(x, columns, false);

    private void ProjectUniformGroups(AxisRange x, int columns, bool cacheEnvelopes)
    {
        // 离屏 Render 可以直接传入未挂载的控件，这时没有集合变更订阅。
        if (_collection == null) BindUniformSources(Series);
        foreach (var group in _uniformGroups)
        {
            // 同一帧、同一组只持有一把锁。退出后才组装 UI 几何，避免绘制阻塞下一批写入。
            lock (group.Key.ReadGate)
                foreach (var source in group)
                {
                    if (cacheEnvelopes && _rolling.TryGetValue(source, out var cache) && cache.Prepare(source, x, columns)) continue;
                    source.ProjectLocked(x, columns, _uniformTraces[source]);
                }
        }
    }

    internal IReadOnlyList<XySample> UniformTrace(UniformChannelSource source) => _uniformTraces[source];
}
