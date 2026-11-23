using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using PlotSharp.SerialMonitor;
using Xunit;

namespace PlotSharp.Tests;

public sealed class SerialMonitorTests
{
    [AvaloniaFact]
    public void FullscreenMonitoringRestoresTheWindowStateAndRespondsOnceOnKeyRelease()
    {
        var window = new Window { Content = new Button { Content = "Focus" } };
        MonitorApp.EnableFullscreen(window);
        try
        {
            window.Show();
            ((Button)window.Content!).Focus();
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.Equal(WindowState.Normal, window.WindowState);
            window.WindowState = WindowState.Maximized;
            window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
            Assert.Equal(WindowState.Maximized, window.WindowState);
            window.KeyReleaseQwerty(PhysicalKey.F11, RawInputModifiers.None);
            Assert.Equal(WindowState.FullScreen, window.WindowState);
            window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.F11, RawInputModifiers.None);
            Assert.Equal(WindowState.Maximized, window.WindowState);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void DecoderKeepsPartialLinesAndRecoversAtNextNewline()
    {
        var port = new SimulatedPort();
        port.Receive("1,0,"u8);
        Assert.Equal(0, port.Status.Frames);
        port.Receive("2.5\n9,1,2\n2,2,3\n"u8);
        port.Receive(new byte[150]);
        port.Receive("\n2,1,9\n3,0,1\n"u8);
        Assert.Equal(3, port.Status.Frames);
        Assert.Equal(new(0, 2.5), port.Channel(0).CaptureRange(new(0, 2)).Samples[0]);
        Assert.Equal(new(2, 3), port.Channel(1).CaptureRange(new(0, 2)).Samples[0]);
        Assert.Equal(new(0, 1), port.Channel(2).CaptureRange(new(0, 2)).Samples[0]);
    }

    [AvaloniaFact]
    public async Task BackgroundReceiverSupportsIndependentViewsSnapshotsAndReconnect()
    {
        var window = new MonitorWindow();
        try
        {
            window.Show();
            using var initial = window.CaptureRenderedFrame();
            var children = window.GetVisualDescendants().ToArray();
            var view = children.OfType<PlotView>().Single();
            var pause = children.OfType<Button>().Single(b => b.Name == "Pause");
            var connect = children.OfType<Button>().Single(b => b.Name == "Connect");
            var counters = children.OfType<TextBlock>().Single(b => b.Name == "RxCounters");
            var source = Assert.IsType<StreamingXySource>(view.Series[0].Source);
            await Until(() => source.GetStatistics().TotalAccepted >= 20 && view.ViewRange.X.Max > 0);
            Click(children.OfType<Button>().Single(b => Equals(b.Content, "实时副图")));
            var second = window.OwnedWindows.Single().GetVisualDescendants().OfType<PlotView>().Single();
            Assert.Same(source, second.Series[0].Source);
            Click(pause);
            var held = view.ViewRange;
            string? received = counters.Text;
            await Until(() => counters.Text != received && second.ViewRange.X.Max > held.X.Max);
            Assert.Equal(held, view.ViewRange);
            Assert.False(view.IsFollowing);
            Assert.True(second.IsFollowing);

            Click(children.OfType<Button>().Single(b => Equals(b.Content, "截取窗口")));
            var snapshotWindow = window.OwnedWindows.Single(w => w.Title!.StartsWith("窗口快照"));
            var captureView = snapshotWindow.GetVisualDescendants().OfType<PlotView>().Single();
            var capture = Assert.IsType<StaticXySource>(captureView.Series[0].Source);
            Assert.True(capture.Count > 0);
            var last = capture[capture.Count - 1];
            Assert.InRange(last.X, held.X.Min, held.X.Max);

            Click(pause);
            Assert.True(view.IsFollowing);
            Assert.True(view.ViewRange.X.Max > held.X.Max);
            var check = children.OfType<CheckBox>().First();
            check.IsChecked = false;
            Assert.False(view.Series[0].IsVisible);
            Click(connect);
            Assert.False(pause.IsEnabled);
            var disconnected = source.GetStatistics();
            Click(connect);
            await Until(() => view.Series[0].Source is StreamingXySource next && next.GetStatistics().TotalAccepted > 0);
            Assert.NotSame(source, view.Series[0].Source);
            Assert.Equal(disconnected, source.GetStatistics());
            Assert.Equal(last, capture[capture.Count - 1]);
            Assert.False(view.Series[0].IsVisible);
            using var csv = new StringWriter();
            MonitorWindow.WriteCsv(csv, [capture]);
            var rows = csv.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal("channel,x,y,breakBefore", rows[0]);
            Assert.Equal(capture.Count + 1, rows.Length);
            Assert.Equal(last.Y, double.Parse(rows[^1].Split(',')[2], System.Globalization.CultureInfo.InvariantCulture));
            snapshotWindow.Close();

            async Task Until(Func<bool> predicate)
            {
                var time = System.Diagnostics.Stopwatch.StartNew();
                while (!predicate())
                {
                    Assert.True(time.Elapsed < TimeSpan.FromSeconds(6), "等待后台批写或视口更新超时");
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                    using var frame = window.CaptureRenderedFrame();
                }
            }

            void Click(Button button)
            {
                using var bitmap = window.CaptureRenderedFrame();
                var pos = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(pos, MouseButton.Left); window.MouseUp(pos, MouseButton.Left);
            }
        }
        finally { window.Close(); }
    }
}
