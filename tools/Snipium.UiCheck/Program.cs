using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Snipium.App;
using Snipium.App.Capture;
using Snipium.App.Editor;
using Snipium.App.Services;
using Snipium.App.Views;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Core.Settings;
using Snipium.Core.Storage;
using PixelRect = Snipium.Core.Imaging.PixelRect;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : "uicheck");
Directory.CreateDirectory(output);
var work = Path.Combine(Path.GetTempPath(), "snipium-uicheck-" + Environment.ProcessId);
Directory.CreateDirectory(work);
AppPaths.RootOverride = Path.Combine(work, "appdata");

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

var failures = new List<string>();
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) failures.Add(what);
}

void Pump(int ms = 300)
{
    var until = DateTime.UtcNow.AddMilliseconds(ms);
    while (DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(15);
    }
    Dispatcher.UIThread.RunJobs();
}

void WaitTask(Task task, int seconds = 60)
{
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (!task.IsCompleted && DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    if (!task.IsCompleted) throw new TimeoutException();
    task.GetAwaiter().GetResult();
}

void Shot(string name, TopLevel window)
{
    Pump(400);
    var frame = window.CaptureRenderedFrame();
#pragma warning disable CS0618
    frame?.Save(Path.Combine(output, name + ".png"));
#pragma warning restore CS0618
    Console.WriteLine("  screenshot " + name + ".png");
}

var app = (App)Application.Current!;
var host = new AppHost(app, null, new NullPlatform());
app.Host = host;
host.Settings.KeepHistory = true;

var desktop = FakeDesktop(1600, 900);

// ---- Overlay ----
var snapshot = new DesktopSnapshot(desktop, new PixelRect(0, 0, 1600, 900),
    [new ScreenInfo("Display 1", new PixelRect(0, 0, 1600, 900), new PixelRect(0, 0, 1600, 860), 1, true)]);
var windows = new List<WindowInfo> { new(1, "Quarterly report — Notes", "notes", new PixelRect(180, 120, 760, 520)) };
using (var session = new OverlaySession(snapshot, windows, OverlayPurpose.Image))
{
    var view = new OverlayView(session, host.Settings, new PixelPoint(0, 0), 1);
    var win = new Window { Width = 1600, Height = 900, Content = view };
    win.Show();
    session.MoveCursor(420, 300);
    Shot("01-overlay-hover-window", win);
    Check(session.HoverWindow?.Title == "Quarterly report — Notes", "overlay highlights the window under the pointer");

    session.MoveCursor(1000, 200);
    session.BeginDrag();
    session.MoveCursor(1380, 470);
    Shot("02-overlay-dragging", win);
    Check(session.Selection is { Width: 381, Height: 271 }, "drag makes a selection of the right size");

    session.EndDrag();
    var result = session.Result.Result;
    Check(result?.Area == new PixelRect(1000, 200, 381, 271), "releasing finishes with the selected area");
    win.Close();
}

using (var session = new OverlaySession(snapshot, windows, OverlayPurpose.Image))
{
    session.MoveCursor(300, 200); // inside the window
    session.BeginDrag();
    session.EndDrag();
    Check(session.Result.Result?.Window?.Handle == 1, "a click captures the window under the pointer");
}

// The hint bar in each colour style, and on a screen too narrow for all of it.
foreach (var (colour, dark, width) in new[] { (OverlayColour.Theme, true, 1600), (OverlayColour.Theme, false, 1600), (OverlayColour.Accent, true, 1600), (OverlayColour.Black, true, 1600), (OverlayColour.Theme, true, 520) })
{
    app.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
    using var session = new OverlaySession(snapshot, [], OverlayPurpose.Image);
    var view = new OverlayView(session, new AppSettings { OverlayColour = colour }, new PixelPoint(0, 0), 1);
    var win = new Window { Width = width, Height = 420, Content = view };
    win.Show();
    session.MoveCursor(width / 2, 300);
    Shot($"04-hints-{colour}-{(dark ? "dark" : "light")}-{width}".ToLowerInvariant(), win);
    var bar = view.LayOutHints()!.Value.Area;
    Check(bar.X >= -16 && bar.Right <= width + 16, $"the hint bar fits a screen {width} wide ({bar.Width:F0})");

    // The Windows overlay draws it straight to a bitmap at the screen's scale, where Avalonia 12.1
    // misplaces what follows some shapes: nothing solid may land outside the bar itself.
    foreach (var scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.5, 3 })
    {
        var (bw, bh) = ((int)(bar.Width * scale), (int)(bar.Height * scale));
        using var direct = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(bw, bh), new Vector(96 * scale, 96 * scale));
        view.LayOutHints()!.Value.DrawInto(direct, (int)(bar.X * scale), (int)(bar.Y * scale), scale);
        var drawn = new byte[bw * bh * 4];
        var pinned = System.Runtime.InteropServices.GCHandle.Alloc(drawn, System.Runtime.InteropServices.GCHandleType.Pinned);
        direct.CopyPixels(new Avalonia.PixelRect(0, 0, bw, bh), pinned.AddrOfPinnedObject(), drawn.Length, bw * 4);
        pinned.Free();
        var solidBelow = 0;
        for (var i = (int)((bar.Height - 20) * scale) * bw; i < bw * bh; i++) if (drawn[i * 4 + 3] > 0xC0) solidBelow++;
        Check(solidBelow == 0, $"the hint bar is drawn in one piece at {scale * 100}% ({solidBelow} stray pixels)");
    }
    win.Close();
}
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;

