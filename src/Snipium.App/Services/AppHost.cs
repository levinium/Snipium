using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Snipium.App.Capture;
using Snipium.App.Editor;
using Snipium.App.Views;
using Snipium.Core.Ai;
using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Core.Settings;
using Snipium.Core.Storage;
using Snipium.Platform.Windows;

namespace Snipium.App.Services;

/// <summary>
/// The running app: owns the settings, the OS back-end, the AI, the history, the tray and every
/// window, and is what tray items, hotkeys and later launches call into. UI thread only.
/// </summary>
internal sealed class AppHost
{
    private readonly Application _app;
    private readonly IClassicDesktopStyleApplicationLifetime? _desktop;
    private readonly Lazy<IAiServices> _ai;
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;
    private UpdateWindow? _updateWindow;

    /// <param name="desktop">Null only in the headless UI check.</param>
    /// <param name="platform">The OS back-end; the UI check passes a do-nothing one.</param>
    public AppHost(Application app, IClassicDesktopStyleApplicationLifetime? desktop, IPlatform? platform = null)
    {
        _app = app;
        _desktop = desktop;
        Settings = SettingsStore.Load();
        ThemeService.Apply(app, Settings);
        Platform = platform ?? PlatformFactory.Create();
        History = new CaptureHistory();
        Clipboard = new ClipboardService(() => OpenWindows);
        Toasts = new ToastService { Enabled = Settings.ShowTrayNotifications };
        Updater = new Updater();
        Tray = new TrayController(this);
        Captures = new CaptureController(this);
        _ai = new Lazy<IAiServices>(() => new Snipium.Ai.AiServices(Snipium.Ai.AiServices.DefaultModelsFolder));
    }

    public AppSettings Settings { get; private set; }
    public IPlatform Platform { get; }
    public CaptureHistory History { get; }
    public ClipboardService Clipboard { get; }
    public ToastService Toasts { get; }
    public Updater Updater { get; }
    public TrayController Tray { get; }
    public CaptureController Captures { get; }
    public IAiServices Ai => _ai.Value;

    public static AppHost Current => ((App)Application.Current!).Host!;

    public IReadOnlyList<Window> OpenWindows => _desktop?.Windows ?? [];

    public void Start(CommandLine line)
    {
        if (!Tray.TryCreate())
        {
            Toasts.Show("Snipium couldn't add its tray icon", Tray.FailureReason + " Use Settings to quit.", important: true);
        }

        Platform.Hotkeys.Pressed += (_, action) => Dispatcher.UIThread.Post(() => Capture(action));
        ApplyHotkeys();

        Updater.StateChanged += (_, _) => Tray.Refresh();
        Updater.Start(Settings.CheckForUpdates);
        // After the updater: only an installed copy starts with the OS, and that's where it finds out.
        ApplyOsIntegration(firstRun: !Settings.Welcomed);

        SingleInstance.Listen(args => Dispatcher.UIThread.Post(() => Handle(CommandLine.Parse(args), fromLaunch: false)));
        History.Trim(Settings.HistoryLimit);

        if (!Settings.Welcomed)
        {
            Settings.Welcomed = true;
            SaveSettings();
            var key = Settings.Hotkeys.GetValueOrDefault(CaptureAction.Region);
            Toasts.Show("Snipium is running",
                string.IsNullOrEmpty(key)
                    ? "Click the Snipium icon in the tray to take a screenshot."
                    : $"Press {key} to take a screenshot, or click the Snipium icon in the tray.",
                [("Settings", ShowSettings)], important: true);
        }

        // Updated by hand, moved, or the task was deleted: say so rather than quietly not do it.
        if (Settings.RunAsAdministrator && Platform.Integration.IsAdministrator == false)
        {
            Toasts.Show("Snipium isn't running as administrator", "Windows has to be asked again.",
                [("Set up again", () => _ = ChangeAdministratorAsync(fromNote: true))], important: true);
        }

        Handle(line, fromLaunch: true);
    }

    private void Handle(CommandLine line, bool fromLaunch)
    {
        foreach (var file in line.Files) OpenFile(file);
        if (line.Settings) ShowSettings();
        // If it didn't work, Start has already said so.
        if (line.ConfirmAdministrator && Platform.Integration.IsAdministrator == true)
        {
            Toasts.Show("Snipium is now running as administrator", "It starts this way by itself from now on.", important: true);
        }
        if (line.Capture is { } action) Capture(action);
        // Started again with nothing to do (e.g. from the Start menu while in the tray): say where it is.
        if (!fromLaunch && line.Files.Count == 0 && !line.Settings && line.Capture is null && !line.Tray && !line.ConfirmAdministrator)
        {
            ShowSettings();
        }
    }

    public void Capture(CaptureAction action) => _ = Captures.RunAsync(action);

    // ---- Settings ----

