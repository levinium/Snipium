using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FluentIcons.Common;
using Snipium.App.Services;
using Snipium.Core.Storage;

namespace Snipium.App.Views;

/// <summary>Recent captures as a grid: click to edit; buttons to copy, save, pin or delete.</summary>
internal sealed class HistoryWindow : Window
{
    private readonly AppHost _host;
    private readonly WrapPanel _grid = new() { Margin = new Thickness(12) };
    private readonly List<Bitmap> _thumbs = [];

    public HistoryWindow(AppHost host)
    {
        _host = host;
        Title = "Recent captures — Snipium";
        Width = 980;
        Height = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var top = new DockPanel { Margin = new Thickness(16, 12) };
        var clear = new Button { Content = "Delete all" };
        clear.Click += (_, _) => _host.History.Clear();
        var folder = new Button { Content = "Open captures folder" };
        folder.Click += (_, _) => { Directory.CreateDirectory(host.Settings.EffectiveSaveFolder); host.Platform.Integration.RevealInFileManager(host.Settings.EffectiveSaveFolder); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(folder);
        buttons.Children.Add(clear);
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        top.Children.Add(new TextBlock { Text = "Recent captures", Classes = { "h1" }, VerticalAlignment = VerticalAlignment.Center });

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Content = _grid });
        Content = root;

        host.History.Changed += OnChanged;
        Closed += (_, _) =>
        {
            host.History.Changed -= OnChanged;
            foreach (var t in _thumbs) t.Dispose();
        };
        Fill();
    }

    private void OnChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(Fill);

    private void Fill()
    {
        _grid.Children.Clear();
        foreach (var t in _thumbs) t.Dispose();
        _thumbs.Clear();
        var entries = _host.History.Entries;
        if (entries.Count == 0)
        {
            _grid.Children.Add(new TextBlock { Text = "Nothing yet. Press Print Screen to take a screenshot.", Classes = { "hint" }, Margin = new Thickness(8) });
            return;
        }
        foreach (var entry in entries) _grid.Children.Add(Card(entry));
    }

    private Control Card(HistoryEntry entry)
    {
        var path = _host.History.PathOf(entry);
        Bitmap? thumb = null;
        try
        {
            using var stream = File.OpenRead(path);
            thumb = Bitmap.DecodeToWidth(stream, 440, BitmapInterpolationMode.HighQuality);
            _thumbs.Add(thumb);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var image = new Border
        {
            Height = 140,
            Width = 220,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Background = PreviewWindow.Checkerboard(),
            Child = new Image { Source = thumb, Stretch = Stretch.Uniform },
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(image, "Open in the editor");
        image.PointerReleased += (_, _) => Open(entry);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        actions.Children.Add(Ui.ToolButton(Symbol.Copy, "Copy to clipboard", () => _ = Run(entry, img => _host.CopyAsync(img)), 15));
        actions.Children.Add(Ui.ToolButton(Symbol.Save, "Save to the captures folder", () => _ = Run(entry, img => _host.SaveToFolderAsync(img, entry.Id)), 15));
        actions.Children.Add(Ui.ToolButton(Symbol.Pin, "Pin to screen", () => _ = Run(entry, img => { _host.Pin(img); return Task.CompletedTask; }), 15));
        if (entry.SavedPath is { } saved && File.Exists(saved))
        {
            actions.Children.Add(Ui.ToolButton(Symbol.FolderOpen, "Show the saved file", () => _host.Platform.Integration.RevealInFileManager(saved), 15));
        }
        actions.Children.Add(Ui.ToolButton(Symbol.Delete, "Delete", () => _host.History.Remove(entry.Id), 15));

        var info = new TextBlock
        {
            Text = $"{entry.Taken:g}  ·  {entry.Width}×{entry.Height}" + (string.IsNullOrEmpty(entry.Source) ? "" : "\n" + entry.Source),
            Classes = { "label" },
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
            MaxLines = 2,
        };
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(image);
        stack.Children.Add(info);
        stack.Children.Add(actions);
        return new Border { Classes = { "card" }, Padding = new Thickness(10), Margin = new Thickness(6), Child = stack };
    }

    private void Open(HistoryEntry entry)
    {
        try
        {
            _host.OpenEditor(ImageIO.Load(_host.History.PathOf(entry)), null, entry.Id);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            _host.Toasts.Show("Couldn't open that capture", e.Message, important: true);
        }
    }

    private async Task Run(HistoryEntry entry, Func<Snipium.Core.Imaging.PixelImage, Task> action)
    {
        try
        {
            await action(ImageIO.Load(_host.History.PathOf(entry)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            _host.Toasts.Show("Couldn't open that capture", e.Message, important: true);
        }
    }
}
