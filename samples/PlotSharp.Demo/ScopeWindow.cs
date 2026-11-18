using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.Demo;

internal sealed class ScopeWindow : Window
{
    internal const int WindowSize = 8192;
    private readonly WaveformBuffer _live;
    private readonly WaveformView _view = new();
    private readonly TextBlock _status = new(), _cursor = new(), _span = new();
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool _armed;
    private readonly Button _detail;

    public ScopeWindow(WaveformBuffer input)
    {
        _live = input;
        Title = "PlotSharp · 单次捕获"; Width = 960; Height = 520; MinWidth = 560; MinHeight = 340;
        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        var title = new TextBlock { Text = "PlotSharp   /   波形监视器", FontSize = 22, FontWeight = FontWeight.Medium };
        var commands = new WrapPanel { Margin = new Thickness(0, 10) };
        Add("实时跟随", Live); Add("冻结", Freeze); Add("单次触发 ↑ 1 V", Arm); Add("全览", Overview);
        _detail = Add("放大触发点", Detail); _detail.IsEnabled = false;
        var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var t in new[] { _status, _span, _cursor }) { t.Margin = new Thickness(0, 0, 16, 0); footer.Children.Add(t); }
        layout.Children.Add(title); Put(commands, 1); Put(_view, 2); Put(footer, 3); Content = layout;
        Live();
        _view.PointerMoved += (_, e) => _cursor.Text = _view.TryReadAt(e.GetPosition(_view).X, out var i, out var v)
            ? $"#{i:N0}  {v:F3} V" : "—";
        _view.PointerExited += (_, _) => _cursor.Text = "";
        _poll.Tick += (_, _) =>
        {
            // 触发判断在写样本时完成。UI 只等完整快照再切换数据源，采集线程无需暂停。
            if (_armed && _live.Capture is { } capture)
            {
                _armed = false; _view.Source = capture; Overview(); _detail.IsEnabled = true;
                long edge = capture.TriggerIndex!.Value;
                capture.TryRead(edge, out var value);
                _status.Text = $"已触发 · #{edge:N0} · {value:F2} V";
            }
            UpdateScale(_view.VisibleWindow.Count);
        };
        Opened += (_, _) => _poll.Start();
        Closed += (_, _) => _poll.Stop();
        return;

        void Put(Control c, int row) { Grid.SetRow(c, row); layout.Children.Add(c); }
        Button Add(string label, Action action)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 2, 8, 2) };
            b.Click += (_, _) => action(); commands.Children.Add(b); return b;
        }
    }

    private void UpdateScale(int count)
    {
        if (count < 2) { _span.Text = "CH1   —   0.5 V/格"; return; }
        double ms = 1000.0 * (count - 1) / _live.SampleRate / 10;
        _span.Text = ms < 1 ? $"CH1   {ms * 1000:G3} µs/格   0.5 V/格" : $"CH1   {ms:G3} ms/格   0.5 V/格";
    }

    private void Live()
    {
        _armed = false; _live.CancelSingle(); _view.Source = _live; _view.SetWindow(null, WindowSize);
        _detail.IsEnabled = false; _status.Text = $"实时 · {_live.SampleRate / 1000:G3} kSa/s 模拟信号";
    }
    private void Freeze()
    {
        if (_view.Source != _live) return;
        var visible = _view.VisibleWindow;
        _armed = false; _live.CancelSingle(); _view.Source = _live.Freeze();
        _view.SetWindow(visible.Start, Math.Max(1, visible.Count)); _status.Text = "已冻结 · 采集继续";
    }
    private void Arm()
    {
        // 窗口共 8192 点 = 边沿前 4096 点 + 触发点 + 边沿后 4095 点，不能两侧都取 4096。
        Live(); _live.ArmSingle(new(1, WindowSize / 2, WindowSize / 2 - 1));
        _armed = true; _status.Text = "等待上升沿 · 1.00 V";
    }
    private void Overview()
    {
        if (_view.Source is { } s) _view.SetWindow(null, Math.Max(1, s.Available.Count));
    }
    private void Detail()
    {
        if (_view.Source is FrozenWaveform { TriggerIndex: long edge }) _view.SetWindow(edge - 8, 17);
    }
}
