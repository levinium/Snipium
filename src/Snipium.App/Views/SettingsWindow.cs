using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentIcons.Common;
using Snipium.App.Services;
using Snipium.Core.Ai;
using Snipium.Core.Hotkeys;
using Snipium.Core.Settings;
using Snipium.Core.Storage;

namespace Snipium.App.Views;

/// <summary>
/// Settings, applied as they change (no Save button to forget): pages for General, Capture,
/// Shortcuts, Saving, Editor, AI, History and About.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly AppHost _host;
    private readonly AppSettings _s;
    private readonly ContentControl _page = new();
    private readonly ListBox _nav = new();
    private readonly TextBlock _hotkeyProblems = new() { Classes = { "hint" }, Foreground = new SolidColorBrush(Color.Parse("#D9534F")) };

    private static readonly (string Name, Symbol Icon)[] Pages =
    [
        ("General", Symbol.Settings),
        ("Capture", Symbol.Screenshot),
        ("Shortcuts", Symbol.Keyboard),
        ("Saving", Symbol.Save),
        ("Editor", Symbol.ImageEdit),
        ("AI", Symbol.Sparkle),
        ("History", Symbol.History),
        ("About", Symbol.Info),
    ];

    public SettingsWindow(AppHost host)
    {
        _host = host;
        _s = host.Settings.Clone();
        Title = "Snipium Settings";
        Width = 820;
        Height = 620;
        MinWidth = 640;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Avalonia.Platform.AssetLoader.Exists(new Uri("avares://Snipium/Assets/snipium.ico")))
        {
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Snipium/Assets/snipium.ico")));
        }

        _nav.ItemsSource = Pages.Select(p => Ui.IconText(p.Icon, p.Name)).ToList();
        _nav.SelectionChanged += (_, _) => ShowPage(_nav.SelectedIndex);
        var navBorder = new Border { Width = 190, Padding = new Thickness(8), Child = _nav, BorderThickness = new Thickness(0, 0, 1, 0) };
        navBorder[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeBg");
        navBorder[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeLine");
        _nav.Background = Brushes.Transparent;

        var root = new DockPanel();
        DockPanel.SetDock(navBorder, Dock.Left);
        root.Children.Add(navBorder);
        root.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(28, 20), Child = _page }, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        Content = root;
        _nav.SelectedIndex = 0;
        host.Updater.StateChanged += OnUpdaterChanged;
        Closed += (_, _) => host.Updater.StateChanged -= OnUpdaterChanged;
    }

    private void OnUpdaterChanged(object? sender, EventArgs e)
    {
        if (_nav.SelectedIndex == Pages.Length - 1) ShowPage(_nav.SelectedIndex);
    }

    private void Commit() => _host.ApplySettings(_s.Clone());

    /// <summary>For the UI check.</summary>
    internal void SelectPage(int index) => _nav.SelectedIndex = index;

    private void ShowPage(int index)
    {
        var page = new StackPanel { Spacing = 6, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = Pages[Math.Max(0, index)].Name, Classes = { "h1" }, Margin = new Thickness(0, 0, 0, 8) });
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
    }

    // ---- Building blocks ----

    private static void Section(Panel page, string title, string? hint = null)
    {
        page.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
        if (hint is not null) page.Children.Add(new TextBlock { Text = hint, Classes = { "hint" }, Margin = new Thickness(0, -2, 0, 2) });
    }

    private void Check(Panel page, string text, bool value, Action<bool> set, string? hint = null)
    {
        var box = new CheckBox { Content = text, IsChecked = value };
        box.IsCheckedChanged += (_, _) => { set(box.IsChecked == true); Commit(); };
        page.Children.Add(box);
        if (hint is not null) page.Children.Add(new TextBlock { Text = hint, Classes = { "hint" }, Margin = new Thickness(28, -6, 0, 4) });
    }

    private void Choice<T>(Panel page, string label, (T Value, string Text)[] options, T current, Action<T> set)
    {
        var combo = new ComboBox { ItemsSource = options.Select(o => o.Text).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(options, o => Equals(o.Value, current))), MinWidth = 240 };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { set(options[combo.SelectedIndex].Value); Commit(); } };
        page.Children.Add(LabelRow(label, combo));
    }

    private void Number(Panel page, string label, int value, int min, int max, Action<int> set, string? suffix = null)
    {
        var box = new NumericUpDown { Value = value, Minimum = min, Maximum = max, FormatString = "0", Width = 130 };
        box.ValueChanged += (_, _) => { if (box.Value is { } v) { set((int)v); Commit(); } };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(box);
        if (suffix is not null) row.Children.Add(new TextBlock { Text = suffix, VerticalAlignment = VerticalAlignment.Center, Classes = { "label" } });
        page.Children.Add(LabelRow(label, row));
    }

    private static Control LabelRow(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("250,*"), Margin = new Thickness(0, 2) };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        Grid.SetColumn(control, 1);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        grid.Children.Add(control);
        return grid;
    }

    // ---- Pages ----

    private void General(Panel page)
    {
        Section(page, "Appearance");
        Choice(page, "Theme", [(ThemeChoice.System, "Same as the system"), (ThemeChoice.Light, "Light"), (ThemeChoice.Dark, "Dark")], _s.Theme, v => _s.Theme = v);
        var accents = new WrapPanel();
        foreach (var hex in new[] { "#3B82F6", "#12939A", "#8B5CF6", "#EC4899", "#E5243B", "#F97316", "#22C55E", "#64748B" })
        {
            var b = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Color.Parse(hex)), Margin = new Thickness(0, 0, 8, 0) };
            if (string.Equals(hex, _s.AccentColor, StringComparison.OrdinalIgnoreCase)) b.Classes.Add("on");
            b.Click += (_, _) => { _s.AccentColor = hex; Commit(); ShowPage(0); };
            accents.Children.Add(b);
        }
        page.Children.Add(LabelRow("Accent colour", accents));

        Section(page, "Start-up");
        Check(page, $"Start Snipium when I sign in to {OsName}", _s.StartWithOs, v => _s.StartWithOs = v,
            _host.Updater.IsInstalled ? null : "Takes effect in the installed app (this is a development copy).");
        Check(page, "Show notifications (saved, copied, text found)", _s.ShowTrayNotifications, v => _s.ShowTrayNotifications = v);

        Section(page, "Updates", "Snipium updates itself from GitHub. Checking never counts as a download.");
        Check(page, "Check for updates automatically", _s.CheckForUpdates, v => _s.CheckForUpdates = v);
    }

    private static string OsName => OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "my Mac" : "my computer";

    private void Capture(Panel page)
    {
        Section(page, "After a capture");
        Choice(page, "Then", [
            (AfterCapture.ShowPreview, "Show a preview with choices"),
            (AfterCapture.CopyToClipboard, "Copy it"),
            (AfterCapture.SaveToFolder, "Save it to the folder"),
            (AfterCapture.CopyAndSave, "Copy and save it"),
            (AfterCapture.OpenEditor, "Open it in the editor"),
        ], _s.AfterCapture, v => _s.AfterCapture = v);
        Check(page, "Always copy to the clipboard as well", _s.AlwaysCopyToClipboard, v => _s.AlwaysCopyToClipboard = v,
            "Paste straight away, whatever else happens.");
        Number(page, "Hide the preview after", _s.PreviewSeconds, 0, 120, v => _s.PreviewSeconds = v, "seconds (0 = keep it)");
        Check(page, "Play a shutter sound", _s.PlaySound, v => _s.PlaySound = v);

        Section(page, "Selecting");
        Check(page, "Show the magnifier", _s.ShowMagnifier, v => _s.ShowMagnifier = v, "Zoomed pixels, position, size and colour beside the pointer.");
        Number(page, "Magnifier zoom", _s.MagnifierZoom, 3, 20, v => _s.MagnifierZoom = v, "×");
        Check(page, "Show crosshair lines", _s.ShowCrosshair, v => _s.ShowCrosshair = v);
        Check(page, "Highlight windows under the pointer (click to capture one)", _s.DetectWindows, v => _s.DetectWindows = v,
            _host.Platform.Windows.IsSupported ? null : "Not available on this desktop.");
        Check(page, "Include the mouse pointer in captures", _s.IncludeCursor, v => _s.IncludeCursor = v);
        Number(page, "Delayed capture waits", _s.DelaySeconds, 1, 60, v => _s.DelaySeconds = v, "seconds");

        if (_host.Platform.Capture.UnavailableReason is { } why)
        {
            Section(page, "Screen capture");
            page.Children.Add(new TextBlock { Text = why, Classes = { "hint" } });
        }
    }

    private void Shortcuts(Panel page)
    {
        page.Children.Add(new TextBlock { Text = "Click a shortcut, then press the keys. Backspace clears it.", Classes = { "hint" } });
        if (_host.Platform.Hotkeys.UnavailableReason is { } why)
        {
            page.Children.Add(new Border { Classes = { "card" }, Child = new TextBlock { Text = why, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 8) });
        }

        Section(page, "Print Screen");
        var osHint = OperatingSystem.IsWindows()
            ? "Also switches off Windows' own Print Screen shortcut (Snipping Tool), so the key does one thing."
            : OperatingSystem.IsMacOS()
                ? "Mac keyboards have no Print Screen: Snipium uses F13, where PC keyboards' Print Screen arrives."
                : "Also switches off the desktop's own screenshot shortcut where Snipium knows how.";
        Check(page, "Use the Print Screen key for Snipium", _s.TakeOverPrintScreen, v => _s.TakeOverPrintScreen = v, osHint);

        Section(page, "Shortcuts");
        (CaptureAction Action, string Text)[] rows =
        [
            (CaptureAction.Region, "Capture an area"),
            (CaptureAction.Window, "Capture the active window"),
            (CaptureAction.FullScreen, "Capture all screens"),
            (CaptureAction.ActiveMonitor, "Capture the screen under the pointer"),
            (CaptureAction.LastRegion, "Capture the last area again"),
            (CaptureAction.DelayedRegion, "Capture an area after a delay"),
            (CaptureAction.TextRegion, "Copy text from the screen"),
            (CaptureAction.EditClipboard, "Edit the image on the clipboard"),
        ];
        foreach (var (action, text) in rows)
        {
            var box = new HotkeyBox(_s.Hotkeys.GetValueOrDefault(action, ""), suspend => _host.Platform.Hotkeys.Suspended = suspend);
            box.Changed += (_, value) =>
            {
                // A key can do only one thing: take it from any other action.
                foreach (var other in _s.Hotkeys.Where(p => p.Key != action && string.Equals(p.Value, value, StringComparison.OrdinalIgnoreCase) && value.Length > 0).Select(p => p.Key).ToList())
                {
                    _s.Hotkeys[other] = "";
                }
                _s.Hotkeys[action] = value;
                Commit();
                ShowHotkeyProblems();
                ShowPage(2);
            };
            page.Children.Add(LabelRow(text, box));
        }
        var reset = new Button { Content = "Restore the default shortcuts", Margin = new Thickness(0, 10, 0, 0) };
        reset.Click += (_, _) => { _s.Hotkeys = AppSettings.DefaultHotkeys(); Commit(); ShowPage(2); };
        page.Children.Add(reset);
        page.Children.Add(_hotkeyProblems);
        ShowHotkeyProblems();

        Section(page, "From the command line", "For scripts, launchers and desktops where you set shortcuts yourself:");
        page.Children.Add(new SelectableTextBlock { Text = "snipium --capture region   (window, fullscreen, monitor, last, delayed, text, clipboard)", FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), FontSize = 12 });
    }

    private void ShowHotkeyProblems()
    {
        var failed = _host.ApplyHotkeys();
        (_hotkeyProblems.Parent as Panel)?.Children.Remove(_hotkeyProblems);
        _hotkeyProblems.Text = failed.Count == 0 ? "" : "Couldn't use: " + string.Join(", ", failed.Select(f => f.Hotkey.ToString())) + " — another app has it, or it's listed twice.";
    }

    private void Saving(Panel page)
    {
        Section(page, "Folder");
        var folder = new TextBlock { Text = _s.EffectiveSaveFolder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.PathSegmentEllipsis, MaxWidth = 340 };
        var browse = new Button { Content = "Change…" };
        browse.Click += async (_, _) =>
        {
            var start = await StorageProvider.TryGetFolderFromPathAsync(_s.EffectiveSaveFolder);
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save captures in", SuggestedStartLocation = start });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            {
                _s.SaveFolder = path;
                Commit();
                ShowPage(3);
            }
        };
        var reset = new Button { Content = "Use Downloads" };
        reset.Click += (_, _) => { _s.SaveFolder = ""; Commit(); ShowPage(3); };
        var open = new Button { Content = "Open" };
        open.Click += (_, _) => { Directory.CreateDirectory(_s.EffectiveSaveFolder); _host.Platform.Integration.RevealInFileManager(_s.EffectiveSaveFolder); };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(folder);
        page.Children.Add(row);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(browse);
        buttons.Children.Add(reset);
        buttons.Children.Add(open);
        page.Children.Add(buttons);
        Check(page, "Show the file in its folder after saving", _s.OpenFolderAfterSave, v => _s.OpenFolderAfterSave = v);

        Section(page, "File name", "{yyyy} {MM} {dd} {HH} {mm} {ss} date and time · {app} {title} the window · {w} {h} size");
        var pattern = new TextBox { Text = _s.FileNamePattern, Width = 340 };
        var example = new TextBlock { Classes = { "hint" } };
        void ShowExample() => example.Text = "e.g. " + FileNamer.Expand(pattern.Text ?? "", DateTime.Now, 1280, 720, "firefox", "GitHub") + FileNamer.Extension(_s.Format);
        pattern.TextChanged += (_, _) => { _s.FileNamePattern = pattern.Text ?? ""; ShowExample(); };
        pattern.LostFocus += (_, _) => Commit();
        page.Children.Add(pattern);
        page.Children.Add(example);
        ShowExample();

        Section(page, "Format");
        Choice(page, "Save as", [(ImageFormat.Png, "PNG — sharp, best for screenshots"), (ImageFormat.Jpeg, "JPEG — smaller, for photos"), (ImageFormat.WebP, "WebP — small and sharp"), (ImageFormat.Bmp, "BMP")], _s.Format, v => { _s.Format = v; ShowExample(); });
        Number(page, "JPEG / WebP quality", _s.JpegQuality, 10, 100, v => _s.JpegQuality = v, "%");
    }

    private void EditorPage(Panel page)
    {
        Section(page, "New markup starts with");
        var colours = new WrapPanel();
        foreach (var hex in new[] { "#E5243B", "#F97316", "#FACC15", "#22C55E", "#0EA5E9", "#3B82F6", "#8B5CF6", "#EC4899", "#111827" })
        {
            var b = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Color.Parse(hex)), Margin = new Thickness(0, 0, 8, 0) };
            if (string.Equals(hex, _s.DefaultColor, StringComparison.OrdinalIgnoreCase)) b.Classes.Add("on");
            b.Click += (_, _) => { _s.DefaultColor = hex; Commit(); ShowPage(4); };
            colours.Children.Add(b);
        }
        page.Children.Add(LabelRow("Colour", colours));
        Number(page, "Line thickness", (int)_s.DefaultStroke, 1, 30, v => _s.DefaultStroke = v, "px");
        Number(page, "Text size", (int)_s.DefaultFontSize, 8, 120, v => _s.DefaultFontSize = v, "px");
        Number(page, "Blur / pixelate strength", _s.BlurStrength, 3, 60, v => _s.BlurStrength = v);
        Check(page, "Soft shadows under markup", _s.EditorShadows, v => _s.EditorShadows = v);
    }

    private void Ai(Panel page)
    {
        page.Children.Add(new TextBlock { Text = "Every AI tool runs on this computer with models that come with Snipium. Nothing is uploaded, ever.", Classes = { "hint" } });
        Check(page, "Turn on the AI tools", _s.AiEnabled, v => _s.AiEnabled = v);
        Check(page, "Blur faces in every capture automatically", _s.AutoBlurFaces, v => _s.AutoBlurFaces = v,
            "Handy before sharing screenshots of video calls.");

        Section(page, "Hide personal info finds");
        (string Kind, string Text)[] kinds =
        [
            (SensitiveKinds.Email, "Email addresses"),
            (SensitiveKinds.Phone, "Phone numbers"),
            (SensitiveKinds.CardNumber, "Card numbers"),
            (SensitiveKinds.IpAddress, "IP addresses"),
            (SensitiveKinds.Secret, "API keys, tokens and passwords"),
            (SensitiveKinds.Url, "Links"),
        ];
        foreach (var (kind, text) in kinds)
        {
            Check(page, text, _s.RedactKinds.Contains(kind), on =>
            {
                _s.RedactKinds.Remove(kind);
                if (on) _s.RedactKinds.Add(kind);
            });
        }

        Section(page, "Status");
        foreach (var (feature, name) in new[] { (AiFeature.FaceDetection, "Face finder"), (AiFeature.TextRecognition, "Text reader"), (AiFeature.ObjectEraser, "Object eraser"), (AiFeature.BackgroundRemoval, "Background remover") })
        {
            string state;
            try { state = _host.Ai.UnavailableReason(feature) ?? "Ready"; }
            catch (Exception e) { state = e.Message; }
            page.Children.Add(LabelRow(name, new TextBlock { Text = state, Classes = { "hint" } }));
        }
    }

    private void History(Panel page)
    {
        Check(page, "Keep recent captures", _s.KeepHistory, v => _s.KeepHistory = v, "So nothing is lost if you forget to save. Kept only on this computer.");
        Number(page, "Keep up to", _s.HistoryLimit, 5, 2000, v => _s.HistoryLimit = v, "captures");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        var show = new Button { Content = "Show recent captures" };
        show.Click += (_, _) => _host.ShowHistory();
        var clear = new Button { Content = $"Delete all ({_host.History.Entries.Count})" };
        clear.Click += (_, _) => { _host.History.Clear(); ShowPage(6); };
        row.Children.Add(show);
        row.Children.Add(clear);
        page.Children.Add(row);
    }

    private void About(Panel page)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        var iconUri = new Uri("avares://Snipium/Assets/snipium-256.png");
        if (Avalonia.Platform.AssetLoader.Exists(iconUri))
        {
            header.Children.Add(new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(iconUri)), Width = 64, Height = 64 });
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Snipium", FontSize = 22, FontWeight = FontWeight.SemiBold });
        text.Children.Add(new TextBlock { Text = $"Version {_host.Updater.Version} · {_host.Platform.Name}", Classes = { "hint" } });
        header.Children.Add(text);
        page.Children.Add(header);
        page.Children.Add(new TextBlock { Text = "Screenshots and markup. Free and open source (MIT).", Margin = new Thickness(0, 8, 0, 0) });

        Section(page, "Updates");
        page.Children.Add(new TextBlock { Text = _host.Updater.Status.Length > 0 ? _host.Updater.Status : "Not checked yet.", Classes = { "hint" } });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_host.Updater.ReadyVersion is { } v)
        {
            var restart = new Button { Content = $"Restart to update to {v}", Classes = { "accent" } };
            restart.Click += (_, _) => _host.RestartToUpdate();
            buttons.Children.Add(restart);
        }
        else
        {
            var check = new Button { Content = "Check now", IsEnabled = _host.Updater.IsInstalled };
            check.Click += (_, _) => _ = _host.CheckForUpdatesAsync();
            buttons.Children.Add(check);
        }
        page.Children.Add(buttons);

        Section(page, "More");
        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void Link(string label, string url)
        {
            var b = new Button { Content = label };
            b.Click += async (_, _) => await Launcher.LaunchUriAsync(new Uri(url));
            links.Children.Add(b);
        }
        Link("Website", "https://github.com/levinium/Snipium");
        Link("Report a problem", "https://github.com/levinium/Snipium/issues");
        Link("Licence", "https://github.com/levinium/Snipium/blob/main/LICENSE");
        var logs = new Button { Content = "Logs folder" };
        logs.Click += (_, _) => { Directory.CreateDirectory(AppPaths.Logs); _host.Platform.Integration.RevealInFileManager(AppPaths.Logs); };
        links.Children.Add(logs);
        page.Children.Add(links);

        Section(page, "Quit");
        var quit = new Button { Content = "Quit Snipium" };
        quit.Click += (_, _) => _host.Quit();
        page.Children.Add(quit);
        page.Children.Add(new TextBlock { Text = "Snipium lives in the tray; closing this window keeps it running.", Classes = { "hint" } });
    }
}
