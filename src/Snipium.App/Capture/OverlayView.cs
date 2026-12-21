using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Snipium.Core.Settings;

namespace Snipium.App.Capture;

/// <summary>
/// Draws one monitor's part of the overlay: the frozen desktop, a dim veil with the selection
/// (or the window under the pointer) cut out, the crosshair, and — on the monitor the pointer
/// is on — the pixel magnifier with position, size and colour.
/// </summary>
internal sealed class OverlayView : Panel
{
    /// <summary>One layer of the overlay. The frozen desktop is its own layer, drawn once, so a
    /// pointer move only redraws the veil, crosshair and lens on top of it.</summary>
    private sealed class Layer(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext ctx) => draw(ctx);
    }

    private static readonly IBrush Veil = new SolidColorBrush(Color.FromArgb(0x78, 0, 0, 0));
    private static readonly Typeface UiBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"));

    /// <summary>The lens shrinks to this while the pointer moves fast, so it hides less on the way.</summary>
    private const double FastScale = 0.72;

    private readonly OverlaySession _session;
    private readonly AppSettings _settings;
    private readonly Layer _marks;
    private readonly DispatcherTimer _settle;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Point _lastPointer;
    private double _lastPointerMs;
    private double _speed;

    public OverlayView(OverlaySession session, AppSettings settings, PixelPoint origin, double scale)
    {
        _session = session;
        _settings = settings;
        Origin = origin;
        Scale = scale;
        // Transparent rather than none, so the view itself receives the pointer.
        Background = Brushes.Transparent;
        var backdrop = new Layer(DrawBackdrop) { IsHitTestVisible = false };
        _marks = new Layer(DrawMarks) { IsHitTestVisible = false };
        RenderOptions.SetBitmapInterpolationMode(backdrop, BitmapInterpolationMode.None);
        RenderOptions.SetBitmapInterpolationMode(_marks, BitmapInterpolationMode.None);
        Children.Add(backdrop);
        Children.Add(_marks);
        session.Changed += (_, _) => Refresh();
        ClipToBounds = true;
        // Back to full size once the pointer has paused.
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            _speed = 0;
            Refresh();
        };
    }

    /// <summary>This monitor's top-left in desktop pixels.</summary>
    public PixelPoint Origin { get; }
    public double Scale { get; }

    public Point ToLocal(int x, int y) => new((x - Origin.X) / Scale, (y - Origin.Y) / Scale);
    public Rect ToLocal(Snipium.Core.Imaging.PixelRect r) => new(ToLocal(r.X, r.Y), new Size(r.Width / Scale, r.Height / Scale));
    public (int X, int Y) ToDesktop(Point p) => ((int)Math.Floor(Origin.X + p.X * Scale), (int)Math.Floor(Origin.Y + p.Y * Scale));

    /// <summary>Called for real pointer moves (not arrow keys), so a fast sweep can shrink the lens.</summary>
    public void NotePointerMove(Point local)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        var dt = Math.Max(1, now - _lastPointerMs);
        var distance = Point.Distance(local, _lastPointer);
        // Pixels per millisecond, smoothed so one jumpy event doesn't flick the size.
        _speed = _speed * 0.6 + distance / dt * 0.4;
        _lastPointer = local;
        _lastPointerMs = now;
        _settle.Stop();
        _settle.Start();
    }

    /// <summary>The colours of the ring, crosshair and labels for the chosen style.</summary>
    private readonly record struct Scheme(Color Ring, Color Outline, IBrush Panel, IBrush Text, IBrush Subtle, IBrush Accent);

    private Scheme Colours()
    {
        var accent = Color.TryParse(_settings.AccentColor, out var a) ? a : Colors.DodgerBlue;
        var dark = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
        var ring = _settings.OverlayColour switch
        {
            OverlayColour.Accent => accent,
            OverlayColour.White => Colors.White,
            OverlayColour.Black => Color.FromRgb(0x14, 0x16, 0x1A),
            _ => dark ? Colors.White : Color.FromRgb(0x1F, 0x23, 0x28),
        };
        // Dark labels go with a light ring and the other way round.
        var darkPanel = _settings.OverlayColour switch
        {
            OverlayColour.Black => false,
            OverlayColour.Theme => dark,
            _ => true,
        };
        return darkPanel
            ? new Scheme(ring, Color.FromArgb(0x99, 0, 0, 0), new SolidColorBrush(Color.FromArgb(0xEB, 0x16, 0x18, 0x1C)),
                Brushes.White, new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)), new SolidColorBrush(accent))
            : new Scheme(ring, Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), new SolidColorBrush(Color.FromArgb(0xF2, 0xFA, 0xFA, 0xFB)),
                new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)), new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63)), new SolidColorBrush(accent));
    }

    /// <summary>Redraws what's on top of the frozen desktop (after a move or a settings change).</summary>
    public void Refresh() => _marks.InvalidateVisual();

    /// <summary>The frozen desktop, one image pixel per device pixel.</summary>
    private void DrawBackdrop(DrawingContext ctx)
    {
        var snap = _session.Snapshot.Bounds;
        var src = new Rect(Origin.X - snap.X, Origin.Y - snap.Y, Bounds.Width * Scale, Bounds.Height * Scale);
        ctx.DrawImage(_session.Bitmap, src, new Rect(Bounds.Size));
    }

    private void DrawMarks(DrawingContext ctx)
    {
        var snap = _session.Snapshot.Bounds;
        var bounds = new Rect(Bounds.Size);
        var scheme = Colours();

        // The veil, with a hole for the selection or the hovered window.
        Rect? hole = _session.Selection is { } sel ? ToLocal(sel) : _session.HoverWindow is { } w ? ToLocal(w.Bounds) : null;
        DrawVeil(ctx, bounds, hole);

        var magnifier = _settings.Magnifier;
        if (hole is { } h)
        {
            ctx.DrawRectangle(null, new Pen(scheme.Accent, 1.5), h.Deflate(0.75));
            // The size sits with the magnifier while dragging; without one, at the selection's corner.
            if (_session.Selection is { } s && magnifier == MagnifierStyle.Off)
            {
                DrawPill(ctx, scheme, $"{s.Width} × {s.Height}", new Point(h.X, h.Y - 6), above: true);
            }
            else if (_session.Selection is null && _session.HoverWindow is { } win)
            {
                var title = string.IsNullOrWhiteSpace(win.Title) ? win.ProcessName : win.Title;
                if (title.Length > 60) title = title[..57] + "…";
                DrawPill(ctx, scheme, $"{title}  ·  {win.Bounds.Width} × {win.Bounds.Height}", new Point(Math.Max(h.X, 0) + 6, Math.Max(h.Y, 0) + 6), above: false);
            }
        }

        if (!_session.HasCursor) return;
        var onThisScreen = _session.CursorScreen is { } cs && cs.Bounds.X == Origin.X && cs.Bounds.Y == Origin.Y
            || new Rect(bounds.Size).Contains(ToLocal(_session.CursorX, _session.CursorY));

        var cursor = ToLocal(_session.CursorX, _session.CursorY);
        var center = new Point(Math.Floor(cursor.X) + 0.5, Math.Floor(cursor.Y) + 0.5);
        var diameter = Diameter();
        if (_speed > 1.2) diameter *= FastScale;
        // The crosshair stops at the lens's edge, or leaves a small gap round the pointer.
        var gap = onThisScreen && magnifier == MagnifierStyle.Lens ? diameter / 2 + 3 : 5;
        DrawCrosshair(ctx, scheme, bounds, center, gap);

        if (!onThisScreen) return;
        if (_session.DragStart is null && _session.Selection is null) DrawHints(ctx, scheme, bounds);
        if (_settings.ShowPositionTags) DrawPositionTags(ctx, scheme, bounds, center);
        if (magnifier != MagnifierStyle.Off) DrawMagnifier(ctx, scheme, bounds, center, diameter, magnifier == MagnifierStyle.Lens);
    }

    private double Diameter() => _settings.MagnifierSize switch
    {
        MagnifierSize.Small => 104,
        MagnifierSize.Large => 184,
        _ => 140,
    };

    private static void DrawVeil(DrawingContext ctx, Rect bounds, Rect? hole)
    {
        if (hole is not { } h || !h.Intersects(bounds))
        {
            ctx.FillRectangle(Veil, bounds);
            return;
        }
        h = h.Intersect(bounds);
        ctx.FillRectangle(Veil, new Rect(0, 0, bounds.Width, h.Top));
        ctx.FillRectangle(Veil, new Rect(0, h.Bottom, bounds.Width, bounds.Height - h.Bottom));
        ctx.FillRectangle(Veil, new Rect(0, h.Top, h.Left, h.Height));
        ctx.FillRectangle(Veil, new Rect(h.Right, h.Top, bounds.Width - h.Right, h.Height));
    }

    /// <summary>A thin line in the ring's colour on a contrasting outline, readable on anything.</summary>
    private void DrawCrosshair(DrawingContext ctx, Scheme scheme, Rect bounds, Point c, double gap)
    {
        if (_settings.Crosshair == CrosshairStyle.Off) return;
        var reach = _settings.Crosshair == CrosshairStyle.Short ? gap + 16 : double.PositiveInfinity;
        var outline = new Pen(new SolidColorBrush(scheme.Outline), 3);
        var line = new Pen(new SolidColorBrush(scheme.Ring), 1);
        void Segment(Point a, Point b)
        {
            ctx.DrawLine(outline, a, b);
            ctx.DrawLine(line, a, b);
        }
        Segment(new Point(Math.Max(0, c.X - reach), c.Y), new Point(c.X - gap, c.Y));
        Segment(new Point(c.X + gap, c.Y), new Point(Math.Min(bounds.Width, c.X + reach), c.Y));
        Segment(new Point(c.X, Math.Max(0, c.Y - reach)), new Point(c.X, c.Y - gap));
        Segment(new Point(c.X, c.Y + gap), new Point(c.X, Math.Min(bounds.Height, c.Y + reach)));
    }

    /// <summary>X at the bottom edge and Y at the left edge, where the crosshair meets them.</summary>
    private void DrawPositionTags(DrawingContext ctx, Scheme scheme, Rect bounds, Point c)
    {
        var snap = _session.Snapshot.Bounds;
        DrawTag(ctx, scheme, $"x {_session.CursorX - snap.X}", new Point(c.X, bounds.Height - 6), horizontal: true, bounds);
        DrawTag(ctx, scheme, $"y {_session.CursorY - snap.Y}", new Point(6, c.Y), horizontal: false, bounds);
    }

    private static void DrawTag(DrawingContext ctx, Scheme scheme, string text, Point at, bool horizontal, Rect bounds)
    {
        var ft = Format(text, Mono, 11.5, scheme.Text);
        var w = ft.Width + 12;
        var h = ft.Height + 6;
        var rect = horizontal
            ? new Rect(Math.Clamp(at.X - w / 2, 2, bounds.Width - w - 2), at.Y - h, w, h)
            : new Rect(at.X, Math.Clamp(at.Y - h / 2, 2, bounds.Height - h - 2), w, h);
        ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(rect, 5));
        ctx.DrawText(ft, new Point(rect.X + 6, rect.Y + 3));
    }

    /// <summary>The magnified pixels, as a lens on the pointer or beside it, with the size (or
    /// position) and colour in a label under it.</summary>
    private void DrawMagnifier(DrawingContext ctx, Scheme scheme, Rect bounds, Point c, double diameter, bool onPointer)
    {
        var zoom = Math.Clamp(_settings.MagnifierZoom, 3, 20);
        var round = _settings.MagnifierShape == MagnifierShape.Round;

        // Beside the pointer: touching it below-right, flipped away from the screen's edges.
        var lens = onPointer
            ? new Rect(c.X - diameter / 2, c.Y - diameter / 2, diameter, diameter)
            : new Rect(c.X + 14, c.Y + 14, diameter, diameter);
        if (!onPointer)
        {
            if (lens.Right > bounds.Width - 4) lens = lens.WithX(c.X - 14 - diameter);
            if (lens.Bottom + 34 > bounds.Height - 4) lens = lens.WithY(c.Y - 14 - diameter);
        }
        var lensCenter = lens.Center;
        var shape = round
            ? new EllipseGeometry(lens)
            : (Geometry)new RectangleGeometry(lens, 12, 12);

        // Enough whole pixels to fill the lens, with the pointer's pixel in the middle.
        var cells = (int)Math.Ceiling(diameter / zoom) | 1;
        var half = cells / 2;
        var cx = _session.CursorX;
        var cy = _session.CursorY;
        var grid = new Rect(lensCenter.X - zoom / 2.0 - half * zoom, lensCenter.Y - zoom / 2.0 - half * zoom, cells * zoom, cells * zoom);
        var snap = _session.Snapshot.Bounds;

        using (ctx.PushGeometryClip(shape))
        {
            ctx.FillRectangle(Brushes.Black, lens);
            var sx0 = cx - half;
            var sy0 = cy - half;
            var visible = new Snipium.Core.Imaging.PixelRect(sx0, sy0, cells, cells).Intersect(snap);
            if (!visible.IsEmpty)
            {
                var srcRect = new Rect(visible.X - snap.X, visible.Y - snap.Y, visible.Width, visible.Height);
                var dst = new Rect(grid.X + (visible.X - sx0) * zoom, grid.Y + (visible.Y - sy0) * zoom, visible.Width * zoom, visible.Height * zoom);
                ctx.DrawImage(_session.Bitmap, srcRect, dst);
            }
            // Mid-grey, so the grid shows on white pixels as well as dark ones.
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x38, 0x80, 0x80, 0x80)), 1);
            for (var i = 1; i < cells; i++)
            {
                ctx.DrawLine(gridPen, new Point(grid.X + i * zoom, grid.Y), new Point(grid.X + i * zoom, grid.Bottom));
                ctx.DrawLine(gridPen, new Point(grid.X, grid.Y + i * zoom), new Point(grid.Right, grid.Y + i * zoom));
            }
            var mid = new Rect(grid.X + half * zoom, grid.Y + half * zoom, zoom, zoom);
            // The crosshair carries on through the magnified pixels, stopping short of the
            // pointer's pixel, so an edge can be lined up against it.
            if (_settings.CrosshairInMagnifier)
            {
                var outline = new Pen(new SolidColorBrush(scheme.Outline), 3);
                var line = new Pen(new SolidColorBrush(scheme.Ring), 1);
                var m = mid.Center;
                var gap = zoom / 2.0 + 4;
                void Segment(Point a, Point b)
                {
                    ctx.DrawLine(outline, a, b);
                    ctx.DrawLine(line, a, b);
                }
                Segment(new Point(lens.X, m.Y), new Point(m.X - gap, m.Y));
                Segment(new Point(m.X + gap, m.Y), new Point(lens.Right, m.Y));
                Segment(new Point(m.X, lens.Y), new Point(m.X, m.Y - gap));
                Segment(new Point(m.X, m.Y + gap), new Point(m.X, lens.Bottom));
            }
            // The pixel under the pointer: a black-and-white outline readable on any colour.
            ctx.DrawRectangle(null, new Pen(Brushes.Black, 3), mid.Inflate(1));
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), mid.Inflate(1));
        }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(scheme.Outline), 4), shape);
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(scheme.Ring), 2), shape);

        // Size while dragging, otherwise the position; then the colour under the pointer.
        var argb = _session.ArgbAt(cx, cy);
        var colour = Color.FromUInt32(argb | 0xFF000000);
        var hex = _session.ColorHexAt(cx, cy);
        var first = _session.Selection is { } s ? $"{s.Width} × {s.Height}" : $"{cx - snap.X}, {cy - snap.Y}";
        var a = Format(first, Mono, 12.5, scheme.Text);
        var b = Format(hex, Mono, 11.5, scheme.Subtle);
        var width = 10 + a.Width + 12 + 12 + 6 + b.Width + 10;
        var height = Math.Max(a.Height, b.Height) + 8;
        var y = lens.Bottom + 8;
        if (y + height > bounds.Height - 4) y = lens.Y - 8 - height;
        var x = Math.Clamp(lensCenter.X - width / 2, 4, Math.Max(4, bounds.Width - width - 4));
        var label = new Rect(x, y, width, height);
        ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(label, height / 2));
        ctx.DrawText(a, new Point(label.X + 10, label.Y + (height - a.Height) / 2));
        var swatch = new Rect(label.X + 10 + a.Width + 12, label.Y + (height - 12) / 2, 12, 12);
        ctx.DrawRectangle(new SolidColorBrush(colour), new Pen(scheme.Subtle, 1), new RoundedRect(swatch, 3));
        ctx.DrawText(b, new Point(swatch.Right + 6, label.Y + (height - b.Height) / 2));
    }

    private void DrawHints(DrawingContext ctx, Scheme scheme, Rect bounds)
    {
        var text = _session.Purpose == OverlayPurpose.Text
            ? "Drag over text to copy it   ·   Esc cancel"
            : "Drag to select   ·   Click a window   ·   Enter whole screen   ·   C copy colour   ·   Esc cancel";
        var ft = Format(text, UiBold, 13, scheme.Text);
        var w = ft.Width + 28;
        var rect = new Rect((bounds.Width - w) / 2, 18, w, 34);
        ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(rect, 17));
        ctx.DrawText(ft, new Point(rect.X + 14, rect.Y + (34 - ft.Height) / 2));
    }

    private void DrawPill(DrawingContext ctx, Scheme scheme, string text, Point at, bool above)
    {
        var ft = Format(text, UiBold, 12, Brushes.White);
        var w = ft.Width + 16;
        var h = ft.Height + 8;
        var y = above ? at.Y - h : at.Y;
        if (y < 2) y = above ? at.Y + 12 : 2;
        var x = Math.Clamp(at.X, 2, Math.Max(2, Bounds.Width - w - 2));
        ctx.DrawRectangle(scheme.Accent, null, new RoundedRect(new Rect(x, y, w, h), 5));
        ctx.DrawText(ft, new Point(x + 8, y + 4));
    }

    private static FormattedText Format(string text, Typeface face, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush);
}
