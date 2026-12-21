using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Snipium.Core.Hotkeys;

namespace Snipium.App.Services;

/// <summary>
/// The tray (menu bar) icon and its menu. Built in code so a failure is visible: a tray icon
/// declared in XAML that fails to load simply doesn't appear, and a tray app with no icon has
/// no way to quit.
/// </summary>
internal sealed class TrayController : IDisposable
{
    private readonly AppHost _host;
    private TrayIcon? _icon;
    private NativeMenuItem? _update;
    private readonly Dictionary<Symbol, Bitmap> _menuIcons = [];
    private ThemeVariant? _menuIconTheme;

    public TrayController(AppHost host) => _host = host;

    public string? FailureReason { get; private set; }

    public bool TryCreate()
    {
        try
        {
            _icon = new TrayIcon
            {
                Icon = LoadIcon(),
                ToolTipText = "Snipium — " + HotkeyText(CaptureAction.Region, "click to capture"),
                IsVisible = true,
                Menu = BuildMenu(),
            };
            if (OperatingSystem.IsMacOS()) MacOSProperties.SetIsTemplateIcon(_icon, true);

            // A click captures: the tray icon is the mouse user's Print Screen. (macOS opens the
            // menu on click instead, as menu-bar items do.)
            _icon.Clicked += (_, _) => _host.Capture(CaptureAction.Region);
            TrayIcon.SetIcons(Application.Current!, [_icon]);

            // The menu shows each icon in an Image we don't create: when one of ours loads,
            // have it scale down smoothly instead of skipping pixels.
            Control.LoadedEvent.AddClassHandler<Image>((image, _) =>
            {
                if (image.Source is Bitmap b && _menuIcons.ContainsValue(b))
                {
                    RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
                }
            });

            // The menu's icons are drawn in the theme's text colour: redraw when it changes.
            Application.Current!.ActualThemeVariantChanged += (_, _) => Refresh();
            return true;
        }
        catch (Exception e)
        {
            FailureReason = e.Message;
            CrashLog.Write(e);
            _icon = null;
            return false;
        }
    }

    /// <summary>Rebuilds the menu, e.g. after hotkeys change or an update is ready.</summary>
    public void Refresh()
    {
        if (_icon is null) return;
        _icon.Menu = BuildMenu();
        _icon.ToolTipText = _host.Updater.ReadyVersion is { } v
            ? $"Snipium — version {v} ready, restart to update"
            : "Snipium — " + HotkeyText(CaptureAction.Region, "click to capture");
    }

