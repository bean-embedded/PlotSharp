using PlotSharp.Core;
using Xunit;

namespace PlotSharp.Tests;

public sealed class StaticXyIndexTests
{
    [Theory]
    [InlineData(4095)]
    [InlineData(4096)]
    [InlineData(8193)]
    public void MatchesRawScanAtColumnBlockAndSegmentBoundaries(int count)
    {
        var random = new Random(31415);
        var points = new XySample[count];
        double x = -100;
        for (int i = 0; i < count; i++)
        {
            // 连续重复 X、并列极值、单样本极值、整组缺样，及落在块边界的显式断段。
            if (i % 7 != 0 && i is not (>= 1024 and < 1536)) x += random.Next(1, 6);
            double y = i switch
            {
                >= 2048 and < 3072 => double.NaN,
                32 or 511 or 1535 => 13,
                64 or 513 or 1537 => -15,
                768 => double.PositiveInfinity,
                _ => random.Next(7)
            };
            points[i] = new(x, y, i is 31 or 512 or 1024 or 1731 or 3072);
        }

        var source = new StaticXySource(points);
        var scan = new XyWindow(points, 0, count);
        var indexed = new List<XySample>();
        var expected = new List<XySample>();
        foreach (int width in new[] { 1, 2, 31, 512, 1920, count + 1 })
        {
            Check(new(points[0].X - 20, points[^1].X + 20), width);
            Check(new(points[511].X, points[1536].X), width);
            Check(new(points[2048].X, points[3071].X), width);
            for (int j = 0; j < 12; j++)
            {
                int start = random.Next(count - 1);
                double left = points[start].X + .25;
                double right = Math.Max(left + .5, points[random.Next(start, count)].X);
                Check(new(left, right), width);
            }
        }
        void Check(AxisRange range, int width)
        {
            scan.Project(range, width, expected);
            source.Project(range, width, indexed);
            Assert.Equal<XySample>(expected, indexed);
        }
    }

    [Fact]
    public void FoldKeepsTheFirstTiedExtremaInOriginalOrder()
    {
        var points = Enumerable.Range(0, 8192).Select(i => new XySample(i,
            i is 512 or 4096 ? 9 : i is 1024 or 2048 ? -9 : 1)).ToArray();
        var source = new StaticXySource(points);
        var output = new List<XySample>();
        source.Project(new(-1, 8192), 1, output);
        Assert.Equal<XySample>([points[0] with { BreakBefore = true }, points[512], points[1024], points[^1]], output);
    }
}
