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
    public void MarkerMenuChangesRenderingWithoutReplacingDataOrResizingThePlot()
    {
        var live = new SynchronizedWaveformBuffer(4, 8192, 20000);
        live.AppendInterleaved(new float[4 * 8192]);
        var window = new ScopeWindow(live);
        try
        {
            window.Show(); using var original = window.CaptureRenderedFrame();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var bounds = view.Bounds;
            var toggle = Assert.IsType<MenuItem>(Assert.Single(view.ContextMenu!.Items));
            Assert.False(view.BatchSampleMarkers);
            foreach (bool enabled in new[] { true, false })
            {
                toggle.IsChecked = enabled;
                using var frame = window.CaptureRenderedFrame();
                Assert.Equal(enabled, view.BatchSampleMarkers); Assert.Same(live, view.Source); Assert.Equal(bounds, view.Bounds);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void WheelZoomPreservesLiveFollowButDoesNotPullHistoryBackToTail()
    {
        var live = new SynchronizedWaveformBuffer(4, 16384, 20000);
        live.AppendInterleaved(new float[8192 * 4]);
        var window = new ScopeWindow(live);
        try
        {
            window.Show(); using var first = window.CaptureRenderedFrame();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var origin = view.TranslatePoint(default, window)!.Value;
            var at = origin + new Point(200, 30);
            void Draw() { view.InvalidateVisual(); using var frame = window.CaptureRenderedFrame(); }
            void Wheel(double delta) { window.MouseWheel(at, new Vector(0, delta), RawInputModifiers.None); Draw(); }

            Wheel(10);
            Assert.Equal(new(8192 - 110, 110), view.VisibleWindow);
            live.AppendInterleaved(new float[400 * 4]); Draw();
            Assert.Equal(new(8592 - 110, 110), view.VisibleWindow);

            // 主动拖离尾端后，即使来源仍在写，也应保持历史锚点；鼠标移动本身不应等同于拖动。
            window.MouseDown(at, MouseButton.Left);
            window.MouseMove(at + new Point(300, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(at + new Point(300, 0), MouseButton.Left); Draw();
            Assert.True(view.VisibleWindow.End < live.Available.End);
            Assert.True(view.TryReadAt(200, out long anchor, out _));
            Wheel(1);
            Assert.True(view.TryReadAt(200, out long afterZoom, out _));
            Assert.InRange(afterZoom, anchor - 1, anchor + 1);
            var history = view.VisibleWindow;
            live.AppendInterleaved(new float[400 * 4]); Draw(); Assert.Equal(history, view.VisibleWindow);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CursorBurstUsesLatestRawFrameWithoutResizingFrozenPlot()
    {
        var live = new SynchronizedWaveformBuffer(4, 8192, 20000);
        var samples = new float[4 * 8192];
        for (int i = 0; i < samples.Length; i++) samples[i] = i % 4 == 2 ? float.NaN : i / 1000f;
        live.AppendInterleaved(samples);
        var window = new ScopeWindow(live) { Width = 560 };
        try
        {
            window.Show();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            view.Source = live.Freeze();
            using var frame = window.CaptureRenderedFrame();
            var bounds = view.Bounds;
            var cursor = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CursorReadout");
            var origin = view.TranslatePoint(default, window)!.Value;
            Assert.True(view.TryReadAt(80, out long anchor, out _));
            window.MouseWheel(origin + new Point(80, 30), new Vector(0, 10), RawInputModifiers.None);
            using var zoomed = window.CaptureRenderedFrame();
            Assert.Equal(110, view.VisibleWindow.Count);
            Assert.True(view.TryReadAt(80, out long afterZoom, out _));
            Assert.InRange(afterZoom, anchor - 1, anchor + 1);

            // 在同一次路由事件的隧道与冒泡阶段夹住 Demo 的处理器；断言不依赖 CI 的定时器精度。
            int routed = 0; string? before = null;
            view.AddHandler(InputElement.PointerMovedEvent, (_, _) => before = cursor.Text, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            view.PointerMoved += (_, _) => { Assert.Equal(before, cursor.Text); routed++; };
            for (int x = 1; x <= 128; x++) window.MouseMove(origin + new Point(x, 30));
            Assert.True(routed > 1);
            var raw = new float[4];
            Assert.True(view.TryReadFrameAt(128, raw, out long index));
            string expected = $"#{index:N0}   CH1: {raw[0]:F3} V   CH2: {raw[1]:F3} V   CH3: 缺样   CH4: {raw[3]:F3} V";
            await WaitForCursor(() => cursor.Text == expected);
            using var withReadout = window.CaptureRenderedFrame(); Assert.Equal(bounds, view.Bounds);

            var toggle = window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "CH2"));
            toggle.IsChecked = false;
            await WaitForCursor(() => cursor.Text == expected.Replace($"   CH2: {raw[1]:F3} V", ""));
            using var afterToggle = window.CaptureRenderedFrame(); Assert.Equal(bounds, view.Bounds);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task StationaryCursorFollowsLiveWindowAndExitCancelsPendingPosition()
    {
        var live = new SynchronizedWaveformBuffer(4, 16384, 20000);
        var batch = new float[8192 * 4]; live.AppendInterleaved(batch);
        var window = new ScopeWindow(live);
        try
        {
            window.Show(); using var frame = window.CaptureRenderedFrame();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            var origin = view.TranslatePoint(default, window)!.Value;
            var cursor = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CursorReadout");
            window.MouseMove(origin + new Point(100, 30));
            Assert.True(view.TryReadAt(100, out long first, out _));
            await WaitForCursor(() => cursor.Text?.StartsWith($"#{first:N0} ") == true);
            live.AppendInterleaved(batch); view.InvalidateVisual(); using var next = window.CaptureRenderedFrame();
            await WaitForCursor(() => cursor.Text?.StartsWith($"#{(first + 8192):N0} ") == true);

            window.MouseMove(origin + new Point(200, 30)); window.MouseMove(new Point(2, 2));
            Assert.True(string.IsNullOrEmpty(cursor.Text));
            await Task.Delay(120, TestContext.Current.CancellationToken);
            Assert.True(string.IsNullOrEmpty(cursor.Text));
        }
        finally { window.Close(); }
    }

    private static async Task WaitForCursor(Func<bool> ready)
    {
        var timeout = Stopwatch.StartNew();
        while (!ready())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(4), "Cursor did not show the expected sample");
            await Task.Delay(15, TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaTheory]
    [InlineData(TriggerEdge.Rising, 1.5f, 2f, "上升沿")]
    [InlineData(TriggerEdge.Falling, 0.5f, 0.25f, "下降沿")]
    public async Task HiddenSecondChannelHonorsSelectedEdgeAndThreshold(TriggerEdge edge, float level, float sample, string label)
    {
        var live = new SynchronizedWaveformBuffer(4, 8192, 20000);
        var window = new ScopeWindow(live) { Width = 560 };
        try
        {
            window.Show(); live.AppendInterleaved(new float[4 * 4096]);
            Draw();
            var view = window.GetVisualDescendants().OfType<WaveformView>().Single();
            T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            var picker = Find<ComboBox>("TriggerChannel"); picker.SelectedIndex = 1;
            var edgePicker = Find<ComboBox>("TriggerEdge"); edgePicker.SelectedIndex = edge == TriggerEdge.Rising ? 0 : 1;
            var levelInput = Find<TextBox>("TriggerLevel");
            var status = Find<TextBlock>("ScopeStatus");
            var arm = Button("单次触发");
            foreach (string invalid in new[] { "", "NaN", "1e50", "1x" })
            {
                levelInput.Text = invalid;
                Assert.False(arm.IsEnabled); Assert.Null(view.LiveTriggerLevel);
            }
            levelInput.Text = $"{level:G}"; Draw();
            Assert.True(arm.IsEnabled); Assert.Equal(level, view.LiveTriggerLevel);
            Click(arm);
            Assert.False(arm.IsEnabled); Assert.False(picker.IsEnabled); Assert.False(edgePicker.IsEnabled); Assert.False(levelInput.IsEnabled);
            Assert.Contains($"等待 CH2 {label}", status.Text);
            window.GetVisualDescendants().OfType<CheckBox>().Single(c => Equals(c.Content, "CH2")).IsChecked = false;

            // 0→1.25 V：对上升沿用例低于 1.5 V，对下降沿用例方向相反；两种情况下都不能捕获。
            Append(1.25f); Assert.Null(live.Capture);
            Append(sample);
            var timer = Stopwatch.StartNew();
            while (view.Source is not FrozenWaveformGroup && timer.Elapsed < TimeSpan.FromSeconds(4))
                await Task.Delay(20, TestContext.Current.CancellationToken);
            var frozen = Assert.IsType<FrozenWaveformGroup>(view.Source);
            Assert.Equal(1, frozen.TriggerChannel); Assert.Equal(8192, frozen.TriggerIndex);
            Assert.Equal(new SingleTrigger(level, 4096, 4095, edge), frozen.TriggerSettings);
            Assert.False(view.IsChannelVisible(1)); Assert.True(picker.IsEnabled); Assert.True(levelInput.IsEnabled);
            Assert.Contains($"CH2 {label}已触发 · 阈值 {level:G} V", status.Text);

            string? captureStatus = status.Text;
            levelInput.Text = "0"; edgePicker.SelectedIndex = 1 - edgePicker.SelectedIndex;
            Assert.Equal(captureStatus, status.Text); Assert.Same(frozen, view.Source);
            Click(arm); Draw(); Assert.False(levelInput.IsEnabled);
            Click(Button("实时跟随"));
            Assert.Same(live, view.Source); Assert.True(levelInput.IsEnabled); Assert.Null(live.Capture);

            void Append(float value)
            {
                var frames = new float[4 * 4096];
                for (int i = 1; i < frames.Length; i += 4) frames[i] = value;
                live.AppendInterleaved(frames);
            }
            void Draw() { using var frame = window.CaptureRenderedFrame(); }
            Button Button(string text) => window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
            void Click(Button b)
            {
                Assert.True(b.IsEnabled);
                var at = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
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
            buffer.AppendInterleaved(Signal(0, rate)); Render(); Click("单次触发");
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
