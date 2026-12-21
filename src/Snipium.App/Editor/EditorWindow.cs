using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentIcons.Common;
using Snipium.App.Services;
using Snipium.App.Views;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;
using Snipium.Core.Settings;

using PixelRect = Snipium.Core.Imaging.PixelRect;

namespace Snipium.App.Editor;

/// <summary>
/// The image editor: tools down the left, the picture in the middle, the style of the current
/// tool or selection on the right with the AI and image tools below it. Every change can be
/// undone; markup stays editable until the picture is saved or copied.
/// </summary>
internal sealed partial class EditorWindow : Window
{
    private static readonly string[] Palette =
        ["#E5243B", "#F97316", "#FACC15", "#22C55E", "#0EA5E9", "#3B82F6", "#8B5CF6", "#EC4899", "#FFFFFF", "#111827"];

    private readonly AppHost _host;
    private readonly EditorStyle _style;
    private readonly EditorCanvas _canvas;
    private readonly Canvas _overlay = new();
    private readonly Dictionary<EditorTool, ToggleButton> _toolButtons = [];
    private readonly StackPanel _props = new() { Spacing = 6 };
    private readonly TextBlock _status = new() { Classes = { "label" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _zoomText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 46, TextAlignment = TextAlignment.Center };
    private readonly Button _undo;
    private readonly Button _redo;
    private readonly Border _notice = new() { IsVisible = false, Padding = new Thickness(12, 8) };
    private EditorDocument _doc;
    private string? _path;
    private string? _historyId;
    private TextBox? _textEditor;
    private bool _busy;
    private bool _allowClose;
    private bool _mergeChange;
    private bool _pickingColor;

    public EditorWindow(AppHost host, PixelImage image, string? path, string? historyId)
    {
        _host = host;
        _path = path;
        _historyId = historyId;
        _doc = new EditorDocument(image);
        var s = host.Settings;
        _style = new EditorStyle
        {
            Color = Color.TryParse(s.DefaultColor, out var c) ? c : Colors.Red,
            StrokeWidth = s.DefaultStroke,
            FontSize = s.DefaultFontSize,
            Shadow = s.EditorShadows,
            Strength = s.BlurStrength,
        };
        _canvas = new EditorCanvas(_doc, _style);

        Title = TitleText();
        Width = 1240;
        Height = 820;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (Avalonia.Platform.AssetLoader.Exists(new Uri("avares://Snipium/Assets/snipium.ico")))
        {
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Snipium/Assets/snipium.ico")));
        }
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);

        _undo = Ui.ToolButton(Symbol.ArrowUndo, "Undo (Ctrl+Z)", Undo);
        _redo = Ui.ToolButton(Symbol.ArrowRedo, "Redo (Ctrl+Y)", Redo);

        var root = new DockPanel();
        var top = BuildTopBar();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(_notice, Dock.Top);
        root.Children.Add(_notice);
        var status = BuildStatusBar();
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        var rail = BuildToolRail();
        DockPanel.SetDock(rail, Dock.Left);
        root.Children.Add(rail);
        var panel = BuildSidePanel();
        DockPanel.SetDock(panel, Dock.Right);
        root.Children.Add(panel);

        var stage = new Panel();
        stage[!Panel.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("DeskBg");
        stage.Children.Add(_canvas);
        stage.Children.Add(_overlay);
        root.Children.Add(stage);
        Content = root;

        _canvas.SelectionChanged += (_, _) => RefreshProperties();
        _canvas.ViewChanged += (_, _) => { UpdateZoomText(); RefreshProperties(); };
        _canvas.TextEditRequested += (_, a) => BeginTextEdit(a);
        _canvas.ColorPicked += (_, color) => SetColor(color, $"Picked {color.ToString()[3..]}");
        _canvas.PointerImagePosition += (_, p) => _status.Text = $"{_doc.Width} × {_doc.Height} px    ·    {p.X}, {p.Y}";
        _doc.Changed += (_, _) => OnDocumentChanged();

        SetTool(EditorTool.Arrow);
        OnDocumentChanged();
    }

    public bool HasUnsavedChanges => _doc.IsDirty;

    private string TitleText() => (_path is null ? "Snipium" : Path.GetFileName(_path) + " — Snipium") + (_doc.IsDirty ? " •" : "");

    // ---- Layout ----

    private Control BuildTopBar()
    {
        var bar = new DockPanel { Margin = new Thickness(8, 6) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };

        var open = new Button { Content = Ui.IconText(Symbol.FolderOpen, "Open"), Classes = { "tool", "labelled" } };
        open.Flyout = new MenuFlyout
        {
            Items =
            {
                Menu("Image from clipboard\tCtrl+Shift+V", () => _ = _host.OpenClipboardInEditorAsync()),
                Menu("Image file…\tCtrl+O", () => _ = _host.OpenFileInEditorAsync(this)),
                Menu("New blank image", _host.OpenBlankEditor),
                Menu("Recent captures…", _host.ShowHistory),
            },
        };
        left.Children.Add(open);
        left.Children.Add(Separator());
        left.Children.Add(_undo);
        left.Children.Add(_redo);
        left.Children.Add(Separator());
        left.Children.Add(Ui.ToolButton(Symbol.ZoomOut, "Zoom out (Ctrl+−)", () => _canvas.ZoomTo(_canvas.Zoom / 1.25)));
        left.Children.Add(_zoomText);
        left.Children.Add(Ui.ToolButton(Symbol.ZoomIn, "Zoom in (Ctrl++)", () => _canvas.ZoomTo(_canvas.Zoom * 1.25)));
        left.Children.Add(Ui.ToolButton(Symbol.ZoomFit, "Fit to window (Ctrl+0)", _canvas.Fit));
        var actual = new Button { Content = "1:1", Classes = { "tool" }, FontSize = 12 };
        ToolTip.SetTip(actual, "Actual pixels (Ctrl+1)");
        actual.Click += (_, _) => _canvas.ActualSize();
        left.Children.Add(actual);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var pin = Ui.ToolButton(Symbol.Pin, "Pin to screen", () => _host.Pin(_doc.Flatten()));
        right.Children.Add(pin);
        var saveAs = new Button { Content = Ui.IconText(Symbol.SaveCopy, "Save as…"), Classes = { "tool", "labelled" } };
        ToolTip.SetTip(saveAs, "Choose where and in which format (Ctrl+Shift+S)");
        saveAs.Click += (_, _) => _ = SaveAsAsync();
        right.Children.Add(saveAs);
        var save = new Button { Content = Ui.IconText(Symbol.Save, "Save"), Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(6) };
        ToolTip.SetTip(save, $"Save to {_host.Settings.EffectiveSaveFolder} (Ctrl+S)");
        save.Click += (_, _) => _ = SaveAsync();
        right.Children.Add(save);
        var copy = new Button { Content = Ui.IconText(Symbol.Copy, "Copy to clipboard"), Padding = new Thickness(12, 6), CornerRadius = new CornerRadius(6), Classes = { "accent" } };
        ToolTip.SetTip(copy, "Copy the finished picture, ready to paste anywhere (Ctrl+C)");
        _copyButton = copy;
        copy.Click += (_, _) => _ = CopyAsync();
        right.Children.Add(copy);

        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(left);

        var border = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeBg");
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeLine");
        return border;
    }

    private Control BuildToolRail()
    {
        // A column that wraps into a second one on a short window, rather than a scroller
        // whose bar would sit on top of the buttons and hide the last tools.
        var stack = new WrapPanel { Orientation = Orientation.Vertical, Margin = new Thickness(5, 8), ItemSpacing = 2, LineSpacing = 2 };
        void Tool(EditorTool tool, Symbol icon, string tip)
        {
            var b = new ToggleButton { Content = Ui.Icon(icon, 20), Classes = { "tool" } };
            ToolTip.SetTip(b, tip);
            ToolTip.SetPlacement(b, PlacementMode.Right);
            b.Click += (_, _) => SetTool(tool);
            _toolButtons[tool] = b;
            stack.Children.Add(b);
        }
        void Gap() => stack.Children.Add(new Border { Height = 1, Width = 26, Margin = new Thickness(4, 4), Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)) });

