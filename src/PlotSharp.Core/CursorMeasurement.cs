namespace PlotSharp.Core;

/// <summary>快照上的两个绝对采样序号；null 表示该游标尚未放置。A、B 可重合或交叉。</summary>
public readonly record struct SampleCursors(long? A, long? B);

/// <summary>当前通道的原始读数。差值均为 B − A；null 表示无法测量，而非零。</summary>
public readonly record struct CursorMeasurement(float? ValueA, float? ValueB, double? DeltaSeconds)
{
    /// <summary>B 减去 A 的原始幅值差；任一值缺失时为空。</summary>
    public double? DeltaValue => (double?)ValueB - ValueA;

    /// <summary>时间间隔绝对值的倒数。只有 A、B 跨越一个周期时，才等于信号频率。</summary>
    public double? ReciprocalHz => DeltaSeconds is double dt && dt != 0 ? 1 / Math.Abs(dt) : null;

    internal static CursorMeasurement Read(SampleStore store, double rate, SampleCursors cursors)
    {
        // TryRead 成功但值为 NaN/∞ 表示该时刻存在、该通道缺样：此时仍能量时间，不能量电压差。
        float a = default, b = default;
        bool hasA = cursors.A is long ia && store.TryRead(ia, out a);
        bool hasB = cursors.B is long ib && store.TryRead(ib, out b);
        // 先将两个整数序号相减，再除以采样率，长时间采集时也不会因浮点舍入丢掉一个采样间隔。
        return new(hasA && float.IsFinite(a) ? a : null, hasB && float.IsFinite(b) ? b : null,
            hasA && hasB ? (cursors.B - cursors.A) / rate : null);
    }
}
