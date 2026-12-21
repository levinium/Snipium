using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Snipium.App.Editor;

/// <summary>Where annotations get what they can't make alone: the picture underneath, for
/// blur and pixelate.</summary>
internal interface IRenderEnv
{
    Bitmap? EffectFor(RectAnnotation annotation);
    bool ForExport { get; }
}

/// <summary>
/// One piece of markup on the picture, in image pixels. Annotations stay editable (select, move,
/// restyle, delete) until the picture is exported; undo works by keeping clones.
/// </summary>
internal abstract class Annotation
{
    public Color Color { get; set; } = Colors.Red;
    public double StrokeWidth { get; set; } = 4;
    public double Opacity { get; set; } = 1;
    public bool Shadow { get; set; } = true;
    /// <summary>Hidden while its text is being typed in place.</summary>
    public bool IsEditing { get; set; }

    public abstract string Name { get; }
    public abstract Rect Bounds { get; }
    public abstract void Render(DrawingContext ctx, IRenderEnv env);
    public abstract bool HitTest(Point p, double tolerance);
    public abstract void Translate(Vector d);

    /// <summary>Drag points that reshape it; empty when it can only be moved.</summary>
    public virtual IReadOnlyList<Point> Handles => [];
    public virtual void MoveHandle(int index, Point p, bool constrain) { }

    /// <summary>Which style controls make sense for it.</summary>
    public virtual bool HasStroke => true;
    public virtual bool HasFont => false;
    public virtual bool HasFill => false;
    public virtual bool HasStrength => false;

    public virtual Annotation Clone() => (Annotation)MemberwiseClone();

    protected static IBrush ShadowBrush(double opacity) => new SolidColorBrush(Color.FromArgb((byte)(70 * opacity), 0, 0, 0));
    protected static Vector ShadowOffset(double width) => new(Math.Max(1.5, width * 0.35), Math.Max(1.5, width * 0.35));

    protected static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        var len2 = ab.X * ab.X + ab.Y * ab.Y;
        if (len2 < 1e-9) return Distance(p, a);
        var t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1);
        return Distance(p, a + ab * t);
    }

    protected static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Best text colour on a fill: black or white, whichever contrasts more.</summary>
    /// <summary>Math.Clamp that copes with a range turned inside out (a shape too small for its
    /// margins) by taking the middle, where Math.Clamp would throw.</summary>
    internal static double ClampSafe(double v, double min, double max) => max < min ? (min + max) / 2 : Math.Clamp(v, min, max);

    internal static Color Contrast(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 150 ? Colors.Black : Colors.White;
}

public enum RectKind { Rectangle, Ellipse, Highlight, Blur, Pixelate, Redact, Spotlight, Magnify }

/// <summary>Box-shaped markup: outlines, highlight boxes and the hiding effects.</summary>
internal sealed class RectAnnotation : Annotation
{
    public RectKind Kind { get; set; }
    public Point A { get; set; }
    public Point B { get; set; }
    public bool Filled { get; set; }
    public double CornerRadius { get; set; } = 4;
    /// <summary>Blur radius or pixel block size.</summary>
    public int Strength { get; set; } = 12;

    public Rect Rect => new(new Point(Math.Min(A.X, B.X), Math.Min(A.Y, B.Y)), new Point(Math.Max(A.X, B.X), Math.Max(A.Y, B.Y)));

    public override string Name => Kind switch
    {
        RectKind.Ellipse => "Ellipse",
        RectKind.Highlight => "Highlight",
        RectKind.Blur => "Blur",
        RectKind.Pixelate => "Pixelate",
        RectKind.Redact => "Redact",
        RectKind.Spotlight => "Spotlight",
        RectKind.Magnify => "Magnifier",
        _ => "Rectangle",
    };

    public bool IsEffect => Kind is RectKind.Blur or RectKind.Pixelate or RectKind.Magnify;
    public override bool HasStroke => Kind is RectKind.Rectangle or RectKind.Ellipse or RectKind.Magnify;
    public override bool HasFill => Kind is RectKind.Rectangle or RectKind.Ellipse;
    public override bool HasStrength => Kind is RectKind.Blur or RectKind.Pixelate or RectKind.Magnify;
    public override Rect Bounds => Rect.Inflate(HasStroke ? StrokeWidth / 2 : 0);

