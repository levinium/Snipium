using System.Runtime.Versioning;
using Avalonia;
using Snipium.App.Services;
using Snipium.Core.Storage;
using Velopack;

namespace Snipium.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First: the installer runs the app briefly with its own arguments for these hooks.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows()) CleanUpOnUninstall(velopack);
        velopack.Run();

        // The release jobs' check of a package: no window, no tray, no single-instance hand-off.
        if (args is ["--self-check", var report])
        {
            return SelfCheck.Run(report);
        }

        if (args is ["--help" or "-h" or "/?"])
        {
            Console.WriteLine(CommandLine.Help);
            return 0;
        }

        // A second launch ("snipium --capture region", a file to edit, or just starting it again)
        // hands its request to the copy already in the tray and exits.
        if (SingleInstance.TryForward(args))
        {
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write(e.Exception); e.SetObserved(); };
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static void CleanUpOnUninstall(VelopackApp velopack) =>
        velopack.OnBeforeUninstallFastCallback(_ => Snipium.Platform.Windows.WindowsPlatform.RemoveFromStartup());

    // Named exactly this because Avalonia's XAML previewer looks it up by convention.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            // The capture overlay draws one picture of the whole desktop: 33 MB per 4K monitor.
            // Avalonia's default budget is smaller than that, and a picture over the budget is
            // sent to the graphics card again for every frame. This is a ceiling, not a reservation.
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 512L * 1024 * 1024 })
            .WithInterFont()
            .LogToTrace();
}

/// <summary>Keeps a crash's stack trace under the app-data folder so it can be diagnosed.</summary>
internal static class CrashLog
{
    public static void Write(object exception)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            File.WriteAllText(Path.Combine(AppPaths.Logs, $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt"),
                $"Snipium {Updater.RunningVersion()} on {Environment.OSVersion}{Environment.NewLine}{exception}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Crashing anyway; nothing more to do.
        }
    }
}
