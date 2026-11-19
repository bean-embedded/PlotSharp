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

public sealed class ContinuousTriggerTests
{
    [Fact]
    public void ContinuousCapturesRespectSpacingAndOwnTheirSamplesAcrossRingWrap()
    {
        var live = new SynchronizedWaveformBuffer(2, 8, 1000);
        Append(0, 0, 0, 0, 0);
        var trigger = new SingleTrigger(1, Before: 2, After: 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => live.ArmContinuous(1, trigger, 0));
        live.ArmContinuous(1, trigger, minimumTriggerSpacing: 6);
        Append(4, 2, 0);
        Assert.Null(live.Capture); // #4 已过阈值，但 #6 的后触发样本尚未到达。
        Append(6, 2);
        var first = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(4, first.TriggerIndex);
        Assert.Equal(1, first.TriggerChannel);
        Assert.Equal(trigger, first.TriggerSettings);
        Assert.Equal(new(2, 5), first.Available);

        // #8 的边沿间隔不足，#10 同样是高电平，不能补触发；#12 越过缺口也不算。
        Append(7, 0, 2, 2, 2, float.NaN, 2, 0);
        Assert.Same(first, live.Capture);
        Append(14, 2, 0);
        Assert.Same(first, live.Capture);
        Append(16, new float[32]); // #14 的捕获必须在本次长批次覆盖窗口之前复制。
        var second = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(14, second.TriggerIndex);
        Assert.Equal(new(12, 5), second.Available);
        Assert.False(live.TryRead(14, out _));
        float[] values = new float[2];
        Assert.True(first.TryReadFrame(4, values)); Assert.Equal(new[] { 104f, 2f }, values);
        Assert.True(second.TryReadFrame(14, values)); Assert.Equal(new[] { 114f, 2f }, values);

        Append(48, 2, 0); // 正在等待第三次的后触发样本，取消后不能再发布。
        live.CancelTrigger();
        Append(50, 0, 2, 0, 0);
        Assert.Null(live.Capture);
        Assert.True(second.TryReadFrame(14, values));

        void Append(int firstIndex, params float[] triggerSamples) => live.AppendInterleaved(triggerSamples
            .SelectMany((sample, i) => new[] { 100f + firstIndex + i, sample }).ToArray());
    }

    [AvaloniaTheory]
    [InlineData("自动", true)]
    [InlineData("正常", false)]
    public async Task ContinuousModesRelockAndFreezeWithoutSpuriousUpdates(string mode, bool useLivePreview)
    {
        const int rate = 20_000;
        var live = new SynchronizedWaveformBuffer(2, 40_000, rate);
        live.AppendInterleaved(new float[8192 * 2]);
        var window = new ScopeWindow(live) { Width = 720 };
        try
        {
            window.Show();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var modes = Find<ComboBox>("TriggerMode");
            var timebase = Find<ComboBox>("TimebasePreset");
            var arm = Find<Button>("ArmTrigger");
            var status = Find<TextBlock>("ScopeStatus");
            var actual = Find<TextBlock>("ActualTimebase");
            var actualReadings = new List<string?>();
            actual.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBlock.TextProperty) actualReadings.Add(actual.Text);
            };
            var measure = window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "A/B 双游标"));
            var detail = Button("放大触发点");
            var sourcePicker = Find<ComboBox>("TriggerChannel");
            sourcePicker.SelectedIndex = 1;
            timebase.SelectedIndex = timebase.Items.IndexOf("1 ms/格");
            modes.SelectedIndex = modes.Items.IndexOf(mode);
            Draw();
            await Until(() => actual.Text == "实际 1 ms/格");
            actualReadings.Clear();
            if (!useLivePreview)
            {
                // 暂时让绘图区无法投影：模拟切换快照后，状态轮询先于第一次有效绘制到达。
                view.Width = 0;
                Draw();
                Assert.Equal(0, view.Bounds.Width);
            }
            Click(arm);
            Assert.False(modes.IsEnabled); Assert.False(sourcePicker.IsEnabled);
            Assert.False(measure.IsEnabled); Assert.False(detail.IsEnabled);
            Assert.Contains("等待触发", status.Text);
            var waiting = view.Source;
            Assert.Equal(useLivePreview, ReferenceEquals(waiting, live));
            if (!useLivePreview) Assert.Null(Assert.IsType<FrozenWaveformGroup>(waiting).TriggerIndex);

            long first = live.Available.End;
            AppendPulse();
            await Until(() => view.Source is FrozenWaveformGroup snap && snap.TriggerIndex == first);
            var captured = Assert.IsType<FrozenWaveformGroup>(view.Source);
            Assert.Equal(1, captured.TriggerChannel);
            if (!useLivePreview)
            {
                Assert.Equal(0, view.VisibleWindow.Count);
                Assert.True(captured.Available.Count > 1);
                Assert.Equal("实际 1 ms/格", actual.Text);
                view.Width = double.NaN;
            }
            Draw(); Assert.Equal(new(first - 100, 201), view.VisibleWindow);
            Assert.False(measure.IsEnabled); Assert.False(detail.IsEnabled);

            live.AppendInterleaved(new float[rate * 3]); // 双通道 1.5 秒，无新边沿。
            await Until(() => status.Text!.Contains(useLivePreview ? "未锁定" : "等待下一次触发"));
            Assert.Same(useLivePreview ? (IWaveformSource)live : captured, view.Source);
            Assert.Same(captured, live.Capture); // 超时只改变显示策略，不伪造新的触发记录。
            Assert.Equal("1 ms/格", timebase.SelectedItem);

            long second = live.Available.End;
            AppendPulse();
            await Until(() => view.Source is FrozenWaveformGroup snap && snap.TriggerIndex == second);
            var relocked = Assert.IsType<FrozenWaveformGroup>(view.Source);
            Draw(); Assert.Equal(new(second - 100, 201), view.VisibleWindow);
            Assert.DoesNotContain("实际 —", actualReadings); // 发布新快照时不把底栏短暂清空。
            Click(Button("冻结"));
            Assert.Same(relocked, view.Source);
            Assert.True(modes.IsEnabled); Assert.True(measure.IsEnabled); Assert.True(detail.IsEnabled);
            Assert.StartsWith("已冻结", status.Text);
            AppendPulse();
            Assert.Null(live.Capture);
            Assert.Same(relocked, view.Source);
            Click(detail); Draw(); Assert.Equal(new(second - 8, 17), view.VisibleWindow);
            Click(Button("实时跟随")); Assert.Same(live, view.Source);

            void AppendPulse()
            {
                var block = new float[4096 * 2];
                block[1] = 2;
                live.AppendInterleaved(block);
            }
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            Button Button(string text) => window.GetVisualDescendants().OfType<Button>().Single(c => Equals(c.Content, text));
            void Draw() { using var frame = window.CaptureRenderedFrame(); }
            void Click(Button button)
            {
                Assert.True(button.IsEnabled);
                var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
        }
        finally { window.Close(); }
    }

    private static async Task Until(Func<bool> ready)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(4), "连续触发界面未进入期望状态");
            await Task.Delay(15, TestContext.Current.CancellationToken);
        }
    }
}
