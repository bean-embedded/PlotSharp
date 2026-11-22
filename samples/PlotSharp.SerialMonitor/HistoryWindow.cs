using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PlotSharp.Avalonia;
using PlotSharp.Core;

namespace PlotSharp.SerialMonitor;

internal sealed class HistoryWindow : Window
{
    public HistoryWindow()
    {
        Title = "PlotSharp · 历史区间回看";
        Width = 1040;
        Height = 760;
        MinWidth = 720;
        MinHeight = 530;
        var overview = new PlotView { IsXRangeSelectionEnabled = true, Name = "Overview" };
        var detail = new PlotView { Name = "Detail", IsSampleCursorEnabled = true };
        overview.YAxis.Title = "总览 · 幅值 (V)";
        detail.YAxis.Title = "细节 · 幅值 (V)";
        detail.XAxis.Title = "时间 (s)";
        var record = CreateRecording();
        for (int channel = 0; channel < record.ChannelCount; channel++)
        {
            var source = UniformChannelSource.FromChannel(record, channel);
            overview.Series.Add(new(source) { UsePeakEnvelope = true });
            detail.Series.Add(new(source) { Name = $"CH{channel + 1}", UsePeakEnvelope = true });
        }
        var full = new PlotViewport(new(0, 10), new(-.6, 4));
        overview.SetViewRange(full);
        var readout = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        overview.XRangeSelected += (_, e) => detail.SetXRange(e.Range);
        detail.ViewRangeChanged += (_, e) =>
        {
            overview.SelectedXRange = e.Current.X;
            readout.Text = $"细节  {e.Current.X.Min:G8} – {e.Current.X.Max:G8} s";
        };
        detail.SetViewRange(new(new(4.9, 5.1), full.Y));

        var mode = new CheckBox { Content = "峰值包络", IsChecked = true };
        mode.IsCheckedChanged += (_, _) =>
        {
            foreach (var line in overview.Series.Concat(detail.Series)) line.UsePeakEnvelope = mode.IsChecked == true;
        };
        var spike = new Button { Content = "查看 5 s 尖峰" };
        spike.Click += (_, _) => detail.SetViewRange(new(new(4.99997, 5.00003), new(2.85, 3.95)));
        var reset = new Button { Content = "全览" };
        reset.Click += (_, _) => { overview.SetViewRange(full); detail.SetViewRange(full); };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { mode, spike, reset, readout } };
        var hint = new TextBlock { Text = "总览图上按住 Shift + 左键拖选时间段，Esc 取消。细节图可滚轮缩放、拖动平移。" };
        var samples = new TextBlock { Name = "SampleReadout", Text = SampleReadoutText.Hint, TextWrapping = TextWrapping.Wrap };
        detail.PropertyChanged += (_, e) =>
        {
            if (e.Property == PlotView.SampleCursorProperty) samples.Text = SampleReadoutText.Format(detail.SampleCursor);
        };
        var grid = new Grid { Margin = new Thickness(14), RowDefinitions = new("Auto,Auto,2*,3*,Auto"), RowSpacing = 6 };
        Grid.SetRow(hint, 1); Grid.SetRow(overview, 2); Grid.SetRow(detail, 3); Grid.SetRow(samples, 4);
        grid.Children.Add(toolbar); grid.Children.Add(hint); grid.Children.Add(overview); grid.Children.Add(detail); grid.Children.Add(samples);
        Content = grid;
    }

    private static SynchronizedWaveformBuffer CreateRecording()
    {
        const int rate = 1_000_000, batch = 20_000, count = 10 * rate, channels = 4;
        var group = new SynchronizedWaveformBuffer(channels, count, rate);
        var carrier = new double[channels, batch];
        var block = new float[batch * channels];
        for (int c = 0; c < channels; c++)
            for (int i = 0; i < batch; i++) carrier[c, i] = Math.Sin(2 * Math.PI * (20 + 8 * c) * i / batch);
        for (int n = 0; n < count / batch; n++)
        {
            for (int c = 0; c < channels; c++)
            {
                double amplitude = .28 + .14 * Math.Cos(2 * Math.PI * n / 125 + c);
                for (int i = 0; i < batch; i++)
                    block[channels * i + c] = c == 2 && n is >= 325 and < 350 ? float.NaN : (float)(3 - c + amplitude * carrier[c, i]);
            }
            // CH1 在 5 秒处有单样本尖峰，CH3 在 6.5–7 秒之间缺样。
            if (n * batch == 5 * rate) block[0] = 3.85f;
            group.AppendInterleaved(block);
        }
        return group;
    }
}
