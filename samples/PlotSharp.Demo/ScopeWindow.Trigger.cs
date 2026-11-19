using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PlotSharp.Core;

namespace PlotSharp.Demo;

internal sealed partial class ScopeWindow
{
    private bool _armed;
    private readonly ComboBox _trigger = new() { Name = "TriggerChannel" };
    private readonly ComboBox _triggerEdge = new() { Name = "TriggerEdge", ItemsSource = new[] { "上升沿", "下降沿" }, SelectedIndex = 0 };
    private readonly TextBox _triggerLevel = new() { Name = "TriggerLevel", Text = "1", Width = 84 };
    private readonly Button _arm = new() { Content = "单次触发" };
    private readonly TextBlock _levelError = new() { Text = "阈值无效", Foreground = Brush.Parse("#FFABAB"), VerticalAlignment = VerticalAlignment.Center };

    private Control BuildTriggerControls()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _trigger.ItemsSource = Enumerable.Range(1, _live.ChannelCount).Select(n => $"CH{n}").ToArray();
        _trigger.SelectedIndex = 0;
        Add("触发源", _trigger);
        Add("边沿", _triggerEdge);
        Add("阈值 (V)", _triggerLevel);
        _arm.Margin = new Thickness(0, 2, 10, 2);
        row.Children.Add(_arm); row.Children.Add(_levelError);
        _trigger.SelectionChanged += (_, _) => RefreshTriggerControls();
        _triggerEdge.SelectionChanged += (_, _) => RefreshTriggerControls();
        _triggerLevel.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) RefreshTriggerControls(); };
        _arm.Click += (_, _) => Arm();
        return row;

        void Add(string label, Control input)
        {
            AutomationProperties.SetName(input, label);
            var pair = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 12, 2) };
            pair.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            pair.Children.Add(input); row.Children.Add(pair);
        }
    }

    private bool TryGetLevel(out float level) => float.TryParse(_triggerLevel.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out level)
        && float.IsFinite(level);

    private void RefreshTriggerControls()
    {
        bool valid = TryGetLevel(out float level);
        _view.LiveTriggerLevel = valid ? level : null;
        _view.LiveTriggerChannel = _trigger.SelectedIndex;
        _levelError.IsVisible = !valid;
        _trigger.IsEnabled = _triggerEdge.IsEnabled = _triggerLevel.IsEnabled = !_armed;
        _arm.IsEnabled = !_armed && valid && _trigger.SelectedIndex >= 0 && _triggerEdge.SelectedIndex is 0 or 1;
    }

    private void Arm()
    {
        if (!_arm.IsEnabled || !TryGetLevel(out float level)) return;
        int channel = _trigger.SelectedIndex;
        var edge = _triggerEdge.SelectedIndex == 0 ? TriggerEdge.Rising : TriggerEdge.Falling;
        // 窗口共 8192 点 = 边沿前 4096 点 + 触发点 + 边沿后 4095 点，不能两侧都取 4096。
        int count = Math.Min(WindowSize, _live.Capacity);
        Live();
        _live.ArmSingle(channel, new(level, count / 2, count - count / 2 - 1, edge));
        _armed = true;
        RefreshTriggerControls();
        _status.Text = $"等待 CH{channel + 1} {EdgeLabel(edge)} · 阈值 {level:G} V";
    }

    private void ShowCapture(FrozenWaveformGroup capture)
    {
        _armed = false; _view.Source = capture; _detail.IsEnabled = true;
        RefreshTriggerControls();
        long edge = capture.TriggerIndex!.Value;
        if (SelectedTimebase.HasValue) ApplyTimebase(edge); else Overview();
        int channel = capture.TriggerChannel!.Value;
        var settings = capture.TriggerSettings!.Value;
        capture.TryReadFrame(edge, _values);
        // 捕获状态取自快照而非编辑框。用户可以准备下一次触发，不会改掉这份记录的阈值。
        _status.Text = $"CH{channel + 1} {EdgeLabel(settings.Edge)}已触发 · 阈值 {settings.Level:G} V · #{edge:N0} · 样本 {_values[channel]:G} V";
    }

    private static string EdgeLabel(TriggerEdge edge) => edge == TriggerEdge.Rising ? "上升沿" : "下降沿";
}
