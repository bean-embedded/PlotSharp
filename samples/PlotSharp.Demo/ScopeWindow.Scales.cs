using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using PlotSharp.Avalonia;

namespace PlotSharp.Demo;

internal sealed partial class ScopeWindow
{
    private static readonly double[] Timebases = [.00005, .0001, .0002, .0005, .001, .002, .005, .01, .02, .05, .1, .2];
    private static readonly double[] Amplitudes = [.05, .1, .2, .5, 1, 2, 5];
    private static readonly double[] ZeroOffsets = [-2, -1.5, -1, -.5, 0, .5, 1, 1.5, 2];
    private static readonly ChannelScale DefaultScale = new(.5, -1);
    private readonly ComboBox _timebase = new() { Name = "TimebasePreset", MinWidth = 106 };
    private readonly ComboBox _scaleChannel = new() { Name = "ScaleChannel" };
    private readonly ComboBox _amplitude = new() { Name = "AmplitudePreset", MinWidth = 92 };
    private readonly ComboBox _zeroOffset = new() { Name = "ZeroOffsetPreset", MinWidth = 70 };
    private readonly Button _resetScale = new() { Content = "重置本路" };
    private bool _loadingScale;
    private int _scaleCount = -1;

    private double? SelectedTimebase => _timebase.SelectedIndex > 0 ? Timebases[_timebase.SelectedIndex - 1] : null;

    private void ConfigureTimebase(WrapPanel commands)
    {
        _timebase.ItemsSource = new[] { "自由缩放" }.Concat(Timebases.Select(FormatTimebase)).ToArray();
        _timebase.SelectedIndex = 0;
        _timebase.SelectionChanged += (_, _) => ApplyTimebase();
        _view.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            // 滚轮已经改变视口，不能继续显示一个没在用的预设。拖动只移动位置，不清除预设。
            if (e.Handled) _timebase.SelectedIndex = 0;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        commands.Children.Add(ScaleInput("时基", _timebase));
    }

    private Control BuildVerticalControls()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _scaleChannel.ItemsSource = Enumerable.Range(1, _live.ChannelCount).Select(n => $"CH{n}").ToArray();
        _amplitude.ItemsSource = Amplitudes.Select(v => $"{v:G} V/格").ToArray();
        _zeroOffset.ItemsSource = ZeroOffsets.Select(v => $"{v:+0.#;-0.#;0} 格").ToArray();
        _scaleChannel.SelectedIndex = 0;
        row.Children.Add(ScaleInput("垂直通道", _scaleChannel));
        row.Children.Add(ScaleInput("幅度", _amplitude));
        row.Children.Add(ScaleInput("零位", _zeroOffset));
        _resetScale.Margin = new Thickness(0, 2, 0, 2);
        row.Children.Add(_resetScale);
        ToolTip.SetTip(_zeroOffset, "相对绘图区中心：正数向上。图中的彩色编号标出每路的 0 V。");
        _scaleChannel.SelectionChanged += (_, _) => LoadChannelScale();
        _amplitude.SelectionChanged += (_, _) => ApplyChannelScale();
        _zeroOffset.SelectionChanged += (_, _) => ApplyChannelScale();
        _resetScale.Click += (_, _) =>
        {
            _view.SetChannelScale(_scaleChannel.SelectedIndex, null);
            LoadChannelScale();
        };
        return row;
    }

    private static Control ScaleInput(string label, Control input)
    {
        AutomationProperties.SetName(input, label);
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 12, 2) };
        pair.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        pair.Children.Add(input);
        return pair;
    }

    private void LoadChannelScale()
    {
        if (_view.Source is null || _scaleChannel.SelectedIndex < 0) return;
        var scale = _view.GetChannelScale(_scaleChannel.SelectedIndex);
        var effective = scale ?? DefaultScale;
        // 切换编辑通道时只回填显示，不能把控件的逐项更新写回新通道。
        _loadingScale = true;
        _amplitude.SelectedIndex = Array.IndexOf(Amplitudes, effective.UnitsPerDivision);
        _zeroOffset.SelectedIndex = Array.IndexOf(ZeroOffsets, effective.ZeroOffsetDivisions);
        _loadingScale = false;
        _resetScale.IsEnabled = scale.HasValue;
    }

    private void ApplyChannelScale()
    {
        if (_loadingScale || _view.Source is null || _scaleChannel.SelectedIndex < 0 || _amplitude.SelectedIndex < 0 || _zeroOffset.SelectedIndex < 0) return;
        var scale = new ChannelScale(Amplitudes[_amplitude.SelectedIndex], ZeroOffsets[_zeroOffset.SelectedIndex]);
        _view.SetChannelScale(_scaleChannel.SelectedIndex, scale == DefaultScale ? null : scale);
        _resetScale.IsEnabled = scale != DefaultScale;
    }

    private void ApplyTimebase(long? center = null)
    {
        if (SelectedTimebase is double preset) _view.SetTimebase(preset, center);
    }

    private void UpdateScale()
    {
        int count = _view.VisibleWindow.Count;
        if (_scaleCount == count) return;
        // 换源会清空 VisibleWindow，轮询可能先于新画面到达。有数据但尚未投影时保留上一读数；
        // 真正没有数据，或已绘制但只有一个样本时，才显示没有时间跨度。
        if (count == 0 && _view.Source is { Available.Count: > 0 }) return;
        _scaleCount = count;
        _span.Text = count < 2 ? "实际 —" : $"实际 {FormatTimebase((count - 1) / _live.SampleRate / WaveformView.HorizontalDivisions)}";
    }

    private static string FormatTimebase(double seconds) => seconds < .001 ? $"{seconds * 1e6:G3} µs/格"
        : seconds < 1 ? $"{seconds * 1000:G3} ms/格" : $"{seconds:G3} s/格";
}