    public void ApplySettings(AppSettings settings)
    {
        var hotkeysChanged = !settings.Hotkeys.OrderBy(p => p.Key).SequenceEqual(Settings.Hotkeys.OrderBy(p => p.Key));
        var startChanged = settings.StartWithOs != Settings.StartWithOs;
        var administratorChanged = settings.RunAsAdministrator != Settings.RunAsAdministrator;
        var printChanged = settings.TakeOverPrintScreen != Settings.TakeOverPrintScreen;
        Settings = settings;
        SaveSettings();
        ThemeService.Apply(_app, Settings);
        Toasts.Enabled = Settings.ShowTrayNotifications;
        Updater.SetAutomatic(Settings.CheckForUpdates);
        History.Trim(Settings.KeepHistory ? Settings.HistoryLimit : 0);
        if (hotkeysChanged || printChanged) ApplyHotkeys();
        if (startChanged || printChanged) ApplyOsIntegration(firstRun: false);
        Tray.Refresh();
        if (administratorChanged) _ = ChangeAdministratorAsync();
    }

    /// <summary>Sets up or removes running as administrator, as Settings says. Turning it on
    /// restarts Snipium, back into Settings or, from the note at start-up, to a note that it
    /// worked; turned off, it has ordinary rights from its next start.</summary>
    private async Task ChangeAdministratorAsync(bool fromNote = false)
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { } exe) return;
        if (!Settings.RunAsAdministrator)
        {
            await Task.Run(ElevatedStart.Remove);
            if (ElevatedStart.IsElevated) Toasts.Show("Snipium will run normally", "From the next time it starts.", important: true);
            return;
        }

        if (await Task.Run(() => OperatingSystem.IsWindows() ? ElevatedStart.SetUp(exe) : null) is { } problem)
        {
            Settings.RunAsAdministrator = false;
            SaveSettings();
            _settingsWindow?.Close();
            Toasts.Show("Snipium can't run as administrator", problem, important: true);
            return;
        }
        if (ElevatedStart.IsElevated) return;

        if (!ConfirmCloseEditors())
        {
            Toasts.Show("Restart Snipium to finish", "It runs as administrator from its next start.", important: true);
            return;
        }
        // An update that's waiting restarts Snipium too, and that start hands over just the same.
        if (Updater.ReadyVersion is not null)
        {
            RestartToUpdate();
            return;
        }
        var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in new[] { "--after", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), fromNote ? CommandLine.ConfirmAdministratorArgument : "--settings" }) start.ArgumentList.Add(a);
        using var _ = System.Diagnostics.Process.Start(start);
        Quit();
    }

    public void SaveSettings()
    {
        try { SettingsStore.Save(Settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toasts.Show("Couldn't save settings", e.Message, important: true); }
    }

    /// <summary>The shortcuts the OS refused at the last registration.</summary>
    public IReadOnlyList<HotkeyBinding> HotkeyFailures { get; private set; } = [];

    /// <summary>Registers the hotkeys; returns the ones the OS refused, for Settings to show.</summary>
    public IReadOnlyList<HotkeyBinding> ApplyHotkeys() => HotkeyFailures = RegisterHotkeys();

    private IReadOnlyList<HotkeyBinding> RegisterHotkeys()
    {
        var bindings = Settings.HotkeyBindings();
        if (!Settings.TakeOverPrintScreen)
        {
            bindings = [.. bindings.Where(b => b.Hotkey.Key != HotkeyKey.PrintScreen)];
        }
        try
        {
            return Platform.Hotkeys.Apply(bindings);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            return bindings;
        }
    }

    private void ApplyOsIntegration(bool firstRun)
    {
        var integration = Platform.Integration;
        try
        {
            // Inside an AppImage the process path is a mount that's gone once Snipium quits;
            // APPIMAGE is the file itself.
            var appImage = OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("APPIMAGE") : null;
            var exe = string.IsNullOrEmpty(appImage) ? Environment.ProcessPath : appImage;
            if (exe is not null && integration.StartsWithOs != Settings.StartWithOs && Updater.IsInstalled)
            {
                integration.SetStartWithOs(Settings.StartWithOs, exe);
            }

            if (integration.OsPrintScreenDisabled is { } disabled && disabled != Settings.TakeOverPrintScreen)
            {
                if (!integration.TrySetOsPrintScreenDisabled(Settings.TakeOverPrintScreen, out var message) && message is not null && firstRun)
                {
                    Toasts.Show("Print Screen", message, important: true);
                }
            }
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
        }
    }

    // ---- Windows ----

    public void ShowSettings()
    {
        if (_settingsWindow is { } open)
        {
            ForegroundHelper.BringToFront(open);
            return;
        }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        ForegroundHelper.BringToFront(_settingsWindow);
    }

    public void ShowHistory()
    {
        if (_historyWindow is { } open)
        {
            ForegroundHelper.BringToFront(open);
            return;
        }
        _historyWindow = new HistoryWindow(this);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        ForegroundHelper.BringToFront(_historyWindow);
    }

    /// <summary>Checks for updates in a window that shows how it goes.</summary>
    public void ShowUpdates()
    {
        // Joins a check that's already running. First, so the window opens on "Checking".
        _ = Updater.CheckNowAsync();
        if (_updateWindow is { } open)
        {
            ForegroundHelper.BringToFront(open);
            return;
        }
        _updateWindow = new UpdateWindow(Updater, RestartToUpdate);
        _updateWindow.Closed += (_, _) => _updateWindow = null;
        ForegroundHelper.BringToFront(_updateWindow);
    }

    public EditorWindow OpenEditor(PixelImage image, string? path = null, string? historyId = null)
    {
        var editor = new EditorWindow(this, image, path, historyId);
        editor.Show();
        ForegroundHelper.BringToFront(editor);
        return editor;
    }

    public void OpenBlankEditor() => OpenEditor(BlankImage(1280, 800));

    public static PixelImage BlankImage(int width, int height)
    {
        var image = new PixelImage(width, height);
        Array.Fill(image.Pixels, (byte)255);
        return image;
    }

    public void OpenFile(string path)
    {
        try
        {
            OpenEditor(ImageIO.Load(path), path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Toasts.Show("Couldn't open " + Path.GetFileName(path), e.Message, important: true);
        }
    }

    public async Task OpenFileInEditorAsync(TopLevel? owner = null)
    {
        var top = owner ?? (TopLevel?)OpenWindows.FirstOrDefault(w => w.IsVisible) ?? new Window();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open image",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.ico"] }],
        });
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is { } path) OpenFile(path);
        }
    }

    public async Task OpenClipboardInEditorAsync()
    {
        if (await Clipboard.GetImageAsync() is { } image)
        {
            OpenEditor(image);
        }
        else
        {
            Toasts.Show("No image on the clipboard", "Copy an image or an image file first.");
        }
    }

    public void Pin(PixelImage image, PixelPoint? at = null)
    {
        var pin = new PinWindow(this, image);
        if (at is { } p) pin.Position = p;
        pin.Show();
    }

    // ---- Output ----

    public async Task<bool> CopyAsync(PixelImage image, bool toast = true)
    {
        try
        {
            await Clipboard.SetImageAsync(image);
            if (toast) Toasts.Show("Copied to the clipboard", $"{image.Width} × {image.Height} pixels");
            return true;
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            Toasts.Show("Couldn't copy the image", e.Message, important: true);
            return false;
        }
    }

    /// <summary>Saves to the capture folder under the file-name pattern. Returns the path, or null.</summary>
    public async Task<string?> SaveToFolderAsync(PixelImage image, string? historyId = null, string? app = null, string? title = null, bool toast = true)
    {
        try
        {
            var folder = Settings.EffectiveSaveFolder;
            Directory.CreateDirectory(folder);
            var name = FileNamer.Expand(Settings.FileNamePattern, DateTime.Now, image.Width, image.Height, app, title);
            var path = FileNamer.UniquePath(folder, name, FileNamer.Extension(Settings.Format));
            var bytes = await Task.Run(() => ImageIO.Encode(image, Settings.Format, Settings.JpegQuality));
            await File.WriteAllBytesAsync(path, bytes);
            if (historyId is not null) History.MarkSaved(historyId, path);
            if (Settings.OpenFolderAfterSave) Platform.Integration.RevealInFileManager(path);
            if (toast)
            {
                Toasts.Show("Saved", path, [("Show in folder", () => Platform.Integration.RevealInFileManager(path)), ("Open", () => OpenFile(path))]);
            }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toasts.Show("Couldn't save the image", e.Message, important: true);
            return null;
        }
    }

    // ---- Updates and quitting ----

    public Task CheckForUpdatesAsync() => Updater.CheckNowAsync();

    public void RestartToUpdate()
    {
        if (!ConfirmCloseEditors()) return;
        Tray.Dispose();
        Platform.Hotkeys.Dispose();
        Updater.RestartToUpdate();
    }

    public void Quit()
    {
        if (!ConfirmCloseEditors()) return;
        Updater.ApplyOnExit();
        Tray.Dispose();
        try { Platform.Dispose(); } catch (Exception e) { CrashLog.Write(e); }
        if (_ai.IsValueCreated) _ai.Value.Dispose();
        _desktop?.Shutdown();
    }

    /// <summary>Editors with unsaved work are brought forward; quitting goes ahead only when none
    /// have unsaved changes (the editor's own close asks).</summary>
    private bool ConfirmCloseEditors()
    {
        var dirty = OpenWindows.OfType<EditorWindow>().Where(e => e.HasUnsavedChanges).ToList();
        if (dirty.Count == 0) return true;
        ForegroundHelper.BringToFront(dirty[0]);
        dirty[0].ShowUnsavedNotice();
        return false;
    }
}
