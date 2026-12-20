using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Snipium.App.Services;
using Snipium.Core.Imaging;

using PixelRect = Snipium.Core.Imaging.PixelRect;

namespace Snipium.App.Editor;

/// <summary>A frame around the exported picture: border, rounded corners, padding and shadow.</summary>
internal sealed record FrameSettings(double Border = 0, Color BorderColor = default, double Padding = 0, Color PaddingColor = default, double CornerRadius = 0, bool Shadow = false)
{
    public bool IsNone => Border <= 0 && Padding <= 0 && CornerRadius <= 0 && !Shadow;
    public double ShadowMargin => Shadow ? 28 : 0;
    /// <summary>How far the frame reaches outside the picture on each side.</summary>
    public double Margin => Border + Padding + ShadowMargin;
}

/// <summary>
/// The picture being edited: a base image plus markup on top, with undo and redo. Pixel
/// operations (crop, AI erase, background removal, resize) replace the base image; markup stays
/// editable until export.
/// </summary>
internal sealed class EditorDocument : IRenderEnv
{
    private sealed record State(PixelImage Base, List<Annotation> Annotations, FrameSettings Frame);

    private readonly Stack<State> _undo = new();
    private readonly Stack<State> _redo = new();
    private readonly Dictionary<string, Bitmap> _effects = [];
    private WriteableBitmap _bitmap;
    private int _baseVersion;
    private int _savedVersion;
    private int _version;

    public EditorDocument(PixelImage image)
    {
        Base = image;
        _bitmap = ImageIO.ToBitmap(image);
    }

    public PixelImage Base { get; private set; }
    public Bitmap Bitmap => _bitmap;
    public List<Annotation> Annotations { get; private set; } = [];
    public FrameSettings Frame { get; private set; } = new();
    public int Width => Base.Width;
    public int Height => Base.Height;
    public Rect ImageRect => new(0, 0, Width, Height);
    public bool ForExport { get; private set; }

    public event EventHandler? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsDirty => _version != _savedVersion;

    public void MarkSaved() => _savedVersion = _version;

    // ---- Undo ----

    /// <summary>Remembers the current state; call before every change.</summary>
    public void Checkpoint()
    {
        _undo.Push(Capture());
        _redo.Clear();
        if (_undo.Count > 200)
        {
            // Keep memory bounded: drop the oldest states.
            var keep = _undo.Take(150).Reverse().ToList();
            _undo.Clear();
            foreach (var s in keep) _undo.Push(s);
        }
        _version++;
    }

    /// <summary>Forgets the last checkpoint when the gesture it was for changed nothing.</summary>
    public void DropCheckpoint()
    {
        if (_undo.Count > 0)
        {
            _undo.Pop();
            _version--;
        }
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Push(Capture());
        Restore(_undo.Pop());
        _version--;
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Push(Capture());
        Restore(_redo.Pop());
        _version++;
    }

    private State Capture() => new(Base, [.. Annotations.Select(a => a.Clone())], Frame);

    private void Restore(State s)
    {
        if (!ReferenceEquals(s.Base, Base)) SetBase(s.Base);
        Annotations = [.. s.Annotations.Select(a => a.Clone())];
        Frame = s.Frame;
        NotifyChanged();
    }

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    // ---- Changes ----

    public void Add(Annotation annotation)
    {
        Checkpoint();
        Annotations.Add(annotation);
        NotifyChanged();
    }

    public void Remove(Annotation annotation)
    {
        Checkpoint();
        Annotations.Remove(annotation);
        NotifyChanged();
    }

    public void SetFrame(FrameSettings frame)
    {
        Checkpoint();
        Frame = frame;
        NotifyChanged();
    }

    /// <summary>A new base picture (AI erase, background removal), markup kept.</summary>
    public void ReplaceBase(PixelImage image)
    {
        Checkpoint();
        SetBase(image);
        NotifyChanged();
    }

    public void Crop(PixelRect area)
    {
        var r = area.Intersect(new PixelRect(0, 0, Width, Height));
        if (r.IsEmpty || (r.Width == Width && r.Height == Height)) return;
        Checkpoint();
        var shift = new Vector(-r.X, -r.Y);
        foreach (var a in Annotations) a.Translate(shift);
        SetBase(Base.Crop(r));
        NotifyChanged();
    }

