using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Snipium.App.Editor;

public enum EditorTool
{
    Select, Crop, Rectangle, Ellipse, Line, Arrow, Pen, Highlighter, HighlightBox, Text, Callout, Step,
    Blur, Pixelate, Redact, Spotlight, Magnify, Eraser, Eyedropper,
}

/// <summary>The current look for new markup, and for the selected one.</summary>
internal sealed class EditorStyle
{
    public Color Color { get; set; } = Color.Parse("#E5243B");
    public double StrokeWidth { get; set; } = 4;
    public double FontSize { get; set; } = 24;
    public bool Filled { get; set; }
    public bool Shadow { get; set; } = true;
    public int Strength { get; set; } = 12;
    public TextBackground TextBackground { get; set; } = TextBackground.Outline;
    public double BrushSize { get; set; } = 24;
}

/// <summary>
/// Shows the document zoomed and panned, and turns pointer input into markup: drawing with the
/// current tool, selecting, moving and reshaping. Wheel zooms around the pointer; middle-drag or
/// Space+drag pans.
/// </summary>
internal sealed class EditorCanvas : Control
{
    private const double HandleSize = 9;
    private static readonly IBrush Desk = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    private static readonly IPen SelectPen = new Pen(new SolidColorBrush(Color.Parse("#3B82F6")), 1.2, new DashStyle([4, 3], 0));
    private static readonly IBrush HandleFill = Brushes.White;
    private static readonly IPen HandlePen = new Pen(new SolidColorBrush(Color.Parse("#3B82F6")), 1.5);

    private readonly IBrush _checker = Views.PreviewWindow.Checkerboard();
    private EditorDocument _doc;
    private Point _pan;
    private double _zoom = 1;
    private bool _fitted;

    // Gesture state.
    private Annotation? _drawing;
    private int _handle = -1;
    private Point _lastImage;
    private Point? _panFrom;
    private bool _changed;
    private bool _spaceHeld;
    private Rect? _cropRect;
    private Point _cropStart;
    private readonly List<(Point P, double R)> _eraseStrokes = [];
    private Point? _hover;

    public EditorCanvas(EditorDocument doc, EditorStyle style)
    {
        _doc = doc;
        Style = style;
        Focusable = true;
        ClipToBounds = true;
        doc.Changed += (_, _) => InvalidateVisual();
    }

    public EditorStyle Style { get; }
    public EditorTool Tool { get; private set; } = EditorTool.Arrow;
    public Annotation? Selected { get; private set; }
    public double Zoom => _zoom;
    public Rect? CropRect => _cropRect;
    public bool HasEraseMask => _eraseStrokes.Count > 0;

    public event EventHandler? SelectionChanged;
    public event EventHandler? ViewChanged;
    public event EventHandler<Annotation>? TextEditRequested;
    public event EventHandler<Color>? ColorPicked;
    public event EventHandler<(int X, int Y)>? PointerImagePosition;

    public void SetDocument(EditorDocument doc)
    {
        _doc = doc;
        doc.Changed += (_, _) => InvalidateVisual();
        Select(null);
        InvalidateVisual();
    }

    public void SetTool(EditorTool tool)
    {
        Tool = tool;
        if (tool != EditorTool.Crop) _cropRect = null;
        if (tool != EditorTool.Eraser) _eraseStrokes.Clear();
        if (tool != EditorTool.Select && Selected is not null && !IsToolFor(tool, Selected)) Select(null);
        Cursor = tool switch
        {
            EditorTool.Select => Cursor.Default,
            EditorTool.Text => new Cursor(StandardCursorType.Ibeam),
            EditorTool.Eraser => new Cursor(StandardCursorType.None),
            _ => new Cursor(StandardCursorType.Cross),
        };
        InvalidateVisual();
    }

    private static bool IsToolFor(EditorTool tool, Annotation a) => (tool, a) switch
    {
        (EditorTool.Text, TextAnnotation) => true,
        (EditorTool.Callout, CalloutAnnotation) => true,
        (EditorTool.Arrow or EditorTool.Line, LineAnnotation) => true,
        _ => false,
    };

