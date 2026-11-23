using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace PlotSharp.SerialMonitor;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var builder = AppBuilder.Configure<MonitorApp>().UsePlatformDetect();
        if (OperatingSystem.IsWindows() && args.Contains("--fullscreen"))
        {
            // 交换链由宿主在启动时选择，保留 Avalonia 的平台回退选项。
            var platform = new Win32PlatformOptions();
            platform.CompositionMode = [Win32CompositionMode.LowLatencyDxgiSwapChain, .. platform.CompositionMode];
            builder.With(platform);
        }
        return builder.StartWithClassicDesktopLifetime(args);
    }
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
        {
            Window window = desktop.Args?.Contains("--history") == true ? new HistoryWindow() : new MonitorWindow();
            if (desktop.Args?.Contains("--fullscreen") == true) EnableFullscreen(window);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static void EnableFullscreen(Window window)
    {
        var previous = WindowState.Normal;
        void Enter()
        {
            previous = window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            window.WindowState = WindowState.FullScreen;
        }

        window.Opened += (_, _) => Enter();
        // 在松开 F11 时切换一次，长按时不会因按键重复而来回切换。
        window.KeyUp += (_, e) =>
        {
            if (e.Key != Key.F11 || e.KeyModifiers != KeyModifiers.None) return;
            if (window.WindowState == WindowState.FullScreen) window.WindowState = previous;
            else Enter();
            e.Handled = true;
        };
        window.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || window.WindowState != WindowState.FullScreen) return;
            window.WindowState = previous;
            e.Handled = true;
        };
    }
}
