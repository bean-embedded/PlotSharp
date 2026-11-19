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
        return AppBuilder.Configure<DemoApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

public sealed class DemoApp : Application
{
    public override void Initialize()
    { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = Program.Stress is { } options ? new StressWindow(options) : SimulatedAcquisition.CreateWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
