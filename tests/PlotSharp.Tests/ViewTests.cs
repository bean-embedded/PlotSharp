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
}
