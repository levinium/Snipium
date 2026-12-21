using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Snipium.App.Views;

/// <summary>
/// A Photoshop-style colour picker: a saturation/brightness square beside a hue strip, an
/// opacity strip, a "new / current" preview (click current to go back to it), and HSB, RGB, hex
/// and opacity fields that take typing and the arrow keys. Below them sit the palette and the
/// colours used recently. Works in HSB internally so the hue survives dragging through grey
/// and black.
/// </summary>
internal sealed class ColorChooser : Border
{
    private const double SquareSize = 200;
    private const double StripWidth = 18;

    /// <summary>Colours picked this session, newest first, shared by every picker.</summary>
    private static readonly List<Color> Recent = [];

    private readonly Color _original;
    private readonly bool _alpha;
    private readonly SaturationSquare _square;
    private readonly HueStrip _hue;
    private readonly AlphaStrip? _alphaStrip;
    private readonly Border _newSwatch = new() { Height = 30 };
    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly WrapPanel _recentRow = new() { Orientation = Orientation.Horizontal };
    private bool _updating;

    private double _h, _s, _v, _a;

    /// <summary>Raised on every change, including each step of a drag.</summary>
    public event Action<Color>? ColorChanged;

    public Color Color => FromHsv(_h, _s, _v, _a);

    /// <param name="current">The colour in use now, shown as "current".</param>
    /// <param name="palette">Quick swatches under the picker.</param>
    /// <param name="alpha">Show the opacity strip and field.</param>
    /// <param name="eyedropper">If given, an eyedropper button that calls it.</param>
    public ColorChooser(Color current, IReadOnlyList<Color> palette, bool alpha = true, Action? eyedropper = null)
    {
        _original = current;
        _alpha = alpha;
        (_h, _s, _v) = ToHsv(current);
        _a = alpha ? current.A / 255.0 : 1;

        Padding = new Thickness(14);
        Width = 420;

        _square = new SaturationSquare(this) { Width = SquareSize, Height = SquareSize };
        _hue = new HueStrip(this) { Width = StripWidth, Height = SquareSize, Margin = new Thickness(10, 0, 0, 0) };
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Children = { _square, _hue } };

        var left = new StackPanel { Spacing = 10, Children = { pickers } };
        if (alpha)
        {
            _alphaStrip = new AlphaStrip(this) { Width = SquareSize + 10 + StripWidth, Height = 14 };
            left.Children.Add(_alphaStrip);
        }

        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        main.Children.Add(left);
        var right = BuildFields(eyedropper);
        Grid.SetColumn(right, 1);
        main.Children.Add(right);