    private NativeMenu BuildMenu()
    {
        NativeMenuItem Item(string header, Symbol symbol, Action run, CaptureAction? hotkeyOf = null)
        {
            var item = new NativeMenuItem(header) { Icon = MenuIcon(symbol) };
            if (hotkeyOf is { } a && ToGesture(a) is { } g) item.Gesture = g;
            item.Click += (_, _) => run();
            return item;
        }

        var menu = new NativeMenu
        {
            Item("Capture area", Symbol.SelectObject, () => _host.Capture(CaptureAction.Region), CaptureAction.Region),
            Item("Capture window", Symbol.Window, () => _host.Capture(CaptureAction.Window), CaptureAction.Window),
            Item("Capture full screen", Symbol.FullScreenMaximize, () => _host.Capture(CaptureAction.FullScreen), CaptureAction.FullScreen),
            Item("Capture this monitor", Symbol.DesktopCursor, () => _host.Capture(CaptureAction.ActiveMonitor), CaptureAction.ActiveMonitor),
            Item("Capture last area again", Symbol.ArrowClockwiseDashes, () => _host.Capture(CaptureAction.LastRegion), CaptureAction.LastRegion),
            Item($"Capture after {_host.Settings.DelaySeconds} seconds", Symbol.Timer3, () => _host.Capture(CaptureAction.DelayedRegion), CaptureAction.DelayedRegion),
            Item("Copy text from screen", Symbol.ScanType, () => _host.Capture(CaptureAction.TextRegion), CaptureAction.TextRegion),
            new NativeMenuItemSeparator(),
            Item("Edit image from clipboard", Symbol.ClipboardImage, () => _host.Capture(CaptureAction.EditClipboard), CaptureAction.EditClipboard),
            Item("Open image…", Symbol.FolderOpen, () => _ = _host.OpenFileInEditorAsync()),
            Item("New blank image", Symbol.ImageAdd, () => _host.OpenBlankEditor()),
            Item("Recent captures…", Symbol.History, () => _host.ShowHistory()),
            new NativeMenuItemSeparator(),
            Item("Settings…", Symbol.Settings, () => _host.ShowSettings()),
        };

        if (_host.Updater.ReadyVersion is { } version)
        {
            _update = Item($"Restart to update to {version}", Symbol.ArrowDownload, () => _host.RestartToUpdate());
            menu.Add(_update);
        }
        else if (_host.Updater.IsInstalled)
        {
            menu.Add(Item("Check for updates", Symbol.ArrowSync, () => _ = _host.CheckForUpdatesAsync()));
        }

        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item("Quit Snipium", Symbol.Power, () => _host.Quit()));
        return menu;
    }

    /// <summary>
    /// A Fluent icon drawn to a 64 px bitmap shown at 16, in the menu's text colour. Drawn at
    /// 4× so every display scaling up to 400% gets real pixels, then scaled down with
    /// high-quality filtering (see TryCreate).
    /// Cached per theme. Null if drawing fails: the item then shows text only.
    /// </summary>
    private const int Px = 64;

    private Bitmap? MenuIcon(Symbol symbol)
    {
        try
        {
            var theme = Application.Current!.ActualThemeVariant;
            if (!Equals(theme, _menuIconTheme))
            {
                foreach (var b in _menuIcons.Values) b.Dispose();
                _menuIcons.Clear();
                _menuIconTheme = theme;
            }
            if (_menuIcons.TryGetValue(symbol, out var cached)) return cached;

            var dark = theme == ThemeVariant.Dark;
            var icon = new SymbolIcon
            {
                Symbol = symbol,
                FontSize = Px,
                // The Fluent menu's own text colours, a touch softer so icons don't outshout labels.
                Foreground = new SolidColorBrush(dark ? Color.Parse("#E6E6E6") : Color.Parse("#2B2B2B")),
            };
            var box = new Border { Width = Px, Height = Px, Child = icon };
            box.Measure(new Size(Px, Px));
            box.Arrange(new Rect(0, 0, Px, Px));
            // 96 DPI on purpose: the menu draws an icon by its pixel size, so a high-DPI bitmap
            // came out as its top-left quarter. The menu's Image is sized to 16 (Styles.axaml).
            var bitmap = new RenderTargetBitmap(new PixelSize(Px, Px), new Vector(96, 96));
            bitmap.Render(box);
            _menuIcons[symbol] = bitmap;
            return bitmap;
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            return null;
        }
    }

    private string HotkeyText(CaptureAction action, string fallback) =>
        _host.Settings.Hotkeys.TryGetValue(action, out var k) && !string.IsNullOrWhiteSpace(k) ? $"press {k} or click to capture" : fallback;

    private KeyGesture? ToGesture(CaptureAction action)
    {
        if (!_host.Settings.Hotkeys.TryGetValue(action, out var text) || !Hotkey.TryParse(text, out var hotkey) || hotkey.IsNone) return null;
        var key = hotkey.Key switch
        {
            HotkeyKey.PrintScreen => Key.PrintScreen,
            >= HotkeyKey.D0 and <= HotkeyKey.D9 => Key.D0 + (hotkey.Key - HotkeyKey.D0),
            _ => Enum.TryParse<Key>(hotkey.Key.ToString(), out var k) ? k : Key.None,
        };
        if (key == Key.None) return null;
        var mods = KeyModifiers.None;
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Ctrl)) mods |= KeyModifiers.Control;
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Alt)) mods |= KeyModifiers.Alt;
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Shift)) mods |= KeyModifiers.Shift;
        if (hotkey.Modifiers.HasFlag(HotkeyModifiers.Meta)) mods |= KeyModifiers.Meta;
        return new KeyGesture(key, mods);
    }

    private static WindowIcon LoadIcon()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? ["tray.ico", "snipium.ico", "snipium-256.png"]
            : OperatingSystem.IsMacOS()
                ? ["tray-mac-template-64.png", "tray-64.png", "snipium-256.png"]
                : ["tray-64.png", "snipium-256.png"];
        foreach (var name in candidates)
        {
            var uri = new Uri($"avares://Snipium/Assets/{name}");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                return new WindowIcon(stream);
            }
        }
        return new WindowIcon(DrawFallbackIcon());
    }

    /// <summary>A plain "Sn" tile, used only if the icon assets are missing (a dev build).</summary>
    private static Bitmap DrawFallbackIcon()
    {
        var rtb = new RenderTargetBitmap(new PixelSize(64, 64), new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext())
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#0E7C86")), null, new RoundedRect(new Rect(0, 0, 64, 64), 12));
            var text = new FormattedText("Sn", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 34, Brushes.White);
            ctx.DrawText(text, new Point((64 - text.Width) / 2, (64 - text.Height) / 2));
        }
        return rtb;
    }

    public void Dispose()
    {
        if (_icon is null) return;
        // Without this the icon can linger in the notification area until hovered.
        _icon.IsVisible = false;
        _icon.Dispose();
        _icon = null;
    }
}
