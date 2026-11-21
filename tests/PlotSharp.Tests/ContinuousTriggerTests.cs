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

    [Theory]
    [InlineData(2, 3, 5, 7)] // 从收齐后算 5 点，不是从边沿算。
    [InlineData(2, 9, 5, 9)] // 边沿最小间隔更长，取较晚的时刻，不叠加。
    [InlineData(0, 1, 5, 5)] // 无后触发窗口时，释抑从边沿样本起算。
    public void HoldoffKeepsTheFirstEdgeAndRearmsAtTheExactSample(int after, int spacing, int holdoff, int distance)
    {
        var live = new SynchronizedWaveformBuffer(1, 8, 1000);
        var trigger = new SingleTrigger(1, Before: 2, After: after);
        live.AppendInterleaved([0, 0]);
        live.ArmContinuous(0, trigger, spacing, holdoff);
        live.AppendInterleaved([2]);
        live.AppendInterleaved(new float[after]);
        var first = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(2, first.TriggerIndex);

        int allowed = 2 + distance;
        live.AppendInterleaved(new float[allowed - 2 - (int)live.Available.End]);
        live.AppendInterleaved([2, 0, 2]); // 前一个边沿过早，正好到期的边沿应接收。
        live.AppendInterleaved(new float[after]);
        var second = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(allowed, second.TriggerIndex);
        Assert.Equal(new(allowed - 2, 3 + after), second.Available);
        Assert.True(first.TryRead(2, out float original)); Assert.Equal(2f, original);

        live.AppendInterleaved(new float[distance - after - 2]);
        live.AppendInterleaved([2, 2, 0, 2]); // 高电平跨过到期点不会补触发，下一个实际边沿才有效。
        live.AppendInterleaved(new float[after]);
        Assert.Equal(allowed + distance + 2, live.Capture?.TriggerIndex);
    }

    [Fact]
    public void LongHoldoffDoesNotOverflowAndRearmingClearsIt()
    {
        var live = new SynchronizedWaveformBuffer(1, 8, 1000);
        var trigger = new SingleTrigger(1, Before: 1, After: 2);
        live.AppendInterleaved([0]);
        live.ArmContinuous(0, trigger, minimumTriggerSpacing: 1, holdoffSamples: int.MaxValue);
        live.AppendInterleaved([2, 0, 0]);
        var first = Assert.IsType<FrozenWaveformGroup>(live.Capture);
        Assert.Equal(1, first.TriggerIndex);
        Assert.Throws<ArgumentOutOfRangeException>("holdoffSamples", () => live.ArmContinuous(0, trigger, 1, -1));
        live.AppendInterleaved([2, 0, 0]);
        Assert.Same(first, live.Capture);

        // 重新布防才会丢弃等待状态；单次触发不继承连续模式的释抑。
        live.ArmSingle(0, trigger);
        Assert.Null(live.Capture);
        live.AppendInterleaved([2, 0, 0]);
        Assert.Equal(7, live.Capture?.TriggerIndex);
    }

    [AvaloniaTheory]
    [InlineData("自动", 960)]
    [InlineData("正常", 560)]
    public async Task HoldoffPresetBlocksNewCapturesUntilEnoughSamplesArrive(string mode, int width)
    {
        var live = new SynchronizedWaveformBuffer(4, 128, 1001);
        Append(new float[128]);
        var window = new ScopeWindow(live) { Width = width, Height = 390 };
        try
        {
            window.Show();
            var controls = window.GetVisualDescendants().ToArray();
            var view = controls.OfType<WaveformView>().Single();
            var modePicker = controls.OfType<ComboBox>().Single(c => c.Name == "TriggerMode");
            var holdoff = controls.OfType<ComboBox>().Single(c => c.Name == "TriggerHoldoff");
            Assert.Equal("关闭", holdoff.SelectedItem?.ToString());
            Assert.False(holdoff.IsEnabled);
            modePicker.SelectedIndex = modePicker.Items.IndexOf(mode);
            Assert.True(holdoff.IsEnabled);
            holdoff.SelectedItem = holdoff.Items.Single(c => c?.ToString() == "100 ms");
            var arm = controls.OfType<Button>().Single(b => b.Name == "ArmTrigger");
            Click(arm);
            Assert.False(holdoff.IsEnabled);
            Assert.True(view.Bounds.Height > 0); // 最小窗口的换行不应挤掉绘图区。

            Append(Pulse());
            await Until(() => view.Source is FrozenWaveformGroup { TriggerIndex: 128 });
            var first = view.Source;
            Append(Pulse()); // 下一块的边沿已过基础限速，但仍在释抑内。
            Assert.Same(first, live.Capture);

            const int allowed = 128 + 63 + 101; // 100 ms × 1001 Sa/s = 100.1，向上取整为 101。
            Append(new float[allowed - 2 - (int)live.Available.End]);
            Append([2, 0, 2]);
            Append(new float[63]);
            await Until(() => view.Source is FrozenWaveformGroup { TriggerIndex: allowed });
            Click(controls.OfType<Button>().Single(b => Equals(b.Content, "冻结")));
            Assert.True(holdoff.IsEnabled);
            modePicker.SelectedIndex = 0;
            Assert.False(holdoff.IsEnabled);
            Assert.Equal("100 ms", holdoff.SelectedItem?.ToString());

            static float[] Pulse()
            {
                var samples = new float[64];
                samples[0] = 2;
                return samples;
            }
            void Click(Button button)
            {
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(button.IsEnabled);
                var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
        }
        finally { window.Close(); }

        void Append(float[] signal) => live.AppendInterleaved(signal.SelectMany(value => new[] { value, 0f, 0f, 0f }).ToArray());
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
