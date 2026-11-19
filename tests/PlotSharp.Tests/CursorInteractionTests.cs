using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.Demo;
using Xunit;

namespace PlotSharp.Tests;

public sealed class CursorInteractionTests
{
    [AvaloniaFact]
    public void PlaceDragZoomAndPanPreserveSampleAnchorsAndOverlappingTagsCanSeparate()
    {
        var live = new WaveformBuffer(101, 20_000);
        live.Append(new float[111]); // 视口 #10..#110：故意不从 0 开始。
        var view = new WaveformView { Source = live.Freeze(), IsCursorMeasurementEnabled = true };
        var window = new Window { Width = 500, Height = 200, Content = view };
        try
        {
            window.Show(); Draw();
            Point At(long i, double y = 40) => new((i - view.VisibleWindow.Start) * view.Bounds.Width / (view.VisibleWindow.Count - 1), y);
            void Draw() { using var frame = window.CaptureRenderedFrame(); }
            void Click(Point p) { window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); }
            void Drag(Point from, Point to)
            {
                window.MouseDown(from, MouseButton.Left); window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left); Draw();
            }

            Click(At(20) + new Point(1, 0)); Click(At(40)); Draw();
            Assert.Equal(new(20, 40), view.Cursors);
            using (var image = window.CaptureRenderedFrame()!)
            using (var pixels = image.Lock())
            {
                int Green(int x, int y) => Marshal.ReadByte(pixels.Address, y * pixels.RowBytes + x * 4 + 1);
                int ax = (int)At(20).X, bx = (int)At(40).X;
                Assert.True(Green(ax + 6, 2) > 150); Assert.True(Green(bx + 6, pixels.Size.Height - 3) > 150);

                // 在上、中、下三处逐行比对线段和空隙；只数亮点会把不同节距的虚线误判为一致。
                bool HasInk(int x, int y) => Math.Max(Green(x - 1, y), Green(x, y)) > Green(x + 3, y) + 50;
                foreach (int quarter in new[] { 1, 2, 3 })
                {
                    var rows = Enumerable.Range(pixels.Size.Height * quarter / 4, 16);
                    var a = rows.Select(y => HasInk(ax, y)).ToArray();
                    var b = rows.Select(y => HasInk(bx, y)).ToArray();
                    Assert.InRange(a.Count(lit => lit), 4, 12); // 同时防止两条线都消失或都变成实线。
                    Assert.Equal(a, b);
                }
            }
            window.MouseWheel(At(20), new Vector(0, 2), RawInputModifiers.None); Draw();
            Assert.True(view.VisibleWindow.Count < 101); Assert.Equal(new(20, 40), view.Cursors);
            Drag(At(20), At(40)); Assert.Equal(new(40, 40), view.Cursors);
            Drag(At(40, view.Bounds.Height - 6), At(24, view.Bounds.Height - 6));
            Assert.Equal(new(40, 24), view.Cursors);
            var before = view.VisibleWindow;
            Drag(At(32), At(15)); Assert.True(view.VisibleWindow.Start > before.Start);
            Assert.Equal(new(40, 24), view.Cursors);
            view.SetWindow(80, 11); Draw(); // 两条游标均在屏外，边缘不是可拖动的游标。
            Drag(At(80) + new Point(1, 0), At(85)); Assert.True(view.VisibleWindow.Start < 80);
            Assert.Equal(new(40, 24), view.Cursors);

            // 切换数据源的瞬间即便还按着鼠标，也不能把下一份快照拖动或量出旧值。
            view.SetWindow(null, 101); Draw(); window.MouseDown(At(40), MouseButton.Left);
            view.Source = live; Draw(); window.MouseMove(new(160, 40), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new(160, 40), MouseButton.Left); Click(At(55)); Draw();
            Assert.Equal(default, view.Cursors);
            view.Source = live.Freeze(); Draw(); Click(At(55)); Assert.Equal(new(55, null), view.Cursors);
            view.IsCursorMeasurementEnabled = false; Assert.Equal(default, view.Cursors);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DemoMeasuresFrozenOrTriggeredCaptureAndSwitchesChannelWithoutMovingCursors()
    {
        var live = new SynchronizedWaveformBuffer(2, 8192, 20_000);
        live.AppendInterleaved(new float[8192 * 2]);
        var window = new ScopeWindow(live);
        try
        {
            window.Show(); Draw();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var toggle = window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "A/B 双游标"));
            var readout = Find<TextBlock>("MeasurementReadout");
            void Draw() { using var frame = window.CaptureRenderedFrame(); }
            void Click(Point p) { window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); }
            void Command(string text)
            {
                var btn = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
                Click(btn.TranslatePoint(new Point(5, 5), window)!.Value); Draw();
            }
            Assert.False(toggle.IsEnabled);
            Command("冻结"); Assert.True(toggle.IsEnabled);
            Command("单次触发"); Assert.False(toggle.IsEnabled);
            var block = new float[4096 * 2]; block[0] = 2; block[40] = 3; block[41] = float.NaN;
            live.AppendInterleaved(block);
            // 与真实 Demo 一样，由 UI 定时器接管新捕获；不直接往控件塞测试快照。
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!toggle.IsEnabled && timer.Elapsed < TimeSpan.FromSeconds(3))
                await Task.Delay(15, TestContext.Current.CancellationToken);
            Assert.True(toggle.IsEnabled); toggle.IsChecked = true;
            view.SetWindow(8192 - 20, 81); Draw();
            var origin = view.TranslatePoint(default, window)!.Value;
            Click(origin + new Point(view.Bounds.Width / 4, 32)); Click(origin + new Point(view.Bounds.Width / 2, 32)); Draw();
            Assert.Equal(new(8192, 8212), view.Cursors);
            Assert.Contains($"Δt: {1:F3} ms", readout.Text); Assert.Contains($"ΔV: {1:F3} V", readout.Text);
            string? beforeScale = readout.Text;
            var amplitude = Find<ComboBox>("AmplitudePreset");
            amplitude.SelectedIndex = amplitude.Items.IndexOf($"{0.2:G} V/格");
            var offset = Find<ComboBox>("ZeroOffsetPreset"); offset.SelectedIndex = offset.Items.IndexOf("+1 格");
            Draw(); Assert.Equal(new ChannelScale(.2, 1), view.GetChannelScale(0)); Assert.Null(view.GetChannelScale(1));
            Assert.Equal(new(8192, 8212), view.Cursors); Assert.Equal(beforeScale, readout.Text);
            var editChannel = Find<ComboBox>("ScaleChannel");
            editChannel.SelectedIndex = 1; Assert.Equal($"{0.5:G} V/格", amplitude.SelectedItem);
            editChannel.SelectedIndex = 0; Assert.Equal($"{0.2:G} V/格", amplitude.SelectedItem);
            Command("重置本路"); Assert.Null(view.GetChannelScale(0)); Assert.Equal(beforeScale, readout.Text);
            Find<ComboBox>("MeasurementChannel").SelectedIndex = 1;
            Assert.Equal(new(8192, 8212), view.Cursors); Assert.Contains("CH2", readout.Text); Assert.Contains("ΔV: —", readout.Text);
            Assert.Contains($"Δt: {1:F3} ms", readout.Text); Assert.Equal(0, Find<ComboBox>("TriggerChannel").SelectedIndex);
            Command("实时跟随"); Assert.False(toggle.IsEnabled); Assert.False(readout.IsVisible); Assert.Equal(default, view.Cursors);
        }
        finally { window.Close(); }
    }
}
