using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Snipium.App.Services;
using Snipium.Core.Ai;
using Snipium.Core.Hotkeys;
using Snipium.Core.Settings;
using Snipium.Core.Storage;

namespace Snipium.App.Views;

/// <summary>
/// Settings. Changes are held until Save, so a slip (a shortcut recorded by mistake) can be
/// thrown away with Discard; closing with unsaved changes asks. Laid out like the OS's own
/// settings: a page list on the left; on each page, groups of rows in cards, each row a title,
/// a line of explanation and its control on the right, all controls one width and lined up.
/// Rows that depend on another setting grey out while it's off.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly AppHost _host;
    private AppSettings _s;
    private string _savedJson;
    private readonly Button _save;
    private readonly Button _discard;
    private readonly TextBlock _saveState = new() { VerticalAlignment = VerticalAlignment.Center, Classes = { "rowHint" } };
    private readonly Border _saveBar;
    private bool _justSaved;
    private int _saveCount;
    private bool _closeConfirmed;
    private const double ControlWidth = 250;
    private readonly ContentControl _page = new();
    private readonly ScrollViewer _scroll;
    private readonly ListBox _nav = new() { Classes = { "nav" } };
    private readonly List<(Control Control, Func<bool> Enabled)> _dependents = [];

    private static readonly (string Name, Symbol Icon, string Blurb)[] Pages =
    [
        ("General", Symbol.Settings, "Look, start-up and updates."),
        ("Capture", Symbol.Screenshot, "What happens when you take a screenshot."),
        ("Shortcuts", Symbol.Keyboard, "Keys for each kind of capture."),
        ("Saving", Symbol.Save, "Where captures go and what they're called."),
        ("Editor", Symbol.ImageEdit, "How new markup starts out."),
        ("AI", Symbol.Sparkle, "Tools that run on this computer. Nothing is uploaded."),
        ("History", Symbol.History, "Recent captures, kept in case you forget to save."),
        ("About", Symbol.Info, ""),
    ];

    public SettingsWindow(AppHost host)
    {
        _host = host;
        _s = host.Settings.Clone();
        _savedJson = _s.ToJson();
        Title = "Snipium Settings";
        Width = 920;
        Height = 700;
        MinWidth = 680;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Dyn(this, BackgroundProperty, "SettingsBg");
        if (Avalonia.Platform.AssetLoader.Exists(new Uri("avares://Snipium/Assets/snipium.ico")))
        {
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Snipium/Assets/snipium.ico")));
        }

        _nav.ItemsSource = Pages.Select(p => NavItem(p.Icon, p.Name)).ToList();
        _nav.Background = Brushes.Transparent;
        _nav.SelectionChanged += (_, _) => ShowPage(_nav.SelectedIndex);

        var side = new DockPanel { Width = 220, Margin = new Thickness(12, 16, 4, 12) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(10, 0, 0, 14) };
        var logoUri = new Uri("avares://Snipium/Assets/snipium-256.png");
        if (Avalonia.Platform.AssetLoader.Exists(logoUri))
        {
            brand.Children.Add(new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(logoUri)), Width = 28, Height = 28 });
        }
        brand.Children.Add(new TextBlock { Text = "Settings", FontSize = 16, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(brand, Dock.Top);
        side.Children.Add(brand);
        side.Children.Add(_nav);

        _scroll = new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(28, 22, 28, 32), Child = _page },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 96, IsEnabled = false };
        _save.Click += (_, _) => Save();
        _discard = new Button { Content = "Discard changes", MinWidth = 96, IsEnabled = false };
        _discard.Click += (_, _) => Discard();
        var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MaxWidth = 720 };
        barGrid.Children.Add(_saveState);
        Grid.SetColumn(_discard, 1);
        Grid.SetColumn(_save, 2);
        _save.Margin = new Thickness(8, 0, 0, 0);
        barGrid.Children.Add(_discard);
        barGrid.Children.Add(_save);
        // Only there when there's something to save (and, briefly, to say it was saved).
        _saveBar = new Border { Classes = { "savebar" }, Child = barGrid, IsVisible = false };

        var main = new DockPanel();
        DockPanel.SetDock(_saveBar, Dock.Bottom);
        main.Children.Add(_saveBar);
        main.Children.Add(_scroll);

        var root = new DockPanel();
        DockPanel.SetDock(side, Dock.Left);
        root.Children.Add(side);
        root.Children.Add(main);
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.S && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) && IsDirty) { Save(); e.Handled = true; }
        };
        Closing += OnClosing;
        UpdateSaveBar();

        _nav.SelectedIndex = 0;
        host.Updater.StateChanged += OnUpdaterChanged;
        Closed += (_, _) =>
        {
            host.Updater.StateChanged -= OnUpdaterChanged;
            _overlayPreview?.Dispose();
        };
    }

    private void OnUpdaterChanged(object? sender, EventArgs e)
    {
        if (_nav.SelectedIndex == Pages.Length - 1) ShowPage(_nav.SelectedIndex);
    }

    private bool IsDirty => _s.ToJson() != _savedJson;

    /// <summary>A setting was changed (not yet saved).</summary>
    private void Commit()
    {
        _overlayPreview?.Refresh();
        UpdateDependents();
        UpdateSaveBar();
    }

    private void UpdateSaveBar()
    {
        var dirty = IsDirty;
        if (dirty) _justSaved = false;
        _save.IsEnabled = _discard.IsEnabled = dirty;
        _save.IsVisible = _discard.IsVisible = dirty;
        _saveState.Text = dirty ? "You have unsaved changes." : "✓ Saved";
        _saveBar.IsVisible = dirty || _justSaved;
    }

    internal void Save()
    {
        _host.ApplySettings(_s.Clone());
        _savedJson = _s.ToJson();
        _justSaved = true;
        _ = HideSavedNoteAsync(++_saveCount);
        UpdateSaveBar();
        if (_nav.SelectedIndex == 2) ShowPage(2);
    }

    /// <summary>Takes the "Saved" note away after a moment, unless another save came since.</summary>
    private async Task HideSavedNoteAsync(int save)
    {
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (save != _saveCount || !_justSaved) return;
            _justSaved = false;
            UpdateSaveBar();
        });
    }

    internal void Discard()
    {
        _s = _host.Settings.Clone();
        _savedJson = _s.ToJson();
        ShowPage(_nav.SelectedIndex);
        UpdateSaveBar();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || !IsDirty) return;
        e.Cancel = true;
        var body = new TextBlock { Text = "Save your changes to Snipium's settings?", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        switch (await Dialog.ChooseAsync(this, "Unsaved changes", body, "Save", "Don't save", "Cancel"))
        {
            case 0:
                Save();
                break;
            case 1:
                break;
            default:
                return;
        }
        _closeConfirmed = true;
        Close();
    }

    private void UpdateDependents()
    {
        foreach (var (control, enabled) in _dependents) control.IsEnabled = enabled();
    }

    /// <summary>For the UI check.</summary>
    internal void SelectPage(int index) => _nav.SelectedIndex = index;

    private int _shownPage = -1;

    private void ShowPage(int index)
    {
        index = Math.Clamp(index, 0, Pages.Length - 1);
        // Rebuilding the page you're on (after a change) keeps your place in it.
        var keep = index == _shownPage ? _scroll.Offset : default;
        _shownPage = index;
        _dependents.Clear();
        var page = new StackPanel { MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(new TextBlock { Text = Pages[index].Name, FontSize = 26, FontWeight = FontWeight.SemiBold });
        if (Pages[index].Blurb.Length > 0)
        {
            page.Children.Add(new TextBlock { Text = Pages[index].Blurb, Classes = { "rowHint" }, FontSize = 13, Margin = new Thickness(0, 4, 0, 0) });
        }
        switch (index)
        {
            case 0: General(page); break;
            case 1: Capture(page); break;
            case 2: Shortcuts(page); break;
            case 3: Saving(page); break;
            case 4: EditorPage(page); break;
            case 5: Ai(page); break;
            case 6: History(page); break;
            default: About(page); break;
        }
        _page.Content = page;
        UpdateDependents();
        if (keep != default) Avalonia.Threading.Dispatcher.UIThread.Post(() => _scroll.Offset = keep, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // ---- Building blocks ----

    private static void Dyn(AvaloniaObject target, AvaloniaProperty property, string key) =>
        target[!property] = new DynamicResourceExtension(key);

    private static Control NavItem(Symbol icon, string name)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        var pill = new Border { Classes = { "pill" }, Width = 3, Height = 16, CornerRadius = new CornerRadius(2), Margin = new Thickness(-6, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var symbol = new SymbolIcon { Symbol = icon, FontSize = 18, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = name, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(symbol, 1);
        Grid.SetColumn(text, 2);
        grid.Children.Add(pill);
        grid.Children.Add(symbol);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>A titled card; rows added to the returned panel get hairlines between them.</summary>
    private static StackPanel Group(Panel page, string? title = null)
    {
        if (title is not null) page.Children.Add(new TextBlock { Text = title, Classes = { "groupTitle" } });
        else page.Children.Add(new Border { Height = 18 });
        var rows = new StackPanel();
        page.Children.Add(new Border { Classes = { "group" }, Child = rows });
        return rows;
    }

    private static void AddRow(StackPanel group, Control row)
    {
        if (group.Children.Count > 0) group.Children.Add(new Border { Classes = { "divider" } });
        group.Children.Add(row);
    }

    /// <summary>Icon, title and explanation on the left; the control on the right.</summary>
    private Control Row(StackPanel group, string title, string? hint, Control? control, Symbol? icon = null, Func<bool>? enabledWhen = null, bool stack = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(16, 12), MinHeight = 40 };
        if (icon is { } sym)
        {
            var glyph = new SymbolIcon { Symbol = sym, FontSize = 20, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            Dyn(glyph, SymbolIcon.ForegroundProperty, "Subtle");
            grid.Children.Add(glyph);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = title, Classes = { "rowTitle" } });
        if (hint is not null) text.Children.Add(new TextBlock { Text = hint, Classes = { "rowHint" } });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (control is not null)
        {
            if (stack)
            {
                // A wide control (path, text box) goes under the title instead of beside it.
                var under = new StackPanel { Spacing = 8 };
                grid.Children.Remove(text);
                under.Children.Add(text);
                under.Children.Add(control);
                Grid.SetColumn(under, 1);
                Grid.SetColumnSpan(under, 2);
                grid.Children.Add(under);
            }
            else
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, 2);
                grid.Children.Add(control);
            }
        }
        AddRow(group, grid);
        if (enabledWhen is not null) _dependents.Add((grid, enabledWhen));
        return grid;
    }

    private void Toggle(StackPanel group, string title, string? hint, bool value, Action<bool> set, Symbol? icon = null, Func<bool>? enabledWhen = null)
    {
        var toggle = new ToggleSwitch { IsChecked = value, OnContent = "On", OffContent = "Off", MinWidth = 0 };
        toggle.IsCheckedChanged += (_, _) => { set(toggle.IsChecked == true); Commit(); };
        Row(group, title, hint, toggle, icon, enabledWhen);
    }

    private void Choice<T>(StackPanel group, string title, string? hint, (T Value, string Text)[] options, T current, Action<T> set, Symbol? icon = null, Func<bool>? enabledWhen = null)
    {
        var combo = new ComboBox
        {
            ItemsSource = options.Select(o => o.Text).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, current))),
            Width = ControlWidth,
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            set(options[combo.SelectedIndex].Value);
            Commit();
        };
        Row(group, title, hint, combo, icon, enabledWhen);
    }

    /// <summary>
    /// A number picked from sensible steps, its unit in the text ("5 seconds", "8× zoom"), so
    /// every control is a dropdown of one width. A value set by hand in the file is kept.
    /// </summary>
    private void NumberChoice(StackPanel group, string title, string? hint, int[] steps, int current, Func<int, string> text, Action<int> set, Symbol? icon = null, Func<bool>? enabledWhen = null)
    {
        var values = steps.Contains(current) ? steps : [.. steps.Append(current).Order()];
        Choice(group, title, hint, [.. values.Select(v => (v, text(v)))], current, set, icon, enabledWhen);
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private static Control Swatches(IEnumerable<string> colours, string current, Action<string> pick)
    {
        var panel = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var hex in colours)
        {
            var on = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase);
            var b = new Button
            {
                Classes = { "swatch" },
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.Parse(hex)),
                Margin = new Thickness(6, 0, 0, 0),
                Content = on ? new SymbolIcon { Symbol = Symbol.Checkmark, FontSize = 14, Foreground = Brushes.White } : null,
            };
            ToolTip.SetTip(b, hex);
            if (on) b.Classes.Add("on");
            b.Click += (_, _) => pick(hex);
            panel.Children.Add(b);
        }
        return panel;
    }

    private static Control InfoBar(string text, bool warn, Symbol? icon = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var sym = new SymbolIcon { Symbol = icon ?? (warn ? Symbol.Warning : Symbol.Info), FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        Dyn(sym, SymbolIcon.ForegroundProperty, warn ? "WarnIcon" : "SystemAccentColor");
        grid.Children.Add(sym);
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        var bar = new Border { Classes = { "infobar" }, Child = grid, Margin = new Thickness(0, 16, 0, 0) };
        if (warn) bar.Classes.Add("warn");
        return bar;
    }

    private static Button Action(string text, Symbol? icon, System.Action click, params string[] classes)
    {
        var b = new Button { Content = icon is { } s ? Ui.IconText(s, text) : text };
        foreach (var c in classes) b.Classes.Add(c);
        b.Click += (_, _) => click();
        return b;
    }

    private static StackPanel Buttons(params Control[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    private static string OsName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "my Mac" : "my computer";

    // ---- Pages ----

    private void General(Panel page)
    {
        var look = Group(page, "Appearance");
        Choice(look, "Theme", "Light, dark, or follow the system.",
            [(ThemeChoice.System, "Same as the system"), (ThemeChoice.Light, "Light"), (ThemeChoice.Dark, "Dark")],
            _s.Theme, v => _s.Theme = v, Symbol.DarkTheme);
        Row(look, "Accent colour", "Buttons, selections and highlights.",
            Swatches(["#3B82F6", "#12939A", "#8B5CF6", "#EC4899", "#E5243B", "#F97316", "#22C55E", "#64748B"], _s.AccentColor, hex =>
            {
                _s.AccentColor = hex;
                Commit();
                ShowPage(0);
            }), Symbol.Color);

        var start = Group(page, "Start-up and notifications");
        Toggle(start, $"Start with {OsName}", _host.Updater.IsInstalled ? "Snipium waits in the tray, ready for Print Screen." : "Takes effect in the installed app; this is a development copy.",
            _s.StartWithOs, v => _s.StartWithOs = v, Symbol.Power);
        if (_host.Platform.Integration.IsAdministrator is { } administrator)
        {
            Toggle(start, "Run as administrator",
                (administrator, _host.Settings.RunAsAdministrator) switch
                {
                    (true, true) => "Snipium is running as administrator now. ",
                    (true, false) => "Snipium is still running as administrator, until it next starts. ",
                    (false, true) => "Not in effect yet. ",
                    _ => "",
                } +
                "For when Esc or a shortcut doesn't work over a game or program that runs as administrator. " +
                "Off is safer, and lets you drag files in from File Explorer.",
                _s.RunAsAdministrator, v => _s.RunAsAdministrator = v, Symbol.Shield);
        }
        Toggle(start, "Notifications", "A short note when a capture is saved or copied, or text is found.",
            _s.ShowTrayNotifications, v => _s.ShowTrayNotifications = v, Symbol.Alert);

        var updates = Group(page, "Updates");
        Toggle(updates, "Check for updates automatically", "From GitHub, in the background. Checking never counts as a download.",
            _s.CheckForUpdates, v => _s.CheckForUpdates = v, Symbol.ArrowSync);
    }

    private void Capture(Panel page)
    {
        if (_host.Platform.Capture.UnavailableReason is { } why) page.Children.Add(InfoBar(why, warn: true));

        var after = Group(page, "After a capture");
        Choice(after, "Then", "The preview offers save, copy, edit and pin.", [
            (AfterCapture.ShowPreview, "Show a preview"),
            (AfterCapture.CopyToClipboard, "Copy it"),
            (AfterCapture.SaveToFolder, "Save it"),
            (AfterCapture.CopyAndSave, "Copy and save it"),
            (AfterCapture.OpenEditor, "Open it in the editor"),
        ], _s.AfterCapture, v => _s.AfterCapture = v, Symbol.ArrowForward);
        NumberChoice(after, "Hide the preview", "Or keep it until you choose what to do.", [0, 3, 5, 8, 10, 15, 30, 60], _s.PreviewSeconds,
            v => v == 0 ? "Keep it open" : "After " + Plural(v, "second", "seconds"), v => _s.PreviewSeconds = v,
            Symbol.Timer, () => _s.AfterCapture == AfterCapture.ShowPreview);
        Toggle(after, "Always copy to the clipboard too", "Ready to paste, whatever else happens.",
            _s.AlwaysCopyToClipboard, v => _s.AlwaysCopyToClipboard = v, Symbol.Copy,
            () => _s.AfterCapture is not (AfterCapture.CopyToClipboard or AfterCapture.CopyAndSave));
        var listen = Ui.ToolButton(Symbol.Play, "Hear it", () => { try { _host.Platform.Integration.PlayCaptureSound(); } catch (Exception e) { CrashLog.Write(e); } }, 16);
        var sound = new ToggleSwitch { IsChecked = _s.PlaySound, OnContent = "On", OffContent = "Off", MinWidth = 0 };
        sound.IsCheckedChanged += (_, _) => { _s.PlaySound = sound.IsChecked == true; Commit(); };
        Row(after, "Shutter sound", "A camera click when a capture is taken.", Buttons(listen, sound), Symbol.Speaker2);

        var select = Group(page, "Selecting an area");
        Toggle(select, "Highlight windows", _host.Platform.Windows.IsSupported ? "Point at a window and click to capture just that window." : "Not available on this desktop.",
            _s.DetectWindows, v => _s.DetectWindows = v, Symbol.Window, () => _host.Platform.Windows.IsSupported);
        Toggle(select, "Include the mouse pointer", null, _s.IncludeCursor, v => _s.IncludeCursor = v, Symbol.CursorClick);
        NumberChoice(select, "Delayed capture waits", "Time to open a menu or hover something first.", [1, 2, 3, 5, 10, 15, 30], _s.DelaySeconds,
            v => Plural(v, "second", "seconds"), v => _s.DelaySeconds = v, Symbol.HourglassHalf);

        // Most people keep these as they are; the preview shows each change as it's made.
        var look = Group(page, "Magnifier and crosshair");
        _overlayPreview?.Dispose();
        _overlayPreview = new OverlayPreview(_s);
        var preview = new StackPanel { Spacing = 8, Margin = new Thickness(16, 14) };
        preview.Children.Add(_overlayPreview);
        preview.Children.Add(new TextBlock { Text = "Move the pointer over the preview to try it.", Classes = { "rowHint" }, HorizontalAlignment = HorizontalAlignment.Center });
        AddRow(look, preview);
        bool HasMagnifier() => _s.Magnifier != MagnifierStyle.Off;
        Choice(look, "Magnifier", "Zoomed pixels for lining up an edge exactly.", [
            (MagnifierStyle.Lens, "On the pointer"),
            (MagnifierStyle.Beside, "Beside the pointer"),
            (MagnifierStyle.Off, "Off"),
        ], _s.Magnifier, v => _s.Magnifier = v, Symbol.ZoomIn);
        Choice(look, "Shape", null, [(MagnifierShape.Round, "Round"), (MagnifierShape.Square, "Square")],
            _s.MagnifierShape, v => _s.MagnifierShape = v, Symbol.Circle, HasMagnifier);
        Choice(look, "Size", null, [(MagnifierSize.Small, "Small"), (MagnifierSize.Medium, "Medium"), (MagnifierSize.Large, "Large")],
            _s.MagnifierSize, v => _s.MagnifierSize = v, Symbol.ArrowMaximize, HasMagnifier);
        NumberChoice(look, "Zoom", "How much bigger it shows each pixel.", [4, 6, 8, 10, 12, 16], _s.MagnifierZoom,
            v => $"{v}× bigger", v => _s.MagnifierZoom = v, Symbol.ZoomFit, HasMagnifier);
        Choice(look, "Crosshair", null, [
            (CrosshairStyle.Full, "Across the screen"),
            (CrosshairStyle.Short, "Short, round the pointer"),
            (CrosshairStyle.Off, "Off"),
        ], _s.Crosshair, v => _s.Crosshair = v, Symbol.Add);
        Toggle(look, "Crosshair in the magnifier", "Lines through the magnified pixels, for lining up an edge.",
            _s.CrosshairInMagnifier, v => _s.CrosshairInMagnifier = v, Symbol.ZoomIn, HasMagnifier);
        Toggle(look, "Position tags", "The pointer's X and Y at the screen's edges.", _s.ShowPositionTags, v => _s.ShowPositionTags = v, Symbol.LineHorizontal1);
        Choice(look, "Colour", "For the magnifier's ring, the crosshair and the labels.", [
            (OverlayColour.Theme, "Match the theme"),
            (OverlayColour.Accent, "Accent colour"),
            (OverlayColour.White, "White"),
            (OverlayColour.Black, "Black"),
        ], _s.OverlayColour, v => _s.OverlayColour = v, Symbol.Color);
    }

    private void Shortcuts(Panel page)
    {
        if (_host.Platform.Hotkeys.UnavailableReason is { } why) page.Children.Add(InfoBar(why, warn: true));

        var prtsc = Group(page, "Print Screen");
        var osHint = OperatingSystem.IsWindows()
            ? "Turns off Windows' own Print Screen shortcut (Snipping Tool) so the key does one thing."
            : OperatingSystem.IsMacOS()
                ? "Macs have no Print Screen key: Snipium uses F13, where a PC keyboard's Print Screen arrives."
                : "Turns off the desktop's own screenshot shortcut where Snipium knows how.";
        Toggle(prtsc, "Use Print Screen for Snipium", osHint, _s.TakeOverPrintScreen, v => _s.TakeOverPrintScreen = v, Symbol.Keyboard);

        var keys = Group(page, "Shortcuts");
        (CaptureAction Action, string Text, Symbol Icon)[] rows =
        [
            (CaptureAction.Region, "Capture an area", Symbol.Screenshot),
            (CaptureAction.Window, "Capture the active window", Symbol.Window),
            (CaptureAction.FullScreen, "Capture all screens", Symbol.Desktop),
            (CaptureAction.ActiveMonitor, "Capture the screen under the pointer", Symbol.TabDesktop),
            (CaptureAction.LastRegion, "Capture the last area again", Symbol.ArrowRepeatAll),
            (CaptureAction.DelayedRegion, "Capture an area after a delay", Symbol.Timer),
            (CaptureAction.TextRegion, "Copy text from the screen", Symbol.ScanText),
            (CaptureAction.EditClipboard, "Edit the image on the clipboard", Symbol.ClipboardImage),
        ];
        var defaults = AppSettings.DefaultHotkeys();
        foreach (var (action, text, icon) in rows)
        {
            var value = _s.Hotkeys.GetValueOrDefault(action, "");
            var standard = defaults.GetValueOrDefault(action, "");
            var box = new HotkeyBox(value, suspend => _host.Platform.Hotkeys.Suspended = suspend) { Width = 240 }; // room for "Ctrl + Shift + PrintScreen"
            ToolTip.SetTip(box, "Click, then press the keys. Esc stops listening.");
            box.Changed += (_, v) => SetHotkey(action, v);
            // Small buttons beside each keycap; a button that doesn't apply stays as an empty
            // space so the keycaps line up.
            var clear = Ui.ToolButton(Symbol.Backspace, "Clear the keys (leaves this without a shortcut)", box.Clear, 16);
            var reset = Ui.ToolButton(Symbol.ArrowUndo, standard.Length > 0 ? $"Back to the default ({standard.Replace("+", " + ", StringComparison.Ordinal)})" : "Back to the default (none)",
                () => SetHotkey(action, standard), 16);
            Slot(clear, value.Length > 0);
            Slot(reset, !string.Equals(value, standard, StringComparison.OrdinalIgnoreCase));
            var controls = Buttons(box, clear, reset);
            controls.Spacing = 0;
            Row(keys, text, null, controls, icon);
        }
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(16, 10) };
        // Footer: problems from the last save on the left, "all back to defaults" on the right.
        var problems = new TextBlock { Classes = { "rowHint" }, VerticalAlignment = VerticalAlignment.Center };
        Dyn(problems, TextBlock.ForegroundProperty, "DangerText");
        _hotkeyProblems = problems;
        footer.Children.Add(problems);
        var resetAll = Action("Restore all defaults", Symbol.ArrowReset, () =>
        {
            _s.Hotkeys = AppSettings.DefaultHotkeys();
            Commit();
            ShowPage(2);
        });
        Grid.SetColumn(resetAll, 1);
        footer.Children.Add(resetAll);
        AddRow(keys, footer);
        ShowHotkeyProblems();

        var cli = Group(page, "From the command line");
        var command = new SelectableTextBlock
        {
            Text = "snipium --capture region\n  also: window, fullscreen, monitor, last, delayed, text, clipboard",
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 12,
        };
        Row(cli, "Run a capture from a script or launcher",
            OperatingSystem.IsLinux() ? "On Wayland, bind your desktop's own shortcuts to this command." : "For launchers, macros and desktops where you set shortcuts yourself.",
            new Border { Classes = { "infobar" }, Child = command, Padding = new Thickness(12, 8) }, Symbol.WindowConsole, stack: true);
    }

    private TextBlock? _hotkeyProblems;
    private OverlayPreview? _overlayPreview;

    private static void Slot(Button b, bool on)
    {
        b.Width = 36;
        b.Opacity = on ? 1 : 0;
        b.IsHitTestVisible = on;
        b.Focusable = on;
    }

    private void SetHotkey(CaptureAction action, string value)
    {
        // A key combination can do only one thing: take it from any other action.
        if (value.Length > 0)
        {
            foreach (var other in _s.Hotkeys.Where(p => p.Key != action && string.Equals(p.Value, value, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList())
            {
                _s.Hotkeys[other] = "";
            }
        }
        _s.Hotkeys[action] = value;
        Commit();
        ShowPage(2);
    }

    /// <summary>Shortcuts the OS refused when settings were last saved.</summary>
    private void ShowHotkeyProblems()
    {
        var failed = _host.HotkeyFailures;
        if (_hotkeyProblems is null) return;
        _hotkeyProblems.Text = failed.Count == 0 ? "" : "Couldn't use " + string.Join(", ", failed.Select(f => f.Hotkey.ToString())) + ": another app has it.";
    }

    private void Saving(Panel page)
    {
        var folder = Group(page, "Folder");
        var path = new TextBox
        {
            Text = _s.EffectiveSaveFolder,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 12,
        };
        var browse = Action("Change…", Symbol.FolderOpen, async () =>
        {
            var start = await StorageProvider.TryGetFolderFromPathAsync(_s.EffectiveSaveFolder);
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save captures in", SuggestedStartLocation = start });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } chosen)
            {
                _s.SaveFolder = chosen;
                Commit();
                ShowPage(3);
            }
        });
        var open = Action("Open", Symbol.Open, () =>
        {
            Directory.CreateDirectory(_s.EffectiveSaveFolder);
            _host.Platform.Integration.RevealInFileManager(_s.EffectiveSaveFolder);
        });
        var controls = new StackPanel { Spacing = 8 };
        controls.Children.Add(path);
        var buttons = Buttons(browse, open);
        if (!string.IsNullOrEmpty(_s.SaveFolder))
        {
            buttons.Children.Add(Action("Use Downloads", Symbol.ArrowDownload, () =>
            {
                _s.SaveFolder = "";
                Commit();
                ShowPage(3);
            }));
        }
        controls.Children.Add(buttons);
        Row(folder, "Save captures in", null, controls, Symbol.Folder, stack: true);
        Toggle(folder, "Show the file after saving", "Opens the folder with the new file selected.", _s.OpenFolderAfterSave, v => _s.OpenFolderAfterSave = v, Symbol.DocumentSearch);

        var name = Group(page, "File name");
        var pattern = new TextBox { Text = _s.FileNamePattern };
        var example = new TextBlock { Classes = { "rowHint" } };
        void ShowExample() => example.Text = "Example: " + FileNamer.Expand(pattern.Text ?? "", DateTime.Now, 1280, 720, "firefox", "GitHub") + FileNamer.Extension(_s.Format);
        pattern.TextChanged += (_, _) => { _s.FileNamePattern = pattern.Text ?? ""; ShowExample(); Commit(); };
        var tokens = new WrapPanel { Margin = new Thickness(0, 2, 0, -6) };
        foreach (var (token, label) in new[] { ("{yyyy}-{MM}-{dd}", "Date"), ("{HH}.{mm}.{ss}", "Time"), ("{app}", "App"), ("{title}", "Window title"), ("{w}×{h}", "Size") })
        {
            var chip = new Button { Classes = { "chip" }, Content = "+ " + label };
            ToolTip.SetTip(chip, "Adds " + token);
            chip.Click += (_, _) =>
            {
                var text = pattern.Text ?? "";
                var at = Math.Clamp(pattern.CaretIndex, 0, text.Length);
                var insert = (at > 0 && text[at - 1] != ' ' ? " " : "") + token;
                pattern.Text = text.Insert(at, insert);
                pattern.CaretIndex = at + insert.Length;
                Commit();
            };
            tokens.Children.Add(chip);
        }
        var nameStack = new StackPanel { Spacing = 6 };
        nameStack.Children.Add(pattern);
        nameStack.Children.Add(tokens);
        nameStack.Children.Add(example);
        Row(name, "Name new files", "Click a part to add it where the cursor is.", nameStack, Symbol.Rename, stack: true);
        ShowExample();

        var format = Group(page, "Format");
        Choice(format, "Save as", null,
            [(ImageFormat.Png, "PNG (sharp, best for screens)"), (ImageFormat.Jpeg, "JPEG (smaller, for photos)"), (ImageFormat.WebP, "WebP (small and sharp)"), (ImageFormat.Bmp, "BMP")],
            _s.Format, v => { _s.Format = v; ShowExample(); }, Symbol.Image);
        NumberChoice(format, "Quality", "JPEG and WebP only. Higher is sharper but bigger.", [50, 60, 70, 80, 85, 90, 95, 100], _s.JpegQuality,
            v => v switch { 100 => "100% (best)", 90 => "90% (recommended)", _ => $"{v}%" }, v => _s.JpegQuality = v, Symbol.Sparkle,
            () => _s.Format is ImageFormat.Jpeg or ImageFormat.WebP);
    }

    private void EditorPage(Panel page)
    {
        var markup = Group(page, "New markup");
        Row(markup, "Colour", null,
            Swatches(["#E5243B", "#F97316", "#FACC15", "#22C55E", "#0EA5E9", "#3B82F6", "#8B5CF6", "#EC4899", "#111827"], _s.DefaultColor, hex =>
            {
                _s.DefaultColor = hex;
                Commit();
                ShowPage(4);
            }), Symbol.Color);
        NumberChoice(markup, "Line thickness", "Arrows, lines, boxes and the pen.", [1, 2, 3, 4, 5, 6, 8, 10, 12, 16, 20], (int)_s.DefaultStroke,
            v => $"{v} px", v => _s.DefaultStroke = v, Symbol.LineThickness);
        NumberChoice(markup, "Text size", null, [12, 14, 16, 18, 20, 24, 28, 32, 40, 48, 64, 72], (int)_s.DefaultFontSize,
            v => $"{v} px", v => _s.DefaultFontSize = v, Symbol.TextFontSize);
        NumberChoice(markup, "Blur and pixelate strength", "Stronger hides more.", [4, 6, 8, 12, 16, 24, 32, 48], _s.BlurStrength,
            v => v switch { <= 6 => $"Light ({v})", <= 12 => $"Medium ({v})", <= 24 => $"Strong ({v})", _ => $"Very strong ({v})" }, v => _s.BlurStrength = v, Symbol.Blur);
        Toggle(markup, "Soft shadows", "A gentle shadow under arrows, shapes and text, so they stand out on busy pictures.", _s.EditorShadows, v => _s.EditorShadows = v, Symbol.Layer);
    }

    private void Ai(Panel page)
    {
        var main = Group(page, "AI tools");
        Toggle(main, "AI tools in the editor", "Blur faces, hide personal info, erase objects, remove backgrounds and copy text. Each runs only when you click it.", _s.AiEnabled, v => _s.AiEnabled = v, Symbol.Sparkle);
        Toggle(main, "Blur faces in every capture", "Off unless you turn it on. Handy before sharing screenshots of video calls.", _s.AutoBlurFaces, v => _s.AutoBlurFaces = v, Symbol.PersonCircle, () => _s.AiEnabled);

        var status = Group(page, "Models");
        foreach (var (feature, name, icon) in new[]
        {
            (AiFeature.FaceDetection, "Face finder", Symbol.PersonCircle),
            (AiFeature.TextRecognition, "Text reader", Symbol.ScanText),
            (AiFeature.ObjectEraser, "Object eraser", Symbol.EraserTool),
            (AiFeature.BackgroundRemoval, "Background remover", Symbol.ImageSparkle),
        })
        {
            string? problem;
            try { problem = _host.Ai.UnavailableReason(feature); }
            catch (Exception e) { problem = e.Message; }
            var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var dot = new SymbolIcon { Symbol = problem is null ? Symbol.CheckmarkCircle : Symbol.Warning, FontSize = 16 };
            Dyn(dot, SymbolIcon.ForegroundProperty, problem is null ? "GoodIcon" : "WarnIcon");
            state.Children.Add(dot);
            state.Children.Add(new TextBlock { Text = problem is null ? "Ready" : "Unavailable", VerticalAlignment = VerticalAlignment.Center });
            Row(status, name, problem, state, icon);
        }
    }

    private void History(Panel page)
    {
        var keep = Group(page, "Recent captures");
        Toggle(keep, "Keep recent captures", "Kept only on this computer.", _s.KeepHistory, v => _s.KeepHistory = v, Symbol.History);
        NumberChoice(keep, "Keep up to", "The oldest go first.", [25, 50, 100, 250, 500, 1000], _s.HistoryLimit,
            v => Plural(v, "capture", "captures"), v => _s.HistoryLimit = v, Symbol.Stack, () => _s.KeepHistory);

        var count = _host.History.Entries.Count;
        var manage = Group(page, "Manage");
        Row(manage, "Browse recent captures", count == 1 ? "1 capture kept." : $"{count} captures kept.",
            Action("Show", Symbol.Open, () => _host.ShowHistory()), Symbol.ImageMultiple);
        var clear = Action("Delete all", Symbol.Delete, async () =>
        {
            var body = new TextBlock { Text = $"Delete all {count} recent captures? Files you saved yourself aren't touched. This can't be undone.", TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
            if (await Dialog.ShowAsync(this, "Delete recent captures", body, "Delete"))
            {
                _host.History.Clear();
                ShowPage(6);
            }
        }, "danger");
        clear.IsEnabled = count > 0;
        Row(manage, "Delete recent captures", "Frees the space they use.", clear, Symbol.Delete);
    }

    private void About(Panel page)
    {
        var card = Group(page);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(18, 16) };
        var iconUri = new Uri("avares://Snipium/Assets/snipium-256.png");
        if (Avalonia.Platform.AssetLoader.Exists(iconUri))
        {
            header.Children.Add(new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(iconUri)), Width = 64, Height = 64 });
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = "Snipium", FontSize = 22, FontWeight = FontWeight.SemiBold });
        text.Children.Add(new TextBlock { Text = $"Version {_host.Updater.Version} · {_host.Platform.Name}", Classes = { "rowHint" } });
        text.Children.Add(new TextBlock { Text = "Screenshots and markup. Free and open source (MIT).", Classes = { "rowHint" } });
        header.Children.Add(text);
        AddRow(card, header);

        var updates = Group(page, "Updates");
        Control updateButton;
        if (_host.Updater.ReadyVersion is { } v)
        {
            var restart = new Button { Content = $"Restart to update to {v}", Classes = { "accent" } };
            restart.Click += (_, _) => _host.RestartToUpdate();
            updateButton = restart;
        }
        else
        {
            var check = Action("Check now", Symbol.ArrowSync, () => _ = _host.CheckForUpdatesAsync());
            check.IsEnabled = _host.Updater.IsInstalled;
            updateButton = check;
        }
        var status = _host.Updater.Status.Length > 0 ? _host.Updater.Status
            : _host.Updater.IsInstalled ? "Not checked yet." : "Development copies don't update themselves.";
        Row(updates, "Snipium updates", status, updateButton, Symbol.ArrowSync);

        var help = Group(page, "Help and feedback");
        Row(help, "Website and source code", "github.com/levinium/Snipium", Link("https://github.com/levinium/Snipium"), Symbol.Globe);
        Row(help, "Report a problem or suggest something", null, Link("https://github.com/levinium/Snipium/issues"), Symbol.PersonFeedback);
        Row(help, "Licence", "MIT", Link("https://github.com/levinium/Snipium/blob/main/LICENSE"), Symbol.Document);
        Row(help, "Logs", "Useful when reporting a problem.", Action("Open folder", Symbol.FolderOpen, () =>
        {
            Directory.CreateDirectory(AppPaths.Logs);
            _host.Platform.Integration.RevealInFileManager(AppPaths.Logs);
        }), Symbol.DocumentText);

        var quit = Group(page);
        Row(quit, "Quit Snipium", "Closing this window keeps Snipium running in the tray. This stops it and its shortcuts.",
            Action("Quit", Symbol.Power, () => _host.Quit(), "danger"), Symbol.Power);
    }

    private Button Link(string url)
    {
        var b = Action("Open", Symbol.Open, async () =>
        {
            if (!_host.Platform.Integration.TryOpenUrl(url)) await Launcher.LaunchUriAsync(new Uri(url));
        });
        ToolTip.SetTip(b, url);
        return b;
    }
}
