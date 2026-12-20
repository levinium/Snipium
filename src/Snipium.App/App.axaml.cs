using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Snipium.App.Services;

namespace Snipium.App;

public partial class App : Application
{
    internal AppHost? Host { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Last chance for an error no screen caught: logged, said in a toast, app keeps running.
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                CrashLog.Write(e.Exception);
                Host?.Toasts.Show("Something went wrong", e.Exception.Message);
                e.Handled = true;
            };

            Host = new AppHost(this, desktop);
            var line = CommandLine.Parse(desktop.Args ?? []);
            Dispatcher.UIThread.Post(() => Host.Start(line), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