    public override IReadOnlyList<Point> Handles
    {
        get
        {
            var r = Rect;
            return [r.TopLeft, new Point(r.Center.X, r.Top), r.TopRight, new Point(r.Right, r.Center.Y),
                    r.BottomRight, new Point(r.Center.X, r.Bottom), r.BottomLeft, new Point(r.Left, r.Center.Y)];
        }
    }

    public override void MoveHandle(int index, Point p, bool constrain)
    {
        var r = Rect;
        double l = r.Left, t = r.Top, rr = r.Right, b = r.Bottom;
        switch (index)
        {
            case 0: l = p.X; t = p.Y; break;
            case 1: t = p.Y; break;
            case 2: rr = p.X; t = p.Y; break;
            case 3: rr = p.X; break;
            case 4: rr = p.X; b = p.Y; break;
            case 5: b = p.Y; break;
            case 6: l = p.X; b = p.Y; break;
            case 7: l = p.X; break;
        }
        A = new Point(l, t);
        B = new Point(rr, b);
        if (constrain && index % 2 == 0)
        {
            // Shift: a square / circle.
            var side = Math.Max(Math.Abs(B.X - A.X), Math.Abs(B.Y - A.Y));
            var anchor = index switch { 0 => r.BottomRight, 2 => r.BottomLeft, 4 => r.TopLeft, _ => r.TopRight };
            var sx = p.X < anchor.X ? -1 : 1;
            var sy = p.Y < anchor.Y ? -1 : 1;
            A = anchor;
            B = new Point(anchor.X + sx * side, anchor.Y + sy * side);
        }
    }

    /// <summary>While drawing: A is where the drag began, B follows the pointer.</summary>
    public void DragTo(Point p, bool constrain)
    {
        if (!constrain)
        {
            B = p;
            return;
        }
        var side = Math.Max(Math.Abs(p.X - A.X), Math.Abs(p.Y - A.Y));
        B = new Point(A.X + Math.Sign(p.X - A.X) * side, A.Y + Math.Sign(p.Y - A.Y) * side);
    }

    public override void Translate(Vector d)
    {
        A += d;
        B += d;
    }

    public override bool HitTest(Point p, double tolerance)
    {
        var r = Rect;
        if (Kind is RectKind.Rectangle or RectKind.Ellipse && !Filled)
        {
            var t = tolerance + StrokeWidth / 2;
            if (Kind == RectKind.Ellipse)
            {
                // Distance from the ellipse outline, normalised.
                if (r.Width < 1 || r.Height < 1) return false;
                var nx = (p.X - r.Center.X) / (r.Width / 2);
                var ny = (p.Y - r.Center.Y) / (r.Height / 2);
                var d = Math.Sqrt(nx * nx + ny * ny);
                return Math.Abs(d - 1) * Math.Min(r.Width, r.Height) / 2 <= t;
            }
            return r.Inflate(t).Contains(p) && !r.Deflate(t).Contains(p);
        }
        return r.Inflate(tolerance).Contains(p);
    }

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        var r = Rect;
        if (r.Width < 0.5 || r.Height < 0.5) return;
        switch (Kind)
        {
            case RectKind.Rectangle:
            case RectKind.Ellipse:
            {
                var pen = new Pen(new SolidColorBrush(Color, Opacity), StrokeWidth, lineJoin: PenLineJoin.Round);
                IBrush? fill = Filled ? new SolidColorBrush(Color, Opacity) : null;
                if (Shadow)
                {
                    using (ctx.PushTransform(Matrix.CreateTranslation(ShadowOffset(StrokeWidth))))
                    {
                        Draw(ctx, r, Filled ? ShadowBrush(Opacity) : null, new Pen(ShadowBrush(Opacity), StrokeWidth));
                    }
                }
                Draw(ctx, r, fill, pen);
                break;
            }
            case RectKind.Highlight:
                // A highlighter pen's yellow wash: see-through so the text stays readable.
                ctx.FillRectangle(new SolidColorBrush(Color, 0.38 * Opacity), r);
                break;
            case RectKind.Redact:
                ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(Color.R, Color.G, Color.B)), r);
                break;
            case RectKind.Blur:
            case RectKind.Pixelate:
                if (env.EffectFor(this) is { } bmp) ctx.DrawImage(bmp, new Rect(bmp.Size), r);
                break;
            case RectKind.Magnify:
                if (env.EffectFor(this) is { } zoomed)
                {
                    using (ctx.PushClip(new RoundedRect(r, CornerRadius)))
                    {
                        ctx.DrawImage(zoomed, new Rect(zoomed.Size), r);
                    }
                }
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color, Opacity), Math.Max(2, StrokeWidth / 2)), new RoundedRect(r, CornerRadius));
                break;
            case RectKind.Spotlight:
                // Drawn by the document in one pass (see EditorDocument.Render); only the outline
                // shows while editing so it can be found.
                if (!env.ForExport) ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF)), 1, new DashStyle([4, 4], 0)), r);
                break;
        }
    }

    private void Draw(DrawingContext ctx, Rect r, IBrush? fill, IPen pen)
    {
        if (Kind == RectKind.Ellipse) ctx.DrawEllipse(fill, pen, r.Center, r.Width / 2, r.Height / 2);
        else ctx.DrawRectangle(fill, pen, new RoundedRect(r, CornerRadius));
    }
}