// Without the lens on it, the pointer's own pixel is marked: the system pointer is hidden.
foreach (var magnifier in new[] { MagnifierStyle.Beside, MagnifierStyle.Off, MagnifierStyle.Lens })
{
    foreach (var crosshair in new[] { CrosshairStyle.Full, CrosshairStyle.Off })
    {
        using var session = new OverlaySession(snapshot, [], OverlayPurpose.Image);
        var look = new AppSettings { Magnifier = magnifier, Crosshair = crosshair };
        var view = new OverlayView(session, look, new PixelPoint(0, 0), 1);
        var win = new Window { Width = 1600, Height = 900, Content = view };
        win.Show();
        session.MoveCursor(1200, 500);
        if (crosshair == CrosshairStyle.Full) Shot($"05-pointer-{magnifier}".ToLowerInvariant(), win);
        var hidden = OverlayWindow.HidesPointer(look);
        Check(hidden == (magnifier == MagnifierStyle.Lens || crosshair == CrosshairStyle.Full) && (!hidden || view.MarksCentre || magnifier == MagnifierStyle.Lens),
            $"magnifier {magnifier}, crosshair {crosshair}: something always shows where the pointer is");
        win.Close();
    }
}

// Space moves the selection; the arrow keys hold the crosshair until the pointer moves.
using (var session = new OverlaySession(snapshot, [], OverlayPurpose.Image))
{
    var b = snapshot.Bounds;
    session.MoveCursor(b.X + 100, b.Y + 100);
    session.BeginDrag();
    session.MoveCursor(b.X + 200, b.Y + 180);
    var size = session.Selection!.Value;
    session.MovesSelection = true;
    session.MoveCursor(b.X + 230, b.Y + 190);
    Check(session.Selection == size.Offset(30, 10), $"Space moves the selection without resizing it ({size} to {session.Selection})");
    session.MovesSelection = false;
    session.MoveCursor(b.X + 240, b.Y + 190);
    Check(session.Selection is { } r && r.Width == size.Width + 10 && r.Height == size.Height, "letting go of Space resizes it again");
    session.Nudge(1, 0);
    var nudged = session.IsNudged && session.CursorX == b.X + 241;
    session.MoveCursor(b.X + 50, b.Y + 50);
    Check(nudged && !session.IsNudged, "the arrow keys' position holds until the pointer moves");
}

using (var session = new OverlaySession(snapshot, [], OverlayPurpose.Text))
{
    var view = new OverlayView(session, host.Settings, new PixelPoint(0, 0), 1);
    var win = new Window { Width = 1600, Height = 900, Content = view };
    win.Show();
    session.MoveCursor(1500, 840); // near the corner: the magnifier flips inside
    Shot("03-overlay-text-corner", win);
    session.PickColor();
    Check(session.Result.Result?.PickedColor is { Length: 7 }, "C picks the colour under the pointer");
    win.Close();
}

// ---- Only what changed is repainted: nothing stale may be left on either of two monitors ----
{
    var left = new PixelRect(0, 0, 800, 900);
    var right = new PixelRect(800, 0, 800, 900);
    var two = new DesktopSnapshot(desktop, new PixelRect(0, 0, 1600, 900),
        [new ScreenInfo("Left", left, left, 1, true), new ScreenInfo("Right", right, right, 1, false)]);
    using var session = new OverlaySession(two, windows, OverlayPurpose.Image);
    session.MoveCursor(300, 300); // on the window before anything is shown
    var shown = new[] { left, right }.Select(r =>
    {
        var view = new OverlayView(session, host.Settings, new PixelPoint(r.X, r.Y), 1);
        var win = new Window { Width = r.Width, Height = r.Height, Content = view };
        win.Show();
        return (View: view, Win: win);
    }).ToList();
    Pump(200);
    void Same(string when)
    {
        foreach (var (view, win) in shown)
        {
            Pump(100);
            using var partial = win.CaptureRenderedFrame()!;
            var a = ImageIO.FromBitmap(partial);
            view.Refresh();
            view.InvalidateVisual();
            Pump(100);
            using var full = win.CaptureRenderedFrame()!;
            Check(a.Pixels.AsSpan().SequenceEqual(ImageIO.FromBitmap(full).Pixels), $"overlay repaints cleanly: {when}, monitor at x {view.Origin.X}");
        }
    }
    session.MoveCursor(60, 800);
    Same("leaving the window it opened on");
    session.MoveCursor(1200, 400);
    Same("moving to the other monitor");
    session.BeginDrag();
    session.MoveCursor(500, 700);
    Same("dragging across monitors");
    session.MoveCursor(1000, 500);
    Same("shrinking the selection back");
    session.CancelDrag();
    session.MoveCursor(1100, 300);
    Same("cancelling the drag");
    foreach (var (_, win) in shown) win.Close();
}

// ---- The Windows compositor gets each piece as its own bitmap; the lens must bring its label ----
{
    using var session = new OverlaySession(snapshot, [], OverlayPurpose.Image);
    var view = new OverlayView(session, host.Settings, new PixelPoint(0, 0), 1.5, new Size(1600 / 1.5, 900 / 1.5));
    session.MoveCursor(700, 400);
    var piece = view.LayOutMagnifier()!.Value;
    var (left, top) = ((int)(piece.Area.X * 1.5), (int)(piece.Area.Y * 1.5));
    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(320, 320), new Vector(144, 144));
    piece.DrawInto(bitmap, left, top, 1.5);
    var image = ImageIO.FromBitmap(bitmap);
    File.WriteAllBytes(Path.Combine(output, "03b-overlay-lens-piece.png"), ImageIO.Encode(image, ImageFormat.Png));
    var under = session.ArgbAt(700, 400);
    var swatch = 0;
    for (var y = 225; y < 320; y++)
        for (var x = 0; x < 320; x++)
            if (image.GetArgb(x, y) == under) swatch++;
    Check(swatch > 100, $"the lens piece has its label, with the colour swatch ({swatch} px)");
}

