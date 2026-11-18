namespace PlotSharp.Core;

// One owner handles synchronization. Block extrema reference raw slots, not rounded pixel values.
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

    // Caller has validated that the complete interval is retained.
    public SampleStore Copy(SampleWindow window)
    {
        var copy = new SampleStore(Math.Max(1, window.Count), window.Start);
        for (long i = window.Start; i < window.End; i++) copy.Add(_raw[Slot(i)]);
        return copy;
    }

    public SampleWindow Project(long? start, int count, int width, List<TracePoint> output)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentNullException.ThrowIfNull(output);
        output.Clear();
        var available = Available;
        int length = Math.Min(count, available.Count);
        long left = Math.Clamp(start ?? End - length, available.Start, End - length);
        int columns = Math.Min(length, width);
        bool breakLine = true;
        for (int col = 0; col < columns; col++)
        {
            long i = left + (long)col * length / columns;
            long limit = left + (col + 1L) * length / columns;
            var run = new Run();
            while (i < limit)
            {
                int slot = Slot(i);
                // A full *physical* block inside this chronological interval cannot straddle a wrap.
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
        return new(left, length);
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
            var (early, late) = _min.Index <= _max.Index ? (_min, _max) : (_max, _min);
            if (early.Index > _first.Index) output.Add(early);
            if (late.Index > early.Index && late.Index > _first.Index) output.Add(late);
            if (_last.Index > output[^1].Index) output.Add(_last);
            _any = false;
        }
    }
}
