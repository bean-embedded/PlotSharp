using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace PlotSharp.SerialMonitor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => AppBuilder.Configure<MonitorApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
}

public sealed class MonitorApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = desktop.Args?.Contains("--history") == true ? new HistoryWindow() : new MonitorWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
