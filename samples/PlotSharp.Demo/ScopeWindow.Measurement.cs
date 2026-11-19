using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PlotSharp.Core;

namespace PlotSharp.Demo;

internal sealed partial class ScopeWindow
{
    private readonly CheckBox _measureToggle = new() { Content = "A/B 双游标", Margin = new Thickness(16, 0, 8, 0) };
    private readonly ComboBox _measureChannel = new() { Name = "MeasurementChannel", IsVisible = false };
    private readonly TextBlock _measurement = new() { Name = "MeasurementReadout", IsVisible = false, LineHeight = 22, MinHeight = 44 };

    private void ConfigureMeasurement(WrapPanel channels)
    {
        ToolTip.SetTip(_measureToggle, "冻结或单次触发后，依次点击波形放置 A、B。自动或正常模式请先冻结。取消勾选可清除游标。");
        var caption = new TextBlock { Text = "测量通道", IsVisible = false, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 8, 0) };
        channels.Children.Add(_measureToggle); channels.Children.Add(caption); channels.Children.Add(_measureChannel);
        _measureChannel.ItemsSource = Enumerable.Range(1, _live.ChannelCount).Select(n => $"CH{n}").ToArray();
        _measureChannel.SelectedIndex = 0;
        _measureChannel.SelectionChanged += (_, _) => RefreshMeasurement();
        _measureToggle.IsCheckedChanged += (_, _) =>
        {
            bool enabled = _measureToggle.IsChecked == true;
            _view.IsCursorMeasurementEnabled = enabled;
            _measurement.IsVisible = _measureChannel.IsVisible = caption.IsVisible = enabled;
            _cursor.IsVisible = !enabled;
            ClearCursor();
            RefreshMeasurement();
        };
    }

    private void RefreshMeasurement()
    {
        if (!_view.IsCursorMeasurementEnabled || _view.Source is not FrozenWaveformGroup snapshot || _measureChannel.SelectedIndex < 0) return;
        var cursors = _view.Cursors;
        var m = snapshot.Measure(cursors, _measureChannel.SelectedIndex);
        static string Reading(long? index, float? value) => index.HasValue ? $"#{index:N0}: {Unit(value, "V")}" : "未放置";
        string second = cursors.B is null ? (cursors.A is null ? "点击波形放置 A，再点击放置 B" : "点击波形放置 B")
            : $"Δt: {Unit(m.DeltaSeconds * 1000, "ms")}    ΔV: {Unit(m.DeltaValue, "V")}    1/|Δt|: {Unit(m.ReciprocalHz, "Hz")}";
        _measurement.Text = $"CH{_measureChannel.SelectedIndex + 1}    A {Reading(cursors.A, m.ValueA)}    B {Reading(cursors.B, m.ValueB)}\n{second}";
        static string Unit(double? value, string unit) => value is double v ? $"{v:F3} {unit}" : "—";
    }
}
