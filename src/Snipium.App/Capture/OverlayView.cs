using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Snipium.Core.Platform;
using Snipium.Core.Settings;

namespace Snipium.App.Capture;

/// <summary>
/// Draws one monitor's part of the overlay: the frozen desktop, a dim veil with the selection
/// (or the window under the pointer) undimmed, and — on the monitor the pointer is on — the
/// crosshair and the pixel magnifier with position, size and colour.
/// </summary>
internal sealed class OverlayView : Panel
{
    /// <summary>One layer of the overlay. Avalonia repaints the box round everything a changed
    /// layer drew, with all the layers under it, so anything that moves by itself is its own
    /// layer: a pointer move then repaints two thin lines, the lens and the tags rather than
    /// every pixel of every monitor.</summary>
    private sealed class Layer(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext ctx) => draw(ctx);
    }

    /// <summary>A small part of the overlay: the box it stays inside, and how to draw it.</summary>
    internal readonly record struct Piece(Rect Area, Action<DrawingContext> Draw)
    {
        /// <summary>Draws it by itself into a bitmap whose top-left is at (x, y) device pixels.</summary>
        public void DrawInto(RenderTargetBitmap bitmap, int x, int y, double scale)
        {
            using var ctx = bitmap.CreateDrawingContext(clear: true);
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            using (ctx.PushTransform(Matrix.CreateTranslation(-x / scale, -y / scale)))
            {
                Draw(ctx);
            }
        }
    }

    public static readonly Color VeilColour = Color.FromArgb(0x78, 0, 0, 0);
    private static readonly IBrush Veil = new SolidColorBrush(VeilColour);
    private static readonly Typeface Ui = new(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    private static readonly Typeface UiBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas, Menlo, DejaVu Sans Mono, monospace"));

    private readonly OverlaySession _session;
    private readonly AppSettings _settings;
    private readonly Size? _size;
    private readonly Layer? _highlight;
    private readonly Layer? _hints;
    /// <summary>The crosshair's two lines, which show on every monitor they cross.</summary>
    private readonly Layer[] _lines = [];
    /// <summary>What shows only on the pointer's monitor: the two tags and the lens.</summary>
    private readonly Layer[] _pointerLayers = [];
    /// <summary>What the last paint of these layers showed.</summary>
    private (Rect? Area, WindowInfo? Window) _shownHighlight;
    private bool _shownHints;
    private bool _shownPointer;

    /// <param name="size">The size to draw for, where it's known before the layout runs.</param>
    /// <param name="inputOnly">Only takes input; <see cref="OverlayCompositor"/> does the showing.</param>
    public OverlayView(OverlaySession session, AppSettings settings, PixelPoint origin, double scale, Size? size = null, bool inputOnly = false)
    {
        _session = session;
        _settings = settings;
        Origin = origin;
        Scale = scale;
        // Transparent rather than none, so the view itself receives the pointer.
        Background = Brushes.Transparent;
        ClipToBounds = true;
        _size = size;
        if (inputOnly) return;
        Add(DrawBackdrop);
        Add(DrawVeil);
        _highlight = Add(DrawHighlight);
        var across = Add(ctx => DrawCrosshair(ctx, horizontal: true));
        var down = Add(ctx => DrawCrosshair(ctx, horizontal: false));
        _lines = [across, down];
        _hints = Add(DrawHints);
        var tagX = Add(ctx => LayOutPositionTag(horizontal: true)?.Draw(ctx));
        var tagY = Add(ctx => LayOutPositionTag(horizontal: false)?.Draw(ctx));
        var lens = Add(ctx => LayOutMagnifier()?.Draw(ctx));
        _pointerLayers = [tagX, tagY, lens];
        session.Changed += (_, _) => Update();
    }

    private Layer Add(Action<DrawingContext> draw)
    {
        var layer = new Layer(draw) { IsHitTestVisible = false };
        RenderOptions.SetBitmapInterpolationMode(layer, BitmapInterpolationMode.None);
        Children.Add(layer);
        return layer;
    }

    /// <summary>This monitor's top-left in desktop pixels.</summary>
    public PixelPoint Origin { get; }
    public double Scale { get; }

    public Point ToLocal(int x, int y) => new((x - Origin.X) / Scale, (y - Origin.Y) / Scale);
    public Rect ToLocal(Snipium.Core.Imaging.PixelRect r) => new(ToLocal(r.X, r.Y), new Size(r.Width / Scale, r.Height / Scale));
    public (int X, int Y) ToDesktop(Point p) => ((int)Math.Floor(Origin.X + p.X * Scale), (int)Math.Floor(Origin.Y + p.Y * Scale));

    /// <summary>The colours of the ring, crosshair and labels for the chosen style.</summary>
    private readonly record struct Scheme(Color Ring, Color Outline, IBrush Panel, IBrush Text, IBrush Subtle, IBrush Accent);

    /// <summary>The crosshair's line and outline, and the selection's border.</summary>
    public static (Color Ring, Color Outline, Color Accent) LineColours(AppSettings settings)
    {
        var scheme = Colours(settings);
        return (scheme.Ring, scheme.Outline, ((ISolidColorBrush)scheme.Accent).Color);
    }

    private Scheme Colours() => Colours(_settings);

    private static Scheme Colours(AppSettings settings)
    {
        var accent = Color.TryParse(settings.AccentColor, out var a) ? a : Colors.DodgerBlue;
        var dark = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
        var ring = settings.OverlayColour switch
        {
            OverlayColour.Accent => accent,
            OverlayColour.White => Colors.White,
            OverlayColour.Black => Color.FromRgb(0x14, 0x16, 0x1A),
            _ => dark ? Colors.White : Color.FromRgb(0x1F, 0x23, 0x28),
        };
        // Dark labels go with a light ring and the other way round.
        var darkPanel = settings.OverlayColour switch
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

    /// <summary>Redraws everything on top of the frozen desktop (after a settings change).</summary>
    public void Refresh()
    {
        _highlight?.InvalidateVisual();
        _hints?.InvalidateVisual();
        foreach (var layer in _lines) layer.InvalidateVisual();
        foreach (var layer in _pointerLayers) layer.InvalidateVisual();
    }

    /// <summary>Redraws what the pointer's move, or the drag, changed.</summary>
    private void Update()
    {
        foreach (var layer in _lines) layer.InvalidateVisual();
        var here = CursorIsHere;
        if (here || _shownPointer)
        {
            foreach (var layer in _pointerLayers) layer.InvalidateVisual();
        }
        _shownPointer = here;
        if (Highlight() != _shownHighlight) _highlight?.InvalidateVisual();
        if (ShowsHints != _shownHints) _hints?.InvalidateVisual();
    }

    /// <summary>The frozen desktop, one image pixel per device pixel.</summary>
    private void DrawBackdrop(DrawingContext ctx) => DrawDesktop(ctx, Screen);

    private void DrawDesktop(DrawingContext ctx, Rect area)
    {
        var snap = _session.Snapshot.Bounds;
        var src = new Rect(Origin.X - snap.X + area.X * Scale, Origin.Y - snap.Y + area.Y * Scale, area.Width * Scale, area.Height * Scale);
        ctx.DrawImage(_session.Bitmap, src, area);
    }

    private void DrawVeil(DrawingContext ctx) => ctx.FillRectangle(Veil, Screen);

    /// <summary>This monitor, in layout units from its top-left.</summary>
    private Rect Screen => new(_size ?? Bounds.Size);

    /// <summary>The part the pointer is picking out, if any of it is on this monitor.</summary>
    internal (Rect? Area, WindowInfo? Window) Highlight()
    {
        Rect? area = _session.Selection is { } s ? ToLocal(s) : _session.HoverWindow is { } w ? ToLocal(w.Bounds) : null;
        if (area is not { } a || !a.Intersects(Screen)) return (null, null);
        return (a, _session.Selection is null ? _session.HoverWindow : null);
    }

    /// <summary>The selection or the hovered window: the desktop again, undimmed, over the veil.
    /// Cutting a hole in the veil instead would mean repainting the whole monitor.</summary>
    private void DrawHighlight(DrawingContext ctx)
    {
        _shownHighlight = Highlight();
        var (area, _) = _shownHighlight;
        if (area is not { } h) return;
        var scheme = Colours();
        DrawDesktop(ctx, h.Intersect(Screen));
        ctx.DrawRectangle(null, new Pen(scheme.Accent, 1.5), h.Deflate(0.75));
        LayOutPill()?.Draw(ctx);
    }

    /// <summary>The label on the highlight: the hovered window's title and size, or the
    /// selection's size when there's no magnifier to show it.</summary>
    internal Piece? LayOutPill()
    {
        var (area, win) = Highlight();
        if (area is not { } h) return null;
        if (win is not null)
        {
            var title = string.IsNullOrWhiteSpace(win.Title) ? win.ProcessName : win.Title;
            if (title.Length > 60) title = title[..57] + "…";
            return LayOutPill($"{title}  ·  {win.Bounds.Width} × {win.Bounds.Height}", new Point(Math.Max(h.X, 0) + 6, Math.Max(h.Y, 0) + 6), above: false);
        }
        return _session.Selection is { } s && _settings.Magnifier == MagnifierStyle.Off
            ? LayOutPill($"{s.Width} × {s.Height}", new Point(h.X, h.Y - 6), above: true)
            : null;
    }

    private bool CursorIsHere => _session.HasCursor
        && (_session.CursorScreen is { } cs && cs.Bounds.X == Origin.X && cs.Bounds.Y == Origin.Y
            || Screen.Contains(ToLocal(_session.CursorX, _session.CursorY)));

    internal bool ShowsHints => CursorIsHere && _session.DragStart is null && _session.Selection is null;

    /// <summary>The middle of the screen pixel the pointer is on, at any display scale.</summary>
    private Point Centre() => ToLocal(_session.CursorX, _session.CursorY) + new Point(0.5 / Scale, 0.5 / Scale);

    private double Diameter() => _settings.MagnifierSize switch
    {
        MagnifierSize.Small => 104,
        MagnifierSize.Large => 184,
        _ => 140,
    };

    /// <summary>Where the crosshair's arms cross, how far from there they start and end.</summary>
    internal (Point Centre, double Gap, double Reach) LayOutCrosshair()
    {
        // The crosshair stops at the lens's edge, or leaves a small gap round the pointer.
        var gap = CursorIsHere && _settings.Magnifier == MagnifierStyle.Lens ? Diameter() / 2 + 3 : 5;
        return (Centre(), gap, _settings.Crosshair == CrosshairStyle.Short ? gap + 16 : double.PositiveInfinity);
    }

    /// <summary>Whether the crosshair marks the pointer's own pixel; the lens on it does so itself.</summary>
    internal bool MarksCentre => CursorIsHere && _settings.Crosshair != CrosshairStyle.Off && _settings.Magnifier != MagnifierStyle.Lens;

    /// <summary>A thin line in the ring's colour on a contrasting outline, readable on anything.</summary>
    private void DrawCrosshair(DrawingContext ctx, bool horizontal)
    {
        if (!_session.HasCursor || _settings.Crosshair == CrosshairStyle.Off) return;
        var scheme = Colours();
        var bounds = Screen;
        var (c, gap, reach) = LayOutCrosshair();
        var outline = new Pen(new SolidColorBrush(scheme.Outline), 3);
        var line = new Pen(new SolidColorBrush(scheme.Ring), 1);
        void Segment(Point a, Point b)
        {
            ctx.DrawLine(outline, a, b);
            ctx.DrawLine(line, a, b);
        }
        if (horizontal)
        {
            Segment(new Point(Math.Max(0, c.X - reach), c.Y), new Point(c.X - gap, c.Y));
            Segment(new Point(c.X + gap, c.Y), new Point(Math.Min(bounds.Width, c.X + reach), c.Y));
            if (MarksCentre)
            {
                ctx.FillRectangle(outline.Brush!, new Rect(c.X - 1.5, c.Y - 1.5, 3, 3));
                ctx.FillRectangle(line.Brush!, new Rect(c.X - 0.5, c.Y - 0.5, 1, 1));
            }
        }
        else
        {
            Segment(new Point(c.X, Math.Max(0, c.Y - reach)), new Point(c.X, c.Y - gap));
            Segment(new Point(c.X, c.Y + gap), new Point(c.X, Math.Min(bounds.Height, c.Y + reach)));
        }
    }

    /// <summary>X at the bottom edge or Y at the left edge, where the crosshair meets them.</summary>
    internal Piece? LayOutPositionTag(bool horizontal)
    {
        if (!CursorIsHere || !_settings.ShowPositionTags) return null;
        var snap = _session.Snapshot.Bounds;
        var bounds = Screen;
        var c = Centre();
        var scheme = Colours();
        var ft = Format(horizontal ? $"x {_session.CursorX - snap.X}" : $"y {_session.CursorY - snap.Y}", Mono, 11.5, scheme.Text);
        var w = ft.Width + 12;
        var h = ft.Height + 6;
        var rect = horizontal
            ? new Rect(Math.Clamp(c.X - w / 2, 2, bounds.Width - w - 2), bounds.Height - 6 - h, w, h)
            : new Rect(6, Math.Clamp(c.Y - h / 2, 2, bounds.Height - h - 2), w, h);
        return new Piece(rect.Inflate(1), ctx =>
        {
            ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(rect, 5));
            ctx.DrawText(ft, new Point(rect.X + 6, rect.Y + 3));
        });
    }

    /// <summary>The magnified pixels, as a lens on the pointer or beside it, with the size (or
    /// position) and colour in a label under it.</summary>
    internal Piece? LayOutMagnifier()
    {
        if (!CursorIsHere || _settings.Magnifier == MagnifierStyle.Off) return null;
        var scheme = Colours();
        var bounds = Screen;
        var c = Centre();
        var diameter = Diameter();
        var onPointer = _settings.Magnifier == MagnifierStyle.Lens;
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

        return new Piece(lens.Inflate(3).Union(label.Inflate(1)), ctx =>
        {
            // Before the lens: drawn straight to a bitmap, Avalonia 12.1 loses what follows the
            // first shape after a geometry clip.
            ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(label, height / 2));
            ctx.DrawText(a, new Point(label.X + 10, label.Y + (height - a.Height) / 2));
            var swatch = new Rect(label.X + 10 + a.Width + 12, label.Y + (height - 12) / 2, 12, 12);
            ctx.DrawRectangle(new SolidColorBrush(colour), new Pen(scheme.Subtle, 1), new RoundedRect(swatch, 3));
            ctx.DrawText(b, new Point(swatch.Right + 6, label.Y + (height - b.Height) / 2));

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
        });
    }

    private void DrawHints(DrawingContext ctx)
    {
        _shownHints = ShowsHints;
        LayOutHints()?.Draw(ctx);
    }

    /// <summary>What a hint starts with: a key to press, or a picture of what the mouse does.</summary>
    private enum HintMark { Key, Drag, Click }

    private static readonly (HintMark Mark, string Key, string Label)[] ImageHints =
    [
        (HintMark.Drag, "", "Drag to select"),
        (HintMark.Click, "", "Click a window"),
        (HintMark.Key, "Enter", "Whole screen"),
        (HintMark.Key, "C", "Copy colour"),
        (HintMark.Key, "Esc", "Cancel"),
    ];

    private static readonly (HintMark Mark, string Key, string Label)[] TextHints =
    [
        (HintMark.Drag, "", "Drag over text to copy it"),
        (HintMark.Key, "Esc", "Cancel"),
    ];

    /// <summary>The bar at the top: what the mouse does, then the keys, drawn as keys.</summary>
    internal Piece? LayOutHints()
    {
        if (!ShowsHints) return null;
        const double height = 44, edge = 16, apart = 28, icon = 18, keyHeight = 24, markToLabel = 8;
        var scheme = Colours();
        var ink = ((ISolidColorBrush)scheme.Text).Color;
        IBrush Tint(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, ink.R, ink.G, ink.B));

        var hints = (_session.Purpose == OverlayPurpose.Text ? TextHints : ImageHints).Select(h =>
        {
            var key = h.Mark == HintMark.Key ? Format(h.Key, UiBold, 12, scheme.Text) : null;
            var label = Format(h.Label, Ui, 13, scheme.Text);
            // A single letter gets a square key.
            var mark = key is null ? icon : Math.Max(keyHeight, Math.Ceiling(key.Width) + 16);
            return (h.Mark, Key: key, Label: label, MarkWidth: mark, Width: mark + markToLabel + Math.Ceiling(label.Width));
        }).ToList();
        double Total() => 2 * edge + hints.Sum(h => h.Width) + apart * (hints.Count - 1);
        // On a narrow screen the keys matter most; the mouse is easily guessed.
        while (hints.Count > 1 && Total() > Screen.Width - 16) hints.RemoveAt(0);

        var width = Total();
        var bar = new Rect(Math.Round((Screen.Width - width) / 2), 16, width, height);
        var middle = bar.Center.Y;
        return new Piece(bar.Inflate(new Thickness(16, 12, 16, 22)), ctx =>
        {
            ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(bar, 12));
            ctx.DrawRectangle(null, new Pen(Tint(0x2E), 1), new RoundedRect(bar.Deflate(0.5), 11.5));
            var x = bar.X + edge;
            for (var i = 0; i < hints.Count; i++)
            {
                var h = hints[i];
                if (i > 0) ctx.FillRectangle(Tint(0x2E), new Rect(Math.Round(x - apart / 2), middle - 9, 1, 18));
                var mark = new Rect(x, middle - (h.Key is null ? icon : keyHeight) / 2, h.MarkWidth, h.Key is null ? icon : keyHeight);
                if (h.Key is { } key)
                {
                    // The key's side showing under its face is what makes it read as a key.
                    ctx.DrawRectangle(Tint(0x66), null, new RoundedRect(mark, 5));
                    var face = mark.Deflate(new Thickness(1, 1, 1, 3));
                    ctx.DrawRectangle(scheme.Panel, null, new RoundedRect(face, 4));
                    ctx.DrawRectangle(Tint(0x24), null, new RoundedRect(face, 4));
                    ctx.DrawText(key, new Point(face.Center.X - key.Width / 2, face.Center.Y - key.Height / 2));
                }
                else if (h.Mark == HintMark.Drag)
                {
                    DrawDragIcon(ctx, mark, scheme);
                }
                else
                {
                    DrawWindowIcon(ctx, mark, scheme);
                }
                ctx.DrawText(h.Label, new Point(mark.Right + markToLabel, middle - h.Label.Height / 2));
                x += h.Width + apart;
            }
            // Last, though it only falls outside the bar: drawn straight to a bitmap, Avalonia 12.1
            // misplaces what follows a shadow.
            var shadow = new BoxShadow { OffsetY = 4, Blur = 16, Color = Color.FromArgb(0x59, 0, 0, 0) };
            ctx.DrawRectangle(Brushes.Transparent, null, new RoundedRect(bar, 12), new BoxShadows(shadow));
        });
    }

    /// <summary>A dashed selection with a handle at the corner being dragged.</summary>
    private static void DrawDragIcon(DrawingContext ctx, Rect r, Scheme scheme)
    {
        ctx.DrawRectangle(null, new Pen(scheme.Text, 1.5, new DashStyle([2, 1.6], 0)), new RoundedRect(r.Deflate(new Thickness(1.5, 2.5, 3.5, 3.5)), 1.5));
        ctx.DrawEllipse(scheme.Accent, null, new Point(r.Right - 3.5, r.Bottom - 3.5), 3.5, 3.5);
    }

    /// <summary>A window with its title bar.</summary>
    private static void DrawWindowIcon(DrawingContext ctx, Rect r, Scheme scheme)
    {
        var frame = r.Deflate(new Thickness(1, 2.5));
        ctx.DrawRectangle(scheme.Accent, null, new RoundedRect(new Rect(frame.X, frame.Y, frame.Width, 4.5), new CornerRadius(2.5, 2.5, 0, 0)));
        ctx.DrawRectangle(null, new Pen(scheme.Text, 1.5), new RoundedRect(frame, 2.5));
    }

    private Piece LayOutPill(string text, Point at, bool above)
    {
        var scheme = Colours();
        var ft = Format(text, UiBold, 12, Brushes.White);
        var w = ft.Width + 16;
        var h = ft.Height + 8;
        var y = above ? at.Y - h : at.Y;
        if (y < 2) y = above ? at.Y + 12 : 2;
        var x = Math.Clamp(at.X, 2, Math.Max(2, Screen.Width - w - 2));
        var rect = new Rect(x, y, w, h);
        return new Piece(rect.Inflate(1), ctx =>
        {
            ctx.DrawRectangle(scheme.Accent, null, new RoundedRect(rect, 5));
            ctx.DrawText(ft, new Point(x + 8, y + 4));
        });
    }

    private static FormattedText Format(string text, Typeface face, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush);
}
