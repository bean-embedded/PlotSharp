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
    [Fact]
    public void DecoderKeepsPartialLinesAndRecoversAtNextNewline()
    {
        var port = new SimulatedPort();
        port.Receive("1,0,"u8);
        Assert.Equal(0, port.Frames);
        port.Receive("2.5\n9,1,2\n2,2,3\n"u8);
        port.Receive(new byte[150]);
        port.Receive("\n2,1,9\n3,0,1\n"u8);
        Assert.Equal(3, port.Frames);
        Assert.Equal(new(0, 2.5), port.Snapshot(0)[0]);
        Assert.Equal(new(2, 3), port.Snapshot(1)[0]);
        Assert.Equal(new(0, 1), port.Snapshot(2)[0]);
    }

    [AvaloniaFact]
    public void SimulatedPortCanPauseThePictureDisconnectAndStartANewSession()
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
            for (int i = 0; i < 65; i++) window.Step();
            Assert.All(view.Series, line => Assert.InRange(Assert.IsType<StaticXySource>(line.Source).Count, 1, 600));
            Assert.True(view.ViewRange.X.Min > 0);
            if (Environment.GetEnvironmentVariable("PLOTSHARP_PREVIEW_DIR") is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
                using var preview = window.CaptureRenderedFrame()!;
                preview.Save(Path.Combine(directory, "serial-monitor.png"), global::Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Click(pause);
            string? received = counters.Text;
            var frozen = view.Series[0].Source;
            window.Step();
            Assert.NotEqual(received, counters.Text);
            Assert.Same(frozen, view.Series[0].Source);
            Click(pause);
            Assert.NotSame(frozen, view.Series[0].Source);
            var check = children.OfType<CheckBox>().First();
            check.IsChecked = false;
            Assert.False(view.Series[0].IsVisible);
            Click(connect);
            received = counters.Text;
            window.Step();
            Assert.Equal(received, counters.Text);
            Assert.False(pause.IsEnabled);
            Click(connect);
            Assert.True(pause.IsEnabled);
            Assert.Equal(0, view.ViewRange.X.Min);
            Assert.Equal(0, Assert.IsType<StaticXySource>(view.Series[0].Source)[0].X);
            Assert.False(view.Series[0].IsVisible);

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
