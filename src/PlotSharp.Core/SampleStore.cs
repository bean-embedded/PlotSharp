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
        // 能在同一圈读到整个物理块；查询下面只用单圈内的完整块，因此无需每点更新父块。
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
        for (ushort i = 1; i < values.Length; i++)
        {
            float v = values[i];
            if (float.IsFinite(v) != finite) return Summary.Gap(true);
            if (v < min) { min = v; lo = i; }
            if (v > max) { max = v; hi = i; }
        }
        return finite ? new(min, max, lo, hi) : Summary.Gap(false);
    }

    private Summary SummarizeGroup(int slot)
    {
        var children = _leaves.AsSpan(slot / LeafSize, GroupSize / LeafSize);
        var result = children[0];
        if (result.MinAt == Summary.Mixed) return result;
        for (int i = 1; i < children.Length; i++)
        {
            var child = children[i];
            if (child.MinAt == Summary.Mixed || (child.MinAt == Summary.AllGap) != (result.MinAt == Summary.AllGap))
                return Summary.Gap(true);
            // 严格比较，遇到并列极值保留最早的真实样本；偏移从叶块坐标转成大块坐标。
            if (child.Min < result.Min) result = result with { Min = child.Min, MinAt = (ushort)(i * LeafSize + child.MinAt) };
            if (child.Max > result.Max) result = result with { Max = child.Max, MaxAt = (ushort)(i * LeafSize + child.MaxAt) };
        }
        return result;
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
        for (int col = 0; col < columns; col++)
        {
            // 把窗口切成不重不漏的半开区间。例如 10 个样本分 3 列，边界是 0、3、6、10。
            long i = left + (long)col * length / columns;
            long limit = left + (col + 1L) * length / columns;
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
    }

    private void ProjectSpan(int slot, int end, long origin, ref Run run, List<TracePoint> output, ref bool breakLine)
    {
        while (slot < end)
        {
            // 只跳过完全落在本列内的块。全缺口块可一次断线；混合块必须下降一级，
            // 不能将隔着 NaN 的两个有限值连接，也不能吞掉缺口中间的单点。
            if (slot % LeafSize == 0 && end - slot >= LeafSize)
            {
                int size = LeafSize;
                Summary block;
                if (slot % GroupSize == 0 && end - slot >= GroupSize && _groups[slot / GroupSize].MinAt != Summary.Mixed)
                { size = GroupSize; block = _groups[slot / GroupSize]; }
                else block = _leaves[slot / LeafSize];
                if (block.MinAt != Summary.Mixed)
                {
                    long first = origin + slot;
                    if (block.MinAt == Summary.AllGap) { run.Flush(this, output, ref breakLine); breakLine = true; }
                    else run.Include(first, first + size - 1, first + block.MinAt, block.Min, first + block.MaxAt, block.Max);
                    slot += size;
                    continue;
                }
            }
            float value = _raw[slot];
            long index = origin + slot++;
            if (float.IsFinite(value)) run.Include(index, index, index, value, index, value);
            else { run.Flush(this, output, ref breakLine); breakLine = true; }
        }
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