    public void Select(Annotation? annotation)
    {
        if (ReferenceEquals(Selected, annotation)) return;
        Selected = annotation;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    // ---- View ----

    public Point ToImage(Point view) => new((view.X - _pan.X) / _zoom, (view.Y - _pan.Y) / _zoom);
    public Point ToView(Point image) => new(image.X * _zoom + _pan.X, image.Y * _zoom + _pan.Y);

    public void ZoomTo(double zoom, Point? aroundView = null)
    {
        var around = aroundView ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var image = ToImage(around);
        _zoom = Math.Clamp(zoom, 0.05, 32);
        _pan = new Point(around.X - image.X * _zoom, around.Y - image.Y * _zoom);
        _fitted = true;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whole picture in view; never enlarged past 100% (screenshots look wrong blown up).</summary>
    public void Fit()
    {
        if (Bounds.Width < 10 || Bounds.Height < 10) return;
        var margin = _doc.Frame.Margin + 24;
        var w = _doc.Width + margin * 2;
        var h = _doc.Height + margin * 2;
        var scale = RenderScale;
        _zoom = Math.Min(1 / scale, Math.Min(Bounds.Width / w, Bounds.Height / h));
        _pan = new Point((Bounds.Width - _doc.Width * _zoom) / 2, (Bounds.Height - _doc.Height * _zoom) / 2);
        _fitted = true;
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Actual pixels: one image pixel per screen pixel.</summary>
    public void ActualSize() => ZoomTo(1 / RenderScale);

    private double RenderScale => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    /// <summary>Zoom as the user thinks of it: 100% = actual pixels.</summary>
    public double DisplayZoom => _zoom * RenderScale;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_fitted) Fit();
    }

    public void ResetView() => _fitted = false;

    // ---- Rendering ----

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Desk, new Rect(Bounds.Size));
        var imageView = new Rect(ToView(new Point(0, 0)), ToView(new Point(_doc.Width, _doc.Height)));

