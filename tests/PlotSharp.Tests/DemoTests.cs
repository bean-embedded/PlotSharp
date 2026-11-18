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
    public async Task ButtonsCaptureSpikeZoomToOriginalSamplesAndReturnToLive()
    {
        const int rate = 20_000; var buffer = new WaveformBuffer(80_000, rate);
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
            static float[] Signal(int start, int count) => Enumerable.Range(start, count)
                .Select(i => (float)(0.1 + 0.42 * Math.Sin(i * (2 * Math.PI * 8 / rate)) + 0.06 * Math.Sin(i * (2 * Math.PI * 75 / rate)))).ToArray();
            buffer.Append(Signal(0, 5000)); Render(); Click("单次触发 ↑ 1 V");
            var burst = Signal(5000, 6000); burst[0] = 1.8f; buffer.Append(burst);
            var wait = Stopwatch.StartNew();
            while (view.Source is not FrozenWaveform && wait.Elapsed < TimeSpan.FromSeconds(4))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            var captured = Assert.IsType<FrozenWaveform>(view.Source);
            Assert.Equal(5000, captured.TriggerIndex); Render();
            await AwaitScale("ms/格"); Render("capture.png");
            Assert.Equal(ScopeWindow.WindowSize, view.VisibleWindow.Count);
            Click("放大触发点"); Render(); await AwaitScale("µs/格"); Render("detail.png"); Assert.Equal(new(4992, 17), view.VisibleWindow);
            Assert.True(view.TryReadAt(view.Bounds.Width / 2, out long index, out float value));
            Assert.Equal(5000, index); Assert.Equal(1.8f, value);
            Click("全览"); Render(); Assert.Equal(ScopeWindow.WindowSize, view.VisibleWindow.Count);
            Click("实时跟随"); Render(); Assert.Same(buffer, view.Source);
            Click("冻结"); Render(); Assert.IsType<FrozenWaveform>(view.Source);
        }
        finally { window.Close(); }
    }
}
