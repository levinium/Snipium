using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Snipium.Core.Settings;

namespace Snipium.App.Capture;

/// <summary>
/// Draws one monitor's part of the overlay: the frozen desktop, a dim veil with the selection
/// (or the window under the pointer) cut out, the crosshair, and — on the monitor the pointer
/// is on — the pixel magnifier with position, size and colour.
/// </summary>
internal sealed class OverlayView : Control
{
    private const int Cells = 15;
    private static readonly IBrush Veil = new SolidColorBrush(Color.FromArgb(0x78, 0, 0, 0));
    private static readonly IBrush PanelBg = new SolidColorBrush(Color.FromArgb(0xE6, 0x16, 0x18, 0x1C));
    private static readonly IBrush PanelText = Brushes.White;
    private static readonly IBrush PanelSubtle = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), 1);
    private static readonly Typeface Ui = new(FontFamily.Default, FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface UiBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"));

    private readonly OverlaySession _session;
    private readonly AppSettings _settings;
    private readonly IBrush _accent;
    private readonly IPen _accentPen;
    private readonly IPen _crossPen;

    public OverlayView(OverlaySession session, AppSettings settings, PixelPoint origin, double scale)
    {
        _session = session;
        _settings = settings;
        Origin = origin;
        Scale = scale;
        var accent = Color.TryParse(settings.AccentColor, out var c) ? c : Colors.DodgerBlue;
        _accent = new SolidColorBrush(accent);
        _accentPen = new Pen(_accent, 1.5);
        _crossPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, accent.R, accent.G, accent.B)), 1, new DashStyle([4, 3], 0));
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        session.Changed += (_, _) => InvalidateVisual();
        ClipToBounds = true;
    }

    /// <summary>This monitor's top-left in desktop pixels.</summary>
    public PixelPoint Origin { get; }
    public double Scale { get; }

    public Point ToLocal(int x, int y) => new((x - Origin.X) / Scale, (y - Origin.Y) / Scale);
    public Rect ToLocal(Snipium.Core.Imaging.PixelRect r) => new(ToLocal(r.X, r.Y), new Size(r.Width / Scale, r.Height / Scale));
    public (int X, int Y) ToDesktop(Point p) => ((int)Math.Floor(Origin.X + p.X * Scale), (int)Math.Floor(Origin.Y + p.Y * Scale));

    public override void Render(DrawingContext ctx)
    {
        var snap = _session.Snapshot.Bounds;
        var bounds = new Rect(Bounds.Size);

        // The frozen desktop, one image pixel per device pixel.
        var src = new Rect(Origin.X - snap.X, Origin.Y - snap.Y, Bounds.Width * Scale, Bounds.Height * Scale);
        ctx.DrawImage(_session.Bitmap, src, bounds);

        // The veil, with a hole for the selection or the hovered window.
        Rect? hole = _session.Selection is { } sel ? ToLocal(sel) : _session.HoverWindow is { } w ? ToLocal(w.Bounds) : null;
        DrawVeil(ctx, bounds, hole);

        if (hole is { } h)
        {
            ctx.DrawRectangle(null, _accentPen, h.Deflate(0.75));
            if (_session.Selection is { } s)
            {
                DrawPill(ctx, $"{s.Width} × {s.Height}", new Point(h.X, h.Y - 6), above: true);
            }
            else if (_session.HoverWindow is { } win)
            {
                var title = string.IsNullOrWhiteSpace(win.Title) ? win.ProcessName : win.Title;
                if (title.Length > 60) title = title[..57] + "…";
                DrawPill(ctx, $"{title}  ·  {win.Bounds.Width} × {win.Bounds.Height}", new Point(Math.Max(h.X, 0) + 6, Math.Max(h.Y, 0) + 6), above: false);
            }
        }

        var onThisScreen = _session.HasCursor && _session.CursorScreen is { } cs && cs.Bounds.X == Origin.X && cs.Bounds.Y == Origin.Y
            || _session.HasCursor && new Rect(bounds.Size).Contains(ToLocal(_session.CursorX, _session.CursorY));
        if (!_session.HasCursor) return;

        var cursor = ToLocal(_session.CursorX, _session.CursorY);
        var center = new Point(Math.Floor(cursor.X) + 0.5, Math.Floor(cursor.Y) + 0.5);
        if (_settings.ShowCrosshair)
        {
            ctx.DrawLine(_crossPen, new Point(0, center.Y), new Point(bounds.Width, center.Y));
            ctx.DrawLine(_crossPen, new Point(center.X, 0), new Point(center.X, bounds.Height));
        }

        if (!onThisScreen) return;
        if (_session.DragStart is null && _session.Selection is null) DrawHints(ctx, bounds);
        if (_settings.ShowMagnifier) DrawMagnifier(ctx, bounds, cursor);
    }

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

    private void DrawMagnifier(DrawingContext ctx, Rect bounds, Point cursor)
    {
        var zoom = Math.Clamp(_settings.MagnifierZoom, 3, 20);
        var size = Cells * zoom;
        var infoHeight = 62.0;
        // The colour line is wider than a small magnifier, so the info panel sets its own width.
        var infoWidth = Math.Max(size, 206);
        var total = new Size(infoWidth, size + infoHeight + 6);

        // Below-right of the pointer, flipped where it would leave the screen.
        var x = cursor.X + 22;
        var y = cursor.Y + 22;
        if (x + total.Width > bounds.Width - 4) x = cursor.X - 22 - total.Width;
        if (y + total.Height > bounds.Height - 4) y = cursor.Y - 22 - total.Height;
        var box = new Rect(x, y, size, size);

        var snap = _session.Snapshot.Bounds;
        var cx = _session.CursorX;
        var cy = _session.CursorY;

        using (ctx.PushClip(new RoundedRect(box, 10)))
        {
            ctx.FillRectangle(Brushes.Black, box);
            // Source cells clipped to the desktop, drawn at the matching place in the box.
            var sx0 = cx - Cells / 2;
            var sy0 = cy - Cells / 2;
            var visible = new Snipium.Core.Imaging.PixelRect(sx0, sy0, Cells, Cells).Intersect(snap);
            if (!visible.IsEmpty)
            {
                var srcRect = new Rect(visible.X - snap.X, visible.Y - snap.Y, visible.Width, visible.Height);
                var dst = new Rect(box.X + (visible.X - sx0) * zoom, box.Y + (visible.Y - sy0) * zoom, visible.Width * zoom, visible.Height * zoom);
                ctx.DrawImage(_session.Bitmap, srcRect, dst);
            }
            for (var i = 1; i < Cells; i++)
            {
                ctx.DrawLine(GridPen, new Point(box.X + i * zoom, box.Y), new Point(box.X + i * zoom, box.Bottom));
                ctx.DrawLine(GridPen, new Point(box.X, box.Y + i * zoom), new Point(box.Right, box.Y + i * zoom));
            }
            // The pixel under the pointer: a black-and-white outline readable on any colour.
            var c = new Rect(box.X + Cells / 2 * zoom, box.Y + Cells / 2 * zoom, zoom, zoom);
            ctx.DrawRectangle(null, new Pen(Brushes.Black, 3), c.Inflate(1));
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), c.Inflate(1));
        }
        ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)), 2), new RoundedRect(box, 10));

        // Position, size and colour.
        var info = new Rect(x, box.Bottom + 6, infoWidth, infoHeight);
        ctx.DrawRectangle(PanelBg, null, new RoundedRect(info, 8));
        var argb = _session.ArgbAt(cx, cy);
        var colour = Color.FromUInt32(argb | 0xFF000000);
        var hex = _session.ColorHexAt(cx, cy);
        var line1 = _session.Selection is { } s ? $"{s.Width} × {s.Height}" : $"{cx - snap.X}, {cy - snap.Y}";
        DrawText(ctx, line1, Mono, 13, PanelText, new Point(info.X + 10, info.Y + 7));
        ctx.DrawRectangle(new SolidColorBrush(colour), new Pen(Brushes.White, 1), new RoundedRect(new Rect(info.X + 10, info.Y + 30, 14, 14), 3));
        DrawText(ctx, $"{hex}  rgb({colour.R},{colour.G},{colour.B})", Mono, 11.5, PanelSubtle, new Point(info.X + 30, info.Y + 29));
    }

    private void DrawHints(DrawingContext ctx, Rect bounds)
    {
        var text = _session.Purpose == OverlayPurpose.Text
            ? "Drag over text to copy it   ·   Esc cancel"
            : "Drag to select   ·   Click a window   ·   Enter whole screen   ·   C copy colour   ·   Esc cancel";
        var ft = Format(text, UiBold, 13, PanelText);
        var w = ft.Width + 28;
        var rect = new Rect((bounds.Width - w) / 2, 18, w, 34);
        ctx.DrawRectangle(PanelBg, null, new RoundedRect(rect, 17));
        ctx.DrawText(ft, new Point(rect.X + 14, rect.Y + (34 - ft.Height) / 2));
    }

    private void DrawPill(DrawingContext ctx, string text, Point at, bool above)
    {
        var ft = Format(text, UiBold, 12, Brushes.White);
        var w = ft.Width + 16;
        var h = ft.Height + 8;
        var y = above ? at.Y - h : at.Y;
        if (y < 2) y = above ? at.Y + 12 : 2;
        var x = Math.Clamp(at.X, 2, Math.Max(2, Bounds.Width - w - 2));
        ctx.DrawRectangle(_accent, null, new RoundedRect(new Rect(x, y, w, h), 5));
        ctx.DrawText(ft, new Point(x + 8, y + 4));
    }

    private static void DrawText(DrawingContext ctx, string text, Typeface face, double size, IBrush brush, Point at) =>
        ctx.DrawText(Format(text, face, size, brush), at);

    private static FormattedText Format(string text, Typeface face, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush);
}