        using (ctx.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_pan.X, _pan.Y)))
        {
            // Transparent pictures (background removed) show a checkerboard.
            ctx.FillRectangle(_checker, _doc.ImageRect);
            // Sharp pixels when zoomed in, smooth when zoomed out. Pushed, not set on the control:
            // changing the control's options during a render pass throws.
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = DisplayZoom >= 2 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
            {
                _doc.Render(ctx, forExport: false);
            }

            _drawing?.Render(ctx, _doc);

            if (Tool == EditorTool.Eraser)
            {
                var brush = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0x3B, 0x5C));
                foreach (var (p, r) in _eraseStrokes) ctx.DrawEllipse(brush, null, p, r, r);
            }
        }

        if (_cropRect is { } crop)
        {
            var cv = new Rect(ToView(crop.TopLeft), ToView(crop.BottomRight));
            var veil = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0));
            ctx.FillRectangle(veil, new Rect(imageView.Left, imageView.Top, imageView.Width, Math.Max(0, cv.Top - imageView.Top)));
            ctx.FillRectangle(veil, new Rect(imageView.Left, cv.Bottom, imageView.Width, Math.Max(0, imageView.Bottom - cv.Bottom)));
            ctx.FillRectangle(veil, new Rect(imageView.Left, cv.Top, Math.Max(0, cv.Left - imageView.Left), cv.Height));
            ctx.FillRectangle(veil, new Rect(cv.Right, cv.Top, Math.Max(0, imageView.Right - cv.Right), cv.Height));
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), cv);
            // Rule-of-thirds guides.
            var guide = new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)), 1);
            for (var i = 1; i < 3; i++)
            {
                ctx.DrawLine(guide, new Point(cv.Left + cv.Width * i / 3, cv.Top), new Point(cv.Left + cv.Width * i / 3, cv.Bottom));
                ctx.DrawLine(guide, new Point(cv.Left, cv.Top + cv.Height * i / 3), new Point(cv.Right, cv.Top + cv.Height * i / 3));
            }
            foreach (var h in RectHandles(crop)) DrawHandle(ctx, ToView(h));
            var label = new FormattedText($"{(int)crop.Width} × {(int)crop.Height}", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 12, Brushes.White);
            ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xD0, 0, 0, 0)), null, new RoundedRect(new Rect(cv.Left, cv.Top - 24, label.Width + 12, 20), 4));
            ctx.DrawText(label, new Point(cv.Left + 6, cv.Top - 22));
        }

        if (Selected is { } sel && Tool != EditorTool.Crop)
        {
            var b = sel.Bounds;
            ctx.DrawRectangle(null, SelectPen, new Rect(ToView(b.TopLeft), ToView(b.BottomRight)).Inflate(3));
            foreach (var h in sel.Handles) DrawHandle(ctx, ToView(h));
        }

        if (Tool == EditorTool.Eraser && _hover is { } hv)
        {
            var r = Style.BrushSize / 2 * _zoom;
            ctx.DrawEllipse(null, new Pen(Brushes.White, 1.5), ToView(hv), r, r);
            ctx.DrawEllipse(null, new Pen(Brushes.Black, 0.8), ToView(hv), r + 1, r + 1);
        }
    }

    private static void DrawHandle(DrawingContext ctx, Point p) =>
        ctx.DrawRectangle(HandleFill, HandlePen, new RoundedRect(new Rect(p.X - HandleSize / 2, p.Y - HandleSize / 2, HandleSize, HandleSize), 2));

    private static Point[] RectHandles(Rect r) =>
        [r.TopLeft, new Point(r.Center.X, r.Top), r.TopRight, new Point(r.Right, r.Center.Y), r.BottomRight, new Point(r.Center.X, r.Bottom), r.BottomLeft, new Point(r.Left, r.Center.Y)];

    // ---- Input ----

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var factor = e.Delta.Y > 0 ? 1.15 : 1 / 1.15;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _pan += new Vector(e.Delta.Y * 60, 0);
            InvalidateVisual();
        }
        else
        {
            ZoomTo(_zoom * factor, e.GetPosition(this));
        }
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var point = e.GetCurrentPoint(this);
        var view = point.Position;
        var p = ToImage(view);
        _lastImage = p;
        _changed = false;

        if (point.Properties.IsMiddleButtonPressed || (_spaceHeld && point.Properties.IsLeftButtonPressed))
        {
            _panFrom = view;
            e.Pointer.Capture(this);
            Cursor = new Cursor(StandardCursorType.SizeAll);
            return;
        }
        if (!point.Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Handles of the selection win over everything, in any tool.
        if (Selected is { } sel && Tool != EditorTool.Crop)
        {
            var hs = sel.Handles;
            for (var i = 0; i < hs.Count; i++)
            {
                if (Math.Abs(ToView(hs[i]).X - view.X) <= HandleSize && Math.Abs(ToView(hs[i]).Y - view.Y) <= HandleSize)
                {
                    _doc.Checkpoint();
                    _handle = i;
                    return;
                }
            }
        }

        var tolerance = 4 / _zoom;
        switch (Tool)
        {
            case EditorTool.Select:
            {
                var hit = HitTest(p, tolerance);
                Select(hit);
                if (hit is not null)
                {
                    _doc.Checkpoint();
                    if (e.ClickCount == 2 && hit is TextAnnotation or CalloutAnnotation)
                    {
                        _doc.DropCheckpoint();
                        TextEditRequested?.Invoke(this, hit);
                    }
                }
                return;
            }
            case EditorTool.Crop:
            {
                if (_cropRect is { } cr)
                {
                    var handles = RectHandles(cr);
                    for (var i = 0; i < handles.Length; i++)
                    {
                        if (Dist(ToView(handles[i]), view) <= HandleSize)
                        {
                            _handle = i;
                            return;
                        }
                    }
                    if (cr.Contains(p))
                    {
                        _handle = 100; // move
                        return;
                    }
                }
                _cropStart = Clamp(p);
                _cropRect = new Rect(_cropStart, new Size(0, 0));
                _handle = -2;
                return;
            }
            case EditorTool.Eyedropper:
                PickColor(p);
                return;
            case EditorTool.Eraser:
                _eraseStrokes.Add((p, Style.BrushSize / 2));
                InvalidateVisual();
                return;
            case EditorTool.Text:
            {
                if (HitTest(p, tolerance) is TextAnnotation existing)
                {
                    Select(existing);
                    TextEditRequested?.Invoke(this, existing);
                    return;
                }
                var text = new TextAnnotation
                {
                    Position = p - new Vector(0, Style.FontSize * 0.6),
                    Color = Style.Color,
                    FontSize = Style.FontSize,
                    Shadow = Style.Shadow,
                    Background = Style.TextBackground,
                };
                _doc.Add(text);
                Select(text);
                TextEditRequested?.Invoke(this, text);
                return;
            }
            case EditorTool.Step:
            {
                if (HitTest(p, tolerance) is StepAnnotation step)
                {
                    Select(step);
                    _doc.Checkpoint();
                    return;
                }
                var size = Math.Max(22, Style.FontSize * 1.4);
                var added = new StepAnnotation { Center = p, Number = _doc.NextStepNumber(), Color = Style.Color, Size = size, Shadow = Style.Shadow };
                _doc.Add(added);
                Select(added);
                return;
            }
        }

        // Clicking existing markup of the same kind selects it rather than drawing over it.
        if (HitTest(p, tolerance) is { } same && IsToolFor(Tool, same))
        {
            Select(same);
            _doc.Checkpoint();
            return;
        }

        _drawing = Create(p);
        Select(null);
    }

    private Annotation Create(Point p)
    {
        var s = Style;
        Annotation a = Tool switch
        {
            EditorTool.Rectangle => new RectAnnotation { Kind = RectKind.Rectangle, A = p, B = p, Filled = s.Filled },
            EditorTool.Ellipse => new RectAnnotation { Kind = RectKind.Ellipse, A = p, B = p, Filled = s.Filled },
            EditorTool.HighlightBox => new RectAnnotation { Kind = RectKind.Highlight, A = p, B = p },
            EditorTool.Blur => new RectAnnotation { Kind = RectKind.Blur, A = p, B = p, Strength = s.Strength },
            EditorTool.Pixelate => new RectAnnotation { Kind = RectKind.Pixelate, A = p, B = p, Strength = s.Strength },
            EditorTool.Redact => new RectAnnotation { Kind = RectKind.Redact, A = p, B = p },
            EditorTool.Spotlight => new RectAnnotation { Kind = RectKind.Spotlight, A = p, B = p },
            EditorTool.Magnify => new RectAnnotation { Kind = RectKind.Magnify, A = p, B = p, CornerRadius = 10 },
            EditorTool.Line => new LineAnnotation { Kind = LineKind.Line, Start = p, End = p },
            EditorTool.Pen => new PenAnnotation { Points = { p } },
            EditorTool.Highlighter => new PenAnnotation { Points = { p }, Highlighter = true },
            EditorTool.Callout => new CalloutAnnotation { A = p, B = p, Tail = p, FontSize = s.FontSize },
            _ => new LineAnnotation { Kind = LineKind.Arrow, Start = p, End = p },
        };
        a.Color = a switch
        {
            RectAnnotation { Kind: RectKind.Highlight } => s.Color == Color.Parse("#E5243B") ? Color.Parse("#FFE14D") : s.Color,
            RectAnnotation { Kind: RectKind.Redact } => Colors.Black,
            PenAnnotation { Highlighter: true } => s.Color == Color.Parse("#E5243B") ? Color.Parse("#FFE14D") : s.Color,
            _ => s.Color,
        };
        a.StrokeWidth = a is PenAnnotation { Highlighter: true } ? Math.Max(14, s.StrokeWidth * 4) : s.StrokeWidth;
        a.Shadow = s.Shadow;
        return a;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var view = e.GetPosition(this);
        var p = ToImage(view);
        _hover = p;
        PointerImagePosition?.Invoke(this, ((int)Math.Floor(p.X), (int)Math.Floor(p.Y)));
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (_panFrom is { } from)
        {
            _pan += view - from;
            _panFrom = view;
            InvalidateVisual();
            return;
        }

        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed)
        {
            if (Tool == EditorTool.Eraser) InvalidateVisual();
            UpdateHoverCursor(view, p);
            return;
        }

        if (Tool == EditorTool.Crop && _cropRect is { } cr)
        {
            p = Clamp(p);
            if (_handle == -2) _cropRect = new Rect(_cropStart, p).Normalize();
            else if (_handle == 100)
            {
                var moved = cr.Translate(p - _lastImage);
                var dx = Math.Clamp(moved.X, 0, _doc.Width - moved.Width) - moved.X;
                var dy = Math.Clamp(moved.Y, 0, _doc.Height - moved.Height) - moved.Y;
                _cropRect = moved.Translate(new Vector(dx, dy));
            }
            else if (_handle >= 0)
            {
                var temp = new RectAnnotation { A = cr.TopLeft, B = cr.BottomRight };
                temp.MoveHandle(_handle, p, false);
                _cropRect = temp.Rect;
            }
            _lastImage = p;
            InvalidateVisual();
            return;
        }

        if (Tool == EditorTool.Eraser)
        {
            // Fill the gap between pointer events so fast strokes stay continuous.
            var last = _eraseStrokes.Count > 0 ? _eraseStrokes[^1].P : p;
            var step = Math.Max(1, Style.BrushSize / 4);
            var dist = Dist(p, last);
            for (var t = step; t < dist; t += step) _eraseStrokes.Add((last + (p - last) * (t / dist), Style.BrushSize / 2));
            _eraseStrokes.Add((p, Style.BrushSize / 2));
            InvalidateVisual();
            return;
        }

        if (_handle >= 0 && Selected is { } sel)
        {
            sel.MoveHandle(_handle, p, shift);
            _changed = true;
            InvalidateVisual();
            return;
        }

        if (_drawing is { } d)
        {
            switch (d)
            {
                case RectAnnotation r: r.DragTo(p, shift); break;
                case LineAnnotation l: l.End = shift ? LineAnnotation.Snap45(l.Start, p) : p; break;
                case PenAnnotation pen:
                    if (Dist(pen.Points[^1], p) * _zoom >= 1.5) pen.Points.Add(p);
                    break;
                case CalloutAnnotation c:
                    // Drag out the bubble; a short tail starts below-left of it.
                    c.B = p;
                    var body = c.Body;
                    c.Tail = new Point(body.Left + body.Width * 0.22, body.Bottom + Math.Clamp(body.Height * 0.3, 14, 28));
                    break;
            }
            InvalidateVisual();
            return;
        }

        if (Selected is { } moving && Tool != EditorTool.Crop)
        {
            moving.Translate(p - _lastImage);
            _lastImage = p;
            _changed = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (_panFrom is not null)
        {
            _panFrom = null;
            SetTool(Tool);
            return;
        }

        if (Tool == EditorTool.Crop)
        {
            if (_cropRect is { } cr && (cr.Width < 4 || cr.Height < 4)) _cropRect = null;
            _handle = -1;
            ViewChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
            return;
        }

        if (Tool == EditorTool.Eraser)
        {
            ViewChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_drawing is { } d)
        {
            _drawing = null;
            var b = d.Bounds;
            var tiny = d switch
            {
                PenAnnotation pen => pen.Points.Count < 2 && !(pen.Highlighter),
                LineAnnotation l => Dist(l.End, l.Start) < 4,
                CalloutAnnotation c => c.Body.Width < 8,
                _ => b.Width < 4 || b.Height < 4,
            };
            if (d is CalloutAnnotation tinyCallout && tiny)
            {
                // A click with the bubble tool makes a bubble of a sensible size, its tail
                // pointing at the spot clicked.
                var clicked = tinyCallout.A;
                tinyCallout.A = clicked - new Vector(36, 64 + 20);
                tinyCallout.B = tinyCallout.A + new Vector(200, 64);
                tinyCallout.Tail = clicked;
                tiny = false;
            }
            if (!tiny)
            {
                _doc.Add(d);
                Select(d);
                if (d is CalloutAnnotation callout) TextEditRequested?.Invoke(this, callout);
            }
            InvalidateVisual();
        }
        else if ((_handle >= 0 || Selected is not null) && !_changed)
        {
            // A click that moved nothing: forget the checkpoint taken on press.
            if (_doc.CanUndo && Tool != EditorTool.Step) _doc.DropCheckpoint();
        }
        else if (_changed)
        {
            _doc.NotifyChanged();
        }
        _handle = -1;
        _changed = false;
    }

    private void UpdateHoverCursor(Point view, Point p)
    {
        if (Tool == EditorTool.Eraser || _spaceHeld) return;
        if (Selected is { } sel)
        {
            foreach (var h in sel.Handles)
            {
                if (Dist(ToView(h), view) <= HandleSize)
                {
                    Cursor = new Cursor(StandardCursorType.Cross);
                    return;
                }
            }
        }
        if (Tool == EditorTool.Select)
        {
            Cursor = HitTest(p, 4 / _zoom) is not null ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
        }
    }

    public Annotation? HitTest(Point p, double tolerance)
    {
        for (var i = _doc.Annotations.Count - 1; i >= 0; i--)
        {
            if (_doc.Annotations[i].HitTest(p, tolerance)) return _doc.Annotations[i];
        }
        return null;
    }

    private static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private Point Clamp(Point p) => new(Math.Clamp(Math.Round(p.X), 0, _doc.Width), Math.Clamp(Math.Round(p.Y), 0, _doc.Height));

    private void PickColor(Point p)
    {
        var x = (int)p.X;
        var y = (int)p.Y;
        if (x < 0 || y < 0 || x >= _doc.Width || y >= _doc.Height) return;
        var argb = _doc.Base.GetArgb(x, y);
        ColorPicked?.Invoke(this, Color.FromUInt32(argb | 0xFF000000));
    }

    public void SetSpaceHeld(bool held)
    {
        _spaceHeld = held;
        Cursor = held ? new Cursor(StandardCursorType.Hand) : Cursor;
        if (!held) SetTool(Tool);
    }

    // ---- Crop and erase results ----

    public void ClearCrop()
    {
        _cropRect = null;
        InvalidateVisual();
    }

    public void ClearEraseMask()
    {
        _eraseStrokes.Clear();
        InvalidateVisual();
    }

    /// <summary>The brushed area as one byte per image pixel (255 = erase).</summary>
    public byte[] BuildEraseMask()
    {
        var w = _doc.Width;
        var h = _doc.Height;
        var mask = new byte[w * h];
        foreach (var (p, r) in _eraseStrokes)
        {
            var x0 = Math.Max(0, (int)(p.X - r));
            var x1 = Math.Min(w - 1, (int)(p.X + r));
            var y0 = Math.Max(0, (int)(p.Y - r));
            var y1 = Math.Min(h - 1, (int)(p.Y + r));
            var r2 = r * r;
            for (var y = y0; y <= y1; y++)
            {
                var dy = y + 0.5 - p.Y;
                for (var x = x0; x <= x1; x++)
                {
                    var dx = x + 0.5 - p.X;
                    if (dx * dx + dy * dy <= r2) mask[y * w + x] = 255;
                }
            }
        }
        return mask;
    }
}