public enum LineKind { Line, Arrow, DoubleArrow }

internal sealed class LineAnnotation : Annotation
{
    public LineKind Kind { get; set; } = LineKind.Arrow;
    public Point Start { get; set; }
    public Point End { get; set; }
    public bool Dashed { get; set; }

    public override string Name => Kind == LineKind.Line ? "Line" : "Arrow";
    public override Rect Bounds => new Rect(Start, End).Normalize().Inflate(StrokeWidth * 3 + 4);
    public override IReadOnlyList<Point> Handles => [Start, End];

    public override void MoveHandle(int index, Point p, bool constrain)
    {
        var anchor = index == 0 ? End : Start;
        if (constrain) p = Snap45(anchor, p);
        if (index == 0) Start = p;
        else End = p;
    }

    /// <summary>Shift: horizontal, vertical or diagonal.</summary>
    public static Point Snap45(Point anchor, Point p)
    {
        var d = p - anchor;
        var angle = Math.Round(Math.Atan2(d.Y, d.X) / (Math.PI / 4)) * (Math.PI / 4);
        var len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
        return anchor + new Vector(Math.Cos(angle) * len, Math.Sin(angle) * len);
    }

    public override void Translate(Vector d)
    {
        Start += d;
        End += d;
    }

    public override bool HitTest(Point p, double tolerance) => DistanceToSegment(p, Start, End) <= tolerance + StrokeWidth / 2 + 2;

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        if (Distance(Start, End) < 1) return;
        if (Shadow)
        {
            using (ctx.PushTransform(Matrix.CreateTranslation(ShadowOffset(StrokeWidth))))
            {
                Draw(ctx, ShadowBrush(Opacity));
            }
        }
        Draw(ctx, new SolidColorBrush(Color, Opacity));
    }

    private void Draw(DrawingContext ctx, IBrush brush)
    {
        var w = StrokeWidth;
        var headLength = w * 3.2 + 8;
        var headWidth = w * 2.6 + 7;
        var dir = End - Start;
        var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        var u = dir / len;
        var n = new Vector(-u.Y, u.X);
        headLength = Math.Min(headLength, len * (Kind == LineKind.DoubleArrow ? 0.45 : 0.6));

        var from = Kind == LineKind.DoubleArrow ? Start + u * headLength * 0.8 : Start;
        var to = Kind == LineKind.Line ? End : End - u * headLength * 0.8;
        var pen = new Pen(brush, w, Dashed ? new DashStyle([2.5, 2], 0) : null, PenLineCap.Round);
        ctx.DrawLine(pen, from, to);

        if (Kind != LineKind.Line) DrawHead(ctx, brush, End, u, n, headLength, headWidth);
        if (Kind == LineKind.DoubleArrow) DrawHead(ctx, brush, Start, -u, n, headLength, headWidth);
    }

    private static void DrawHead(DrawingContext ctx, IBrush brush, Point tip, Vector u, Vector n, double length, double width)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var b = tip - u * length;
            g.BeginFigure(tip, true);
            g.LineTo(b + n * width / 2);
            g.LineTo(tip - u * length * 0.78);
            g.LineTo(b - n * width / 2);
            g.EndFigure(true);
        }
        ctx.DrawGeometry(brush, new Pen(brush, 1, lineJoin: PenLineJoin.Round), geometry);
    }
}

