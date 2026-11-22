namespace PlotSharp.Core;

// End 是单调递增的采样序号，_nextSlot 是会绕回 0 的数组下标。两者不能混用。
// 例如容量为 4、从序号 0 开始，写入序号 4 会覆盖槽 0；此时还能读取序号 1 到 4。
internal sealed class SampleStore(int capacity, long origin = 0)
{
    private const int LeafSize = 32, GroupSize = LeafSize * 16;
    private readonly long _origin = origin;
    private readonly float[] _raw = new float[capacity];
    // 只为完整的物理块建索引。环形数组末尾不足一块的样本始终查原始值。
    private readonly Summary[] _leaves = new Summary[capacity / LeafSize];
    private readonly Summary[] _groups = new Summary[capacity / GroupSize];
    private int _nextSlot;
    // 极值保存块内偏移和原始 float：读摘要时不用再跳到大数组查数值。
    private readonly record struct Summary(float Min, float Max, ushort MinAt, ushort MaxAt)
    {
        // 块内最大偏移不超过 511；用一个高位标记整块严格单调，不增加数组大小。
        internal const ushort Strict = 1 << 15;
        internal int MaxOffset => MaxAt & ~Strict;
        internal bool IsStrict => (MaxAt & Strict) != 0;
        internal const ushort Mixed = ushort.MaxValue, AllGap = ushort.MaxValue - 1;
        internal static Summary Gap(bool mixed) => new(0, 0, mixed ? Mixed : AllGap, 0);
    }
    public long End { get; private set; } = origin;
    public SampleWindow Available
    {
        get
        {
            int count = (int)Math.Min(End - _origin, capacity);
            return new(End - count, count);
        }
    }
    private int Slot(long index) => (int)((index - _origin) % capacity);

    public void Add(float value)
    {
        int slot = _nextSlot;
        _raw[slot] = value;
        int end = slot + 1;
        // 只有写完最后一个样本才发布块摘要。在旧摘要被部分覆盖期间，没有合法的时间窗口
        // 能在同一圈读到整个物理块；查询半块前另行检查写指针，因此无需每点更新父块。
        if (end % LeafSize == 0)
        {
            _leaves[end / LeafSize - 1] = SummarizeLeaf(end - LeafSize);
            if (end % GroupSize == 0) _groups[end / GroupSize - 1] = SummarizeGroup(end - GroupSize);
        }
        _nextSlot = slot + 1 == capacity ? 0 : slot + 1;
        End++;
    }

    private Summary SummarizeLeaf(int slot)
    {
        var values = _raw.AsSpan(slot, LeafSize);
        float min = values[0], max = min;
        bool finite = float.IsFinite(min);
        ushort lo = 0, hi = 0;
        // 复用极值比较：31 次更新中，只有每次都刷新最大（或最小）值才可能得分 +31（或 -31）。
        // 并列或中途折返都不会被误判为严格单调，无须再逐点比较相邻样本。
        int directionScore = 0;
        for (ushort i = 1; i < values.Length; i++)
        {
            float v = values[i];
            if (float.IsFinite(v) != finite) return Summary.Gap(true);
            if (v < min) { min = v; lo = i; directionScore--; }
            else if (v > max) { max = v; hi = i; directionScore++; }
        }
        bool strict = Math.Abs(directionScore) == LeafSize - 1;
        return finite ? new(min, max, lo, (ushort)(hi | (strict ? Summary.Strict : 0))) : Summary.Gap(false);
    }

    private Summary SummarizeGroup(int slot)
    {
        var children = _leaves.AsSpan(slot / LeafSize, GroupSize / LeafSize);
        var result = children[0];
        if (result.MinAt == Summary.Mixed) return result;
        bool rising = result.IsStrict && result.MinAt == 0, falling = result.IsStrict && result.MaxOffset == 0;
        result = result with { MaxAt = (ushort)result.MaxOffset };
        for (int i = 1; i < children.Length; i++)
        {
            var child = children[i];
            if (child.MinAt == Summary.Mixed || (child.MinAt == Summary.AllGap) != (result.MinAt == Summary.AllGap))
                return Summary.Gap(true);
            rising &= child.IsStrict && child.MinAt == 0 && child.Min > result.Max;
            falling &= child.IsStrict && child.MaxOffset == 0 && child.Max < result.Min;
            // 严格比较，遇到并列极值保留最早的真实样本；偏移从叶块坐标转成大块坐标。
            if (child.Min < result.Min) result = result with { Min = child.Min, MinAt = (ushort)(i * LeafSize + child.MinAt) };
            if (child.Max > result.Max) result = result with { Max = child.Max, MaxAt = (ushort)(i * LeafSize + child.MaxOffset) };
        }
        return rising || falling ? result with { MaxAt = (ushort)(result.MaxAt | Summary.Strict) } : result;
    }

    public bool TryRead(long index, out float value)
    {
        if (index >= Available.Start && index < End) { value = _raw[Slot(index)]; return true; }
        value = default;
        return false;
    }

    // 调用方已保证整个窗口仍在历史中。副本从 window.Start 编号，冻结后游标仍能读原序号。
    public SampleStore Copy(SampleWindow window)
    {
        var copy = new SampleStore(Math.Max(1, window.Count), window.Start);
        for (long i = window.Start; i < window.End; i++) copy.Add(_raw[Slot(i)]);
        return copy;
    }

