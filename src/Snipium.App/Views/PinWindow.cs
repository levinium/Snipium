using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Snipium.App.Services;
using Snipium.Core.Imaging;

namespace Snipium.App.Views;

/// <summary>
/// A capture floating above everything, for comparing or copying from. Drag to move, scroll to
/// zoom, Ctrl+scroll for see-through, double-click to edit, Esc or right-click › Close.
/// </summary>
internal sealed class PinWindow : Window
{
    private readonly AppHost _host;
    private readonly PixelImage _image;
    private readonly Image _view;
    private double _zoom = 1;

    public PinWindow(AppHost host, PixelImage image)
    {
        _host = host;
        _image = image;
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Snipium pin";
        Background = Brushes.Transparent;
        TransparencyLevelHint = [Avalonia.Controls.WindowTransparencyLevel.Transparent];

        _view = new Image { Source = ImageIO.ToBitmap(image), Stretch = Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(_view, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        Content = new Border
        {
            Child = _view,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x90, 0x12, 0x93, 0x9A)),
            BoxShadow = BoxShadows.Parse("0 4 18 0 #60000000"),
            Margin = new Thickness(12),
        };

        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                Item("Copy to clipboard", () => _ = _host.CopyAsync(_image)),
                Item("Save", () => _ = _host.SaveToFolderAsync(_image)),
                Item("Edit", () => { _host.OpenEditor(_image); Close(); }),
                new Separator(),
                Item("Actual size", () => SetZoom(1)),
                Item("Half size", () => SetZoom(0.5)),
                Item("Opacity 100%", () => Opacity = 1),
                Item("Opacity 60%", () => Opacity = 0.6),
                new Separator(),
                Item("Close", Close),
            },
        };
        ContextMenu = menu;

        PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(this);
            if (!p.Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                _host.OpenEditor(_image);
                Close();
                return;
            }
            BeginMoveDrag(e);
        };
        PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) Opacity = Math.Clamp(Opacity + e.Delta.Y * 0.08, 0.2, 1);
            else SetZoom(_zoom * (e.Delta.Y > 0 ? 1.1 : 1 / 1.1));
        };
        Opened += (_, _) => SetZoom(1);
    }

    private static MenuItem Item(string header, Action run)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>1 = one image pixel per screen pixel.</summary>
    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, 0.1, 8);
        var scale = RenderScaling <= 0 ? 1 : RenderScaling;
        _view.Width = _image.Width * _zoom / scale;
        _view.Height = _image.Height * _zoom / scale;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; return; }
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { _ = _host.CopyAsync(_image); e.Handled = true; return; }
        base.OnKeyDown(e);
    }
}
