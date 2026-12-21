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

internal sealed partial class EditorWindow
{
    // ---- AI and image sections of the panel ----

    private void AddAiSection()
    {
        _props.Children.Add(new TextBlock { Text = "AI tools", Classes = { "h2" } });
        _props.Children.Add(new TextBlock { Text = "Run on this computer. Nothing is uploaded.", Classes = { "hint" }, Margin = new Thickness(0, -2, 0, 4) });
        var grid = new StackPanel();
        Button Ai(Symbol icon, string text, string tip, AiFeature feature, Func<Task>? run)
        {
            var b = new Button { Content = Ui.IconText(icon, text), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) };
            var why = !_host.Settings.AiEnabled ? "AI tools are switched off in Settings." : _host.Ai.UnavailableReason(feature);
            ToolTip.SetTip(b, why ?? tip);
            b.IsEnabled = why is null && !_busy;
            if (run is not null) b.Click += (_, _) => _ = RunBusyAsync(run);
            grid.Children.Add(b);
            return b;
        }
        Ai(Symbol.PersonCircle, "Blur faces", "Finds every face and pixelates it. Each one stays editable.", AiFeature.FaceDetection, BlurFacesAsync);
        var hide = Ai(Symbol.ShieldLock, "Hide personal info…", "Choose what to look for, then black it out.", AiFeature.TextRecognition, null);
        hide.Flyout = RedactFlyout();
        Ai(Symbol.EraserTool, "Erase objects…", "Brush over anything to remove it and fill in the background.", AiFeature.ObjectEraser, () => { SetTool(EditorTool.Eraser); return Task.CompletedTask; });
        Ai(Symbol.ImageSparkle, "Remove background", "Keeps the main subject; the rest becomes transparent.", AiFeature.BackgroundRemoval, RemoveBackgroundAsync);
        Ai(Symbol.ScanText, "Copy text", "Reads the text in the picture and copies it.", AiFeature.TextRecognition, CopyTextAsync);
        _props.Children.Add(grid);
    }

    private void AddImageSection()
    {
        _props.Children.Add(new TextBlock { Text = "Picture", Classes = { "h2" } });
        var row = new WrapPanel();
        row.Children.Add(Ui.ToolButton(Symbol.RotateLeft, "Rotate left", () => _doc.Transform(i => ImageEffects.Rotate(i, false))));
        row.Children.Add(Ui.ToolButton(Symbol.RotateRight, "Rotate right", () => _doc.Transform(i => ImageEffects.Rotate(i, true))));
        row.Children.Add(Ui.ToolButton(Symbol.FlipHorizontal, "Flip left to right", () => _doc.Transform(i => ImageEffects.Flip(i, true))));
        row.Children.Add(Ui.ToolButton(Symbol.FlipVertical, "Flip upside down", () => _doc.Transform(i => ImageEffects.Flip(i, false))));
        row.Children.Add(Ui.ToolButton(Symbol.ResizeImage, "Resize…", () => _ = ResizeAsync()));
        row.Children.Add(Ui.ToolButton(Symbol.ArrowMaximize, "Add space around (for notes)", () => _doc.Extend(40, 40, 40, 40, Colors.White)));
        _props.Children.Add(row);

        _props.Children.Add(new TextBlock { Text = "Frame", Classes = { "label" }, Margin = new Thickness(0, 6, 0, 0) });
        var f = _doc.Frame;
        // Two even columns, so the boxes line up whatever the width of their labels.
        var frame = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        CheckBox Box(string text, bool on, Func<bool, FrameSettings> make)
        {
            var c = new CheckBox { Content = text, IsChecked = on, MinWidth = 0 };
            c.IsCheckedChanged += (_, _) => _doc.SetFrame(make(c.IsChecked == true));
            Grid.SetColumn(c, frame.Children.Count % 2);
            Grid.SetRow(c, frame.Children.Count / 2);
            frame.Children.Add(c);
            return c;
        }
        Box("Shadow", f.Shadow, on => _doc.Frame with { Shadow = on });
        Box("Rounded", f.CornerRadius > 0, on => _doc.Frame with { CornerRadius = on ? 12 : 0 });
        Box("Border", f.Border > 0, on => _doc.Frame with { Border = on ? 3 : 0, BorderColor = _style.Color });
        Box("Padding", f.Padding > 0, on => _doc.Frame with { Padding = on ? 32 : 0, PaddingColor = Color.Parse("#F3F4F6") });
        _props.Children.Add(frame);
    }

    private async Task RunBusyAsync(Func<Task> run)
    {
        if (_busy) return;
        _busy = true;
        Cursor = new Cursor(StandardCursorType.Wait);
        RefreshProperties();
        try
        {
            await run();
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            _host.Toasts.Show("That didn't work", e.Message, important: true);
        }
        finally
        {
            _busy = false;
            Cursor = Cursor.Default;
            RefreshProperties();
        }
    }

    private async Task BlurFacesAsync()
    {
        _status.Text = "Looking for faces…";
        var faces = await _host.Ai.DetectFacesAsync(_doc.Base);
        if (faces.Count == 0)
        {
            _status.Text = "No faces found.";
            return;
        }
        _doc.Checkpoint();
        foreach (var face in faces)
        {
            var r = face.Bounds;
            _doc.Annotations.Add(new RectAnnotation
            {
                Kind = RectKind.Pixelate,
                A = new Point(r.X, r.Y),
                B = new Point(r.Right, r.Bottom),
                Strength = Math.Max(_style.Strength, Math.Min(r.Width, r.Height) / 8),
            });
        }
        _doc.NotifyChanged();
        _status.Text = faces.Count == 1 ? "Blurred 1 face." : $"Blurred {faces.Count} faces.";
        SetTool(EditorTool.Select);
    }

    private static readonly (string Kind, string Text)[] RedactChoices =
    [
        (SensitiveKinds.Email, "Email addresses"),
        (SensitiveKinds.Phone, "Phone numbers"),
        (SensitiveKinds.CardNumber, "Card numbers"),
        (SensitiveKinds.IpAddress, "IP addresses"),
        (SensitiveKinds.Secret, "API keys, tokens and passwords"),
        (SensitiveKinds.Url, "Links"),
    ];

    /// <summary>
    /// What to hide, ticked here each time rather than buried in Settings. The choice is
    /// remembered for next time.
    /// </summary>
    private Flyout RedactFlyout()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var panel = new StackPanel { Spacing = 2, Width = 260 };
        panel.Children.Add(new TextBlock { Text = "Hide personal info", FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Reads the text in the picture and blacks out:", Classes = { "hint" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
        var chosen = _host.Settings.RedactKinds.Count > 0 ? _host.Settings.RedactKinds : [.. SensitiveKinds.All];
        var boxes = new List<(string Kind, CheckBox Box)>();
        var go = new Button { Content = Ui.IconText(Symbol.ShieldLock, "Hide"), Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (kind, text) in RedactChoices)
        {
            var box = new CheckBox { Content = text, IsChecked = chosen.Contains(kind) };
            box.IsCheckedChanged += (_, _) => go.IsEnabled = boxes.Any(b => b.Box.IsChecked == true);
            boxes.Add((kind, box));
            panel.Children.Add(box);
        }
        go.Click += (_, _) =>
        {
            var kinds = boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Kind).ToList();
            flyout.Hide();
            var settings = _host.Settings.Clone();
            settings.RedactKinds = kinds;
            _host.ApplySettings(settings);
            _ = RunBusyAsync(() => RedactAsync(kinds));
        };
        panel.Children.Add(go);
        flyout.Content = panel;
        return flyout;
    }

    private Task RedactAsync() => RedactAsync(_host.Settings.RedactKinds.Count > 0 ? _host.Settings.RedactKinds : [.. SensitiveKinds.All]);

    private async Task RedactAsync(IReadOnlyCollection<string> kinds)
    {
        _status.Text = "Reading the picture…";
        var matches = await _host.Ai.FindSensitiveTextAsync(_doc.Base, kinds);
        if (matches.Count == 0)
        {
            _status.Text = "Nothing personal found.";
            return;
        }
        _doc.Checkpoint();
        foreach (var m in matches)
        {
            var r = m.Bounds;
            _doc.Annotations.Add(new RectAnnotation { Kind = RectKind.Redact, Color = Colors.Black, A = new Point(r.X - 2, r.Y - 2), B = new Point(r.Right + 2, r.Bottom + 2) });
        }
        _doc.NotifyChanged();
        var summary = string.Join(", ", matches.GroupBy(m => m.Kind).Select(g => $"{g.Count()} {KindName(g.Key, g.Count())}"));
        _status.Text = $"Hid {summary}. Check the picture: text recognition can miss things.";
        SetTool(EditorTool.Select);
    }

    private static string KindName(string kind, int n) => kind switch
    {
        SensitiveKinds.Email => n == 1 ? "email" : "emails",
        SensitiveKinds.Phone => n == 1 ? "phone number" : "phone numbers",
        SensitiveKinds.CardNumber => n == 1 ? "card number" : "card numbers",
        SensitiveKinds.IpAddress => n == 1 ? "IP address" : "IP addresses",
        SensitiveKinds.Secret => n == 1 ? "key or password" : "keys and passwords",
        SensitiveKinds.Url => n == 1 ? "link" : "links",
        _ => kind,
    };

    private async Task EraseAsync()
    {
        if (!_canvas.HasEraseMask) return;
        await RunBusyAsync(async () =>
        {
            _status.Text = "Erasing…";
            var mask = _canvas.BuildEraseMask();
            var result = await _host.Ai.EraseAsync(_doc.Base, mask);
            _doc.ReplaceBase(result);
            _canvas.ClearEraseMask();
            _status.Text = "Erased. Brush again to touch up, or Ctrl+Z to undo.";
        });
    }

    private async Task RemoveBackgroundAsync()
    {
        _status.Text = "Removing the background…";
        var result = await _host.Ai.RemoveBackgroundAsync(_doc.Base);
        _doc.ReplaceBase(result);
        _status.Text = "Background removed. Save as PNG or WebP to keep it transparent.";
    }

    private async Task CopyTextAsync()
    {
        _status.Text = "Reading text…";
        var lines = await _host.Ai.RecognizeTextAsync(_doc.Base);
        var text = Capture.OcrText.Join(lines);
        if (text.Length == 0)
        {
            _status.Text = "No text found.";
            return;
        }
        await _host.Clipboard.SetTextAsync(text);
        _status.Text = $"Copied {lines.Count} line{(lines.Count == 1 ? "" : "s")} of text.";
    }

    private async Task ResizeAsync()
    {
        var width = new NumericUpDown { Value = _doc.Width, Minimum = 1, Maximum = 20000, Increment = 10, FormatString = "0", Width = 130 };
        var height = new NumericUpDown { Value = _doc.Height, Minimum = 1, Maximum = 20000, Increment = 10, FormatString = "0", Width = 130 };
        var keep = new CheckBox { Content = "Keep proportions", IsChecked = true };
        var aspect = (double)_doc.Width / _doc.Height;
        var updating = false;
        width.ValueChanged += (_, _) => { if (keep.IsChecked == true && !updating) { updating = true; height.Value = (decimal)Math.Max(1, Math.Round((double)(width.Value ?? 1) / aspect)); updating = false; } };
        height.ValueChanged += (_, _) => { if (keep.IsChecked == true && !updating) { updating = true; width.Value = (decimal)Math.Max(1, Math.Round((double)(height.Value ?? 1) * aspect)); updating = false; } };
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var pct in new[] { 25, 50, 75, 150, 200 })
        {
            var b = new Button { Content = $"{pct}%" };
            b.Click += (_, _) => { updating = true; width.Value = Math.Max(1, _doc.Width * pct / 100); height.Value = Math.Max(1, _doc.Height * pct / 100); updating = false; };
            presets.Children.Add(b);
        }
        var body = new StackPanel { Spacing = 10 };
        var sizes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        sizes.Children.Add(new StackPanel { Children = { new TextBlock { Text = "Width", Classes = { "label" } }, width } });
        sizes.Children.Add(new StackPanel { Children = { new TextBlock { Text = "Height", Classes = { "label" } }, height } });
        body.Children.Add(sizes);
        body.Children.Add(keep);
        body.Children.Add(presets);
        body.Children.Add(new TextBlock { Text = "Markup is merged into the picture when it's resized.", Classes = { "hint" } });
        if (await Dialog.ShowAsync(this, "Resize", body, "Resize") && width.Value is { } w && height.Value is { } h)
        {
            var nw = (int)w;
            var nh = (int)h;
            if (nw != _doc.Width || nh != _doc.Height)
            {
                _doc.Transform(i => ImageEffects.Resize(i, nw, nh));
                _canvas.ResetView();
                _canvas.Fit();
            }
        }
    }

    // ---- Text editing in place ----

    private Annotation? _editing;

    private void BeginTextEdit(Annotation annotation)
    {
        CommitTextEdit();
        if (annotation is not (TextAnnotation or CalloutAnnotation)) return;
        _editing = annotation;
        var zoom = _canvas.Zoom;
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = annotation is CalloutAnnotation ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)),
            Foreground = Brushes.Black,
            BorderThickness = new Thickness(1.5),
            BorderBrush = new SolidColorBrush(Color.Parse("#3B82F6")),
            Padding = new Thickness(4, 2),
            MinWidth = 120,
            PlaceholderText = "Type here",
        };
        switch (annotation)
        {
            case TextAnnotation t:
                box.Text = t.Text;
                box.FontSize = Math.Max(10, t.FontSize * zoom);
                box.FontWeight = t.Bold ? FontWeight.Bold : FontWeight.Normal;
                var p = _canvas.ToView(t.Position);
                Canvas.SetLeft(box, p.X - 6);
                Canvas.SetTop(box, p.Y - 4);
                PaintEditor(box, Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF), Colors.Black, Color.Parse("#3B82F6"));
                box.TextChanged += (_, _) => { t.Text = box.Text ?? ""; };
                t.IsEditing = true;
                break;
            case CalloutAnnotation c:
                box.Text = c.Text;
                box.FontSize = Math.Max(10, c.FontSize * zoom);
                var r = new Rect(_canvas.ToView(c.Body.TopLeft), _canvas.ToView(c.Body.BottomRight));
                Canvas.SetLeft(box, r.X);
                Canvas.SetTop(box, r.Y);
                box.Width = Math.Max(120, r.Width);
                box.MinHeight = r.Height;
                box.TextAlignment = TextAlignment.Center;
                // Type straight into the bubble, in the colour the text will have.
                var ink = Annotation.Contrast(c.FillColor);
                PaintEditor(box, Colors.Transparent, ink, Colors.Transparent);
                box.FontWeight = FontWeight.SemiBold;
                box.VerticalContentAlignment = VerticalAlignment.Center;
                box.Padding = new Thickness(c.FontSize * 0.5 * zoom - 1, 2);
                box.TextChanged += (_, _) => { c.Text = box.Text ?? ""; };
                c.IsEditing = true;
                break;
        }
        _doc.Checkpoint();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                CommitTextEdit();
                _canvas.Focus();
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => CommitTextEdit();
        _overlay.Children.Add(box);
        _textEditor = box;
        _canvas.InvalidateVisual();
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; };
    }

    /// <summary>
    /// Fixes the editing box's colours in every state. Set plainly, the theme's own focus and
    /// hover colours win, so dark mode typed light text on the white bubble.
    /// </summary>
    private static void PaintEditor(TextBox box, Color background, Color text, Color border)
    {
        var bg = new SolidColorBrush(background);
        var fg = new SolidColorBrush(text);
        var line = new SolidColorBrush(border);
        var hint = new SolidColorBrush(text, 0.45);
        box.Background = bg;
        box.Foreground = fg;
        box.BorderBrush = line;
        box.CaretBrush = fg;
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            box.Resources["TextControlBackground" + state] = bg;
            box.Resources["TextControlForeground" + state] = fg;
            box.Resources["TextControlBorderBrush" + state] = line;
            box.Resources["TextControlPlaceholderForeground" + state] = hint;
        }
    }

    private void CommitTextEdit()
    {
        if (_textEditor is not { } box || _editing is not { } a) return;
        _textEditor = null;
        _editing = null;
        _overlay.Children.Remove(box);
        a.IsEditing = false;
        var empty = a switch { TextAnnotation t => string.IsNullOrWhiteSpace(t.Text), _ => false };
        if (empty)
        {
            _doc.Annotations.Remove(a);
            _canvas.Select(null);
        }
        _doc.NotifyChanged();
    }

    // ---- Keyboard ----

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_textEditor is not null)
        {
            base.OnKeyDown(e);
            return;
        }
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var handled = true;
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift: Redo(); break;
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.C: _ = CopyAsync(); break;
                case Key.S when shift: _ = SaveAsAsync(); break;
                case Key.S: _ = SaveAsync(); break;
                case Key.O: _ = _host.OpenFileInEditorAsync(this); break;
                case Key.V when shift: _ = _host.OpenClipboardInEditorAsync(); break;
                case Key.V: _ = PasteAsync(); break;
                case Key.D: DuplicateSelected(); break;
                case Key.OemPlus or Key.Add: _canvas.ZoomTo(_canvas.Zoom * 1.25); break;
                case Key.OemMinus or Key.Subtract: _canvas.ZoomTo(_canvas.Zoom / 1.25); break;
                case Key.D0 or Key.NumPad0: _canvas.Fit(); break;
                case Key.D1 or Key.NumPad1: _canvas.ActualSize(); break;
                case Key.OemCloseBrackets: Reorder(true); break;
                case Key.OemOpenBrackets: Reorder(false); break;
                case Key.W: Close(); break;
                default: handled = false; break;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.Delete or Key.Back: DeleteSelected(); break;
                case Key.Escape:
                    if (_canvas.Tool == EditorTool.Crop && _canvas.CropRect is not null) { _canvas.ClearCrop(); RefreshProperties(); }
                    else if (_canvas.Selected is not null) _canvas.Select(null);
                    else SetTool(EditorTool.Select);
                    break;
                case Key.Enter when _canvas.Tool == EditorTool.Crop: ApplyCrop(); break;
                case Key.Enter when _canvas.Tool == EditorTool.Eraser: _ = EraseAsync(); break;
                case Key.Space: _canvas.SetSpaceHeld(true); break;
                case Key.V: SetTool(EditorTool.Select); break;
                case Key.C: SetTool(EditorTool.Crop); break;
                case Key.A: SetTool(EditorTool.Arrow); break;
                case Key.L: SetTool(EditorTool.Line); break;
                case Key.R: SetTool(EditorTool.Rectangle); break;
                case Key.E: SetTool(EditorTool.Ellipse); break;
                case Key.P: SetTool(EditorTool.Pen); break;
                case Key.H: SetTool(shift ? EditorTool.HighlightBox : EditorTool.Highlighter); break;
                case Key.T: SetTool(EditorTool.Text); break;
                case Key.B: SetTool(EditorTool.Callout); break;
                case Key.N: SetTool(EditorTool.Step); break;
                case Key.X: SetTool(EditorTool.Pixelate); break;
                case Key.U: SetTool(EditorTool.Blur); break;
                case Key.D: SetTool(EditorTool.Redact); break;
                case Key.S: SetTool(EditorTool.Spotlight); break;
                case Key.M: SetTool(EditorTool.Magnify); break;
                case Key.Z: SetTool(EditorTool.Eraser); break;
                case Key.I: SetTool(EditorTool.Eyedropper); break;
                case Key.Left or Key.Right or Key.Up or Key.Down when _canvas.Selected is { } sel:
                    var step = shift ? 10 : 1;
                    _doc.Checkpoint();
                    sel.Translate(new Vector(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0, e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0));
                    _doc.NotifyChanged();
                    break;
                default: handled = false; break;
            }
        }
        if (handled) e.Handled = true;
        else base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Space) _canvas.SetSpaceHeld(false);
        base.OnKeyUp(e);
    }

    /// <summary>Ctrl+V: an image on the clipboard goes on top of the picture as movable markup.</summary>
    private async Task PasteAsync()
    {
        if (await _host.Clipboard.GetImageAsync() is not { } image) return;
        AddImage(image);
    }

    private void AddImage(PixelImage image)
    {
        var bmp = ImageIO.ToBitmap(image);
        var scale = Math.Min(1, Math.Min(_doc.Width * 0.8 / image.Width, _doc.Height * 0.8 / image.Height));
        var w = image.Width * scale;
        var h = image.Height * scale;
        var a = new ImageAnnotation { Bitmap = bmp, Rect = new Rect((_doc.Width - w) / 2, (_doc.Height - h) / 2, w, h), Shadow = _style.Shadow };
        _doc.Add(a);
        SetTool(EditorTool.Select);
        _canvas.Select(a);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        foreach (var item in e.DataTransfer.TryGetFiles() ?? [])
        {
            if (item.TryGetLocalPath() is not { } path) continue;
            try
            {
                AddImage(ImageIO.Load(path));
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    // ---- Output ----

    private async Task CopyAsync()
    {
        CommitTextEdit();
        var image = _doc.Flatten();
        if (!await _host.CopyAsync(image, toast: false)) return;
        _status.Text = "Copied to the clipboard. Paste it anywhere with Ctrl+V.";
        // Say so on the button too, for a moment: that's where the eye is.
        if (_copyButton is { } button)
        {
            button.Content = Ui.IconText(Symbol.Checkmark, "Copied");
            var stamp = ++_copyFlash;
            await Task.Delay(1800);
            if (stamp == _copyFlash) button.Content = Ui.IconText(Symbol.Copy, "Copy to clipboard");
        }
    }

    private Button? _copyButton;
    private int _copyFlash;

    private async Task SaveAsync()
    {
        CommitTextEdit();
        var image = _doc.Flatten();
        if (_path is not null && File.Exists(_path) && Path.GetDirectoryName(_path) is { } dir)
        {
            await WriteAsync(image, _path);
            return;
        }
        if (await _host.SaveToFolderAsync(image, _historyId, toast: true) is { } saved)
        {
            _path = saved;
            _doc.MarkSaved();
            Title = TitleText();
            _status.Text = "Saved to " + saved;
        }
    }

    private async Task SaveAsAsync()
    {
        CommitTextEdit();
        var settings = _host.Settings;
        var folder = await StorageProvider.TryGetFolderFromPathAsync(_path is not null ? Path.GetDirectoryName(_path)! : settings.EffectiveSaveFolder);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save picture",
            SuggestedFileName = _path is not null ? Path.GetFileNameWithoutExtension(_path) : Snipium.Core.Storage.FileNamer.Expand(settings.FileNamePattern, DateTime.Now, _doc.Width, _doc.Height),
            SuggestedStartLocation = folder,
            DefaultExtension = Snipium.Core.Storage.FileNamer.Extension(settings.Format).TrimStart('.'),
            FileTypeChoices =
            [
                new FilePickerFileType("PNG") { Patterns = ["*.png"] },
                new FilePickerFileType("JPEG") { Patterns = ["*.jpg", "*.jpeg"] },
                new FilePickerFileType("WebP") { Patterns = ["*.webp"] },
                new FilePickerFileType("Bitmap") { Patterns = ["*.bmp"] },
            ],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        await WriteAsync(_doc.Flatten(), path);
    }

    private async Task WriteAsync(PixelImage image, string path)
    {
        try
        {
            var format = ImageIO.FormatFromPath(path, _host.Settings.Format);
            var bytes = await Task.Run(() => ImageIO.Encode(image, format, _host.Settings.JpegQuality));
            await File.WriteAllBytesAsync(path, bytes);
            _path = path;
            _doc.MarkSaved();
            Title = TitleText();
            _status.Text = "Saved to " + path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _host.Toasts.Show("Couldn't save", e.Message, important: true);
        }
    }

    // ---- Closing ----

    public void ShowUnsavedNotice()
    {
        var row = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var save = new Button { Content = "Save", Classes = { "accent" } };
        save.Click += async (_, _) => { await SaveAsync(); if (!_doc.IsDirty) { _allowClose = true; Close(); } };
        var discard = new Button { Content = "Discard changes" };
        discard.Click += (_, _) => { _allowClose = true; _doc.MarkSaved(); Close(); };
        var keep = new Button { Content = "Keep editing" };
        keep.Click += (_, _) => _notice.IsVisible = false;
        buttons.Children.Add(save);
        buttons.Children.Add(discard);
        buttons.Children.Add(keep);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(new TextBlock { Text = "This picture has changes that aren't saved or copied.", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold });
        _notice.Child = row;
        _notice[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ToolChecked");
        _notice.IsVisible = true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        CommitTextEdit();
        if (!_allowClose && _doc.IsDirty && !e.IsProgrammatic)
        {
            e.Cancel = true;
            ShowUnsavedNotice();
        }
        base.OnClosing(e);
    }
}
