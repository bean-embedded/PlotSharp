using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class ProjectionTests
{
    [Fact]
    public void SingleSamplePeakAndBothSidesOfGapSurviveOnePixelProjection()
    {
        var live = new WaveformBuffer(1024, 1);
        var data = new float[1024]; data[403] = -2; data[417] = 17; data[600] = float.NaN; data[601] = 8;
        live.Append(data); var points = new List<TracePoint>(); live.Project(null, 1024, 1, points);
        Assert.Equal(new long[] { 0, 403, 417, 599, 601, 602, 1023 }, points.Select(p => p.Index));
        Assert.Equal(new long[] { 0, 601 }, points.Where(p => p.StartsSegment).Select(p => p.Index));
    }

    [Theory]
    [InlineData(8192, 3)]
    [InlineData(923, 1)]
    [InlineData(1021, 1100)]
    public void IndexedAndFrozenViewsMatchIndependentRawReferenceAfterWraps(int capacity, int maxWidth)
    {
        var rng = new Random(217); var live = new WaveformBuffer(capacity, 1);
        var data = Enumerable.Range(0, capacity * 4 + 19).Select(_ => (float)rng.Next(-90, 91)).ToArray();
        for (int i = 53; i < data.Length; i += 237) data[i] = float.PositiveInfinity;
        live.Append(data);
        foreach (IWaveformSource source in new IWaveformSource[] {live, live.Freeze()})
        for (int trial = 0; trial < 40; trial++)
        {
            int count = rng.Next(1, capacity + 1), width = rng.Next(1, maxWidth + 1);
            long start = rng.Next((int)source.Available.Start, (int)source.Available.End - count + 1);
            AssertMatchesRaw(source, data, start, count, width);
        }
    }

    [Theory]
    [InlineData(16_384, 511)] // 正在覆盖一个已建好索引的大块，还差一点才写完整。
    [InlineData(16_403, 33)]  // 环尾有残块；写指针停在叶块中间。
    public void PartialOverwritesGapsAndTiedExtremaMatchRawAtAllScales(int capacity, int tail)
    {
        var data = new float[3 * capacity + tail];
        Array.Fill(data, -999f, 0, capacity); // 上一圈的极值不能跑进当前窗口。
        for (int i = capacity; i < data.Length; i++)
        {
            int slot = i % capacity;
            data[i] = slot switch
            {
                // 同一个像素列中既有整块缺口，也有夹在非有限值之间的单点。
                >= 512 and < 2048 => slot == 1023 ? 8 : (slot % 3) switch
                    { 0 => float.NaN, 1 => float.NegativeInfinity, _ => float.PositiveInfinity },
                // 相邻叶块并列极值（取最早）；两个相邻像素边界上的尖峰不能串列。
                4095 or 4096 => i / capacity * 200 + slot % 2,
                _ => (slot % 97) - 48 + 100 * (i / capacity)
            };
        }
        var live = new WaveformBuffer(capacity, 1);
        live.Append(data.AsSpan(0, 2 * capacity + tail));
        var frozen = live.Freeze();
        live.Append(data.AsSpan(2 * capacity + tail));
        foreach (IWaveformSource source in new IWaveformSource[] { frozen, live })
        {
            long start = source.Available.Start;
            foreach (int width in new[] { 1, 2, 4, 7, 32, 127 })
                AssertMatchesRaw(source, data, start, capacity, width);
            AssertMatchesRaw(source, data, start - tail + 3072, 2048, 2); // 精确以槽 4096 为两列的分界。
            AssertMatchesRaw(source, data, start + 7, capacity - 73, 11);
            AssertMatchesRaw(source, data, start + 1, 777, 1000);
        }
    }

    [Theory]
    [InlineData(513)]  // 未写满，且写指针刚进入下一组。
    [InlineData(1739)] // 第二圈，写指针落在叶块中间；同一物理块的两端属于不同代。
    [InlineData(3075)] // 非块对齐容量，恰好覆盖完整的三圈。
    public void PartialBlockAnswersMatchRawAcrossTurnsTiesAndGenerations(int written)
    {
        const int capacity = 1025;
        foreach (int shape in Enumerable.Range(0, 6))
        {
            var data = new float[written];
            for (int i = 0; i < written; i++)
            {
                int x = i % capacity, lap = i / capacity;
                float v = shape switch
                {
                    0 => x, 1 => -x, 2 => 17,
                    3 => x == 350 ? 349 : x, // 不严格：部分区间末尾并列时要输出最早的最大值。
                    4 => x % 32,             // 每个叶块严格递增，但跨叶边界下降。
                    _ => x % 512 < 256 ? float.NaN : x == 401 ? float.PositiveInfinity : -x
                };
                // 前一代单调不代表本代也单调。过时摘要若忽略写指针，可能吞掉这个尖峰。
                data[i] = lap % 2 == 1 && x == 12 ? 9000 : v + 2000 * lap;
            }
            var live = new WaveformBuffer(capacity, 1); live.Append(data);
            foreach (IWaveformSource source in new IWaveformSource[] { live, live.Freeze() })
            {
                long start = source.Available.Start; int count = source.Available.Count;
                foreach (int width in new[] { 1, 3, 17, 63, count, count + 1 })
                    AssertMatchesRaw(source, data, start + 3, count - 9, width);
                // 全部落在非对齐块内部，两个端点不足以代表带并列值或折返的片段。
                AssertMatchesRaw(source, data, start + 329, 22, 1);
            }
        }
    }

    [Theory]
    [InlineData(15)]  // 正在覆盖第一片 32 点叶块。
    [InlineData(47)]  // 已完成第一片叶块，但 512 点父组仍是上一圈的。
    public void PreviousGapSummaryCannotHideNewPointsInsidePartiallyWrittenBlock(int tail)
    {
        const int capacity = 1024;
        float[] data = new float[capacity + tail];
        Array.Fill(data, float.NaN, 0, capacity);
        data[capacity + 6] = 11;
        data[capacity + 9] = float.PositiveInfinity;
        var live = new WaveformBuffer(capacity, 1); live.Append(data);
        AssertMatchesRaw(live, data, capacity + 3, 10, 1);
        AssertMatchesRaw(live, data, capacity - 3, tail, 1);
    }

    // 独立真值只看原始数组，不知道索引的分块方式；同时对齐绝对序号、数值和断线标记。
    private static void AssertMatchesRaw(IWaveformSource source, float[] data, long start, int count, int width)
    {
        var expected = new List<TracePoint>(); bool newLine = true;
        int cols = Math.Min(width, count);
        for (int c = 0; c < cols; c++)
        {
            long from = start + (long)c * count / cols, to = start + (c + 1L) * count / cols;
            var run = new List<long>();
            void Flush()
            {
                if (run.Count == 0) return;
                foreach (long i in new[]{run[0],run.MinBy(i => data[i]),run.MaxBy(i => data[i]),run[^1]}.Distinct().Order())
                { expected.Add(new(i, data[i], newLine)); newLine = false; }
                run.Clear();
            }
            for (long i = from; i < to; i++)
                if (float.IsFinite(data[i])) run.Add(i); else { Flush(); newLine = true; }
            Flush();
        }
        var actual = new List<TracePoint>(); Assert.Equal(new(start, count), source.Project(start, count, width, actual));
        Assert.Equal(expected, actual);
    }
}
