using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Snipium.App.Capture;
using Snipium.App.Services;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Core.Settings;

namespace Snipium.App.Views;

/// <summary>
/// The real capture overlay, drawn over a small made-up page, for Settings: it shows the
/// magnifier and crosshair as they're set. Moving the pointer over it moves the lens, and drags
/// out the selection from a fixed corner.
/// </summary>
internal sealed class OverlayPreview : Border, IDisposable
{
    public const int PreviewWidth = 560;
    public const int PreviewHeight = 240;
    private static readonly PixelPoint Start = new(96, 52);
    // The corner of the tallest bar, so the lens has an edge to show.
    private static readonly PixelPoint Rest = new(397, 101);

    private readonly OverlaySession _session;
    private readonly OverlayView _view;
    private readonly AppSettings _settings;

    public OverlayPreview(AppSettings settings)
    {
        _settings = settings;
        var rect = new Snipium.Core.Imaging.PixelRect(0, 0, PreviewWidth, PreviewHeight);
        var snapshot = new DesktopSnapshot(Sample(), rect, [new ScreenInfo("Preview", rect, rect, 1, true)]);
        _session = new OverlaySession(snapshot, [], OverlayPurpose.Image);
        _view = new OverlayView(_session, settings, new PixelPoint(0, 0), 1) { Width = PreviewWidth, Height = PreviewHeight };
        _session.MoveCursor(Start.X, Start.Y);
        _session.BeginDrag();
        _session.MoveCursor(Rest.X, Rest.Y);

        // Shrinks to fit a narrow Settings window; never grows past real size.
        Child = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = _view };
        MaxWidth = PreviewWidth;
        CornerRadius = new CornerRadius(8);
        ClipToBounds = true;
        HorizontalAlignment = HorizontalAlignment.Center;
        ToolTip.SetTip(this, "Move the pointer over it to try the magnifier.");
        PointerMoved += (_, e) =>
        {
            var p = e.GetPosition(_view);
            _view.NotePointerMove(p);
            var (x, y) = _view.ToDesktop(p);
            _session.MoveCursor(Math.Clamp(x, 0, PreviewWidth - 1), Math.Clamp(y, 0, PreviewHeight - 1));
        };
        PointerExited += (_, _) => _session.MoveCursor(Rest.X, Rest.Y);
        Refresh();
    }

    /// <summary>Redraws after a setting changed.</summary>
    public void Refresh()
    {
        Cursor = new Avalonia.Input.Cursor(_settings.Magnifier == MagnifierStyle.Lens
            ? Avalonia.Input.StandardCursorType.None : Avalonia.Input.StandardCursorType.Cross);
        _view.Refresh();
    }

    public void Dispose() => _session.Dispose();

    /// <summary>A bit of made-up screen: wallpaper, a light page with a heading, text and a chart.</summary>
    private static PixelImage Sample()
    {
        IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));
        var canvas = new Canvas
        {
            Width = PreviewWidth,
            Height = PreviewHeight,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#0B3B4A"), 0), new GradientStop(Color.Parse("#2E7F78"), 1) },
            },
        };
        void Add(Control c, double x, double y)
        {
            Canvas.SetLeft(c, x);
            Canvas.SetTop(c, y);
            canvas.Children.Add(c);
        }
        Add(new Border { Width = 470, Height = 196, CornerRadius = new CornerRadius(10), Background = B("#FFFFFF") }, 45, 22);
        Add(new TextBlock { Text = "Quarterly update", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = B("#111827") }, 72, 42);
        double[] lines = [190, 170, 182, 120];
        for (var i = 0; i < lines.Length; i++)
        {
            Add(new Border { Width = lines[i], Height = 7, CornerRadius = new CornerRadius(3), Background = B("#C9CED6") }, 72, 84 + i * 18);
        }
        Add(new Border { Width = 110, Height = 30, CornerRadius = new CornerRadius(6), Background = B("#3B82F6") }, 72, 168);
        Add(new TextBlock { Text = "Read more", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White }, 94, 174);
        double[] bars = [40, 52, 48, 70, 96];
        for (var i = 0; i < bars.Length; i++)
        {
            Add(new Border { Width = 18, Height = bars[i], CornerRadius = new CornerRadius(3, 3, 0, 0), Background = B(i == 4 ? "#14B8A6" : "#CBD5E1") }, 300 + i * 24, 196 - bars[i]);
        }
        Add(new Border { Width = 160, Height = 2, Background = B("#E5E7EB") }, 292, 196);

        canvas.Measure(new Size(PreviewWidth, PreviewHeight));
        canvas.Arrange(new Rect(0, 0, PreviewWidth, PreviewHeight));
        using var target = new RenderTargetBitmap(new PixelSize(PreviewWidth, PreviewHeight));
        target.Render(canvas);
        return ImageIO.FromBitmap(target);
    }
}
