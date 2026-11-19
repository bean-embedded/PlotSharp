using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using PlotSharp.Demo.Stress;

namespace PlotSharp.Demo;

internal static class Program
{
    internal static StressOptions? Stress { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--stress")
        {
            try { Stress = StressOptions.Parse(args); }
            catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 2; }
            // 必须早于 Avalonia 初始化；普通 Demo 不启用诊断计量。
            AppContext.SetSwitch("Avalonia.Diagnostics.Diagnostic.IsEnabled", true);
        }
        bool lowLatency = Stress?.LowLatency == true || args is ["--low-latency"];
        if (lowLatency && !OperatingSystem.IsWindows()) { Console.Error.WriteLine("--low-latency requires Windows."); return 2; }
        return DemoApp.ConfigureDesktop(lowLatency).StartWithClassicDesktopLifetime(args);
    }
}

public sealed class DemoApp : Application
{
    // Demo 与原生鼠标探针共用同一套宿主配置。不替使用控件的应用更改全局后端。
    public static AppBuilder ConfigureDesktop(bool preferLowLatency)
    {
        var builder = AppBuilder.Configure<DemoApp>().UsePlatformDetect();
        if (preferLowLatency && OperatingSystem.IsWindows())
        {
            var platform = new Win32PlatformOptions();
            platform.CompositionMode = [Win32CompositionMode.LowLatencyDxgiSwapChain, .. platform.CompositionMode];
            builder.With(platform);
        }
        return builder;
    }

    public override void Initialize()
    { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = Program.Stress is { } options ? new StressWindow(options) : SimulatedAcquisition.CreateWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