// ---- Magnifier and crosshair styles ----
{
    var look = host.Settings.Clone();
    look.Magnifier = MagnifierStyle.Lens;
    look.OverlayColour = OverlayColour.White;
    using var session = new OverlaySession(snapshot, [], OverlayPurpose.Image);
    var view = new OverlayView(session, look, new PixelPoint(0, 0), 1);
    var win = new Window { Width = 1600, Height = 900, Content = view };
    win.Show();
    session.MoveCursor(700, 400);
    PixelImage Grab(string? name = null)
    {
        view.Refresh();
        Pump(300);
        using var frame = win.CaptureRenderedFrame()!;
        var image = ImageIO.FromBitmap(frame);
        if (name is not null) File.WriteAllBytes(Path.Combine(output, name + ".png"), ImageIO.Encode(image, ImageFormat.Png));
        return image;
    }
    static int Brightness(uint argb) => (int)(((argb >> 16) & 0xFF) + ((argb >> 8) & 0xFF) + (argb & 0xFF)) / 3;
    static int Differences(PixelImage a, PixelImage b, PixelRect area)
    {
        var n = 0;
        for (var y = area.Y; y < area.Bottom; y++)
            for (var x = area.X; x < area.Right; x++)
                if (a.GetArgb(x, y) != b.GetArgb(x, y)) n++;
        return n;
    }

    var lens = Grab("04-overlay-lens");
    Check(lens.GetArgb(700, 400) == desktop.GetArgb(700, 400), "the lens shows the pointer's own pixel at the pointer, undimmed");
    // Medium lens: 140 across, so its ring passes 70 px right of the pointer.
    var ring = Enumerable.Range(768, 5).Max(x => Brightness(lens.GetArgb(x, 400)));
    Check(ring > 225, $"the lens has a ring in the chosen colour (brightest {ring})");
    Check(Brightness(lens.GetArgb(200, 400)) > 200, "the crosshair runs across the screen");

    // White crosshair through the lens: 30 px right of the pointer, on its row.
    var through = Enumerable.Range(399, 3).Max(y => Brightness(lens.GetArgb(730, y)));
    look.CrosshairInMagnifier = false;
    var plainLens = Grab();
    Check(through > 225 && Differences(lens, plainLens, new PixelRect(640, 340, 120, 120)) > 100,
        "the crosshair carries on through the lens, and can be turned off");
    look.CrosshairInMagnifier = true;

    look.Magnifier = MagnifierStyle.Off;
    var off = Grab();
    Check(Differences(lens, off, new PixelRect(640, 340, 120, 120)) > 2000, "turning the magnifier off takes the lens away");

    look.Magnifier = MagnifierStyle.Beside;
    look.MagnifierShape = MagnifierShape.Square;
    var beside = Grab("05-overlay-beside-square");
    Check(Differences(beside, off, new PixelRect(720, 420, 120, 120)) > 2000, "beside the pointer: the magnifier sits below-right");
    Check(Differences(beside, off, new PixelRect(600, 300, 80, 80)) < 50, "beside the pointer: nothing covers the page above-left");

    look.Magnifier = MagnifierStyle.Lens;
    look.Crosshair = CrosshairStyle.Short;
    var shortCross = Grab();
    Check(Brightness(shortCross.GetArgb(200, 400)) < 200 && Brightness(shortCross.GetArgb(700 - 70 - 10, 400)) > 200,
        "a short crosshair stops near the lens");
    look.Crosshair = CrosshairStyle.Off;
    var noCross = Grab();
    Check(Brightness(noCross.GetArgb(700 - 70 - 10, 400)) < 200, "the crosshair can be turned off");

    look.ShowPositionTags = false;
    var noTags = Grab();
    Check(Differences(noCross, noTags, new PixelRect(0, 380, 60, 40)) > 100, "position tags show Y at the left edge");
    Check(Differences(noCross, noTags, new PixelRect(670, 860, 60, 40)) > 100, "position tags show X at the bottom edge");

    look.Crosshair = CrosshairStyle.Full;
    look.ShowPositionTags = true;
    look.OverlayColour = OverlayColour.Theme;
    look.Magnifier = MagnifierStyle.Lens;
    look.MagnifierShape = MagnifierShape.Round;
    session.MoveCursor(1160, 290); // an edge of the dashboard's chart
    app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    Grab("04b-overlay-lens-dark");
    app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    look.MagnifierSize = MagnifierSize.Large;
    session.MoveCursor(1560, 880); // the corner: the label flips above the lens
    Grab("06-overlay-lens-corner");
    win.Close();
}

// ---- Screen mapping (macOS points vs pixels) ----

// ---- Preview ----
var capture = desktop.Crop(new PixelRect(180, 120, 760, 520));
var preview = new PreviewWindow(host, capture, null, windows[0], new PixelPoint(800, 450));
preview.Show();
Shot("04-preview", preview);
preview.Close();

// ---- Editor ----
var editor = host.OpenEditor(capture);
editor.Width = 1300;
editor.Height = 820;
Pump(600);
Shot("05-editor-empty", editor);