        var swatches = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var c in palette) swatches.Children.Add(Swatch(c, Hex(c)));

        Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                main,
                Caption("Palette"),
                swatches,
                Caption("Recent"),
                _recentRow,
            },
        };
        FillRecent();
        Sync(raise: false);
    }

    /// <summary>Remembers the picked colour for the Recent row (call when the picker closes).</summary>
    public void RememberColor()
    {
        var c = Color;
        if (c == _original) return;
        Recent.RemoveAll(r => r == c);
        Recent.Insert(0, c);
        if (Recent.Count > 12) Recent.RemoveRange(12, Recent.Count - 12);
    }

    private Control BuildFields(Action? eyedropper)
    {
        // New over current, as in Photoshop: click "current" to go back to it.
        var current = new Border { Height = 30, Background = new SolidColorBrush(_original), Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(current, "The colour before you opened this. Click to go back to it.");
        current.PointerPressed += (_, e) => { SetColor(_original); e.Handled = true; };
        var preview = new Border
        {
            Width = 64,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            BorderThickness = new Thickness(1),
            Background = Checkerboard(),
            Child = new StackPanel { Children = { _newSwatch, current } },
        };
        preview.Bind(BorderBrushProperty, preview.GetResourceObservable("CardLine"));
        var labels = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Children = { Caption("new"), new Border { Height = 14 }, Caption("current") },
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { preview, labels } };
        if (eyedropper is not null)
        {
            var drop = new Button
            {
                Content = new SymbolIcon { Symbol = Symbol.Eyedropper, FontSize = 16 },
                Padding = new Thickness(7),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(drop, "Pick a colour from the picture (I)");
            drop.Click += (_, _) => eyedropper();
            head.Children.Add(drop);
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("16,52,18,14,16,52"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            Margin = new Thickness(0, 12, 0, 0),
        };
        void Field(string key, string label, string unit, int row, int col)
        {
            var l = Caption(label);
            l.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(l, row); Grid.SetColumn(l, col);
            var box = NumberBox(key);
            Grid.SetRow(box, row); Grid.SetColumn(box, col + 1);
            grid.Children.Add(l);
            grid.Children.Add(box);
            if (unit.Length > 0)
            {
                var u = Caption(unit);
                u.VerticalAlignment = VerticalAlignment.Center;
                u.Margin = new Thickness(3, 0, 0, 0);
                Grid.SetRow(u, row); Grid.SetColumn(u, col + 2);
                grid.Children.Add(u);
            }
        }
        Field("H", "H", "°", 0, 0);
        Field("S", "S", "%", 1, 0);
        Field("V", "B", "%", 2, 0);
        Field("R", "R", "", 0, 4);
        Field("G", "G", "", 1, 4);
        Field("B", "B", "", 2, 4);

        var hexRow = new Grid { ColumnDefinitions = new ColumnDefinitions("16,*"), Margin = new Thickness(0, 6, 0, 0) };
        var hash = Caption("#");
        hash.VerticalAlignment = VerticalAlignment.Center;
        var hex = Box("Hex", 7);
        Grid.SetColumn(hex, 1);
        hexRow.Children.Add(hash);
        hexRow.Children.Add(hex);

        var panel = new StackPanel { Margin = new Thickness(16, 0, 0, 0), Children = { head, grid, hexRow } };
        if (_alpha)
        {
            var alphaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("16,52,18,*"), Margin = new Thickness(0, 6, 0, 0) };
            var a = Caption("A");
            a.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(a, "Opacity");
            var box = NumberBox("A");
            Grid.SetColumn(box, 1);
            var pct = Caption("%");
            pct.VerticalAlignment = VerticalAlignment.Center;
            pct.Margin = new Thickness(3, 0, 0, 0);
            Grid.SetColumn(pct, 2);
            alphaRow.Children.Add(a);
            alphaRow.Children.Add(box);
            alphaRow.Children.Add(pct);
            panel.Children.Add(alphaRow);
        }
        return panel;
    }

    private TextBox NumberBox(string key)
    {
        var box = Box(key, 3);
        box.HorizontalContentAlignment = HorizontalAlignment.Right;
        // Arrow keys nudge the value, Shift for steps of ten, as in Photoshop.
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return;
            var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            box.Text = (n + (e.Key == Key.Up ? step : -step)).ToString(CultureInfo.InvariantCulture);
            Commit(key, box.Text);
            box.CaretIndex = box.Text.Length;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        return box;
    }

    private TextBox Box(string key, int maxLength)
    {
        var box = new TextBox
        {
            Padding = new Thickness(6, 3),
            MinHeight = 26,
            MinWidth = 0,
            FontSize = 13,
            Margin = new Thickness(0, 2),
            MaxLength = maxLength,
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Commit(key, box.Text);
            box.SelectAll();
            e.Handled = true;
        };
        box.LostFocus += (_, _) => Commit(key, box.Text);
        box.GotFocus += (_, _) => box.SelectAll();
        _fields[key] = box;
        return box;
    }

    private void Commit(string key, string? text)
    {
        if (_updating) return;
        text = (text ?? "").Trim();
        if (key == "Hex")
        {
            var t = text.TrimStart('#');
            if (t.Length == 3) t = string.Concat(t.Select(ch => new string(ch, 2)));
            if (t.Length == 6 && uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            {
                SetColor(Color.FromArgb((byte)Math.Round(_a * 255), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
            }
            else Sync(raise: false);
            return;
        }
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) { Sync(raise: false); return; }
        var c = Color;
        switch (key)
        {
            case "H": _h = ((n % 360) + 360) % 360; break;
            case "S": _s = Math.Clamp(n, 0, 100) / 100.0; break;
            case "V": _v = Math.Clamp(n, 0, 100) / 100.0; break;
            case "A": _a = Math.Clamp(n, 0, 100) / 100.0; break;
            case "R": SetRgb(Color.FromArgb(c.A, (byte)Math.Clamp(n, 0, 255), c.G, c.B)); return;
            case "G": SetRgb(Color.FromArgb(c.A, c.R, (byte)Math.Clamp(n, 0, 255), c.B)); return;
            case "B": SetRgb(Color.FromArgb(c.A, c.R, c.G, (byte)Math.Clamp(n, 0, 255))); return;
        }
        Sync(raise: true);
    }

    private void SetRgb(Color c)
    {
        var (h, s, v) = ToHsv(c);
        // Keep the hue (and saturation) when the colour has none of its own.
        if (s > 0 && v > 0) _h = h;
        if (v > 0) _s = s;
        _v = v;
        Sync(raise: true);
    }

    private void SetColor(Color c)
    {
        _a = _alpha ? c.A / 255.0 : 1;
        SetRgb(c);
    }

    internal void SetSaturationValue(double s, double v)
    {
        _s = Math.Clamp(s, 0, 1);
        _v = Math.Clamp(v, 0, 1);
        Sync(raise: true);
    }

    internal void SetHue(double h)
    {
        _h = Math.Clamp(h, 0, 360);
        Sync(raise: true);
    }

    internal void SetAlpha(double a)
    {
        _a = Math.Clamp(a, 0, 1);
        Sync(raise: true);
    }

    internal (double H, double S, double V, double A) Hsva => (_h, _s, _v, _a);

    /// <summary>Brings every part of the picker in line with the current colour.</summary>
    private void Sync(bool raise)
    {
        var c = Color;
        _updating = true;
        try
        {
            var opaque = Color.FromRgb(c.R, c.G, c.B);
            _newSwatch.Background = new SolidColorBrush(c);
            ToolTip.SetTip(_newSwatch, Hex(opaque));
            Set("H", Math.Round(_h) % 360);
            Set("S", Math.Round(_s * 100));
            Set("V", Math.Round(_v * 100));
            Set("R", c.R);
            Set("G", c.G);
            Set("B", c.B);
            if (_alpha) Set("A", Math.Round(_a * 100));
            if (_fields.TryGetValue("Hex", out var hex) && !hex.IsFocused) hex.Text = Hex(opaque)[1..];
        }
        finally
        {
            _updating = false;
        }
        _square.InvalidateVisual();
        _hue.InvalidateVisual();
        _alphaStrip?.InvalidateVisual();
        if (raise) ColorChanged?.Invoke(c);

        void Set(string key, double value)
        {
            if (_fields.TryGetValue(key, out var box) && !box.IsFocused) box.Text = value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

    private void FillRecent()
    {
        _recentRow.Children.Clear();
        if (Recent.Count == 0)
        {
            _recentRow.Children.Add(new TextBlock { Text = "Colours you pick appear here.", Classes = { "hint" } });
            return;
        }
        foreach (var c in Recent) _recentRow.Children.Add(Swatch(c, Hex(c)));
    }

    private Button Swatch(Color c, string tip)
    {
        var b = new Button
        {
            Classes = { "swatch" },
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 5, 5),
            Background = Checkerboard(),
            Content = new Border { Background = new SolidColorBrush(c), CornerRadius = new CornerRadius(3) },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => SetColor(c);
        return b;
    }

    private static TextBlock Caption(string text) => new() { Text = text, Classes = { "label" }, FontSize = 12 };

    internal static string Hex(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.R:X2}{c.G:X2}{c.B:X2} ({Math.Round(c.A / 2.55)}%)";

    /// <summary>The grey-and-white squares behind see-through colours.</summary>
    internal static IBrush Checkerboard()
    {
        var tile = new DrawingGroup
        {
            Children =
            {
                new GeometryDrawing { Brush = Brushes.White, Geometry = new RectangleGeometry(new Rect(0, 0, 12, 12)) },
                new GeometryDrawing { Brush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)), Geometry = new RectangleGeometry(new Rect(0, 0, 6, 6)) },
                new GeometryDrawing { Brush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)), Geometry = new RectangleGeometry(new Rect(6, 6, 6, 6)) },
            },
        };
        return new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute),
            Stretch = Stretch.None,
        };
    }

    internal static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    internal static Color FromHsv(double h, double s, double v, double a = 1)
    {
        h = ((h % 360) + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        static byte B(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return Color.FromArgb(B(a), B(r + m), B(g + m), B(b + m));
    }

    /// <summary>A control that tracks a drag from press to release.</summary>
    private abstract class DragArea : Control
    {
        private bool _dragging;

        protected DragArea() => Cursor = new Cursor(StandardCursorType.Cross);

        protected abstract void Track(Point p);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _dragging = true;
            e.Pointer.Capture(this);
            Track(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_dragging) Track(e.GetPosition(this));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            _dragging = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            _dragging = false;
        }

        protected static void Ring(DrawingContext ctx, Point at, double radius)
        {
            ctx.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), at, radius, radius);
            ctx.DrawEllipse(null, new Pen(Brushes.White, 1.5), at, radius, radius);
        }
    }

    /// <summary>Saturation left to right, brightness bottom to top, at the current hue.</summary>
    private sealed class SaturationSquare(ColorChooser owner) : DragArea
    {
        private static readonly IBrush WhiteToClear = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
        };

        private static readonly IBrush ClearToBlack = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1) },
        };

        protected override void Track(Point p) =>
            owner.SetSaturationValue(p.X / Bounds.Width, 1 - p.Y / Bounds.Height);

        public override void Render(DrawingContext ctx)
        {
            var (h, s, v, _) = owner.Hsva;
            var r = new Rect(Bounds.Size);
            using (ctx.PushClip(new RoundedRect(r, 6)))
            {
                ctx.FillRectangle(new SolidColorBrush(FromHsv(h, 1, 1)), r);
                ctx.FillRectangle(WhiteToClear, r);
                ctx.FillRectangle(ClearToBlack, r);
            }
            Ring(ctx, new Point(s * r.Width, (1 - v) * r.Height), 6);
        }
    }

    /// <summary>The hue strip: red at the top and bottom, as in Photoshop.</summary>
    private sealed class HueStrip(ColorChooser owner) : DragArea
    {
        private static readonly IBrush Rainbow = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.Parse("#FF0000"), 0),
                new GradientStop(Color.Parse("#FF00FF"), 1 / 6.0),
                new GradientStop(Color.Parse("#0000FF"), 2 / 6.0),
                new GradientStop(Color.Parse("#00FFFF"), 3 / 6.0),
                new GradientStop(Color.Parse("#00FF00"), 4 / 6.0),
                new GradientStop(Color.Parse("#FFFF00"), 5 / 6.0),
                new GradientStop(Color.Parse("#FF0000"), 1),
            },
        };

        protected override void Track(Point p) => owner.SetHue(360 * (1 - Math.Clamp(p.Y / Bounds.Height, 0, 1)));

        public override void Render(DrawingContext ctx)
        {
            var r = new Rect(Bounds.Size);
            ctx.DrawRectangle(Rainbow, null, r, 4, 4);
            var y = (1 - owner.Hsva.H / 360) * r.Height;
            Bar(ctx, r, y);
        }

        internal static void Bar(DrawingContext ctx, Rect r, double y)
        {
            var bar = new Rect(-2, Math.Clamp(y, 0, r.Height) - 3, r.Width + 4, 6);
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), bar, 3, 3);
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), bar, 3, 3);
        }
    }

    /// <summary>Opacity, see-through on the left to solid on the right.</summary>
    private sealed class AlphaStrip(ColorChooser owner) : DragArea
    {
        private readonly IBrush _checks = Checkerboard();

        protected override void Track(Point p) => owner.SetAlpha(p.X / Bounds.Width);

        public override void Render(DrawingContext ctx)
        {
            var (h, s, v, a) = owner.Hsva;
            var solid = FromHsv(h, s, v);
            var r = new Rect(Bounds.Size);
            using (ctx.PushClip(new RoundedRect(r, 4)))
            {
                ctx.FillRectangle(_checks, r);
                ctx.FillRectangle(new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(0, solid.R, solid.G, solid.B), 0), new GradientStop(solid, 1) },
                }, r);
            }
            var x = Math.Clamp(a * r.Width, 0, r.Width);
            var bar = new Rect(x - 3, -2, 6, r.Height + 4);
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 3), bar, 3, 3);
            ctx.DrawRectangle(null, new Pen(Brushes.White, 1.5), bar, 3, 3);
        }
    }
}
