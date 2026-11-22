using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.SerialMonitor;

internal sealed class MonitorWindow : Window
{
    private readonly PlotView _plot = new();
    private readonly Button _connect = new() { Name = "Connect" };
    private readonly Button _pause = new() { Name = "Pause" };
    private readonly TextBlock _state = new();
    private readonly TextBlock _rx = new() { Name = "RxCounters" };
    private readonly TextBlock _last = new();
    private readonly TextBlock _readout = new() { Name = "SampleReadout" };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private SimulatedPort _port = new();
    private bool _connected, _paused;
    private Point? _cursor;

    public MonitorWindow()
    {
        Title = "PlotSharp · 模拟串口监视器";
        Width = 940; Height = 550; MinWidth = 680; MinHeight = 410;
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"), Margin = new Thickness(18) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var heading = new TextBlock { Text = "串口监视器", FontSize = 23, FontWeight = FontWeight.SemiBold };
        DockPanel.SetDock(heading, Dock.Left); header.Children.Add(heading);
        _state.HorizontalAlignment = HorizontalAlignment.Right;
        _state.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_state);
        Put(header, 0);
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10) };
        commands.Children.Add(_connect);
        commands.Children.Add(_pause);
        var fit = new Button { Content = "全览" };
        commands.Children.Add(fit);
        _connect.Click += (_, _) => { if (_connected) Disconnect(); else Connect(); };
        _pause.Click += (_, _) => { _paused = !_paused; if (!_paused) RefreshPlot(); UpdateState(); };
        fit.Click += (_, _) => { if (_connected) _paused = true; _plot.FitToData(); UpdateState(); };
        AddChannel("CH1 正弦", Brushes.Turquoise);
        AddChannel("CH2 余弦", Brushes.Gold);
        AddChannel("CH3 脉冲", Brushes.Plum);
        Put(commands, 1);
        _plot.XAxis.Title = "设备时间 (s)";
        _plot.YAxis.Title = "电压 (V)";
        _plot.ViewRangeChanged += (_, e) =>
        {
            if (_connected && e.Reason == ViewRangeChangeReason.Interaction) { _paused = true; UpdateState(); }
            ReadCursor();
        };
        _plot.PointerMoved += (_, e) => { _cursor = e.GetPosition(_plot); ReadCursor(); };
        _plot.PointerExited += (_, _) => { _cursor = null; ReadCursor(); };
        Put(_plot, 2);
        _readout.Margin = new Thickness(0, 9, 0, 8);
        Put(_readout, 3);
        var footer = new DockPanel();
        DockPanel.SetDock(_rx, Dock.Left); footer.Children.Add(_rx);
        _last.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(_last); Put(footer, 4);
        Content = layout;
        _timer.Tick += (_, _) => Step();
        Opened += (_, _) => Connect();
        Closed += (_, _) => _timer.Stop();

        void Put(Control control, int row) { Grid.SetRow(control, row); layout.Children.Add(control); }
        void AddChannel(string name, IBrush color)
        {
            var line = new LineSeries { Name = name, Stroke = color };
            _plot.Series.Add(line);
            var check = new CheckBox { Content = name, Foreground = color, IsChecked = true };
            check.IsCheckedChanged += (_, _) => { line.IsVisible = check.IsChecked == true; ReadCursor(); };
            commands.Children.Add(check);
        }
    }

    private void Connect()
    {
        _port = new();
        _connected = true; _paused = false;
        Step(); UpdateState();
        _timer.Start();
    }
    private void Disconnect()
    {
        _timer.Stop();
        _connected = false; _paused = false;
        UpdateState();
    }
    internal void Step()
    {
        if (!_connected) return;
        _port.Advance();
        if (!_paused) RefreshPlot();
        _rx.Text = $"RX  {_port.Bytes:N0} B    ·    {_port.Frames:N0} 帧";
        _last.Text = $"末帧   {_port.LastLine}";
    }
    private void RefreshPlot()
    {
        // S1 宿主按批替换三份有界的只读快照，暂停时保留现有引用，接收计数继续增长。
        for (int i = 0; i < SimulatedPort.ChannelCount; i++) _plot.Series[i].Source = _port.Snapshot(i);
        double end = Math.Max(6, _port.Time);
        _plot.SetViewRange(new(new(end - 6, end), new(0, 3)));
        ReadCursor();
    }
    private void UpdateState()
    {
        _state.Text = !_connected ? "模拟设备 · 已断开" : _paused ? "模拟设备 · 接收中 / 画面暂停" : "模拟设备 · 实时接收";
        _connect.Content = _connected ? "断开模拟设备" : "连接模拟设备";
        _pause.Content = _paused ? "恢复跟随" : "暂停画面";
        _pause.IsEnabled = _connected;
    }
    private void ReadCursor()
    {
        if (_cursor is not Point pos || !_plot.TryGetDataPosition(pos, out double x, out _))
        {
            _readout.Text = "滚轮缩放 · 拖动平移 · 指向曲线读取原始样本";
            return;
        }
        _readout.Text = string.Join("     ", _plot.Series.Where(line => line.IsVisible).Select(line =>
            line.Source?.TryGetNearestSample(x, out var p) == true ? $"{line.Name}   {p.X:F2} s / {p.Y:F3} V" : $"{line.Name}   —"));
    }
}