        Tool(EditorTool.Select, Symbol.CursorClick, "Select and move (V)");
        Tool(EditorTool.Crop, Symbol.Crop, "Crop (C)");
        Gap();
        Tool(EditorTool.Arrow, Symbol.ArrowUpRight, "Arrow (A) — Shift for 45°");
        Tool(EditorTool.Line, Symbol.LineHorizontal1, "Line (L)");
        Tool(EditorTool.Rectangle, Symbol.RectangleLandscape, "Box (R) — Shift for a square");
        Tool(EditorTool.Ellipse, Symbol.Circle, "Circle (E)");
        Tool(EditorTool.Pen, Symbol.Pen, "Draw (P)");
        Tool(EditorTool.Highlighter, Symbol.Highlight, "Highlighter pen (H)");
        Tool(EditorTool.HighlightBox, Symbol.HighlightAccent, "Highlight box (Shift+H)");
        Gap();
        Tool(EditorTool.Text, Symbol.TextT, "Text (T)");
        Tool(EditorTool.Callout, Symbol.CommentText, "Speech bubble (B)");
        Tool(EditorTool.Step, Symbol.NumberCircle1, "Numbered step (N)");
        Gap();
        Tool(EditorTool.Pixelate, Symbol.GridDots, "Pixelate (X) — safest way to hide things");
        Tool(EditorTool.Blur, Symbol.Blur, "Blur (U)");
        Tool(EditorTool.Redact, Symbol.EyeOff, "Black out (D)");
        Tool(EditorTool.Spotlight, Symbol.Lightbulb, "Spotlight: darken everything else (S)");
        Tool(EditorTool.Magnify, Symbol.ZoomIn, "Magnifier: show a detail bigger (M)");
        Gap();
        Tool(EditorTool.Eraser, Symbol.EraserTool, "AI eraser: brush over something to remove it (Z)");
        Tool(EditorTool.Eyedropper, Symbol.Eyedropper, "Pick a colour from the picture (I)");

