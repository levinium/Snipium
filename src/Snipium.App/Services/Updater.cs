using System.Reflection;
using Avalonia.Threading;
using Velopack;

namespace Snipium.App.Services;

/// <summary>How far the last check for updates got.</summary>
internal enum UpdateState { Idle, Checking, UpToDate, Downloading, Ready, CheckFailed, DownloadFailed, NotInstalled }

/// <summary>
/// Updates: checks at start-up, every four hours and on "Check for updates…"; downloads in the
/// background, then the tray offers "Restart to update". A downloaded update is also applied
/// whenever Snipium quits, so it's never more than one restart behind.
/// The list of releases is read from the repository's updates branch (see ReleaseFeedSource), so
/// checking never counts as a download of a release.
/// </summary>
/// <param name="connect">Makes the update manager; the UI check passes one with a made-up feed.</param>
internal sealed class Updater(Func<UpdateManager>? connect = null)
{
    private const string Repository = "https://github.com/levinium/Snipium";
    private const string Feed = "https://raw.githubusercontent.com/levinium/Snipium/updates/";
    private static readonly TimeSpan Every = TimeSpan.FromHours(4);

    private UpdateManager? _manager;
    private UpdateInfo? _ready;
    private Task? _running;
    private bool _enabled;

    /// <summary>A new state. Raised on the UI thread, as is <see cref="ProgressChanged"/>.</summary>
    public event EventHandler? StateChanged;

    /// <summary>The download got further. Separate, so the tray menu isn't rebuilt for every percent.</summary>
    public event EventHandler? ProgressChanged;

    public string Version { get; } = RunningVersion();
    public bool IsInstalled { get; private set; }
    public UpdateState State { get; private set; }
    public string Status { get; private set; } = "";

    /// <summary>Percent of the download, while there is one.</summary>
    public int Progress { get; private set; }

    /// <summary>The newer version the last check found, downloaded or not.</summary>
    public string? FoundVersion { get; private set; }
    public string? ReadyVersion { get; private set; }

    public void Start(bool automatic)
    {
        _enabled = automatic;
        try
        {
            var manager = connect?.Invoke() ?? new UpdateManager(new ReleaseFeedSource(Repository, Feed));
            if (!manager.IsInstalled)
            {
                SetState(UpdateState.NotInstalled, "Updates work in installed copies only.");
                return;
            }
            _manager = manager;
            IsInstalled = true;
        }
        catch (Exception)
        {
            SetState(UpdateState.NotInstalled, "Updates work in installed copies only.");
            return;
        }

        _ = LoopAsync();
    }

    public void SetAutomatic(bool automatic) => _enabled = automatic;

    public Task CheckNowAsync()
    {
        if (_running is { IsCompleted: false }) return _running;
        return _running = CheckAsync();
    }

    public void RestartToUpdate()
    {
        if (_manager is { } m && _ready is { } u) m.ApplyUpdatesAndRestart(u.TargetFullRelease, ["--tray"]);
    }

    /// <summary>Called on quit: installs a downloaded update once Snipium has exited.</summary>
    public void ApplyOnExit()
    {
        try
        {
            if (_manager is { } m && _ready is { } u) m.WaitExitThenApplyUpdates(u.TargetFullRelease, silent: true, restart: false);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
        }
    }

    public static string RunningVersion()
    {
        var version = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+');
        return plus < 0 ? version : version[..plus];
    }

    private async Task LoopAsync()
    {
        while (_ready is null)
        {
            if (_enabled) await CheckNowAsync();
            await Task.Delay(Every);
        }
    }

    private async Task CheckAsync()
    {
        if (_manager is not { } manager)
        {
            SetState(UpdateState.NotInstalled, "Updates work in installed copies only.");
            return;
        }
        if (_ready is not null) return;

        SetState(UpdateState.Checking, "Checking for updates…");
        try
        {
            if (await manager.CheckForUpdatesAsync() is not { } update)
            {
                SetState(UpdateState.UpToDate, $"Up to date (checked {DateTime.Now:t}).");
                return;
            }

            var version = update.TargetFullRelease.Version.ToString();
            FoundVersion = version;
            Progress = 0;
            SetState(UpdateState.Downloading, $"Downloading version {version}…");
            await manager.DownloadUpdatesAsync(update, SetProgress);
            _ready = update;
            ReadyVersion = version;
            SetState(UpdateState.Ready, $"Version {version} is ready. Restart Snipium to use it.");
        }
        catch (Exception)
        {
            // Offline, rate-limited or GitHub unreachable: say so; the timer tries again later.
            if (State == UpdateState.Downloading) SetState(UpdateState.DownloadFailed, $"Couldn't download version {FoundVersion} (tried {DateTime.Now:t}).");
            else SetState(UpdateState.CheckFailed, $"Couldn't check for updates (tried {DateTime.Now:t}).");
        }
    }

    /// <summary>Called on whichever thread is downloading.</summary>
    private void SetProgress(int percent) => Dispatcher.UIThread.Post(() =>
    {
        if (State != UpdateState.Downloading || percent == Progress) return;
        Progress = percent;
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    });

    private void SetState(UpdateState state, string text)
    {
        State = state;
        Status = text;
        Dispatcher.UIThread.Post(() => StateChanged?.Invoke(this, EventArgs.Empty));
    }
}
