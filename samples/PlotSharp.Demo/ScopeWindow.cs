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
    private readonly WaveformView _view = new();
    private readonly TextBlock _status = new(), _span = new();
    private readonly TextBlock _cursor = new() { Name = "CursorReadout", MinHeight = 22, LineHeight = 22, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StringBuilder _readout = new();
    private readonly float[] _values;
    private double? _cursorX;
    private long? _cursorIndex;
    private readonly Action<TimeSpan> _onCursorFrame;
    private bool _cursorFramePending;
    private int _scaleCount = -1;
    private readonly DispatcherTimer _poll = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
    private bool _armed;
    private readonly ComboBox _trigger = new() { Name = "TriggerChannel" };
    private readonly Button _detail;

    public ScopeWindow(SynchronizedWaveformBuffer input)
    {
        _live = input; _values = new float[input.ChannelCount];
        _onCursorFrame = _ =>
        {
            _cursorFramePending = false;
            if (_view.IsCursorMeasurementEnabled) RefreshMeasurement(); else RefreshReadout();
        };
        Title = "PlotSharp · 四通道同步捕获"; Width = 960; Height = 520; MinWidth = 560; MinHeight = 340;
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto") };
        var title = new TextBlock { Text = "PlotSharp   /   四通道波形监视器", FontSize = 22, FontWeight = FontWeight.Medium };
        var commands = new WrapPanel { Margin = new Thickness(0, 10) };
        Add("实时跟随", Live); Add("冻结", Freeze); Add("单次触发 ↑ 1 V", Arm); Add("全览", Overview);
        _detail = Add("放大触发点", Detail); _detail.IsEnabled = false;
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
        channels.Children.Add(new TextBlock { Text = "触发源", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6,0,8,0) });
        _trigger.ItemsSource = Enumerable.Range(1, input.ChannelCount).Select(n => $"CH{n}").ToArray();
        _trigger.SelectedIndex = 0; channels.Children.Add(_trigger);
        layout.Children.Add(title); Put(commands, 1); Put(channels, 2); Put(_view, 3); Put(footer, 4);
        // 单独预留一行：读数出现、消失或变长时，不让底栏换行挤压绘图区。
        Put(_cursor, 5); Put(_measurement, 5); ConfigureMeasurement(channels); Content = layout;
        _view.PropertyChanged += (_, e) =>
        {
            if (e.Property == WaveformView.CursorsProperty) QueueCursorFrame();
            if (e.Property != WaveformView.SourceProperty) return;
            _measureToggle.IsChecked = false;
            _measureToggle.IsEnabled = _view.Source is FrozenWaveformGroup { Available.Count: > 0 };
            _view.KeepFollowingOnWheelZoom = ReferenceEquals(_view.Source, _live);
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
            // 触发判断在写样本时完成。UI 只等完整快照再切换数据源，采集线程无需暂停。
            if (_armed && _live.Capture is { } capture)
            {
                _armed = false; _view.Source = capture; Overview(); _detail.IsEnabled = true;
                long edge = capture.TriggerIndex!.Value;
                capture.TryReadFrame(edge, _values);
                int channel = capture.TriggerChannel!.Value;
                _trigger.IsEnabled = true;
                _status.Text = $"CH{channel + 1} 已触发 · #{edge:N0} · {_values[channel]:F2} V";
            }
            UpdateScale(_view.VisibleWindow.Count);
            if (!_cursorFramePending) RefreshReadout(); // 鼠标静止时，仍读实时窗口中的新样本。
        };
        Opened += (_, _) => _poll.Start();
        Closed += (_, _) => { _poll.Stop(); ClearCursor(); };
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

    private void UpdateScale(int count)
    {
        if (_scaleCount == count) return;
        _scaleCount = count;
        if (count < 2) { _span.Text = "—   0.5 V/格"; return; }
        double ms = 1000.0 * (count - 1) / _live.SampleRate / 10;
        _span.Text = ms < 1 ? $"{ms * 1000:G3} µs/格   0.5 V/格" : $"{ms:G3} ms/格   0.5 V/格";
    }

    private void Live()
    {
        _armed = false; _live.CancelSingle(); _view.Source = _live; _view.SetWindow(null, WindowSize);
        _trigger.IsEnabled = true; _detail.IsEnabled = false; _status.Text = $"实时 · {_live.SampleRate / 1000:G3} kSa/s 模拟信号";
    }
    private void Freeze()
    {
        if (_view.Source != _live) return;
        _trigger.IsEnabled = true;
        var visible = _view.VisibleWindow;
        _armed = false; _live.CancelSingle(); _view.Source = _live.Freeze();
        _view.SetWindow(visible.Start, Math.Max(1, visible.Count)); _status.Text = "已冻结 · 采集继续";
    }
    private void Arm()
    {
        // 窗口共 8192 点 = 边沿前 4096 点 + 触发点 + 边沿后 4095 点，不能两侧都取 4096。
        Live(); _trigger.IsEnabled = false; _live.ArmSingle(_trigger.SelectedIndex, new(1, WindowSize / 2, WindowSize / 2 - 1));
        _armed = true; _status.Text = $"等待 CH{_trigger.SelectedIndex + 1} 上升沿 · 1.00 V";
    }
    private void Overview()
    {
        if (_view.Source is { } s) _view.SetWindow(null, Math.Max(1, s.Available.Count));
    }
    private void Detail()
    {
        if (_view.Source is FrozenWaveformGroup { TriggerIndex: long edge }) _view.SetWindow(edge - 8, 17);
    }
}
