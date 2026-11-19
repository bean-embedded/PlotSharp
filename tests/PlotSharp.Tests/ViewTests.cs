using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PlotSharp.Avalonia;
using PlotSharp.Core;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(PlotSharp.Tests.HeadlessApp))]
namespace PlotSharp.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HeadlessTheme>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class HeadlessTheme : Application
{
    public override void Initialize()
    { Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme()); RequestedThemeVariant = global::Avalonia.Styling.ThemeVariant.Dark; }
}

public sealed class ViewTests
{
    [AvaloniaFact]
    public void SkiaDrawsSingleSampleSpikeAndWheelZoomKeepsCursorOnThatSample()
    {
        var live = new WaveformBuffer(4096, 1000); var data = new float[4096]; data[2048] = 1.8f;
        live.Append(data);
        var view = new WaveformView { Source = live.Freeze() };
        var window = new Window { Width = 400, Height = 240, Content = view };
        try
        {
            window.Show();
            using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame);
            Assert.Equal(4096, view.VisibleWindow.Count);
            // Near the top of the center column only the injected peak can produce an amber pixel.
            using (var fb = frame.Lock())
            {
                bool ink = false;
                for (int y = fb.Size.Height / 10; y < fb.Size.Height / 5; y++)
                for (int x = fb.Size.Width / 2 - 2; x <= fb.Size.Width / 2 + 2; x++)
                {
                    int offset = y * fb.RowBytes + x * 4;
                    int green = Marshal.ReadByte(fb.Address, offset + 1);
                    if (green > 70 && Math.Max(Marshal.ReadByte(fb.Address, offset), Marshal.ReadByte(fb.Address, offset + 2)) > green + 10) ink = true;
                }
                Assert.True(ink, "No waveform pixels near single-sample peak");
            }
            var middle = new Point(view.Bounds.Width * 2048 / 4095, view.Bounds.Height / 2);
            window.MouseWheel(middle, new Vector(0, 1), RawInputModifiers.None);
            using var zoomed = window.CaptureRenderedFrame();
            Assert.InRange(view.VisibleWindow.Count, 1, 4095);
            Assert.True(view.TryReadAt(middle.X, out var i, out var v)); Assert.Equal(2048, i); Assert.Equal(1.8f, v);
            view.SetWindow(2040, 17); using var detail = window.CaptureRenderedFrame();
            Assert.Equal(new(2040, 17), view.VisibleWindow);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void TriggerGuideStaysAtCapturedLevelAndIsHiddenForManualFreezeOrOffScale()
    {
        var live = new SynchronizedWaveformBuffer(1, 101, 1000);
        live.AppendInterleaved(new float[51]);
        var view = new WaveformView { Source = live, LiveTriggerLevel = .5f, ShowGrid = false };
        var window = new Window { Width = 400, Height = 200, Content = view };
        try
        {
            window.Show();
            view.SetChannelVisible(0, false); // 像素只来自触发辅助线，通道不参与这个断言。
            Assert.True(LineAt(.5f));
            view.Source = live.Freeze();
            Assert.False(LineAt(.5f));

            live.ArmSingle(0, new(-.25f, 50, 50, TriggerEdge.Falling));
            live.AppendInterleaved(Enumerable.Repeat(-.5f, 51).ToArray());
            view.Source = Assert.IsType<FrozenWaveformGroup>(live.Capture);
            view.LiveTriggerLevel = 1.25f; // 为下一次输入的预览，不应覆盖抓到的 −0.25 V。
            Assert.True(LineAt(-.25f)); Assert.False(LineAt(1.25f)); Assert.False(LineAt(.5f));
            view.SetVerticalRange(0, 2);
            Assert.False(LineAt(0, 0)); // 不把屏外的 −0.25 V 画在底边。
            view.SetVerticalRange(-1, 2);
            view.Source = live;
            Assert.True(LineAt(1.25f)); Assert.False(LineAt(-.25f));

            bool LineAt(float v, double min = -1)
            {
                using var frame = window.CaptureRenderedFrame()!;
                using var fb = frame.Lock();
                int y = (int)Math.Round((2 - v) / (2 - min) * fb.Size.Height);
                // 只看左侧一段横线的像素，避开右端 T 标签和捕获点的竖线。
                for (int row = Math.Max(0, y - 1); row <= Math.Min(y + 1, fb.Size.Height - 1); row++)
                    for (int x = 20; x < 60; x++)
                        if (Marshal.ReadByte(fb.Address, row * fb.RowBytes + x * 4 + 1) > 80) return true;
                return false;
            }
        }
        finally { window.Close(); }
    }
}