internal sealed class PenAnnotation : Annotation
{
    public List<Point> Points { get; private set; } = [];
    public bool Highlighter { get; set; }

    public override string Name => Highlighter ? "Highlighter" : "Pen";
    public override Rect Bounds
    {
        get
        {
            if (Points.Count == 0) return default;
            double l = Points.Min(p => p.X), t = Points.Min(p => p.Y), r = Points.Max(p => p.X), b = Points.Max(p => p.Y);
            return new Rect(l, t, r - l, b - t).Inflate(StrokeWidth / 2 + 1);
        }
    }

    public override void Translate(Vector d) => Points = [.. Points.Select(p => p + d)];

    public override bool HitTest(Point p, double tolerance)
    {
        var t = tolerance + StrokeWidth / 2;
        for (var i = 1; i < Points.Count; i++)
        {
            if (DistanceToSegment(p, Points[i - 1], Points[i]) <= t) return true;
        }
        return Points.Count == 1 && Distance(p, Points[0]) <= t;
    }

    public override Annotation Clone()
    {
        var c = (PenAnnotation)base.Clone();
        c.Points = [.. Points];
        return c;
    }

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        if (Points.Count == 0) return;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(Points[0], false);
            if (Points.Count == 1)
            {
                g.LineTo(Points[0] + new Vector(0.01, 0));
            }
            // Smooth the hand-drawn line through midpoints (quadratic B-spline).
            for (var i = 1; i < Points.Count - 1; i++)
            {
                var mid = new Point((Points[i].X + Points[i + 1].X) / 2, (Points[i].Y + Points[i + 1].Y) / 2);
                g.QuadraticBezierTo(Points[i], mid);
            }
            if (Points.Count > 1) g.LineTo(Points[^1]);
            g.EndFigure(false);
        }

        if (Highlighter)
        {
            var pen = new Pen(new SolidColorBrush(Color, 0.4 * Opacity), StrokeWidth, lineCap: PenLineCap.Square, lineJoin: PenLineJoin.Round);
            ctx.DrawGeometry(null, pen, geometry);
            return;
        }
        if (Shadow)
        {
            using (ctx.PushTransform(Matrix.CreateTranslation(ShadowOffset(StrokeWidth))))
            {
                ctx.DrawGeometry(null, new Pen(ShadowBrush(Opacity), StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
            }
        }
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Color, Opacity), StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }
}

public enum TextBackground { Outline, Box, None }

internal sealed class TextAnnotation : Annotation
{
    public Point Position { get; set; }
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 24;
    public bool Bold { get; set; } = true;
    public string FontFamily { get; set; } = "Inter";
    public TextBackground Background { get; set; } = TextBackground.Outline;

    public override string Name => "Text";
    public override bool HasFont => true;
    public override bool HasStroke => false;
    public override Rect Bounds
    {
        get
        {
            var ft = Format(Brushes.Black);
            var pad = Background == TextBackground.Box ? FontSize * 0.35 : FontSize * 0.1;
            return new Rect(Position, new Size(Math.Max(ft.WidthIncludingTrailingWhitespace, FontSize * 0.5), ft.Height)).Inflate(pad);
        }
    }

    public override void Translate(Vector d) => Position += d;
    public override bool HitTest(Point p, double tolerance) => Bounds.Inflate(tolerance).Contains(p);

    public FormattedText Format(IBrush brush) =>
        new(Text.Length == 0 ? " " : Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(FontFamily), FontStyle.Normal, Bold ? FontWeight.Bold : FontWeight.Normal), FontSize, brush);

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        if (IsEditing || Text.Length == 0) return;
        var brush = new SolidColorBrush(Color, Opacity);
        var ft = Format(brush);
        switch (Background)
        {
            case TextBackground.Box:
            {
                var box = Bounds;
                if (Shadow) ctx.DrawRectangle(ShadowBrush(Opacity), null, new RoundedRect(box.Translate(ShadowOffset(4)), FontSize * 0.3));
                ctx.DrawRectangle(new SolidColorBrush(Color, Opacity), null, new RoundedRect(box, FontSize * 0.3));
                ctx.DrawText(Format(new SolidColorBrush(Contrast(Color), Opacity)), Position);
                break;
            }
            case TextBackground.Outline:
            {
                // A halo in the contrasting colour keeps text readable on any screenshot.
                var geometry = ft.BuildGeometry(Position);
                if (geometry is not null)
                {
                    var halo = new Pen(new SolidColorBrush(Contrast(Color), 0.9 * Opacity), Math.Max(2, FontSize / 7), lineJoin: PenLineJoin.Round);
                    if (Shadow)
                    {
                        using (ctx.PushTransform(Matrix.CreateTranslation(ShadowOffset(FontSize / 8))))
                        {
                            ctx.DrawGeometry(ShadowBrush(Opacity), new Pen(ShadowBrush(Opacity), Math.Max(2, FontSize / 7)), geometry);
                        }
                    }
                    ctx.DrawGeometry(null, halo, geometry);
                    ctx.DrawGeometry(brush, null, geometry);
                }
                break;
            }
            default:
                ctx.DrawText(ft, Position);
                break;
        }
    }
}