    public SampleWindow Project(long? start, int count, int width, List<TracePoint> output)
    {
        var window = ResolveWindow(start, count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentNullException.ThrowIfNull(output);
        ProjectWindow(window, width, output);
        return window;
    }

    public SampleWindow ResolveWindow(long? start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        int length = Math.Min(count, Available.Count);
        return new(Math.Clamp(start ?? End - length, Available.Start, End - length), length);
    }

    // 成组查询只确定一次窗口。调用方保证原始数据在所有通道查询结束前不被覆盖。
    public void ProjectWindow(SampleWindow window, int width, List<TracePoint> output)
    {
        output.Clear();
        var (left, length) = window;
        int columns = Math.Min(length, width);
        bool breakLine = true;
        if (columns == length && length > 0)
        {
            // 放大到每列最多一个样本：直接遍历一圈，既不查摘要，也不再逐列计算极值。
            int slot = Slot(left);
            for (int j = 0; j < length; j++)
            {
                float value = _raw[slot];
                if (++slot == capacity) slot = 0;
                if (!float.IsFinite(value)) { breakLine = true; continue; }
                output.Add(new(left + j, value, breakLine));
                breakLine = false;
            }
            return;
        }
        for (int col = 0; col < columns; col++)
        {
            // 把窗口切成不重不漏的半开区间。例如 10 个样本分 3 列，边界是 0、3、6、10。
            long i = left + (long)col * length / columns;
            long limit = left + (col + 1L) * length / columns;
            ProjectColumn(i, limit, output, ref breakLine);
        }
    }

    // 同步 XY 适配器按真实秒坐标切列，复用相同的跨环尾、缺样和极值处理。
    internal void ProjectColumn(long i, long limit, List<TracePoint> output, ref bool breakLine)
    {
        var run = new Run();
        int slot = Slot(i);
        // 一列最多跨一次环尾。先切成物理上连续的片段，热循环不再逐点做长整数取模。
        while (i < limit)
        {
            int count = (int)Math.Min(limit - i, capacity - slot);
            ProjectSpan(slot, slot + count, i - slot, ref run, output, ref breakLine);
            i += count;
            slot = 0;
        }
        run.Flush(this, output, ref breakLine);
    }

    private void ProjectSpan(int slot, int end, long origin, ref Run run, List<TracePoint> output, ref bool breakLine)
    {
        while (slot < end)
        {
            // 优先看整组；即使像素边界只切到半组，严格单调 / 常值 / 全缺口片段也有精确答案。
            // 写指针落在块内部时，旧摘要可能横跨两代数据：这种半块绝不能查摘要。
            int groupEnd = slot + Math.Min(end - slot, GroupSize - slot % GroupSize);
            if (!TryIncludeBlock(_groups, slot / GroupSize, GroupSize, slot, groupEnd, origin, ref run, output, ref breakLine))
            {
                // 随机噪声常要下钻；只尝试一次父组，不在每个叶块重复检查同一个失败摘要。
                while (slot < groupEnd)
                {
                    int leafEnd = slot + Math.Min(groupEnd - slot, LeafSize - slot % LeafSize);
                    if (!TryIncludeBlock(_leaves, slot / LeafSize, LeafSize, slot, leafEnd, origin, ref run, output, ref breakLine))
                    {
                        do
                        {
                            float value = _raw[slot];
                            long index = origin + slot++;
                            if (float.IsFinite(value)) run.Include(index, index, index, value, index, value);
                            else { run.Flush(this, output, ref breakLine); breakLine = true; }
                        } while (slot < leafEnd);
                    }
                    slot = leafEnd;
                }
            }
            slot = groupEnd;
        }
    }

    private bool TryIncludeBlock(Summary[] blocks, int blockIndex, int size, int slot, int limit, long origin,
        ref Run run, List<TracePoint> output, ref bool breakLine)
    {
        if (blockIndex >= blocks.Length) return false; // 环尾不足一个完整块。
        int start = blockIndex * size, stop = start + size;
        var block = blocks[blockIndex];
        if (block.MinAt == Summary.Mixed || (start < _nextSlot && _nextSlot < stop)) return false;
        long first = origin + slot, last = origin + limit - 1;
        if (block.MinAt == Summary.AllGap) { run.Flush(this, output, ref breakLine); breakLine = true; }
        else if (slot == start && limit == stop)
            run.Include(first, last, first + block.MinAt, block.Min, first + block.MaxOffset, block.Max);
        else if (block.Min == block.Max || block.IsStrict)
        {
            // 平台取最早并列极值。严格递增/递减才允许用两个端点，含局部平台的普通块继续下钻。
            float left = _raw[slot], right = _raw[limit - 1];
            run.Include(first, last, left <= right ? first : last, left <= right ? left : right,
                left >= right ? first : last, left >= right ? left : right);
        }
        else return false;
        return true;
    }

    private struct Run
    {
        private bool _any;
        private long _first, _last;
        private TracePoint _min, _max;

        // 首末只存序号，到 Flush 才各读一次原始值；不为每个中间块回查首末样本。
        public void Include(long first, long last, long minAt, float min, long maxAt, float max)
        {
            if (!_any || min < _min.Value) _min = new(minAt, min, false);
            if (!_any || max > _max.Value) _max = new(maxAt, max, false);
            if (!_any) { _first = first; _any = true; }
            _last = last;
        }

        public void Flush(SampleStore store, List<TracePoint> output, ref bool breakLine)
        {
            if (!_any) return;
            output.Add(new(_first, store._raw[store.Slot(_first)], breakLine));
            breakLine = false;
            // 依采样顺序输出并去重。若波峰先于波谷出现，固定按“最小值→最大值”连线就会画反。
            var (early, late) = _min.Index <= _max.Index ? (_min, _max) : (_max, _min);
            if (early.Index > _first) output.Add(early);
            if (late.Index > early.Index && late.Index > _first) output.Add(late);
            if (_last > output[^1].Index) output.Add(new(_last, store._raw[store.Slot(_last)], false));
            _any = false;
        }
    }
}