        var border = new Border { Child = stack, BorderThickness = new Thickness(0, 0, 1, 0) };
        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeBg");
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeLine");
        return border;
    }

    private Control BuildSidePanel()
    {
        var border = new Border
        {
            Width = 264,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = new Border { Padding = new Thickness(14, 12), Child = _props }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("PanelBg");
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeLine");
        return border;
    }

    private Control BuildStatusBar()
    {
        var bar = new DockPanel { Margin = new Thickness(12, 4) };
        bar.Children.Add(_status);
        var border = new Border { Child = bar, BorderThickness = new Thickness(0, 1, 0, 0), Height = 28 };
        border[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeBg");
        border[!Border.BorderBrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeLine");
        return border;
    }

    private static Control Separator() => new Border { Width = 1, Margin = new Thickness(6, 6), Background = new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)) };

    private static MenuItem Menu(string header, Action run)
    {
        var parts = header.Split('\t');
        var item = new MenuItem { Header = parts[0] };
        if (parts.Length > 1) item.InputGesture = KeyGesture.Parse(parts[1]);
        item.Click += (_, _) => run();
        return item;
    }

    // ---- Tools and properties ----

    private void SetTool(EditorTool tool)
    {
        CommitTextEdit();
        _canvas.SetTool(tool);
        foreach (var (t, b) in _toolButtons) b.IsChecked = t == tool;
        RefreshProperties();
    }

    private void OnDocumentChanged()
    {
        _undo.IsEnabled = _doc.CanUndo;
        _redo.IsEnabled = _doc.CanRedo;
        Title = TitleText();
        if (_canvas.Selected is { } sel && !_doc.Annotations.Contains(sel)) _canvas.Select(null);
        _status.Text = $"{_doc.Width} × {_doc.Height} px";
    }

    private void UpdateZoomText() => _zoomText.Text = $"{Math.Round(_canvas.DisplayZoom * 100)}%";

    /// <summary>Rebuilds the right-hand panel for the current tool or selection.</summary>
    private void RefreshProperties()
    {
        _props.Children.Clear();
        var sel = _canvas.Selected;
        var tool = _canvas.Tool;

        Heading(sel?.Name ?? ToolName(tool));

        if (tool == EditorTool.Crop && sel is null)
        {
            Hint("Drag over the part to keep, adjust the handles, then press Enter.");
            var row = Row();
            var apply = new Button { Content = "Crop", Classes = { "accent" }, IsEnabled = _canvas.CropRect is not null };
            apply.Click += (_, _) => ApplyCrop();
            var cancel = new Button { Content = "Cancel" };
            cancel.Click += (_, _) => { _canvas.ClearCrop(); RefreshProperties(); };
            row.Children.Add(apply);
            row.Children.Add(cancel);
            _props.Children.Add(row);
            AddImageSection();
            return;
        }

        if (tool == EditorTool.Eraser && sel is null)
        {
            Hint("Brush over what should disappear — a person, a logo, a notification — then press Erase. It all happens on this computer.");
            SliderRow("Brush size", 6, 200, _style.BrushSize, v => { _style.BrushSize = v; _canvas.InvalidateVisual(); });
            var row = Row();
            var erase = new Button { Content = Ui.IconText(Symbol.EraserTool, "Erase"), Classes = { "accent" }, IsEnabled = _canvas.HasEraseMask && !_busy };
            erase.Click += (_, _) => _ = EraseAsync();
            var clear = new Button { Content = "Clear" };
            clear.Click += (_, _) => { _canvas.ClearEraseMask(); RefreshProperties(); };
            row.Children.Add(erase);
            row.Children.Add(clear);
            _props.Children.Add(row);
            AiUnavailableHint(AiFeature.ObjectEraser);
            AddAiSection();
            return;
        }

        if (tool == EditorTool.Eyedropper)
        {
            Hint("Click the picture to use that colour.");
        }

        if (tool == EditorTool.Select && sel is null)
        {
            Hint("Click markup to change it; drag to move. Delete removes it; Ctrl+D duplicates.");
            AddAiSection();
            AddImageSection();
            return;
        }

        var target = sel;
        var showStroke = target?.HasStroke ?? tool is EditorTool.Arrow or EditorTool.Line or EditorTool.Rectangle or EditorTool.Ellipse
            or EditorTool.Pen or EditorTool.Highlighter or EditorTool.Callout or EditorTool.Magnify;
        var showFont = target?.HasFont ?? tool is EditorTool.Text or EditorTool.Callout or EditorTool.Step;
        var showFill = target?.HasFill ?? tool is EditorTool.Rectangle or EditorTool.Ellipse;
        var showStrength = target?.HasStrength ?? tool is EditorTool.Blur or EditorTool.Pixelate;
        var showColour = target is not RectAnnotation { Kind: RectKind.Blur or RectKind.Pixelate or RectKind.Spotlight }
            && tool is not (EditorTool.Blur or EditorTool.Pixelate or EditorTool.Spotlight) || target is RectAnnotation { Kind: RectKind.Rectangle or RectKind.Ellipse or RectKind.Highlight or RectKind.Redact or RectKind.Magnify };

        if (showColour) AddColourRow(target);

        if (showStroke)
        {
            SliderRow("Thickness", 1, 30, target?.StrokeWidth ?? _style.StrokeWidth, v => Apply(a => a.StrokeWidth = v, () => _style.StrokeWidth = v));
        }
        if (showFont)
        {
            var size = target switch
            {
                TextAnnotation t => t.FontSize,
                CalloutAnnotation c => c.FontSize,
                StepAnnotation s => s.Size / 1.4,
                _ => _style.FontSize,
            };
            SliderRow("Size", 8, 120, size, v => Apply(a =>
            {
                switch (a)
                {
                    case TextAnnotation t: t.FontSize = v; break;
                    case CalloutAnnotation c: c.FontSize = v; break;
                    case StepAnnotation s: s.Size = Math.Max(22, v * 1.4); break;
                }
            }, () => _style.FontSize = v));
        }
        if (target is TextAnnotation || (target is null && tool == EditorTool.Text))
        {
            var current = (target as TextAnnotation)?.Background ?? _style.TextBackground;
            var combo = new ComboBox { ItemsSource = new[] { "Outlined", "On a box", "Plain" }, SelectedIndex = (int)current, HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.SelectionChanged += (_, _) =>
            {
                var bg = (TextBackground)combo.SelectedIndex;
                Apply(a => { if (a is TextAnnotation t) t.Background = bg; }, () => _style.TextBackground = bg);
            };
            Label("Style");
            _props.Children.Add(combo);
        }
        if (target is TextAnnotation or CalloutAnnotation)
        {
            var edit = new Button { Content = Ui.IconText(Symbol.Edit, "Edit text"), HorizontalAlignment = HorizontalAlignment.Stretch };
            edit.Click += (_, _) => BeginTextEdit(target);
            _props.Children.Add(edit);
        }
        if (target is CalloutAnnotation callout)
        {
            Label("Bubble colour");
            _props.Children.Add(SwatchRow(callout.FillColor, c => Apply(a => { if (a is CalloutAnnotation cc) cc.FillColor = c; }, () => { })));
        }
        // A bubble is always filled: its colour is the Bubble colour row above.
        if (showFill && target is not CalloutAnnotation)
        {
            var filled = (target as RectAnnotation)?.Filled ?? _style.Filled;
            Toggle("Filled", filled, v => Apply(a => { if (a is RectAnnotation r) r.Filled = v; }, () => _style.Filled = v));
        }
        if (target is LineAnnotation line)
        {
            var kind = new ComboBox { ItemsSource = new[] { "Line", "Arrow", "Double arrow" }, SelectedIndex = (int)line.Kind, HorizontalAlignment = HorizontalAlignment.Stretch };
            kind.SelectionChanged += (_, _) => Apply(a => { if (a is LineAnnotation l) l.Kind = (LineKind)kind.SelectedIndex; }, () => { });
            Label("Ends");
            _props.Children.Add(kind);
            Toggle("Dashed", line.Dashed, v => Apply(a => { if (a is LineAnnotation l) l.Dashed = v; }, () => { }));
        }
        if (showStrength)
        {
            SliderRow("Strength", 3, 60, (target as RectAnnotation)?.Strength ?? _style.Strength, v => Apply(a => { if (a is RectAnnotation r) r.Strength = (int)v; }, () => _style.Strength = (int)v));
        }
        if (target is RectAnnotation { Kind: RectKind.Blur or RectKind.Pixelate or RectKind.Redact } hider)
        {
            var kind = new ComboBox { ItemsSource = new[] { "Pixelate", "Blur", "Black out" }, HorizontalAlignment = HorizontalAlignment.Stretch };
            kind.SelectedIndex = hider.Kind switch { RectKind.Blur => 1, RectKind.Redact => 2, _ => 0 };
            kind.SelectionChanged += (_, _) => Apply(a =>
            {
                if (a is RectAnnotation r) r.Kind = kind.SelectedIndex switch { 1 => RectKind.Blur, 2 => RectKind.Redact, _ => RectKind.Pixelate };
                if (a is RectAnnotation { Kind: RectKind.Redact } rr) rr.Color = Colors.Black;
            }, () => { });
            Label("Hide with");
            _props.Children.Add(kind);
        }
        if (target is not RectAnnotation { IsEffect: true } && target is not RectAnnotation { Kind: RectKind.Spotlight or RectKind.Redact or RectKind.Highlight }
            && tool is not (EditorTool.Blur or EditorTool.Pixelate or EditorTool.Redact or EditorTool.Spotlight or EditorTool.HighlightBox or EditorTool.Highlighter or EditorTool.Eyedropper))
        {
            Toggle("Shadow", target?.Shadow ?? _style.Shadow, v => Apply(a => a.Shadow = v, () => _style.Shadow = v));
        }

        if (target is not null)
        {
            SliderRow("Opacity", 10, 100, target.Opacity * 100, v => Apply(a => a.Opacity = v / 100, () => { }));
            var row = Row();
            row.Children.Add(Ui.ToolButton(Symbol.Delete, "Delete (Del)", DeleteSelected));
            row.Children.Add(Ui.ToolButton(Symbol.Copy, "Duplicate (Ctrl+D)", DuplicateSelected));
            row.Children.Add(Ui.ToolButton(Symbol.ArrowUp, "Bring to front (Ctrl+])", () => Reorder(true)));
            row.Children.Add(Ui.ToolButton(Symbol.ArrowDown, "Send to back (Ctrl+[)", () => Reorder(false)));
            _props.Children.Add(row);
        }

        AddAiSection();
        AddImageSection();
    }

    private void AddColourRow(Annotation? target)
    {
        Label("Colour");
        _props.Children.Add(SwatchRow(target?.Color ?? _style.Color, c => SetColor(c, null)));
    }

    private Control SwatchRow(Color current, Action<Color> pick)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var hex in Palette)
        {
            var color = Color.Parse(hex);
            var b = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(color), Margin = new Thickness(0, 0, 6, 6) };
            if (color == current) b.Classes.Add("on");
            ToolTip.SetTip(b, hex);
            b.Click += (_, _) => pick(color);
            wrap.Children.Add(b);
        }
        // The last swatch opens the full picker. It shows the colour in use when that isn't one
        // of the palette's, so the panel always says what the colour is.
        var custom = !Palette.Any(h => Color.Parse(h) == current);
        var more = new Button
        {
            Classes = { "swatch" },
            Margin = new Thickness(0, 0, 6, 6),
            Background = custom ? new SolidColorBrush(current) : new ConicGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.Parse("#FF0000"), 0), new GradientStop(Color.Parse("#FFFF00"), 1 / 6.0),
                    new GradientStop(Color.Parse("#00FF00"), 2 / 6.0), new GradientStop(Color.Parse("#00FFFF"), 3 / 6.0),
                    new GradientStop(Color.Parse("#0000FF"), 4 / 6.0), new GradientStop(Color.Parse("#FF00FF"), 5 / 6.0),
                    new GradientStop(Color.Parse("#FF0000"), 1),
                },
            },
        };
        if (custom) more.Classes.Add("on");
        ToolTip.SetTip(more, custom ? $"{ColorChooser.Hex(current)}. Click for any colour." : "Any colour…");
        more.Click += (_, _) => OpenColorPicker(wrap, current, pick);
        wrap.Children.Add(more);
        return wrap;
    }

    /// <summary>
    /// The full colour picker beside the panel. Changes show on the picture as you drag, all of
    /// them one undo step, and the panel is rebuilt only when the picker closes (rebuilding it
    /// mid-drag would close the picker).
    /// </summary>
    private void OpenColorPicker(Control anchor, Color current, Action<Color> pick)
    {
        Flyout? flyout = null;
        var picker = new ColorChooser(current, [.. Palette.Select(Color.Parse)], alpha: true,
            eyedropper: () => { flyout?.Hide(); SetTool(EditorTool.Eyedropper); });
        flyout = new Flyout { Content = picker, Placement = PlacementMode.LeftEdgeAlignedTop };
        var first = true;
        picker.ColorChanged += c =>
        {
            _pickingColor = true;
            _mergeChange = !first;
            try { pick(c); }
            finally { _mergeChange = false; _pickingColor = false; }
            first = false;
        };
        flyout.Closed += (_, _) =>
        {
            picker.RememberColor();
            RefreshProperties();
        };
        flyout.ShowAt(anchor);
    }

    private void SetColor(Color color, string? message)
    {
        Apply(a =>
        {
            if (a is RectAnnotation { Kind: RectKind.Blur or RectKind.Pixelate or RectKind.Spotlight }) return;
            a.Color = color;
        }, () => _style.Color = color);
        if (message is not null) _status.Text = message;
        if (_canvas.Tool == EditorTool.Eyedropper) SetTool(EditorTool.Arrow);
        if (!_pickingColor) RefreshProperties();
    }

    /// <summary>Changes the selection (undoably) or, with nothing selected, the style for new markup.</summary>
    private void Apply(Action<Annotation> change, Action changeStyle)
    {
        changeStyle();
        if (_canvas.Selected is { } sel)
        {
            if (!_mergeChange) _doc.Checkpoint();
            change(sel);
            _doc.NotifyChanged();
        }
    }

    private void Heading(string text) => _props.Children.Add(new TextBlock { Text = text, Classes = { "h1" }, FontSize = 16, Margin = new Thickness(0, 0, 0, 4) });
    private void Label(string text) => _props.Children.Add(new TextBlock { Text = text, Classes = { "label" }, Margin = new Thickness(0, 6, 0, 0) });
    private void Hint(string text) => _props.Children.Add(new TextBlock { Text = text, Classes = { "hint" } });
    private StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };

    private void SliderRow(string label, double min, double max, double value, Action<double> changed)
    {
        var text = new TextBlock { Text = Math.Round(value).ToString(System.Globalization.CultureInfo.CurrentCulture), Classes = { "label" }, MinWidth = 26, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(text, Dock.Right);
        head.Children.Add(text);
        head.Children.Add(new TextBlock { Text = label, Classes = { "label" } });
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Margin = new Thickness(0, -6, 0, -6) };
        // One undo step per drag, not one per pixel of slider movement.
        var dragging = false;
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty) return;
            text.Text = Math.Round(slider.Value).ToString(System.Globalization.CultureInfo.CurrentCulture);
            _mergeChange = dragging;
            changed(slider.Value);
            _mergeChange = false;
            dragging = true;
        };
        slider.AddHandler(PointerReleasedEvent, (_, _) => dragging = false, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        slider.PointerCaptureLost += (_, _) => dragging = false;
        slider.LostFocus += (_, _) => dragging = false;
        _props.Children.Add(head);
        _props.Children.Add(slider);
    }

    private void Toggle(string label, bool value, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = value };
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        _props.Children.Add(box);
    }

    private static string ToolName(EditorTool tool) => tool switch
    {
        EditorTool.Select => "Select",
        EditorTool.HighlightBox => "Highlight box",
        EditorTool.Callout => "Speech bubble",
        EditorTool.Step => "Numbered steps",
        EditorTool.Redact => "Black out",
        EditorTool.Eraser => "AI eraser",
        EditorTool.Eyedropper => "Colour picker",
        EditorTool.Magnify => "Magnifier",
        _ => tool.ToString(),
    };

    private void AiUnavailableHint(AiFeature feature)
    {
        if (!_host.Settings.AiEnabled) Hint("AI tools are switched off in Settings.");
        else if (_host.Ai.UnavailableReason(feature) is { } why) Hint(why);
    }

    // ---- Selection commands ----

    private void DeleteSelected()
    {
        if (_canvas.Selected is not { } sel) return;
        _doc.Remove(sel);
        _canvas.Select(null);
    }

    private void DuplicateSelected()
    {
        if (_canvas.Selected is not { } sel) return;
        var copy = sel.Clone();
        copy.Translate(new Vector(16, 16));
        if (copy is StepAnnotation step) step.Number = _doc.NextStepNumber();
        _doc.Add(copy);
        _canvas.Select(copy);
    }

    private void Reorder(bool front)
    {
        if (_canvas.Selected is not { } sel) return;
        _doc.Checkpoint();
        _doc.Annotations.Remove(sel);
        if (front) _doc.Annotations.Add(sel);
        else _doc.Annotations.Insert(0, sel);
        _doc.NotifyChanged();
    }

    private void Undo()
    {
        CommitTextEdit();
        _doc.Undo();
        _canvas.Select(null);
    }

    private void Redo()
    {
        CommitTextEdit();
        _doc.Redo();
        _canvas.Select(null);
    }

    private void ApplyCrop()
    {
        if (_canvas.CropRect is not { } r) return;
        _doc.Crop(new PixelRect((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));
        _canvas.ClearCrop();
        _canvas.ResetView();
        _canvas.Fit();
        SetTool(EditorTool.Select);
    }
}