/// <summary>A speech bubble: a rounded box with a tail pointing at something, text inside.</summary>
internal sealed class CalloutAnnotation : Annotation
{
    public Point A { get; set; }
    public Point B { get; set; }
    public Point Tail { get; set; }
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 20;
    public Color FillColor { get; set; } = Colors.White;

    public Rect Body => new(new Point(Math.Min(A.X, B.X), Math.Min(A.Y, B.Y)), new Point(Math.Max(A.X, B.X), Math.Max(A.Y, B.Y)));
    public override string Name => "Speech bubble";
    public override bool HasFont => true;
    public override bool HasFill => true;
    public override Rect Bounds => Body.Union(new Rect(Tail, new Size(1, 1))).Inflate(StrokeWidth + 2);

    public override IReadOnlyList<Point> Handles
    {
        get
        {
            var r = Body;
            return [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft, Tail];
        }
    }

    public override void MoveHandle(int index, Point p, bool constrain)
    {
        var r = Body;
        switch (index)
        {
            case 0: A = p; B = r.BottomRight; break;
            case 1: A = new Point(r.Left, p.Y); B = new Point(p.X, r.Bottom); break;
            case 2: A = r.TopLeft; B = p; break;
            case 3: A = new Point(p.X, r.Top); B = new Point(r.Right, p.Y); break;
            case 4: Tail = p; break;
        }
    }

    public override void Translate(Vector d)
    {
        A += d;
        B += d;
        Tail += d;
    }

    public override bool HitTest(Point p, double tolerance) => Body.Inflate(tolerance).Contains(p) || Distance(p, Tail) < tolerance + 6;

    public Geometry BuildShape()
    {
        var r = Body;
        var radius = Math.Min(14, Math.Min(r.Width, r.Height) / 3);
        var body = new RectangleGeometry(r, radius, radius);
        if (r.Contains(Tail)) return body;

        // The tail's base: a short stretch of the edge facing the tail, near the centre.
        var c = r.Center;
        var d = Tail - c;
        // A slim base: a wide one reads as a wedge, not a pointer.
        var baseWidth = Math.Clamp(Math.Min(r.Width, r.Height) * 0.22, 10, 24);
        Point p1, p2;
        if (Math.Abs(d.X) / Math.Max(1, r.Width) > Math.Abs(d.Y) / Math.Max(1, r.Height))
        {
            var x = d.X > 0 ? r.Right - 1 : r.Left + 1;
            var y = ClampSafe(c.Y + d.Y * 0.3, r.Top + radius + baseWidth / 2, r.Bottom - radius - baseWidth / 2);
            p1 = new Point(x, y - baseWidth / 2);
            p2 = new Point(x, y + baseWidth / 2);
        }
        else
        {
            var y = d.Y > 0 ? r.Bottom - 1 : r.Top + 1;
            var x = ClampSafe(c.X + d.X * 0.3, r.Left + radius + baseWidth / 2, r.Right - radius - baseWidth / 2);
            p1 = new Point(x - baseWidth / 2, y);
            p2 = new Point(x + baseWidth / 2, y);
        }
        var tail = new StreamGeometry();
        using (var g = tail.Open())
        {
            g.BeginFigure(p1, true);
            g.LineTo(Tail);
            g.LineTo(p2);
            g.EndFigure(true);
        }
        return new CombinedGeometry(GeometryCombineMode.Union, body, tail);
    }

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        var r = Body;
        if (r.Width < 2 || r.Height < 2) return;
        var shape = BuildShape();
        if (Shadow)
        {
            using (ctx.PushTransform(Matrix.CreateTranslation(ShadowOffset(5))))
            {
                ctx.DrawGeometry(ShadowBrush(Opacity), null, shape);
            }
        }
        // The outline a little lighter than other shapes': a bubble frames text, it isn't the point.
        ctx.DrawGeometry(new SolidColorBrush(FillColor, Opacity), new Pen(new SolidColorBrush(Color, Opacity), Math.Max(1.5, StrokeWidth * 0.75), lineJoin: PenLineJoin.Round), shape);
        if (IsEditing || Text.Length == 0) return;
        var pad = FontSize * 0.5;
        var ft = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Avalonia.Media.FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), FontSize, new SolidColorBrush(Contrast(FillColor), Opacity))
        {
            MaxTextWidth = Math.Max(10, r.Width - pad * 2),
            MaxTextHeight = Math.Max(10, r.Height - pad),
            TextAlignment = TextAlignment.Center,
        };
        ctx.DrawText(ft, new Point(r.X + pad, r.Y + Math.Max(pad / 2, (r.Height - ft.Height) / 2)));
    }
}

