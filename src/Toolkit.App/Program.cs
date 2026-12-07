using Avalonia;
using System;
using Toolkit.App.Services;

namespace Toolkit.App;

internal static class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't
    // initialized yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        StartOptions.Parse(args);
        // 已经有一个实例在跑：它已经被请去把窗口拿到前台，本进程直接退出
        if (OperatingSystem.IsWindows() && !SingleInstance.TryBecomePrimary()) return;
        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