var doc = (EditorDocument)typeof(EditorWindow).GetField("_doc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;
var canvas = (EditorCanvas)typeof(EditorWindow).GetField("_canvas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;
var red = Color.Parse("#E5243B");
doc.Add(new LineAnnotation { Kind = LineKind.Arrow, Start = new Point(560, 420), End = new Point(380, 300), Color = red, StrokeWidth = 5 });
doc.Add(new RectAnnotation { Kind = RectKind.Rectangle, A = new Point(40, 90), B = new Point(330, 170), Color = red, StrokeWidth = 4 });
doc.Add(new RectAnnotation { Kind = RectKind.Ellipse, A = new Point(400, 200), B = new Point(560, 260), Color = Color.Parse("#22C55E"), StrokeWidth = 4 });
doc.Add(new RectAnnotation { Kind = RectKind.Highlight, A = new Point(40, 200), B = new Point(360, 228), Color = Color.Parse("#FFE14D") });
doc.Add(new RectAnnotation { Kind = RectKind.Pixelate, A = new Point(40, 250), B = new Point(330, 290), Strength = 10 });
doc.Add(new RectAnnotation { Kind = RectKind.Blur, A = new Point(40, 300), B = new Point(330, 340), Strength = 8 });
doc.Add(new TextAnnotation { Position = new Point(380, 420), Text = "Click here first", FontSize = 26, Color = red });
doc.Add(new CalloutAnnotation { A = new Point(470, 40), B = new Point(720, 120), Tail = new Point(420, 160), Text = "This total is wrong — should be 1,240", FontSize = 17, Color = Color.Parse("#3B82F6"), StrokeWidth = 3 });
doc.Add(new StepAnnotation { Center = new Point(30, 80), Number = 1, Color = Color.Parse("#3B82F6") });
doc.Add(new StepAnnotation { Center = new Point(380, 190), Number = 2, Color = Color.Parse("#3B82F6") });
doc.Add(new PenAnnotation { Color = Color.Parse("#8B5CF6"), StrokeWidth = 4 });
var pen = (PenAnnotation)doc.Annotations[^1];
for (var t = 0.0; t < Math.PI * 2; t += 0.15) pen.Points.Add(new Point(640 + Math.Cos(t) * 60, 330 + Math.Sin(t) * 30 + t * 4));
doc.Add(new RectAnnotation { Kind = RectKind.Magnify, A = new Point(590, 400), B = new Point(740, 500), Color = Color.Parse("#1F2937"), StrokeWidth = 4, CornerRadius = 10 });
doc.NotifyChanged();
Shot("06-editor-markup", editor);
Check(doc.Annotations.Count == 12 && doc.CanUndo, "markup added, undo available");

canvas.Select(doc.Annotations[7]);
Shot("07-editor-callout-selected", editor);

doc.Undo();
Check(doc.Annotations.Count == 11, "undo removes the last change");
doc.Redo();
Check(doc.Annotations.Count == 12, "redo puts it back");

doc.Add(new RectAnnotation { Kind = RectKind.Spotlight, A = new Point(380, 400), B = new Point(600, 450) });
canvas.Select(null);
Shot("08-editor-spotlight", editor);

var flat = doc.Flatten();
File.WriteAllBytes(Path.Combine(output, "09-export.png"), ImageIO.Encode(flat, ImageFormat.Png));
Check(flat.Width == capture.Width && flat.Height == capture.Height, "export keeps the picture's size");

doc.SetFrame(new FrameSettings(Border: 0, Padding: 0, CornerRadius: 12, Shadow: true));
var framed = doc.Flatten();
File.WriteAllBytes(Path.Combine(output, "10-export-framed.png"), ImageIO.Encode(framed, ImageFormat.Png));
Check(framed.Width > capture.Width, "the frame adds room for its shadow");

doc.Crop(new PixelRect(20, 20, 400, 300));
Check(doc.Width == 400 && doc.Height == 300, "crop");
doc.Undo();
Check(doc.Width == capture.Width, "crop undone");

// AI, when the models are present.
var ai = host.Ai;
foreach (var f in Enum.GetValues<Snipium.Core.Ai.AiFeature>()) Console.WriteLine($"  AI {f}: {ai.UnavailableReason(f) ?? "ready"}");
if (ai.UnavailableReason(Snipium.Core.Ai.AiFeature.TextRecognition) is null)
{
    var redact = typeof(EditorWindow).GetMethod("RedactAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, Type.EmptyTypes)!;
    var before = doc.Annotations.Count;
    WaitTask((Task)redact.Invoke(editor, null)!);
    var hidden = doc.Annotations.Count - before;
    Check(hidden >= 2, $"Hide personal info hid the email and phone number ({hidden} areas)");
    Shot("11-editor-redacted", editor);
}
if (ai.UnavailableReason(Snipium.Core.Ai.AiFeature.ObjectEraser) is null)
{
    var mask = new byte[doc.Width * doc.Height];
    for (var y = 380; y < 470; y++) for (var x = 590; x < 740; x++) mask[y * doc.Width + x] = 255;
    var erased = ai.EraseAsync(doc.Base, mask);
    WaitTask(erased, 120);
    File.WriteAllBytes(Path.Combine(output, "12-ai-erase.png"), ImageIO.Encode(erased.Result, ImageFormat.Png));
}

// Hide personal info asks what to look for.
var hideButton = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<Button>().FirstOrDefault(b => b.Flyout is not null && Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(b).OfType<TextBlock>().Any(t => t.Text == "Hide personal info…"));
Check(hideButton is not null, "Hide personal info opens a chooser");
if (hideButton?.Flyout is { } chooser)
{
    chooser.ShowAt(hideButton);
    Shot("11b-editor-hide-chooser", editor);
    chooser.Hide();
}

// The colour picker: Photoshop-style square, hue strip and fields; one undo step per visit.
{
    var editorCanvas = (EditorCanvas)typeof(EditorWindow).GetField("_canvas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(editor)!;
    var target = doc.Annotations.First(a => a is LineAnnotation);
    var targetIndex = doc.Annotations.IndexOf(target);
    editorCanvas.Select(target);
    Pump(200);
    var before = target.Color;
    var open = typeof(EditorWindow).GetMethod("OpenColorPicker", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var anchor = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<Button>().Last(b => b.Classes.Contains("swatch")).Parent!;
    var setColor = typeof(EditorWindow).GetMethod("SetColor", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    open.Invoke(editor, [anchor, before, new Action<Color>(c => setColor.Invoke(editor, [c, null]))]);
    Pump(300);
    var chooserView = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<ColorChooser>().FirstOrDefault();
    Check(chooserView is not null, "the colour picker opens beside the panel");
    if (chooserView is not null)
    {
        Shot("16-editor-color-picker", editor);
        chooserView.SetHue(210);
        chooserView.SetSaturationValue(0.8, 0.9);
        Pump(100);
        var picked = chooserView.Color;
        Check(target.Color == picked && picked != before, $"dragging in the picker recolours the arrow live ({ColorChooser.Hex(picked)})");
        Check(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<ColorChooser>().Any(), "the picker stays open while you pick");
        var hexBox = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(chooserView).OfType<TextBox>().FirstOrDefault(t => t.MaxLength == 7);
        Check(hexBox?.Text == ColorChooser.Hex(picked)[1..], $"hex field follows the colour ({hexBox?.Text})");
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Shot("16b-editor-color-picker-dark", editor);
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        foreach (var popup in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<Avalonia.Controls.Primitives.Popup>()) popup.IsOpen = false;
        Pump(200);
        doc.Undo();
        Check(doc.Annotations[targetIndex].Color == before, "one undo puts the colour back, however much you dragged");
    }
    editorCanvas.Select(null);
    Pump(100);
    var frameBox = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<CheckBox>().Where(c => c.Parent is Grid && c.Content is "Shadow" or "Rounded" or "Border" or "Padding").TakeLast(4).ToList();
    if (frameBox.Count == 4)
    {
        var x = frameBox.Select(c => Math.Round(c.TranslatePoint(new Point(0, 0), editor)!.Value.X)).ToList();
        Check(x[0] == x[2] && x[1] == x[3] && x[1] > x[0], $"frame options line up in two columns ({string.Join(", ", x)})");
    }
    else Check(false, $"frame options found ({frameBox.Count})");
}

// Dark theme editor.
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
typeof(EditorWindow).GetMethod("SetTool", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)!.Invoke(editor, [EditorTool.Text]);
Shot("13-editor-dark-text-tool", editor);
// Typing in a speech bubble in dark mode: the text is the bubble's, not the theme's.
var callout = doc.Annotations.OfType<CalloutAnnotation>().First();
typeof(EditorWindow).GetMethod("BeginTextEdit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(editor, [callout]);
Pump(300);
var editBox = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor).OfType<TextBox>().FirstOrDefault(t => t.Text == callout.Text);
Check(editBox?.Foreground is ISolidColorBrush { Color: var ink } && ink == Colors.Black, "bubble text is typed in black on its white fill, in dark mode too");
Shot("14-editor-dark-bubble-typing", editor);
typeof(EditorWindow).GetMethod("CommitTextEdit", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(editor, null);

// A short window: the tools wrap into a second column instead of scrolling under a bar.
editor.Height = 560;
Shot("15-editor-short-window", editor);
editor.Height = 820;
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
editor.Close();

// ---- Settings ----
var settings = new SettingsWindow(host) { Width = 860, Height = 680 };
settings.Show();
for (var i = 0; i < 8; i++)
{
    settings.SelectPage(i);
    Shot($"20-settings-{i}", settings);
}
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
settings.SelectPage(2);
Shot("28-settings-shortcuts-dark", settings);
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

// Changes wait for Save; Discard puts them back.
var sField = typeof(SettingsWindow).GetField("_s", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
var saveButton = (Button)typeof(SettingsWindow).GetField("_save", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(settings)!;
var setHotkey = typeof(SettingsWindow).GetMethod("SetHotkey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
var saveBar = (Border)typeof(SettingsWindow).GetField("_saveBar", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(settings)!;
Check(!saveBar.IsVisible, "no save bar while nothing has changed");
var liveBefore = host.Settings.Hotkeys[Snipium.Core.Hotkeys.CaptureAction.Region];
setHotkey.Invoke(settings, [Snipium.Core.Hotkeys.CaptureAction.Region, ""]);
Pump(200);
Check(saveButton.IsEnabled && saveBar.IsVisible && host.Settings.Hotkeys[Snipium.Core.Hotkeys.CaptureAction.Region] == liveBefore, "a cleared shortcut waits for Save, and the save bar appears");
Shot("29-settings-unsaved", settings);
settings.Discard();
Check(!saveButton.IsEnabled && !saveBar.IsVisible && ((AppSettings)sField.GetValue(settings)!).Hotkeys[Snipium.Core.Hotkeys.CaptureAction.Region] == liveBefore, "Discard brings the shortcut back and hides the save bar");
((AppSettings)sField.GetValue(settings)!).DelaySeconds = 7;
settings.Save();
Check(host.Settings.DelaySeconds == 7 && !saveButton.IsVisible && saveBar.IsVisible, "Save applies the change and says so briefly");
Shot("29b-settings-saved", settings);
Pump(2800);
Check(!saveBar.IsVisible, "the saved note goes away by itself");
// The magnifier section: a live preview that follows the choices.
{
    settings.SelectPage(1);
    Pump(300);
    var lookPreview = settings.GetVisualDescendants().OfType<OverlayPreview>().FirstOrDefault();
    Check(lookPreview is not null, "Settings has a live preview of the magnifier");
    if (lookPreview is not null)
    {
        lookPreview.BringIntoView();
        Shot("29c-settings-magnifier", settings);
        PixelImage Render()
        {
            Pump(200);
            var target = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(OverlayPreview.PreviewWidth, OverlayPreview.PreviewHeight));
            target.Render(lookPreview);
            return ImageIO.FromBitmap(target);
        }
        var before = Render();
        var combo = settings.GetVisualDescendants().OfType<ComboBox>()
            .First(c => c.ItemsSource is IEnumerable<string> items && items.Contains("On the pointer"));
        combo.SelectedIndex = 0;
        var after = Render();
        var changed = 0;
        for (var i = 0; i < before.Pixels.Length; i += 4) if (before.Pixels[i] != after.Pixels[i]) changed++;
        Check(changed > 1000, "choosing 'On the pointer' redraws the preview");
        Check(((AppSettings)sField.GetValue(settings)!).Magnifier == MagnifierStyle.Lens, "the choice is kept for saving");
        settings.Discard();
    }
}
settings.Close();

// ---- History ----
host.History.Add(ImageIO.Encode(capture, ImageFormat.Png), capture.Width, capture.Height, "Quarterly report — Notes", 50);
host.History.Add(ImageIO.Encode(desktop, ImageFormat.Png), desktop.Width, desktop.Height, null, 50);
var history = new HistoryWindow(host);
history.Show();
Shot("30-history", history);
history.Close();

// ---- Tray menu icons ----
foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
{
    app.RequestedThemeVariant = theme;
    Pump(100);
    var tray = new TrayController(host);
    var menuIcon = typeof(TrayController).GetMethod("MenuIcon", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var strip = new SKBitmap(72 * 6, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
    using (var sc = new SKCanvas(strip))
    {
        sc.Clear(theme == Avalonia.Styling.ThemeVariant.Dark ? new SKColor(0x2B, 0x2B, 0x2B) : SKColors.White);
        var i = 0;
        foreach (var sym in new[] { FluentIcons.Common.Symbol.SelectObject, FluentIcons.Common.Symbol.Window, FluentIcons.Common.Symbol.FullScreenMaximize, FluentIcons.Common.Symbol.ScanType, FluentIcons.Common.Symbol.Settings, FluentIcons.Common.Symbol.Power })
        {
            var bmp = (Avalonia.Media.Imaging.Bitmap?)menuIcon.Invoke(tray, [sym]);
            Check(bmp is { PixelSize.Width: 64 }, $"tray menu icon {sym} ({theme})");
            if (bmp is null) continue;
            using var ms = new MemoryStream();
#pragma warning disable CS0618
            bmp.Save(ms);
#pragma warning restore CS0618
            using var decoded = SKBitmap.Decode(ms.ToArray());
            var inked = 0;
            for (var y = 0; y < 64; y++) for (var x = 0; x < 64; x++) if (decoded.GetPixel(x, y).Alpha > 64) inked++;
            Check(inked > 20, $"  icon has ink ({inked} px)");
            sc.DrawBitmap(decoded, i++ * 72, 0);
        }
    }
    using (var f = File.Create(Path.Combine(output, $"32-tray-icons-{theme}.png"))) strip.Encode(f, SKEncodedImageFormat.Png, 100);

    // The menu as Windows shows it: Avalonia draws the tray menu itself, from these items.
    var build = typeof(TrayController).GetMethod("BuildMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var native = (NativeMenu)build.Invoke(tray, null)!;
    var menu = new StackPanel { Width = 340 };
    foreach (var item in native.Items)
    {
        if (item is NativeMenuItem m)
        {
            var img = new Image { Source = m.Icon, Width = 16, Height = 16 };
            RenderOptions.SetBitmapInterpolationMode(img, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
            menu.Children.Add(new MenuItem { Header = m.Header, Icon = img, InputGesture = m.Gesture });
        }
        else menu.Children.Add(new Separator());
    }
    var menuWin = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = new Border { Padding = new Thickness(4), Child = menu } };
    menuWin.Show();
    Shot($"33-tray-menu-{theme}", menuWin);
    menuWin.Close();
}
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

// ---- Toast ----
var toast = new ToastWindow("Saved", @"C:\Users\you\Downloads\Snipium 2026-12-20 14.03.12.png", [("Show in folder", () => { }), ("Open", () => { })], TimeSpan.FromSeconds(30));
toast.Show();
Shot("31-toast", toast);
toast.Close();

// ---- Check for updates, against a made-up feed ----
foreach (var dark in new[] { false, true })
{
    app.RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
    var theme = dark ? "dark" : "light";
    var packages = Directory.CreateDirectory(Path.Combine(work, $"packages-{theme}")).FullName;
    var feed = new FakeFeed();
    var updater = new Updater(() => new Velopack.UpdateManager(feed, null, new Velopack.Locators.TestVelopackLocator("Snipium", "0.2.2", packages)));
    updater.Start(automatic: false);
    var restarts = 0;
    var win = new UpdateWindow(updater, () => restarts++);
    string Texts() => string.Join(" | ", win.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
    Button? Named(string text) => win.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.IsEffectivelyVisible && Equals(b.Content, text));
    void Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) Pump(50); }

    _ = updater.CheckNowAsync();
    win.Show();
    Pump(100);
    Shot($"34-update-checking-{theme}", win);
    var closeAt = Named("Close")!.TranslatePoint(default, win);
    Check(Texts().Contains("Checking for updates") && win.GetVisualDescendants().OfType<ProgressBar>().Single().IsEffectivelyVisible, $"update window says it's checking ({theme})");

    feed.Answer.SetResult(null);
    Until(() => updater.State != UpdateState.Checking);
    Shot($"35-update-latest-{theme}", win);
    Check(Texts().Contains("You have the latest version") && Named("Install and restart") is null, $"update window says this is the latest version ({theme})");

    feed.Answer = new();
    feed.Answer.SetException(new HttpRequestException("offline"));
    _ = updater.CheckNowAsync();
    Until(() => updater.State == UpdateState.CheckFailed);
    Shot($"36-update-failed-{theme}", win);
    Check(Texts().Contains("Couldn't check for updates") && Named("Try again") is not null, $"update window says the check failed ({theme})");

    feed.Answer = new();
    feed.Answer.SetResult("9.9.9");
    Named("Try again")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Until(() => updater.Progress == 40);
    Shot($"37-update-downloading-{theme}", win);
    Check(updater.State == UpdateState.Downloading && Texts().Contains("Downloading Snipium 9.9.9") && win.GetVisualDescendants().OfType<ProgressBar>().Single().Value == 40,
        $"trying again finds the update and shows its download ({theme}, {updater.State} {updater.Progress})");

    feed.Finish.SetException(new HttpRequestException("cut off"));
    Until(() => updater.State == UpdateState.DownloadFailed);
    Check(Texts().Contains("Couldn't download Snipium 9.9.9"), $"update window says the download failed, not the check ({theme})");

    feed.Finish = new();
    feed.Finish.SetResult();
    _ = updater.CheckNowAsync();
    Until(() => updater.State is UpdateState.Ready or UpdateState.DownloadFailed);
    Shot($"38-update-ready-{theme}", win);
    Check(updater.ReadyVersion == "9.9.9" && Texts().Contains("Snipium 9.9.9 is ready to install"), $"update window offers the downloaded update ({theme}, {updater.State})");
    Named("Install and restart")?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Check(restarts == 1, $"its button restarts into the update ({theme})");
    Check(Named("Close")!.TranslatePoint(default, win) == closeAt, $"Close stays in the same place throughout ({theme})");
    win.Close();
}
app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;

// ---- Running as administrator: the restart from the note at start-up, and what Settings says ----
{
    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
    // As it arrives through the task: the restart's own argument plus --tray, sent between copies.
    var sent = CommandLine.Parse([.. CommandLine.Parse([CommandLine.ConfirmAdministratorArgument, "--tray"]).ToArgs()]);
    Check(sent is { ConfirmAdministrator: true, Tray: true, Settings: false }, "the request to confirm administrator survives being passed between copies");

    foreach (var (isAdministrator, wanted, says) in new[]
             { (true, true, "Snipium is running as administrator now. For"), (true, false, "Snipium is still running as administrator, until it next starts. For"), (false, true, "Not in effect yet. For"), (false, false, "For") })
    {
        var other = new AppHost(app, null, new AdministratorPlatform(isAdministrator));
        other.Settings.RunAsAdministrator = wanted;
        var page = new SettingsWindow(other) { Width = 860, Height = 900 };
        page.Show();
        Pump();
        var text = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").FirstOrDefault(t => t.Contains("For when Esc", StringComparison.Ordinal));
        Check(text?.StartsWith(says, StringComparison.Ordinal) == true, $"Settings describes administrator correctly (is {isAdministrator}, wanted {wanted})");
        if (isAdministrator && wanted)
        {
            page.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text).BringIntoView();
            Shot("39-settings-administrator", page);
        }
        page.Close();
        if (!wanted) continue;

        typeof(AppHost).GetMethod("Handle", flags)!.Invoke(other, [sent with { Tray = false }, false]);
        Pump();
        var notes = (List<ToastWindow>)typeof(ToastService).GetField("_open", flags)!.GetValue(other.Toasts)!;
        var opened = typeof(AppHost).GetField("_settingsWindow", flags)!.GetValue(other);
        Check(notes.Count == (isAdministrator ? 1 : 0) && opened is null, $"the restart confirms only when it worked, without opening Settings (is {isAdministrator})");
        if (notes.Count == 1)
        {
            Shot("39-administrator-note", notes[0]);
            notes[0].Close();
        }
    }
}

// ---- Shutter sound (the built-in recording) ----
{
    var wav = Snipium.Core.Platform.ShutterSound.Wav;
    File.WriteAllBytes(Path.Combine(output, "40-shutter.wav"), wav);
    var peak = 0;
    for (var i = 44; i + 1 < wav.Length; i += 2) peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i)));
    var ms = (wav.Length - 44) / 2 * 1000 / 44100;
    Check(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) && ms is > 250 and < 500 && peak is > 20000 and < 24000,
        $"shutter sound is the recorded press, {ms} ms, not clipped (peak {peak})");

    // Windows: the copy with a silent lead-in, for a headset that's still waking up.
    if (OperatingSystem.IsWindows() && Type.GetType("Snipium.Platform.Windows.ShutterPlayer, Snipium.Platform.Windows") is { } player)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var (pcm, rate) = ((byte[], int))player.GetMethod("ReadPcm", flags)!.Invoke(null, [wav])!;
        var lead = (byte[])player.GetMethod("MakeWav", flags)!.Invoke(null, [pcm, rate, 300])!;
        File.WriteAllBytes(Path.Combine(output, "41-shutter-lead-in.wav"), lead);
        var silent = rate * 300 / 1000 * 2;
        Check(rate == 44100 && pcm.Length == wav.Length - 44
              && lead.Length == 44 + silent + pcm.Length
              && lead.AsSpan(44, silent).IndexOfAnyExcept((byte)0) < 0
              && lead.AsSpan(44 + silent).SequenceEqual(pcm)
              && lead.AsSpan(0, 44).SequenceEqual(((byte[])player.GetMethod("MakeWav", flags)!.Invoke(null, [pcm, rate, 300])!).AsSpan(0, 44)),
            "shutter with a 300 ms lead-in is the same sound after 300 ms of silence");
    }
}

Console.WriteLine(failures.Count == 0 ? "ALL PASSED" : $"{failures.Count} FAILED");
try { Directory.Delete(work, true); } catch (IOException) { }
return failures.Count == 0 ? 0 : 1;

// A made-up desktop: wallpaper, a notes window with personal details, a toolbar.
static PixelImage FakeDesktop(int w, int h)
{
    using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
    using var c = new SKCanvas(bmp);
    using (var bg = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), [new SKColor(0x1E, 0x3A, 0x5F), new SKColor(0x6D, 0x28, 0x6E)], SKShaderTileMode.Clamp) })
    {
        c.DrawRect(0, 0, w, h, bg);
    }
    using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
    using var title = new SKPaint { Color = new SKColor(0xF1, 0xF3, 0xF5) };
    using var ink = new SKPaint { Color = new SKColor(0x22, 0x22, 0x22), IsAntialias = true };
    using var blue = new SKPaint { Color = new SKColor(0x25, 0x63, 0xEB), IsAntialias = true };
    using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI"), 22);
    using var big = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 30);
    c.DrawRoundRect(180, 120, 760, 520, 8, 8, white);
    c.DrawRect(180, 120, 760, 40, title);
    c.DrawText("Quarterly report — Notes", 200, 148, font, ink);
    c.DrawText("Q4 summary", 220, 210, big, ink);
    c.DrawText("Contact: jordan.smith@example.com", 220, 260, font, ink);
    c.DrawText("Phone: +1 (555) 013-2748", 220, 300, font, ink);
    c.DrawText("Server: 192.168.20.14", 220, 340, font, ink);
    c.DrawText("Revenue  $1,204,330   Costs  $830,120", 220, 400, font, ink);
    c.DrawText("Total   $374,210", 220, 440, big, ink);
    c.DrawRoundRect(740, 560, 160, 48, 8, 8, blue);
    c.DrawText("Approve", 775, 592, font, white);
    for (var i = 0; i < 6; i++) c.DrawRoundRect(1060 + i * 70, 820, 52, 52, 10, 10, new SKPaint { Color = new SKColor((byte)(60 + i * 30), 120, 200) });
    var image = new PixelImage(w, h);
    System.Runtime.InteropServices.Marshal.Copy(bmp.GetPixels(), image.Pixels, 0, image.Pixels.Length);
    return image;
}

/// <summary>The do-nothing platform, with or without administrator rights.</summary>
sealed class AdministratorPlatform(bool isAdministrator) : IPlatform, IOsIntegration
{
    private readonly NullPlatform _rest = new();
    public string Name => _rest.Name;
    public IScreenCapture Capture => _rest;
    public IGlobalHotkeys Hotkeys => _rest;
    public IWindowLocator Windows => _rest;
    public IOsIntegration Integration => this;
    public bool? IsAdministrator => isAdministrator;
    public bool StartsWithOs => false;
    public void SetStartWithOs(bool enabled, string executable) { }
    public bool? OsPrintScreenDisabled => null;
    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message) { message = null; return false; }
    public void RevealInFileManager(string path) { }
    public void Dispose() => _rest.Dispose();
}

/// <summary>An update feed that answers when told to.</summary>
sealed class FakeFeed : Velopack.Sources.IUpdateSource
{
    private static readonly byte[] Package = Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();

    /// <summary>The version on offer; null for none.</summary>
    public TaskCompletionSource<string?> Answer = new();
    public TaskCompletionSource Finish = new();

    public async Task<Velopack.VelopackAssetFeed> GetReleaseFeed(Velopack.Logging.IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, Velopack.VelopackAsset? latestLocalRelease = null)
    {
        var version = await Answer.Task ?? "0.2.2";
        return new Velopack.VelopackAssetFeed
        {
            Assets =
            [
                new Velopack.VelopackAsset
                {
                    PackageId = "Snipium", Version = Velopack.SemanticVersion.Parse(version), Type = Velopack.VelopackAssetType.Full,
                    FileName = $"Snipium-{version}-full.nupkg", Size = Package.Length,
                    SHA1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Package)),
                    SHA256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Package)),
                },
            ],
        };
    }

    public async Task DownloadReleaseEntry(Velopack.Logging.IVelopackLogger logger, Velopack.VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        progress(40);
        await Finish.Task;
        await File.WriteAllBytesAsync(localFile, Package, cancelToken);
    }
}
