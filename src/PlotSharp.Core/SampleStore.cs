namespace PlotSharp.Core;

// End 是单调递增的采样序号，_nextSlot 是会绕回 0 的数组下标。两者不能混用。
// 例如容量为 4、从序号 0 开始，写入序号 4 会覆盖槽 0；此时还能读取序号 1 到 4。
internal sealed class SampleStore(int capacity, long origin = 0)
{
    private const int BlockSize = 64;
    private readonly long _origin = origin;
    private readonly float[] _raw = new float[capacity];
    private readonly Block[] _blocks = new Block[(capacity - 1) / BlockSize + 1];
    private int _nextSlot;
    private struct Block { public int Min, Max; public bool HasGap; }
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
        ref var block = ref _blocks[slot / BlockSize];
        // 每块保存极值所在的槽位而非仅保存数值，这样画尖峰时还能还原它出现的时间。
        // 绕回块首就重新统计，不能沿用上一次写到这里时的极值。
        if (slot % BlockSize == 0) block = new Block { Min = slot, Max = slot };
        if (!float.IsFinite(value)) block.HasGap = true;
        else if (value < _raw[block.Min]) block.Min = slot;
        else if (value > _raw[block.Max]) block.Max = slot;
        _nextSlot = slot + 1 == capacity ? 0 : slot + 1;
        End++;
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
            while (i < limit)
            {
                int slot = Slot(i);
                // 快速路径：整块恰好落在本列、数组末尾之前，且块内没有缺口，才可用摘要跳过逐点扫描。
                // 半块直接用摘要可能引入相邻列的尖峰；有缺口时则必须找到断线的确切位置。
                if (slot % BlockSize == 0 && limit - i >= BlockSize && capacity - slot >= BlockSize
                    && !_blocks[slot / BlockSize].HasGap)
                {
                    var block = _blocks[slot / BlockSize];
                    run.Include(i, _raw[slot]);
                    run.Include(i + block.Min - slot, _raw[block.Min]);
                    run.Include(i + block.Max - slot, _raw[block.Max]);
                    run.Include(i + BlockSize - 1, _raw[slot + BlockSize - 1]);
                    i += BlockSize;
                }
                else
                {
                    float v = _raw[slot];
                    if (float.IsFinite(v)) run.Include(i, v);
                    else { run.Flush(output, ref breakLine); breakLine = true; }
                    i++;
                }
            }
            run.Flush(output, ref breakLine);
        }
    }

    private struct Run
    {
        private bool _any;
        private TracePoint _first, _min, _max, _last;
        public void Include(long i, float v)
        {
            var p = new TracePoint(i, v, false);
            if (!_any) { _first = _min = _max = p; _any = true; }
            if (v < _min.Value) _min = p;
            if (v > _max.Value) _max = p;
            _last = p;
        }

        public void Flush(List<TracePoint> output, ref bool breakLine)
        {
            if (!_any) return;
            output.Add(_first with { StartsSegment = breakLine });
            breakLine = false;
            // 依采样顺序输出并去重。若波峰先于波谷出现，固定按“最小值→最大值”连线就会画反。
            var (early, late) = _min.Index <= _max.Index ? (_min, _max) : (_max, _min);
            if (early.Index > _first.Index) output.Add(early);
            if (late.Index > early.Index && late.Index > _first.Index) output.Add(late);
            if (_last.Index > output[^1].Index) output.Add(_last);
            _any = false;
        }
    }
}
