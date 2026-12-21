using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using FluentIcons.Common;
using Snipium.App.Services;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;

namespace Snipium.App.Views;

/// <summary>
/// The small card that appears after a capture: the picture, its size, and the obvious next
/// steps — Save, Copy, Edit, Pin, Copy text. Keys work too (S, C, E, P, T, Esc) once clicked.
/// Hides itself after a few seconds unless pointed at; the capture stays in Recent captures.
/// </summary>
internal sealed class PreviewWindow : FloatingWindow
{
    private readonly AppHost _host;
    private readonly PixelImage _image;
    private readonly string? _historyId;
    private readonly WindowInfo? _window;
    private readonly DispatcherTimer? _timer;
    private readonly Avalonia.Media.Imaging.WriteableBitmap _bitmap;

    public PreviewWindow(AppHost host, PixelImage image, string? historyId, WindowInfo? window, PixelPoint near)
    {
        _host = host;
        _image = image;
        _historyId = historyId;
        _window = window;
        _bitmap = ImageIO.ToBitmap(image);
        PlaceNear(near);
        Focusable = true;

        var thumb = new Image
        {
            Source = _bitmap,
            Stretch = Stretch.Uniform,
            MaxWidth = 300,
            MaxHeight = 190,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        RenderOptions.SetBitmapInterpolationMode(thumb, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        var thumbFrame = new Border
        {
            Child = thumb,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Background = Checkerboard(),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        ToolTip.SetTip(thumbFrame, "Open in the editor");
        thumbFrame.PointerReleased += (_, _) => Edit();

        var close = Ui.ToolButton(Symbol.Dismiss, "Close (Esc)", Close, 14);
        close.MinWidth = 26; close.MinHeight = 26; close.Padding = new Thickness(4);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(new TextBlock
        {
            Text = $"{image.Width} × {image.Height}" + (window is { Title.Length: > 0 } ? "  ·  " + window.Title : ""),
            Classes = { "label" },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 260,
        });

        var folder = Path.GetFileName(host.Settings.EffectiveSaveFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var save = Ui.ActionButton(Symbol.Save, $"Save to {folder}", () => _ = SaveAsync(), primary: true);
        // Two buttons to a row leave room for a short label only; the tooltip says where it goes.
        var copied = host.Settings.AlwaysCopyToClipboard;
        var copy = Ui.ActionButton(copied ? Symbol.Checkmark : Symbol.Copy, copied ? "Copied" : "Copy image", () => _ = CopyAsync());
        var edit = Ui.ActionButton(Symbol.Edit, "Edit", Edit);
        var pin = Ui.ActionButton(Symbol.Pin, "Pin to screen", Pin);
        var text = Ui.ActionButton(Symbol.TextT, "Copy text", () => _ = CopyTextAsync());
        ToolTip.SetTip(save, $"{host.Settings.EffectiveSaveFolder} (S)");
        ToolTip.SetTip(copy, copied
            ? "It's on the clipboard: paste it anywhere with Ctrl+V. Click to copy it again (C)."
            : "Copy the picture to the clipboard, ready to paste anywhere (C)");
        ToolTip.SetTip(edit, "Mark it up: arrows, text, blur, AI tools (E)");
        ToolTip.SetTip(pin, "Keep it floating on top of other windows (P)");
        ToolTip.SetTip(text, "Read the text in the picture and copy it (T)");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,*"), RowDefinitions = new RowDefinitions("Auto,6,Auto,6,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        void Place(Control c, int row, int col, int span = 1) { Grid.SetRow(c, row); Grid.SetColumn(c, col); Grid.SetColumnSpan(c, span); grid.Children.Add(c); }
        Place(save, 0, 0, 3);
        Place(copy, 2, 0);
        Place(edit, 2, 2);
        Place(pin, 4, 0);
        Place(text, 4, 2);

        var stack = new StackPanel { Width = 300 };
        stack.Children.Add(header);
        stack.Children.Add(thumbFrame);
        stack.Children.Add(grid);
        Card = stack;

        if (host.Settings.PreviewSeconds > 0)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(host.Settings.PreviewSeconds) };
            _timer.Tick += (_, _) => Close();
            PointerEntered += (_, _) => _timer.Stop();
            PointerExited += (_, _) => { if (IsVisible) _timer.Start(); };
            Opened += (_, _) => _timer.Start();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.S: _ = SaveAsync(); break;
            case Key.C: _ = CopyAsync(); break;
            case Key.E or Key.Enter: Edit(); break;
            case Key.P: Pin(); break;
            case Key.T: _ = CopyTextAsync(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        base.OnClosed(e);
        _bitmap.Dispose();
    }

    private async Task SaveAsync()
    {
        Close();
        await _host.SaveToFolderAsync(_image, _historyId, _window?.ProcessName, _window?.Title);
    }

    private async Task CopyAsync()
    {
        Close();
        await _host.CopyAsync(_image);
    }

    private void Edit()
    {
        Close();
        _host.OpenEditor(_image, null, _historyId);
    }

    private void Pin()
    {
        Close();
        _host.Pin(_image);
    }

    private async Task CopyTextAsync()
    {
        Close();
        if (_host.Ai.UnavailableReason(Snipium.Core.Ai.AiFeature.TextRecognition) is { } why)
        {
            _host.Toasts.Show("Text recognition isn't available", why, important: true);
            return;
        }
        var lines = await _host.Ai.RecognizeTextAsync(_image);
        var text = Capture.OcrText.Join(lines);
        if (text.Length == 0)
        {
            _host.Toasts.Show("No text found", null);
            return;
        }
        await _host.Clipboard.SetTextAsync(text);
        _host.Toasts.Show("Text copied", text.Length > 300 ? text[..300] + "…" : text);
    }

    /// <summary>Grey-and-white squares behind transparent pictures.</summary>
    public static IBrush Checkerboard()
    {
        var tile = new DrawingGroup();
        tile.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#FFFFFF")), Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) });
        tile.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#E3E3E3")), Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
        tile.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#E3E3E3")), Geometry = new RectangleGeometry(new Rect(8, 8, 8, 8)) });
        return new DrawingBrush(tile) { TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute) };
    }
}
