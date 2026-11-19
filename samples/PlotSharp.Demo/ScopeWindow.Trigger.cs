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
    private enum TriggerMode { Single, Auto, Normal }
    private TriggerMode? _activeMode;
    private FrozenWaveformGroup? _lastTriggerCapture;
    private bool _waitingForNextTrigger;
    private const double TriggerTimeoutSeconds = 1.5;
    private readonly ComboBox _triggerMode = new() { Name = "TriggerMode", ItemsSource = new[] { "单次", "自动", "正常" }, SelectedIndex = 0 };
    private readonly ComboBox _trigger = new() { Name = "TriggerChannel" };
    private readonly ComboBox _triggerEdge = new() { Name = "TriggerEdge", ItemsSource = new[] { "上升沿", "下降沿" }, SelectedIndex = 0 };
    private readonly TextBox _triggerLevel = new() { Name = "TriggerLevel", Text = "1", Width = 84 };
    private readonly Button _arm = new() { Name = "ArmTrigger", Content = "单次触发" };
    private readonly TextBlock _levelError = new() { Text = "阈值无效", Foreground = Brush.Parse("#FFABAB"), VerticalAlignment = VerticalAlignment.Center };

    private Control BuildTriggerControls()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        _trigger.ItemsSource = Enumerable.Range(1, _live.ChannelCount).Select(n => $"CH{n}").ToArray();
        _trigger.SelectedIndex = 0;
        Add("模式", _triggerMode);
        ToolTip.SetTip(_triggerMode, "单次：捕获一帧并冻结。自动：没触发时滚动预览。正常：只在有效触发后更新画面。");
        Add("触发源", _trigger);
        Add("边沿", _triggerEdge);
        Add("阈值 (V)", _triggerLevel);
        _arm.Margin = new Thickness(0, 2, 10, 2);
        row.Children.Add(_arm); row.Children.Add(_levelError);
        _triggerMode.SelectionChanged += (_, _) => RefreshTriggerControls();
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
        bool idle = !_activeMode.HasValue;
        _triggerMode.IsEnabled = _trigger.IsEnabled = _triggerEdge.IsEnabled = _triggerLevel.IsEnabled = idle;
        _arm.Content = _triggerMode.SelectedIndex == (int)TriggerMode.Single ? "单次触发" : "开始触发";
        _arm.IsEnabled = idle && valid && _triggerMode.SelectedIndex is >= 0 and <= 2
            && _trigger.SelectedIndex >= 0 && _triggerEdge.SelectedIndex is 0 or 1;
    }

    private void RefreshReviewControls()
    {
        bool continuous = _activeMode is TriggerMode.Auto or TriggerMode.Normal;
        // 连续捕获会替换快照；先冻结再平移、放大细节或放置固定绝对序号的 A/B。
        _view.IsHitTestVisible = !continuous;
        _detail.IsEnabled = !continuous && _view.Source is FrozenWaveformGroup { TriggerIndex: not null };
        _measureToggle.IsEnabled = !continuous && _view.Source is FrozenWaveformGroup { Available.Count: > 0 };
    }

    private void Arm()
    {
        if (!_arm.IsEnabled || !TryGetLevel(out float level)) return;
        int channel = _trigger.SelectedIndex;
        var edge = _triggerEdge.SelectedIndex == 0 ? TriggerEdge.Rising : TriggerEdge.Falling;
        // 窗口共 8192 点 = 边沿前 4096 点 + 边沿点 + 边沿后 4095 点。
        int count = Math.Min(WindowSize, _live.Capacity);
        var settings = new SingleTrigger(level, count / 2, count - count / 2 - 1, edge);
        var mode = (TriggerMode)_triggerMode.SelectedIndex;
        _activeMode = mode;
        _lastTriggerCapture = null;
        _waitingForNextTrigger = false;
        _measureToggle.IsChecked = false;
        ClearCursor();
        if (mode == TriggerMode.Normal) FreezeCurrentView(); else FollowTail();
        if (mode == TriggerMode.Single) _live.ArmSingle(channel, settings);
        else
        {
            // 每秒最多复制 20 份完整捕获，防止高频边沿反复复制同一段历史。
            int spacing = (int)Math.Clamp(Math.Ceiling(_live.SampleRate / 20), 1, int.MaxValue);
            _live.ArmContinuous(channel, settings, spacing);
        }
        RefreshTriggerControls();
        RefreshReviewControls();
        _status.Text = mode switch
        {
            TriggerMode.Single => $"等待 CH{channel + 1} {EdgeLabel(edge)} · 阈值 {level:G} V",
            TriggerMode.Auto => "自动 · 等待触发 · 滚动预览",
            _ => "正常 · 等待触发 · 保留当前画面"
        };
    }

    private void PollTrigger()
    {
        if (_activeMode is not TriggerMode mode) return;
        // 先读写入进度、再读捕获，避免已发布的新快照被旧超时判断盖过去。
        long nextSample = mode == TriggerMode.Single ? 0 : _live.Available.End;
        var capture = _live.Capture;
        if (capture is not null && !ReferenceEquals(capture, _lastTriggerCapture))
        {
            _lastTriggerCapture = capture;
            _waitingForNextTrigger = false;
            if (mode == TriggerMode.Single) _activeMode = null;
            _view.Source = capture;
            if (SelectedTimebase.HasValue) ApplyTimebase(capture.TriggerIndex); else Overview();
            RefreshTriggerControls();
            RefreshReviewControls();
            _status.Text = (mode == TriggerMode.Auto ? "自动 · " : mode == TriggerMode.Normal ? "正常 · " : "") + DescribeCapture(capture);
            return;
        }

        // 使用采样序号而不是 UI 轮询次数。没有新样本就继续保留现有画面，不声称又扫了一帧。
        if (mode == TriggerMode.Single || _waitingForNextTrigger || capture is null
            || (nextSample - capture.Available.End) / _live.SampleRate < TriggerTimeoutSeconds) return;
        _waitingForNextTrigger = true;
        if (mode == TriggerMode.Auto)
        {
            FollowTail();
            _status.Text = "自动 · 未锁定 · 滚动预览";
        }
        else _status.Text = "正常 · 等待下一次触发 · 保留上一帧";
    }

    private void StopTrigger()
    {
        _activeMode = null;
        _lastTriggerCapture = null;
        _waitingForNextTrigger = false;
        _live.CancelTrigger();
    }

    private string DescribeCapture(FrozenWaveformGroup capture)
    {
        long edge = capture.TriggerIndex!.Value;
        int channel = capture.TriggerChannel!.Value;
        var settings = capture.TriggerSettings!.Value;
        capture.TryReadFrame(edge, _values);
        // 状态取自快照，而不是可能已编辑过的下一次触发参数。
        return $"CH{channel + 1} {EdgeLabel(settings.Edge)}已触发 · 阈值 {settings.Level:G} V · #{edge:N0} · 样本 {_values[channel]:G} V";
    }

    private static string EdgeLabel(TriggerEdge edge) => edge == TriggerEdge.Rising ? "上升沿" : "下降沿";
}
