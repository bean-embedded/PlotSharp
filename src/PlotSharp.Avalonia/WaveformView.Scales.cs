using System.Globalization;
using Avalonia;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Avalonia;

/// <summary>通道的显示刻度。零位相对绘图区中心以格计，正数向上；两项都不改变原始样本。</summary>
public readonly record struct ChannelScale(double UnitsPerDivision, double ZeroOffsetDivisions);

public sealed partial class WaveformView
{
    /// <summary>时基横向分格数。</summary>
    public const int HorizontalDivisions = 10;
    /// <summary>幅度纵向分格数。</summary>
    public const int VerticalDivisions = 6;

    /// <summary><see cref="ShowChannelZeroMarkers"/> 的 Avalonia 属性标识。</summary>
    public static readonly StyledProperty<bool> ShowChannelZeroMarkersProperty =
        AvaloniaProperty.Register<WaveformView, bool>(nameof(ShowChannelZeroMarkers));

    /// <summary>为每个可见通道标出范围内的零位，不依赖网格和独立刻度。默认关闭。</summary>
    public bool ShowChannelZeroMarkers { get => GetValue(ShowChannelZeroMarkersProperty); set => SetValue(ShowChannelZeroMarkersProperty, value); }

    private ChannelScale?[] _channelScales = [];
    private FormattedText?[] _zeroLabels = [];

    /// <summary>设置每格秒数，按采样率取最接近的整数采样间隔；数据不足时可见窗口会更短。
    /// 跟随中的实时源仍跟随尾部；查看历史时以当前窗口中央为锚点，也可指定绝对样本序号。</summary>
    public void SetTimebase(double secondsPerDivision, long? center = null)
    {
        if (!double.IsFinite(secondsPerDivision) || secondsPerDivision <= 0)
            throw new ArgumentOutOfRangeException(nameof(secondsPerDivision));
        if (Source is not { } source) return;
        // N 个采样间隔对应 N+1 个样本。网格 10 格、20 kSa/s、1 ms/格恰好需要 201 点。
        int intervals = (int)Math.Clamp(Math.Round(secondsPerDivision * source.SampleRate * HorizontalDivisions), 1, int.MaxValue - 1);
        if (center is null && (_left.HasValue || source is FrozenWaveform or FrozenWaveformGroup))
        {
            var window = VisibleWindow.Count > 0 ? VisibleWindow : source.Available;
            if (window.Count > 0) center = window.Start + (window.Count - 1) / 2;
        }
        long half = intervals / 2;
        long? start = center is long index ? Math.Max(index, long.MinValue + half) - half : null;
        SetWindow(start, intervals + 1);
    }

    /// <summary>读取指定通道（从 0 起）的独立刻度。null 表示继承 SetVerticalRange 设定的公共范围。</summary>
    public ChannelScale? GetChannelScale(int channel) => _channelScales[channel];

    /// <summary>仅修改指定通道的显示。零位限定在 ±3 格；传 null 恢复公共范围。</summary>
    public void SetChannelScale(int channel, ChannelScale? scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, _channelScales.Length);
        if (scale is { } s && (!(s.UnitsPerDivision > 0) || !double.IsFinite(s.UnitsPerDivision * VerticalDivisions)
            || !double.IsFinite(s.ZeroOffsetDivisions) || Math.Abs(s.ZeroOffsetDivisions) > VerticalDivisions / 2.0))
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (_channelScales[channel] == scale) return;
        _channelScales[channel] = scale;
        InvalidateVisual();
    }

    private readonly record struct VerticalMap(double Min, double Max)
    {
        public double Y(double value, double height) => (Max - value) / (Max - Min) * height;
    }

    private VerticalMap MapFor(int channel)
    {
        if (_channelScales[channel] is not { } s) return new(_yMin, _yMax);
        // 零位上移 1 格，意味着零电压上方少 1 格、下方多 1 格。触发电平和轨迹用同一映射。
        double half = VerticalDivisions / 2.0;
        return new((-half - s.ZeroOffsetDivisions) * s.UnitsPerDivision, (half - s.ZeroOffsetDivisions) * s.UnitsPerDivision);
    }

    private bool HasVisibleIndependentScale()
    {
        for (int c = 0; c < _visible.Length; c++)
            if (_visible[c] is not null && _channelScales[c].HasValue) return true;
        return false;
    }

    private void DrawChannelZeros(DrawingContext context, Size size)
    {
        const double tagWidth = 18, tagHeight = 16;
        // 每路固定一列标签，零位相同也不会把前一个通道的标签盖住。
        for (int c = 0; c < _visible.Length; c++)
        {
            if (_visible[c] is null) continue;
            var map = MapFor(c);
            if (map.Min > 0 || map.Max < 0) continue;
            double x = 2 + c * (tagWidth + 2);
            if (x + tagWidth > size.Width) break;
            double y = Math.Clamp(map.Y(0, size.Height) - tagHeight / 2, 0, Math.Max(0, size.Height - tagHeight));
            var tag = new Rect(x, y, tagWidth, tagHeight);
            context.DrawRectangle(ChannelBrush(c), null, tag);
            var label = _zeroLabels[c] ??= Label((c + 1).ToString(CultureInfo.InvariantCulture));
            context.DrawText(label, new(tag.Center.X - label.Width / 2, tag.Center.Y - label.Height / 2));
        }
    }
}
