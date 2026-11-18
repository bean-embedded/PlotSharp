using System.Diagnostics;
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

public sealed class DemoTests
{
    [AvaloniaFact]
    public async Task HiddenSecondChannelCanTriggerWithAFlatFirstChannel()
    {
        var live = new SynchronizedWaveformBuffer(4, 8192, 20000);
        var window = new ScopeWindow(live);
        try
        {
            window.Show(); live.AppendInterleaved(new float[4 * 4096]);
            using var before = window.CaptureRenderedFrame();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "CH2")).IsChecked = false;
            var picker = window.GetVisualDescendants().OfType<ComboBox>().Single(); picker.SelectedIndex = 1;
            var arm = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "单次触发 ↑ 1 V"));
            var at = arm.TranslatePoint(new Point(arm.Bounds.Width / 2, arm.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            Assert.False(picker.IsEnabled);
            var block = new float[4 * 4096]; block[1] = 1.5f; live.AppendInterleaved(block);
            var timer = Stopwatch.StartNew();
            while (view.Source is not FrozenWaveformGroup && timer.Elapsed < TimeSpan.FromSeconds(4))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            var frozen = Assert.IsType<FrozenWaveformGroup>(view.Source);
            Assert.Equal(1, frozen.TriggerChannel); Assert.Equal(4096, frozen.TriggerIndex);
            Assert.False(view.IsChannelVisible(1)); Assert.True(picker.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ButtonsCaptureSpikeZoomToOriginalSamplesAndReturnToLive()
    {
        const int rate = 20_000; var buffer = new SynchronizedWaveformBuffer(4, 80_000, rate);
        var window = new ScopeWindow(buffer);
        try
        {
            window.Show();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var buttons = window.GetVisualDescendants().OfType<Button>().ToArray();
            void Click(string label)
            {
                var btn = buttons.Single(b => Equals(b.Content, label));
                Assert.True(btn.IsEnabled);
                var at = btn.TranslatePoint(new Point(btn.Bounds.Width / 2, btn.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
            void Render(string? image = null)
            {
                using var bitmap = window.CaptureRenderedFrame(); Assert.NotNull(bitmap);
                if (image != null && Environment.GetEnvironmentVariable("PLOTSHARP_PREVIEW_DIR") is { Length: > 0 } dir)
                { Directory.CreateDirectory(dir); bitmap.Save(Path.Combine(dir, image), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
            }
            async Task AwaitScale(string unit)
            {
                var timer = Stopwatch.StartNew();
                while (!window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(unit) == true))
                {
                    Assert.True(timer.Elapsed < TimeSpan.FromSeconds(4), "Timebase readout did not update");
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }
            }
            static float[] Signal(int start, int count)
            {
                var block = new float[count * 4]; PlotSharp.Samples.ScopeSignal.Fill(block, start, rate); return block;
            }
            buffer.AppendInterleaved(Signal(0, rate)); Render(); Click("单次触发 ↑ 1 V");
            buffer.AppendInterleaved(Signal(rate, 6000));
            var wait = Stopwatch.StartNew();
            while (view.Source is not FrozenWaveformGroup && wait.Elapsed < TimeSpan.FromSeconds(4))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            var captured = Assert.IsType<FrozenWaveformGroup>(view.Source);
            Assert.Equal(rate, captured.TriggerIndex); Render();
            await AwaitScale("ms/格"); Render("capture.png");
            Assert.Equal(ScopeWindow.WindowSize, view.VisibleWindow.Count);
            Click("放大触发点"); Render(); await AwaitScale("µs/格"); Render("detail.png"); Assert.Equal(new(rate - 8, 17), view.VisibleWindow);
            Assert.True(view.TryReadAt(view.Bounds.Width / 2, out long index, out float value));
            Assert.Equal(rate, index); Assert.Equal(1.8f, value);
            var frame = new float[4]; Assert.True(view.TryReadFrameAt(view.Bounds.Width / 2, frame, out long at));
            Assert.Equal(rate, at); Assert.Equal(Signal(rate, 1), frame);
            var toggle = window.GetVisualDescendants().OfType<CheckBox>().Single(b => Equals(b.Content, "CH2"));
            toggle.IsChecked = false; Render(); Assert.False(view.IsChannelVisible(1));
            Click("全览"); Render(); Assert.Equal(ScopeWindow.WindowSize, view.VisibleWindow.Count);
            Click("实时跟随"); Render(); Assert.Same(buffer, view.Source); Assert.False(view.IsChannelVisible(1));
            Click("冻结"); Render(); Assert.IsType<FrozenWaveformGroup>(view.Source);
        }
        finally { window.Close(); }
    }
}
