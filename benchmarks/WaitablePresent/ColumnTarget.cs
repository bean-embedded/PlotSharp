using PlotSharp.Core;

namespace PlotSharp.WaitablePresent;

// 仅供普通窗口提交实验。列边界按绝对样本序号确定，两种提交方式共用同一份峰值数据。
internal sealed class ColumnTarget(SynchronizedWaveformBuffer group, nint presenter, bool scroll, int batchHz)
{
    internal const int Width = 1920, Height = 1080;
    private readonly uint[] _pixels = new uint[Width * Height];
    private readonly List<TracePoint>[] _channels = [new(4), new(4), new(4), new(4)];
    private long _previousEnd;

    internal readonly record struct Update(int Shift, int Rebuilt, int Copied);

    internal Update Draw(long end)
    {
        long last = (end - 1) * Width / group.Capacity;
        long left = last + 1 - Width;
        // 上次可能只写了一个时间列的前半段。从第一份新样本所属列开始重新计算。
        long firstDirty = Math.Max(left, _previousEnd * Width / group.Capacity);
        int rebuilt = checked((int)(last + 1 - firstDirty));
        int shift = _previousEnd == 0 ? 0 : checked((int)(last - (_previousEnd - 1) * Width / group.Capacity));
        int copied = scroll ? rebuilt : Width;
        Array.Fill(_pixels, 0xff181c22u, 0, rebuilt * Height);
        for (int x = 0; x < rebuilt; x++)
        {
            long start = FirstSample(firstDirty + x);
            long limit = Math.Min(end, FirstSample(firstDirty + x + 1));
            int count = checked((int)(limit - start));
            var actual = group.ProjectChannels(start, count, 1, _channels);
            if (actual.Start != start || actual.Count != count) throw new InvalidOperationException("Column samples expired");
            long batch = Math.Max(0, ((limit - group.Capacity) * batchHz + (long)group.SampleRate - 1) / (long)group.SampleRate);
            uint colour = (uint)(0x080808 + ((batch & 15) << 4) + ((batch & 240) << 8) + ((batch & 3840) << 12));
            for (int c = 0; c < _channels.Length; c++)
            {
                // 各连续段单独绘制，缺样区间不连接。色标直接写在 CH1、CH2 的峰值包络上。
                uint rgb = c switch { 0 => colour, 1 => 0xffffff ^ colour, 2 => 0x35cdb1, _ => 0xffad42 };
                var points = _channels[c];
                for (int i = 0; i < points.Count;)
                {
                    int top = ToY(points[i++].Value), bottom = top;
                    while (i < points.Count && !points[i].StartsSegment)
                    {
                        int y = ToY(points[i++].Value);
                        top = Math.Min(top, y); bottom = Math.Max(bottom, y);
                    }
                    for (int y = top; y <= bottom; y++) _pixels[y * rebuilt + x] = 0xff000000 | rgb;
                }
            }
        }
        int slot = (int)(firstDirty % Width), first = Math.Min(rebuilt, Width - slot);
        Native.upload_columns(presenter, slot, first, Height, _pixels, rebuilt * sizeof(uint), 0);
        if (first < rebuilt) Native.upload_columns(presenter, 0, rebuilt - first, Height, _pixels, rebuilt * sizeof(uint), first);
        int x0 = Width - copied;
        slot = (int)((left + x0) % Width); first = Math.Min(copied, Width - slot);
        Native.copy_columns(presenter, slot, first, Height, x0);
        if (first < copied) Native.copy_columns(presenter, 0, copied - first, Height, x0 + first);
        _previousEnd = end;
        return new(shift, rebuilt, copied);
    }

    private long FirstSample(long column) => (column * group.Capacity + Width - 1) / Width;
    internal static int ToY(float value) => Math.Clamp((int)Math.Round((5.0 - value) * Height / 7), 0, Height - 1);
}
