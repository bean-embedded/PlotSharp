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

public sealed class ScopeScaleTests
{
    [AvaloniaFact]
    public async Task TimebasePresetFollowsTailCentersACaptureAndIsReleasedByWheelZoom()
    {
        var live = new SynchronizedWaveformBuffer(1, 16_384, 20_000);
        live.AppendInterleaved(new float[100]);
        var window = new ScopeWindow(live) { Width = 560 };
        try
        {
            window.Show();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            Draw();
            var preset = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "TimebasePreset");
            preset.SelectedIndex = preset.Items.IndexOf("1 ms/格");
            Assert.True(preset.SelectedIndex > 0); Draw();
            Assert.Equal(new(0, 100), view.VisibleWindow); // 启动时数据不满，不能读到未采集的样本。
            var actual = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ActualTimebase");
            await Until(() => actual.Text == $"实际 {495:G3} µs/格");
            live.AppendInterleaved(new float[4900]); Draw();
            Assert.Equal(new(4799, 201), view.VisibleWindow); // 1 ms/格 × 10 格，在 20 kSa/s 下是 200 个间隔。
            await Until(() => actual.Text == "实际 1 ms/格");

            Command("单次触发");
            var post = new float[4096]; post[0] = 2;
            live.AppendInterleaved(post);
            await Until(() => view.Source is FrozenWaveformGroup);
            Draw();
            Assert.Equal(new(4900, 201), view.VisibleWindow);
            Assert.Equal("1 ms/格", preset.SelectedItem);
            var center = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(center, new Vector(0, 1), RawInputModifiers.None); Draw();
            Assert.Equal("自由缩放", preset.SelectedItem);
            Assert.Equal(131, view.VisibleWindow.Count);
            Assert.True(view.TryReadAt(view.Bounds.Width / 2, out long edge, out float value));
            Assert.Equal(5000, edge); Assert.Equal(2f, value);

            preset.SelectedIndex = preset.Items.IndexOf("2 ms/格"); Draw();
            Assert.Equal(new(4800, 401), view.VisibleWindow); // 改预设时以当前历史中心为锚点，而不是跳回尾部。
            Command("全览"); Draw();
            Assert.Equal("自由缩放", preset.SelectedItem); Assert.Equal(8192, view.VisibleWindow.Count);

            void Draw() { view.InvalidateVisual(); using var frame = window.CaptureRenderedFrame(); }
            void Command(string text)
            {
                var b = window.GetVisualDescendants().OfType<Button>().Single(x => Equals(x.Content, text));
                Assert.True(b.IsEnabled);
                var p = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value;
                window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ScalingOneChannelLeavesOtherTracesUnchangedAndMapsItsTriggerAndZero()
    {
        var live = new SynchronizedWaveformBuffer(2, 101, 1000);
        var samples = Enumerable.Range(0, 101).SelectMany(_ => new[] { .25f, .5f }).ToArray();
        live.AppendInterleaved(samples);
        var view = new WaveformView { Source = live, ShowChannelZeroMarkers = true, LiveTriggerLevel = .375f, LiveTriggerChannel = 1 };
        var window = new Window { Width = 400, Height = 240, Content = view };
        try
        {
            window.Show();
            Check(p => { Assert.True(p(140, 80, 160)); Assert.True(p(120, 80, 160)); Assert.True(p(130, 80, 160)); });
            view.SetChannelScale(1, new(.25, 0));
            Check(p =>
            {
                Assert.True(p(140, 80, 160)); // CH1 仍在原来的 y=140。
                Assert.True(p(40, 80, 160)); Assert.False(p(120, 80, 160)); // CH2 的 0.5 V 向上移至 y=40。
                Assert.True(p(60, 80, 160)); Assert.False(p(130, 80, 160)); // 阈值用 CH2 的刻度。
                Assert.True(p(120, 22, 25)); // CH2 彩色零位标签中心在 y=120。
            });
            float[] raw = new float[2];
            Assert.True(view.TryReadFrameAt(200, raw, out _)); Assert.Equal(new[] { .25f, .5f }, raw);

            live.ArmSingle(1, new(.375f, 50, 0, TriggerEdge.Falling));
            live.AppendInterleaved([.25f, .25f]);
            view.Source = Assert.IsType<FrozenWaveformGroup>(live.Capture);
            view.LiveTriggerChannel = 0;
            Assert.Equal(new ChannelScale(.25, 0), view.GetChannelScale(1));
            Check(p => { Assert.True(p(60, 80, 160)); Assert.False(p(130, 80, 160)); });
            view.SetChannelScale(1, null);
            Check(p => { Assert.False(p(60, 80, 160)); Assert.True(p(130, 80, 160)); });
            Assert.Throws<ArgumentOutOfRangeException>(() => view.SetChannelScale(1, new(0, 0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => view.SetChannelScale(1, new(.25, 4)));

            void Check(Action<Func<int, int, int, bool>> check)
            {
                using var frame = window.CaptureRenderedFrame()!;
                using var pixels = frame.Lock();
                // 背景与网格的 G 值小于 60；亮点来自波形、触发线或零位标签。
                bool Ink(int y, int left, int right)
                {
                    for (int row = y - 1; row <= y + 1; row++)
                        for (int x = left; x < right; x++)
                            if (Marshal.ReadByte(pixels.Address, row * pixels.RowBytes + x * 4 + 1) > 80) return true;
                    return false;
                }
                check(Ink);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void HidingTheOnlyIndependentlyScaledChannelDoesNotHideOtherZeroMarkers()
    {
        var live = new SynchronizedWaveformBuffer(4, 101, 1000);
        live.AppendInterleaved(Enumerable.Repeat(-.5f, 101 * 4).ToArray());
        var view = new WaveformView { Source = live, ShowChannelZeroMarkers = true };
        var window = new Window { Width = 400, Height = 240, Content = view };
        try
        {
            window.Show();
            view.SetChannelVisible(2, false);
            AssertMarkers(ch1: true, ch1Y: 160); // 没有独立刻度时仍然逐通道标零。
            view.SetChannelScale(0, new(2, 1)); // CH1 零位移到 y=80，其它标记仍在 y=160。
            AssertMarkers(ch1: true, ch1Y: 80);
            view.SetChannelVisible(0, false);
            AssertMarkers(ch1: false, ch1Y: 80);
            view.SetChannelVisible(0, true);
            AssertMarkers(ch1: true, ch1Y: 80);
            view.SetChannelScale(0, null);
            AssertMarkers(ch1: true, ch1Y: 160);
            view.ShowGrid = false;
            AssertMarkers(ch1: true, ch1Y: 160);

            void AssertMarkers(bool ch1, int ch1Y)
            {
                using var frame = window.CaptureRenderedFrame()!;
                using var pixels = frame.Lock();
                Check(0, ch1Y, ch1);
                Check(1, 160, true);
                Check(2, 160, false);
                Check(3, 160, true);

                void Check(int channel, int y, bool visible)
                {
                    // 在数字左侧采样色块，确保数值文字、网格和波形不会被误判为零位标记。
                    int offset = y * pixels.RowBytes + (3 + channel * 20) * 4;
                    var color = ((global::Avalonia.Media.ISolidColorBrush)WaveformView.ChannelBrush(channel)).Color;
                    int red = pixels.Format == global::Avalonia.Platform.PixelFormats.Rgba8888 ? 0 : 2;
                    bool hasTag = Marshal.ReadByte(pixels.Address, offset + red) == color.R
                        && Marshal.ReadByte(pixels.Address, offset + 1) == color.G
                        && Marshal.ReadByte(pixels.Address, offset + 2 - red) == color.B;
                    Assert.True(hasTag == visible, $"CH{channel + 1} zero marker at y={y}: expected {visible}, got {hasTag}");
                }
            }
        }
        finally { window.Close(); }
    }

    private static async Task Until(Func<bool> ready)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(4), "The scope did not show the expected state");
            await Task.Delay(15, TestContext.Current.CancellationToken);
        }
    }
}
