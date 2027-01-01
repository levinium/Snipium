using System.Runtime.Versioning;
using Avalonia;
using Snipium.App.Services;
using Snipium.Core.Storage;
using Snipium.Core.Settings;
using Snipium.Platform.Windows;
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

        if (OperatingSystem.IsWindows())
        {
            if (args is [ElevatedStart.SetUpArgument, var user]) return ElevatedStart.RunSetUp(user, Environment.ProcessPath!);
            args = WaitForPrevious(args);
        }

        // A second launch ("snipium --capture region", a file to edit, or just starting it again)
        // hands its request to the copy already in the tray and exits.
        if (SingleInstance.TryForward(args))
        {
            return 0;
        }

        if (OperatingSystem.IsWindows() && HandOverToAdministrator(args)) return 0;

        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write(e.Exception); e.SetObserved(); };
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    /// <summary>Snipium restarting itself: "--after 1234" lets that copy finish closing first.</summary>
    private static string[] WaitForPrevious(string[] args)
    {
        if (args is not ["--after", var id, .. var rest]) return args;
        try
        {
            using var previous = System.Diagnostics.Process.GetProcessById(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture));
            previous.WaitForExit(15_000);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has gone already.
        }
        return rest;
    }

    /// <summary>When the user wants Snipium to run as administrator and this copy isn't, starts one
    /// that is and passes the request on. False to carry on as this copy.</summary>
    [SupportedOSPlatform("windows")]
    private static bool HandOverToAdministrator(string[] args)
    {
        if (ElevatedStart.IsElevated || !SettingsStore.Load().RunAsAdministrator) return false;
        if (!ElevatedStart.IsSetUpFor(Environment.ProcessPath!) || !ElevatedStart.TryRun()) return false;

        // The task always starts it quietly in the tray; anything more is sent once it's listening.
        for (var i = 0; i < 40; i++)
        {
            if (SingleInstance.TryForward([.. args, "--tray"])) return true;
            Thread.Sleep(250);
        }
        return false;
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