/// <summary>A numbered circle for step-by-step instructions; numbers count up as placed.</summary>
internal sealed class StepAnnotation : Annotation
{
    public Point Center { get; set; }
    public int Number { get; set; } = 1;
    public double Size { get; set; } = 34;

    public override string Name => "Step";
    public override bool HasFont => true;
    public override bool HasStroke => false;
    public override Rect Bounds => new Rect(Center.X - Size / 2, Center.Y - Size / 2, Size, Size).Inflate(2);
    public override void Translate(Vector d) => Center += d;
    public override bool HitTest(Point p, double tolerance) => Distance(p, Center) <= Size / 2 + tolerance;

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        var radius = Size / 2;
        if (Shadow) ctx.DrawEllipse(ShadowBrush(Opacity), null, Center + ShadowOffset(4), radius, radius);
        ctx.DrawEllipse(new SolidColorBrush(Color, Opacity), new Pen(new SolidColorBrush(Colors.White, Opacity), Math.Max(2, Size / 14)), Center, radius, radius);
        var ft = new FormattedText(Number.ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Avalonia.Media.FontFamily.Default, FontStyle.Normal, FontWeight.Bold), Size * (Number >= 10 ? 0.46 : 0.56), new SolidColorBrush(Contrast(Color), Opacity));
        ctx.DrawText(ft, new Point(Center.X - ft.Width / 2, Center.Y - ft.Height / 2));
    }
}

/// <summary>A picture placed on top: pasted from the clipboard or dropped in.</summary>
internal sealed class ImageAnnotation : Annotation
{
    public required Bitmap Bitmap { get; init; }
    public Rect Rect { get; set; }

    public override string Name => "Image";
    public override bool HasStroke => false;
    public override Rect Bounds => Rect;
    public override IReadOnlyList<Point> Handles => [Rect.TopLeft, Rect.TopRight, Rect.BottomRight, Rect.BottomLeft];

    public override void MoveHandle(int index, Point p, bool constrain)
    {
        var r = Rect;
        var opposite = index switch { 0 => r.BottomRight, 1 => r.BottomLeft, 2 => r.TopLeft, _ => r.TopRight };
        var nr = new Rect(opposite, p).Normalize();
        // Keeps its proportions unless Shift is held.
        if (!constrain && Bitmap.Size.Width > 0)
        {
            var aspect = Bitmap.Size.Width / Bitmap.Size.Height;
            var w = Math.Max(nr.Width, nr.Height * aspect);
            nr = new Rect(p.X < opposite.X ? opposite.X - w : opposite.X, p.Y < opposite.Y ? opposite.Y - w / aspect : opposite.Y, w, w / aspect);
        }
        if (nr.Width >= 4 && nr.Height >= 4) Rect = nr;
    }

    public override void Translate(Vector d) => Rect = Rect.Translate(d);
    public override bool HitTest(Point p, double tolerance) => Rect.Inflate(tolerance).Contains(p);

    public override void Render(DrawingContext ctx, IRenderEnv env)
    {
        if (Shadow) ctx.DrawRectangle(ShadowBrush(Opacity), null, Rect.Translate(ShadowOffset(6)));
        using (ctx.PushOpacity(Opacity))
        {
            ctx.DrawImage(Bitmap, Rect);
        }
    }
}
