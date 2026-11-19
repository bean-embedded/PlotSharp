using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.Demo;

internal sealed partial class ScopeWindow : Window
{
    internal const int WindowSize = 8192;
    private readonly SynchronizedWaveformBuffer _live;
    private readonly WaveformView _view = new() { ShowChannelZeroMarkers = true };
    private readonly TextBlock _status = new() { Name = "ScopeStatus" }, _span = new() { Name = "ActualTimebase", Text = "实际 —" };
    private readonly TextBlock _cursor = new() { Name = "CursorReadout", MinHeight = 22, LineHeight = 22, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StringBuilder _readout = new();
    private readonly float[] _values;
    private double? _cursorX;
    private long? _cursorIndex;
    private readonly Action<TimeSpan> _onCursorFrame;
    private bool _cursorFramePending;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Button _detail;

    public ScopeWindow(SynchronizedWaveformBuffer input)
    {
        _live = input; _values = new float[input.ChannelCount];
        _onCursorFrame = _ =>
        {
            _cursorFramePending = false;
            if (_view.IsCursorMeasurementEnabled) RefreshMeasurement(); else RefreshReadout();
        };
        Title = "PlotSharp · 四通道同步捕获"; Width = 960; Height = 560; MinWidth = 560; MinHeight = 390;
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto,Auto") };
        var title = new TextBlock { Text = "PlotSharp   /   四通道波形监视器", FontSize = 22, FontWeight = FontWeight.Medium };
        var commands = new WrapPanel { Margin = new Thickness(0, 10) };
        Add("实时跟随", Live);
        ToolTip.SetTip(Add("冻结", Freeze), "停止触发并保留当前画面；冻结后可缩放和使用 A/B 游标。");
        Add("全览", Overview);
        _detail = Add("放大触发点", Detail); _detail.IsEnabled = false;
        ConfigureTimebase(commands);
        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var t in new[] { _status, _span }) { t.Margin = new Thickness(0, 0, 16, 0); footer.Children.Add(t); }
        var channels = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        for (int c = 0; c < input.ChannelCount; c++)
        {
            int channel = c;
            var toggle = new CheckBox { Content = $"CH{c + 1}", Foreground = WaveformView.ChannelBrush(c),
                IsChecked = true, Margin = new Thickness(0, 0, 14, 0) };
            toggle.IsCheckedChanged += (_, _) => { _view.SetChannelVisible(channel, toggle.IsChecked == true); InvalidateReadout(); };
            channels.Children.Add(toggle);
        }
        layout.Children.Add(title); Put(commands, 1); Put(BuildTriggerControls(), 2); Put(BuildVerticalControls(), 3);
        Put(channels, 4); Put(_view, 5); Put(footer, 6);
        // 单独预留一行：读数出现、消失或变长时，不让底栏换行挤压绘图区。
        Put(_cursor, 7); Put(_measurement, 7); ConfigureMeasurement(channels); Content = layout;
        _view.PropertyChanged += (_, e) =>
        {
            if (e.Property == WaveformView.CursorsProperty) QueueCursorFrame();
            if (e.Property != WaveformView.SourceProperty) return;
            _measureToggle.IsChecked = false;
            RefreshReviewControls();
            _view.KeepFollowingOnWheelZoom = ReferenceEquals(_view.Source, _live);
            LoadChannelScale();
            InvalidateReadout();
        };
        // 不改默认画质/呈现模式，也不占用绘图区；可以对相同的放大窗口现场做 A/B。
        var markers = new MenuItem { Header = "合批绘制采样点（实验）", ToggleType = MenuItemToggleType.CheckBox };
        markers.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.IsCheckedProperty) _view.BatchSampleMarkers = markers.IsChecked;
        };
        _view.ContextMenu = new ContextMenu { ItemsSource = new[] { markers } };
        Live();
        _view.PointerMoved += (_, e) =>
        {
            // 鼠标报告率可能远高于屏幕刷新率。只保留最后的位置，不在输入回调里争用采集锁或排版文本。
            if (_view.IsCursorMeasurementEnabled) return;
            var point = e.GetPosition(_view);
            if (new Rect(_view.Bounds.Size).Contains(point))
            {
                _cursorX = point.X;
                // 同一屏幕帧前收到再多移动也只申请一次回调；不再等 40 ms 的状态轮询才显示最新读数。
                QueueCursorFrame();
            }
            else ClearCursor(); // 拖动时控件捕获了指针，也可能收到边界外的移动。
        };
        _view.PointerExited += (_, _) => ClearCursor();
        _poll.Tick += (_, _) =>
        {
            UpdateScale();
            PollTrigger();
            if (!_cursorFramePending) RefreshReadout(); // 鼠标静止时，仍读实时窗口中的新样本。
        };
        Opened += (_, _) => _poll.Start();
        Closed += (_, _) => { _poll.Stop(); StopTrigger(); ClearCursor(); };
        return;

        void Put(Control c, int row) { Grid.SetRow(c, row); layout.Children.Add(c); }
        Button Add(string label, Action action)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 2, 8, 2) };
            b.Click += (_, _) => action(); commands.Children.Add(b); return b;
        }
    }

    private void QueueCursorFrame()
    {
        if (_cursorFramePending) return;
        _cursorFramePending = true;
        RequestAnimationFrame(_onCursorFrame);
    }

    private void ClearCursor()
    {
        _cursorX = null; InvalidateReadout();
    }

    private void InvalidateReadout()
    {
        _cursorIndex = null; _cursor.Text = null;
    }

    private void RefreshReadout()
    {
        if (_cursorX is not double x) return;
        // 以已绘制的窗口为准：实时跟随时即使鼠标静止，同一像素也会对应新的原始采样序号。
        if (!_view.TryReadFrameAt(x, _values, out long index))
        {
            _cursorIndex = null; _cursor.Text = "—"; return;
        }
        if (_cursorIndex == index) return; // 切换数据源或显隐通道会先作废缓存。
        _cursorIndex = index;
        _readout.Clear().Append($"#{index:N0}");
        for (int c = 0; c < _values.Length; c++)
        {
            if (!_view.IsChannelVisible(c)) continue;
            _readout.Append($"   CH{c + 1}: ");
            if (float.IsFinite(_values[c])) _readout.Append($"{_values[c]:F3} V");
            else _readout.Append("缺样");
        }
        _cursor.Text = _readout.ToString();
    }

    private void Live()
    {
        StopTrigger();
        FollowTail();
        RefreshTriggerControls();
        RefreshReviewControls();
        _status.Text = $"实时 · {_live.SampleRate / 1000:G3} kSa/s 模拟信号";
    }

    private void FollowTail()
    {
        _view.Source = _live;
        _view.SetWindow(null, WindowSize);
        ApplyTimebase();
    }

    private void Freeze()
    {
        if (_view.Source != _live && !_activeMode.HasValue) return;
        StopTrigger();
        FreezeCurrentView();
        RefreshTriggerControls();
        RefreshReviewControls();
        _status.Text = _view.Source is FrozenWaveformGroup { TriggerIndex: not null } capture
            ? $"已冻结 · {DescribeCapture(capture)}" : "已冻结 · 采集继续";
    }

    private void FreezeCurrentView()
    {
        // 如果屏幕上已是一份触发快照，直接保留它；不能拿采集尾部覆盖用户想看的那一帧。
        if (_view.Source != _live) return;
        var visible = _view.VisibleWindow;
        _view.Source = _live.Freeze();
        if (SelectedTimebase is double preset)
            _view.SetTimebase(preset, visible.Count > 0 ? visible.Start + (visible.Count - 1) / 2 : null);
        else _view.SetWindow(visible.Count > 0 ? visible.Start : null, visible.Count > 0 ? visible.Count : WindowSize);
    }

    private void Overview()
    {
        _timebase.SelectedIndex = 0;
        if (_view.Source is { } s) _view.SetWindow(null, Math.Max(1, s.Available.Count));
    }
    private void Detail()
    {
        if (_view.Source is not FrozenWaveformGroup { TriggerIndex: long edge }) return;
        _timebase.SelectedIndex = 0;
        _view.SetWindow(edge - 8, 17);
    }
}
