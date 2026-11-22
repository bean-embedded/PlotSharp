using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.SerialMonitor;

internal sealed partial class MonitorWindow : Window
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
    private CancellationTokenSource? _stop;
    private Task? _reader;
    private Window? _liveDetail;
    private readonly Button _openDetail = new() { Content = "实时副图" };
    private readonly Button _capture = new() { Content = "截取窗口" };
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
        var commands = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        commands.Children.Add(_connect);
        commands.Children.Add(_pause);
        var fit = new Button { Content = "全览" };
        commands.Children.Add(fit);
        _connect.Click += (_, _) => { if (_stop != null) Disconnect(); else Connect(); };
        _pause.Click += (_, _) => { if (_plot.IsFollowing) _plot.PauseFollowing(); else _plot.FollowLatest(6); };
        fit.Click += (_, _) => _plot.FitToData();
        _openDetail.Click += (_, _) => OpenInspection(snapshot: false);
        _capture.Click += (_, _) => OpenInspection(snapshot: true);
        commands.Children.Add(_openDetail);
        commands.Children.Add(_capture);
        AddChannel("CH1 正弦", Brushes.Turquoise);
        AddChannel("CH2 余弦", Brushes.Gold);
        AddChannel("CH3 脉冲", Brushes.Plum);
        foreach (var command in commands.Children) command.Margin = new Thickness(0, 2, 8, 2);
        Put(commands, 1);
        _plot.XAxis.Title = "设备时间 (s)";
        _plot.YAxis.Title = "电压 (V)";
        _plot.ViewRangeChanged += (_, _) => ReadCursor();
        _plot.PropertyChanged += (_, e) => { if (e.Property == PlotView.IsFollowingProperty) UpdateState(); };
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
        _timer.Tick += (_, _) => RefreshStatus();
        Opened += (_, _) => Connect();
        Closed += (_, _) => Disconnect();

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
        var session = _port = new();
        _stop = new();
        var token = _stop.Token;
        for (int i = 0; i < SimulatedPort.ChannelCount; i++) _plot.Series[i].Source = session.Channel(i);
        _plot.SetViewRange(new(new(-6, 0), new(0, 3)));
        _plot.FollowLatest(6);
        _reader = Task.Run(() => session.RunAsync(token));
        RefreshStatus();
        UpdateState();
        _timer.Start();
    }

    private void Disconnect()
    {
        if (_stop == null) return;
        _timer.Stop();
        _stop.Cancel();
        // 后台任务只解帧和批写，不等待 UI。等最后一批结束，再读取最终计数或开始下一会话。
        _reader!.GetAwaiter().GetResult();
        _stop.Dispose();
        _stop = null;
        _reader = null;
        _plot.PauseFollowing();
        _liveDetail?.Close();
        RefreshStatus();
        UpdateState();
    }

    private void RefreshStatus()
    {
        var status = _port.Status;
        long evicted = _plot.Series.Sum(line => (line.Source as StreamingXySource)?.GetStatistics().EvictedCount ?? 0);
        _rx.Text = $"RX  {status.Bytes:N0} B    ·    {status.Frames:N0} 帧    ·    历史覆盖 {evicted:N0} 点";
        _last.Text = $"末帧   {status.LastLine}";
        ReadCursor();
    }

    private void UpdateState()
    {
        bool connected = _stop != null;
        _state.Text = !connected ? "模拟设备 · 已断开" : _plot.IsFollowing ? "模拟设备 · 实时接收" : "模拟设备 · 接收中 / 浏览历史";
        _connect.Content = connected ? "断开模拟设备" : "连接模拟设备";
        _pause.Content = _plot.IsFollowing ? "暂停跟随" : "恢复跟随";
        _pause.IsEnabled = _openDetail.IsEnabled = connected;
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
