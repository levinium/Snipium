using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Snipium.App.Services;

namespace Snipium.App.Views;

/// <summary>
/// "Check for updates…" from the tray: says it's checking, then that this is the latest version,
/// or downloads the new one and offers to restart into it. It only shows what the
/// <see cref="Updater"/> is doing, so closing it stops nothing.
/// </summary>
internal sealed class UpdateWindow : Window
{
    private readonly Updater _updater;
    private readonly SymbolIcon _icon = new() { FontSize = 32, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 16, 0) };
    private readonly TextBlock _title = new() { FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detail = new() { Classes = { "rowHint" }, FontSize = 13, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 4, MinHeight = 4, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _act = new() { Classes = { "accent" }, MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _close = new() { Content = "Close", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };

    public UpdateWindow(Updater updater, Action restart)
    {
        _updater = updater;
        Title = "Snipium Update";
        // One size for every stage, so nothing jumps and Close stays where it is.
        Width = 420;
        Height = 190;
        CanResize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Bind(BackgroundProperty, this.GetResourceObservable("SettingsBg"));
        var icon = new Uri("avares://Snipium/Assets/snipium.ico");
        if (Avalonia.Platform.AssetLoader.Exists(icon)) Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(icon));

        _act.Click += (_, _) =>
        {
            if (_updater.State == UpdateState.Ready) restart();
            else _ = _updater.CheckNowAsync();
        };
        _close.Click += (_, _) => Close();
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);

        var text = new StackPanel { Children = { _title, _detail, _progress } };
        var top = new DockPanel { Children = { _icon, text } };
        DockPanel.SetDock(_icon, Dock.Left);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _act, _close },
        };
        var root = new DockPanel { Margin = new Thickness(20), Children = { buttons, top } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        Content = root;

        _updater.StateChanged += OnChanged;
        _updater.ProgressChanged += OnChanged;
        Closed += (_, _) =>
        {
            _updater.StateChanged -= OnChanged;
            _updater.ProgressChanged -= OnChanged;
        };
        Refresh();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        var found = _updater.FoundVersion;
        var (symbol, title, detail, action) = _updater.State switch
        {
            UpdateState.UpToDate => (Symbol.CheckmarkCircle, "You have the latest version", $"Snipium {_updater.Version} is up to date.", null),
            UpdateState.Downloading => (Symbol.ArrowDownload, $"Downloading Snipium {found}…",
                "You can close this window. The download carries on, and the tray menu offers the update when it's ready.", null),
            UpdateState.Ready => (Symbol.ArrowCircleUp, $"Snipium {found} is ready to install",
                $"You have {_updater.Version}. Snipium closes, installs the update and starts again.", "Install and restart"),
            UpdateState.CheckFailed => (Symbol.ErrorCircle, "Couldn't check for updates", "Check your internet connection, then try again.", "Try again"),
            UpdateState.DownloadFailed => (Symbol.ErrorCircle, $"Couldn't download Snipium {found}", "Check your internet connection, then try again.", "Try again"),
            UpdateState.NotInstalled => (Symbol.Info, "This copy doesn't update itself", "Updates work in installed copies only.", null),
            _ => (Symbol.ArrowSync, "Checking for updates…", $"You have Snipium {_updater.Version}.", (string?)null),
        };
        _icon.Symbol = symbol;
        _icon.Bind(ForegroundProperty, this.GetResourceObservable(
            _updater.State is UpdateState.CheckFailed or UpdateState.DownloadFailed ? "DangerText" : "SystemAccentColor",
            c => c is Color colour ? new SolidColorBrush(colour) : c));
        _title.Text = title;
        _detail.Text = detail;
        _progress.IsVisible = _updater.State is UpdateState.Idle or UpdateState.Checking or UpdateState.Downloading;
        // No figure until the first bytes are in.
        _progress.IsIndeterminate = _updater.State != UpdateState.Downloading || _updater.Progress == 0;
        _progress.Value = _updater.Progress;
        _act.IsVisible = action is not null;
        _act.Content = action;
    }
}
