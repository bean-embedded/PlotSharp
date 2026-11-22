using System.Globalization;
using System.Text;
using System.Runtime.InteropServices;
using PlotSharp.Core;

namespace PlotSharp.SerialMonitor;

/// <summary>模拟设备的 ASCII 行为 channel,time,value。生成端和解帧端只通过字节块交换数据。</summary>
internal sealed class SimulatedPort
{
    internal const int ChannelCount = 3;
    private const int Capacity = 600;
    // 解析线程复用这些小批次，Append 返回后即可 Clear；界面只持有各通道的长期数据源。
    private readonly List<XySample>[] _batch = [new(), new(), new()];
    private readonly StreamingXySource[] _channels = [new(Capacity), new(Capacity), new(Capacity)];
    public StreamingXySource Channel(int channel) => _channels[channel];
    private readonly StringBuilder _pending = new();
    private long _tick;
    private bool _discardLine;
    private long _bytes, _frames;
    private string _lastLine = "";
    internal sealed record RxStatus(long Bytes, long Frames, string LastLine);
    private RxStatus _status = new(0, 0, "");
    public RxStatus Status => Volatile.Read(ref _status);

    public async Task RunAsync(CancellationToken stop)
    {
        using var clock = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            do { Advance(); } while (await clock.WaitForNextTickAsync(stop).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public void Advance()
    {
        // 每次推进 100 ms 设备时间，三路分别以 100、50、25 Hz 发帧。
        var packet = new StringBuilder();
        for (int n = 0; n < 10; n++, _tick++)
        {
            double t = _tick / 100d;
            Emit(0, 1.8 + .75 * Math.Sin(t * 2.1));
            if (_tick % 2 == 0) Emit(1, 1.15 + .35 * Math.Cos(t * 3.5));
            if (_tick % 4 == 0) Emit(2, _tick % 160 < 40 ? .7 : .2);
            void Emit(int channel, double value) => packet.Append(CultureInfo.InvariantCulture, $"{channel + 1},{t:F2},{value:F3}\n");
        }
        var bytes = Encoding.ASCII.GetBytes(packet.ToString());
        // 切分与帧边界无关，一块可能含半帧或多帧。
        for (int i = 0; i < bytes.Length; i += 23) DecodeBytes(bytes.AsSpan(i, Math.Min(23, bytes.Length - i)));
        PublishBatch();
    }

    internal void Receive(ReadOnlySpan<byte> bytes)
    {
        DecodeBytes(bytes);
        PublishBatch();
    }

    private void PublishBatch()
    {
        for (int i = 0; i < ChannelCount; i++)
        {
            _channels[i].Append(CollectionsMarshal.AsSpan(_batch[i]));
            _batch[i].Clear();
        }
        Volatile.Write(ref _status, new(_bytes, _frames, _lastLine));
    }

    private void DecodeBytes(ReadOnlySpan<byte> bytes)
    {
        _bytes += bytes.Length;
        foreach (byte value in bytes)
        {
            if (value == '\n')
            {
                if (!_discardLine) Decode(_pending.ToString());
                _pending.Clear();
                _discardLine = false;
            }
            else if (!_discardLine)
            {
                if (_pending.Length == 96) _discardLine = true;
                else _pending.Append((char)value);
            }
        }
    }

    private void Decode(string line)
    {
        var fields = line.Split(',');
        var culture = CultureInfo.InvariantCulture;
        if (fields.Length != 3 || !int.TryParse(fields[0], NumberStyles.None, culture, out int id) || id is < 1 or > ChannelCount ||
            !double.TryParse(fields[1], NumberStyles.Float, culture, out double x) || !double.IsFinite(x) ||
            !double.TryParse(fields[2], NumberStyles.Float, culture, out double y) || !double.IsFinite(y)) return;
        if (x < _lastX[id - 1]) return;
        _lastX[id - 1] = x;
        _batch[id - 1].Add(new(x, y));
        _lastLine = line;
        _frames++;
    }

    private readonly double[] _lastX = [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity];
}