    /// <summary>Grows the canvas (for adding notes beside a capture), filling with a colour.</summary>
    public void Extend(int left, int top, int right, int bottom, Color fill)
    {
        Checkpoint();
        var image = new PixelImage(Width + left + right, Height + top + bottom);
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            image.Pixels[i] = fill.B; image.Pixels[i + 1] = fill.G; image.Pixels[i + 2] = fill.R; image.Pixels[i + 3] = fill.A;
        }
        ImageEffects.Paste(image, Base, left, top);
        foreach (var a in Annotations) a.Translate(new Vector(left, top));
        SetBase(image);
        NotifyChanged();
    }

    /// <summary>Resizes or rotates the picture. Markup is merged into the picture first, since
    /// scaled or turned markup would no longer match its own settings.</summary>
    public void Transform(Func<PixelImage, PixelImage> transform)
    {
        Checkpoint();
        var flat = Flatten(includeFrame: false);
        Annotations = [];
        SetBase(transform(flat));
        NotifyChanged();
    }

    private void SetBase(PixelImage image)
    {
        Base = image;
        _baseVersion++;
        var old = _bitmap;
        _bitmap = ImageIO.ToBitmap(image);
        old.Dispose();
        foreach (var b in _effects.Values) b.Dispose();
        _effects.Clear();
    }

    // ---- Rendering ----

    public Bitmap? EffectFor(RectAnnotation a)
    {
        var r = a.Rect;
        var area = new PixelRect((int)Math.Floor(r.X), (int)Math.Floor(r.Y), (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
        if (a.Kind == RectKind.Magnify)
        {
            // Shows the middle half of the box at twice the size.
            area = new PixelRect(area.X + area.Width / 4, area.Y + area.Height / 4, Math.Max(1, area.Width / 2), Math.Max(1, area.Height / 2));
        }
        area = area.Intersect(new PixelRect(0, 0, Width, Height));
        if (area.IsEmpty) return null;
        var key = $"{a.Kind}|{area}|{a.Strength}|{_baseVersion}";
        if (_effects.TryGetValue(key, out var cached)) return cached;
        if (_effects.Count > 48)
        {
            foreach (var b in _effects.Values) b.Dispose();
            _effects.Clear();
        }
        var pixels = a.Kind switch
        {
            RectKind.Blur => ImageEffects.Blur(Base, area, Math.Max(2, a.Strength)),
            RectKind.Pixelate => ImageEffects.Pixelate(Base, area, Math.Max(3, a.Strength)),
            _ => Base.Crop(area),
        };
        var bmp = ImageIO.ToBitmap(pixels);
        _effects[key] = bmp;
        return bmp;
    }

    /// <summary>Draws the picture and its markup in image-pixel coordinates.</summary>
    public void Render(DrawingContext ctx, bool forExport, Annotation? hidden = null)
    {
        ForExport = forExport;
        RenderFrameBehind(ctx);
        var clip = Frame.CornerRadius > 0 ? ctx.PushClip(new RoundedRect(ImageRect, Frame.CornerRadius)) : (IDisposable?)null;
        try
        {
            ctx.DrawImage(_bitmap, ImageRect);
            var spotlightDone = false;
            foreach (var a in Annotations)
            {
                if (ReferenceEquals(a, hidden)) continue;
                if (a is RectAnnotation { Kind: RectKind.Spotlight } && !spotlightDone)
                {
                    RenderSpotlights(ctx);
                    spotlightDone = true;
                }
                a.Render(ctx, this);
            }
        }
        finally
        {
            clip?.Dispose();
        }
        RenderFrameInFront(ctx);
        ForExport = false;
    }

    /// <summary>Darkens everything outside every spotlight box, in one pass.</summary>
    private void RenderSpotlights(DrawingContext ctx)
    {
        Geometry dim = new RectangleGeometry(ImageRect);
        foreach (var s in Annotations.OfType<RectAnnotation>().Where(a => a.Kind == RectKind.Spotlight))
        {
            dim = new CombinedGeometry(GeometryCombineMode.Exclude, dim, new RectangleGeometry(s.Rect, 6, 6));
        }
        ctx.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x96, 0, 0, 0)), null, dim);
    }

    private void RenderFrameBehind(DrawingContext ctx)
    {
        if (Frame.IsNone) return;
        var inner = Frame.Border + Frame.Padding;
        var outer = ImageRect.Inflate(inner);
        var radius = Frame.CornerRadius > 0 ? Frame.CornerRadius + inner : 0;
        if (Frame.Shadow)
        {
            // A soft shadow from stacked, fading rounded rectangles: no blur effect needed, so
            // it renders the same on screen and in the export.
            for (var i = 10; i >= 1; i--)
            {
                var spread = i * 2.2;
                var alpha = (byte)(10 + (10 - i) * 2);
                ctx.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), null,
                    new RoundedRect(outer.Inflate(spread).Translate(new Vector(0, 8)), radius + spread));
            }
        }
        if (Frame.Border > 0) ctx.DrawRectangle(new SolidColorBrush(Frame.BorderColor), null, new RoundedRect(outer, radius));
        if (Frame.Padding > 0) ctx.DrawRectangle(new SolidColorBrush(Frame.PaddingColor), null, new RoundedRect(ImageRect.Inflate(Frame.Padding), Frame.CornerRadius > 0 ? Frame.CornerRadius + Frame.Padding : 0));
    }

    private static void RenderFrameInFront(DrawingContext ctx) { }

    /// <summary>The finished picture: markup merged, frame included.</summary>
    public PixelImage Flatten(bool includeFrame = true)
    {
        var margin = includeFrame ? Frame.Margin : 0;
        var size = new PixelSize((int)Math.Ceiling(Width + margin * 2), (int)Math.Ceiling(Height + margin * 2));
        using var rtb = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var ctx = rtb.CreateDrawingContext(true))
        {
            using (ctx.PushTransform(Matrix.CreateTranslation(margin, margin)))
            {
                if (includeFrame)
                {
                    Render(ctx, forExport: true);
                }
                else
                {
                    var frame = Frame;
                    Frame = new FrameSettings();
                    Render(ctx, forExport: true);
                    Frame = frame;
                }
            }
        }
        return ImageIO.FromBitmap(rtb);
    }

    public int NextStepNumber() => Annotations.OfType<StepAnnotation>().Select(s => s.Number).DefaultIfEmpty(0).Max() + 1;
}
