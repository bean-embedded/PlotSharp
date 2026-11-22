namespace PlotSharp.Core;

/// <summary>只为不可变的大数组建立两级摘要。索引记录原始下标，极值相等时保留最早的点。</summary>
internal sealed class StaticXyIndex
{
    internal const int LeafSize = 32;
    private const int GroupSize = 512;
    private readonly XySample[] _samples;
    private readonly Block[] _leaves, _groups;

    // Min 为 -1 表示包含断段或混合缺样，需要下钻；-2 表示整块缺样。
    private readonly record struct Block(int Min, int Max)
    {
        public static readonly Block Mixed = new(-1, -1);
        public static readonly Block Gap = new(-2, -2);
    }

    internal static StaticXyIndex? Create(XySample[] samples) =>
        samples.Length >= 4096 ? new(samples) : null;

    private StaticXyIndex(XySample[] samples)
    {
        _samples = samples;
        _leaves = new Block[samples.Length / LeafSize];
        _groups = new Block[samples.Length / GroupSize];
        for (int i = 0; i < _leaves.Length; i++)
            _leaves[i] = SummarizeLeaf(i * LeafSize);
        const int children = GroupSize / LeafSize;
        for (int i = 0; i < _groups.Length; i++)
        {
            var block = _leaves[i * children];
            for (int j = 1; j < children && block != Block.Mixed; j++)
                block = Combine(block, _leaves[i * children + j]);
            _groups[i] = block;
        }
    }

    private Block SummarizeLeaf(int start)
    {
        var points = _samples.AsSpan(start, LeafSize);
        double low = points[0].Y, high = low;
        bool finite = double.IsFinite(low);
        int min = start, max = start;
        for (int i = 0; i < points.Length; i++)
        {
            ref readonly var p = ref points[i];
            if (double.IsFinite(p.Y) != finite || (finite && p.BreakBefore)) return Block.Mixed;
            if (p.Y < low) { low = p.Y; min = start + i; }
            else if (p.Y > high) { high = p.Y; max = start + i; }
        }
        return finite ? new(min, max) : Block.Gap;
    }

    private Block Combine(Block a, Block b)
    {
        if (a.Min < 0 || b.Min < 0) return a == b ? a : Block.Mixed;
        return new(_samples[a.Min].Y <= _samples[b.Min].Y ? a.Min : b.Min,
                   _samples[a.Max].Y >= _samples[b.Max].Y ? a.Max : b.Max);
    }

    internal int GapLength(int i, int end)
    {
        if (i % GroupSize == 0 && end - i >= GroupSize && _groups[i / GroupSize] == Block.Gap) return GroupSize;
        if (i % LeafSize == 0 && end - i >= LeafSize && _leaves[i / LeafSize] == Block.Gap) return LeafSize;
        return 1;
    }

    // 调用位置已经对齐叶块。X 单调，故末点仍在当前像素列就能证明整个连续块都在该列。
    internal int Fold(int i, int end, AxisRange range, int columns, double column, ref int min, ref int max)
    {
        if (i % GroupSize == 0 && end - i >= GroupSize &&
            Fits(_groups[i / GroupSize], i + GroupSize - 1, range, columns, column))
        {
            Include(_groups[i / GroupSize], ref min, ref max);
            return GroupSize;
        }
        if (end - i >= LeafSize && Fits(_leaves[i / LeafSize], i + LeafSize - 1, range, columns, column))
        {
            Include(_leaves[i / LeafSize], ref min, ref max);
            return LeafSize;
        }
        return 0;
    }

    private bool Fits(Block block, int last, AxisRange range, int columns, double column) =>
        block.Min >= 0 && XyWindow.Column(_samples[last].X, range, columns) == column;

    private void Include(Block block, ref int min, ref int max)
    {
        if (_samples[block.Min].Y < _samples[min].Y) min = block.Min;
        if (_samples[block.Max].Y > _samples[max].Y) max = block.Max;
    }
}
