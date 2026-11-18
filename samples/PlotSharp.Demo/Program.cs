using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace PlotSharp.Demo;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args) => AppBuilder.Configure<DemoApp>().UsePlatformDetect()
        .StartWithClassicDesktopLifetime(args);
}

public sealed class DemoApp : Application
{
    public override void Initialize()
    { Styles.Add(new FluentTheme()); RequestedThemeVariant = ThemeVariant.Dark; }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow = SimulatedAcquisition.CreateWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
