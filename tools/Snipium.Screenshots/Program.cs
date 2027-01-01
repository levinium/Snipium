using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Snipium.App;
using Snipium.App.Capture;
using Snipium.App.Editor;
using Snipium.App.Services;
using Snipium.App.Views;
using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Core.Settings;
using Snipium.Core.Storage;
using PixelRect = Snipium.Core.Imaging.PixelRect;

// Draws the README's screenshots from the real windows, headlessly: a made-up desktop and a
// made-up booking page with made-up personal details, nothing from this computer.
// Usage: dotnet run --project tools/Snipium.Screenshots -- docs/screenshots
var output = Path.GetFullPath(args.Length > 0 ? args[0] : "docs/screenshots");
Directory.CreateDirectory(output);
var work = Path.Combine(Path.GetTempPath(), "snipium-screenshots-" + Environment.ProcessId);
Directory.CreateDirectory(work);
AppPaths.RootOverride = Path.Combine(work, "appdata");

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .WithInterFont()
    .SetupWithoutStarting();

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

void WaitTask(Task task, int seconds = 120)
{
    var until = DateTime.UtcNow.AddSeconds(seconds);
    while (!task.IsCompleted && DateTime.UtcNow < until)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(10);
    }
    task.GetAwaiter().GetResult();
}

PixelImage Frame(TopLevel window)
{
    Pump(500);
    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing rendered.");
    return ImageIO.FromBitmap(frame);
}

void Save(string name, PixelImage image)
{
    File.WriteAllBytes(Path.Combine(output, name + ".png"), ImageIO.Encode(image, ImageFormat.Png));
    Console.WriteLine("  " + name + ".png");
}

void Shot(string name, TopLevel window) => Save(name, Frame(window));

T Field<T>(object owner, string name) =>
    (T)owner.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(owner)!;

object? Call(object owner, string name, params object?[] args) =>
    owner.GetType().GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
        .First(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(owner, args);

var app = (App)Application.Current!;
var host = new AppHost(app, null, new ShowcasePlatform());
app.Host = host;
// Dark by default; one shot shows the light theme.
app.RequestedThemeVariant = ThemeVariant.Dark;

// ---- The README's opening pair: dragging out an article, then the same article marked up ----
{
    const int PageW = 780, PageH = 470, Bar = 36;
    // A thin edge of wallpaper round the window.
    const int Left = 32, Top = 28, Right = 32, Bottom = 28;
    var deskW = Left + PageW + Right;
    var deskH = Top + Bar + PageH + Bottom;
    var winRect = new PixelRect(Left, Top, PageW, Bar + PageH);
    var pageRect = new PixelRect(Left, Top + Bar, PageW, PageH);
    var article = new ArticlePage();
    var deskWin = new Window { Width = deskW, Height = deskH, Content = Desktop.Small(article, "Field notes — Snipium blog", winRect, deskW, deskH) };
    deskWin.Show();
    var smallDesk = Frame(deskWin);
    Rect Spot(string name)
    {
        var c = article.Spots[name];
        return new Rect(c.TranslatePoint(new Point(0, 0), deskWin)!.Value - new Point(pageRect.X, pageRect.Y), c.Bounds.Size);
    }
    var key = Spot("key");
    var bar = Spot("bar");
    var chart = Spot("chart");
    deskWin.Close();
    var articleShot = smallDesk.Crop(pageRect);

    var snap = new DesktopSnapshot(smallDesk, new PixelRect(0, 0, deskW, deskH),
        [new ScreenInfo("Display 1", new PixelRect(0, 0, deskW, deskH), new PixelRect(0, 0, deskW, deskH), 1, true)]);
    using (var session = new OverlaySession(snap, [new(2, "Field notes", "browser", winRect)], OverlayPurpose.Image))
    {
        var view = new OverlayView(session, host.Settings, new PixelPoint(0, 0), 1);
        var win = new Window { Width = deskW, Height = deskH, Content = view };
        win.Show();
        // Mid-drag, the pointer on the top corner of the tall bar: the lens has an edge to show.
        session.MoveCursor(pageRect.X + 20, pageRect.Y + 18);
        session.BeginDrag();
        session.MoveCursor(pageRect.X + (int)bar.Right - 1, pageRect.Y + (int)bar.Y);
        Shot("select", win);
        session.EndDrag();
        win.Close();
    }

    // The editor just big enough for the picture at 100%.
    var heroEditor = host.OpenEditor(articleShot);
    heroEditor.Width = 45 + PageW + 100 + 263;
    heroEditor.Height = 46 + PageH + 80 + 28;
    Pump(600);
    var heroDoc = Field<EditorDocument>(heroEditor, "_doc");
    var heroCanvas = Field<EditorCanvas>(heroEditor, "_canvas");
    heroCanvas.Fit();
    var heroRed = Color.Parse("#EF4444");
    var heroBlue = Color.Parse("#3B82F6");
    heroDoc.Add(new RectAnnotation { Kind = RectKind.Rectangle, A = new Point(key.X - 8, key.Y - 6), B = new Point(key.Right + 8, key.Bottom + 6), Color = heroRed, StrokeWidth = 3, CornerRadius = 8 });
    heroDoc.Add(new CalloutAnnotation
    {
        A = new Point(key.X + 70, key.Bottom + 34),
        B = new Point(key.X + 300, key.Bottom + 80),
        Tail = new Point(key.X + 110, key.Bottom + 8),
        Text = "Can we do this too?",
        FontSize = 17,
        Color = heroBlue,
        FillColor = heroBlue,
        StrokeWidth = 3,
    });
    heroDoc.Add(new LineAnnotation { Kind = LineKind.Arrow, Start = new Point(bar.X - 20, chart.Bottom + 34), End = new Point(bar.X + 2, bar.Y + 10), Color = heroRed, StrokeWidth = 5 });
    heroDoc.Add(new TextAnnotation { Position = new Point(bar.X - 246, chart.Bottom + 22), Text = "Doubled since January", FontSize = 18, Color = heroRed, Background = TextBackground.Box });
    heroDoc.NotifyChanged();
    Call(heroEditor, "SetTool", EditorTool.Select);
    heroCanvas.Select(null);
    Shot("editor", heroEditor);
    heroEditor.Close();
}

// ---- The made-up desktop ----
const int DeskW = 1600, DeskH = 900;
var appRect = new PixelRect(220, 130, 1000, 540);
// What gets captured: the page, without the window's title bar (36 px).
var shotRect = new PixelRect(appRect.X, appRect.Y + 36, appRect.Width, appRect.Height - 36);
var page = new BookingPage();
var desktopWindow = new Window
{
    Width = DeskW,
    Height = DeskH,
    Content = Desktop.Build(page, appRect),
};
desktopWindow.Show();
var desktop = Frame(desktopWindow);
// Where each spot is in the captured picture.
Rect PageRect(Control c) => new(c.TranslatePoint(new Point(0, 0), desktopWindow)!.Value - new Point(shotRect.X, shotRect.Y), c.Bounds.Size);
var spots = page.Spots.ToDictionary(kv => kv.Key, kv => PageRect(kv.Value));
desktopWindow.Close();
var capture = desktop.Crop(shotRect);

var windows = new List<WindowInfo> { new(1, "Northwind Travel — Checkout", "travel", appRect) };

// ---- The preview in the corner ----
{
    var preview = new PreviewWindow(host, capture, null, windows[0], new PixelPoint(DeskW - 200, DeskH - 200));
    preview.Show();
    var card = Frame(preview);
    preview.Close();
    var region = new PixelRect(DeskW - 820, DeskH - 560, 820, 560);
    Save("preview", Composite(desktop.Crop(region), card, 820 - card.Width - 24, 560 - card.Height - 48 - 16));
}

// ---- The editor, marked up ----
var editor = host.OpenEditor(capture);
editor.Width = 1600; // the same shape as the drag shot beside it
editor.Height = 900;
Pump(600);
var doc = Field<EditorDocument>(editor, "_doc");
var canvas = Field<EditorCanvas>(editor, "_canvas");
canvas.Fit();
var red = Color.Parse("#E5243B");
var blue = Color.Parse("#3B82F6");

var email = spots["email"];
var card2 = spots["card"];
var dates = spots["dates"];
var total = spots["total"];
var confirm = spots["confirm"];
doc.Add(new StepAnnotation { Center = new Point(email.Right - 24, email.Y + email.Height / 2), Number = 1, Color = blue });
doc.Add(new StepAnnotation { Center = new Point(card2.Right - 24, card2.Y + card2.Height / 2), Number = 2, Color = blue });
doc.Add(new StepAnnotation { Center = new Point(confirm.X - 22, confirm.Y + confirm.Height / 2), Number = 3, Color = blue });
doc.Add(new RectAnnotation { Kind = RectKind.Pixelate, A = new Point(card2.X + 8, card2.Y + 7), B = new Point(card2.X + 166, card2.Bottom - 7), Strength = 8 });
doc.Add(new RectAnnotation { Kind = RectKind.Rectangle, A = new Point(confirm.X - 6, confirm.Y - 6), B = new Point(confirm.Right + 6, confirm.Bottom + 6), Color = red, StrokeWidth = 4, CornerRadius = 10 });
doc.Add(new CalloutAnnotation
{
    A = new Point(email.X + 250, email.Y - 6),
    B = new Point(email.X + 500, email.Bottom + 8),
    Tail = new Point(dates.X + 190, dates.Y + 6),
    Text = "Check these match the invite",
    FontSize = 17,
    Color = blue,
    FillColor = blue,
    StrokeWidth = 3,
});
doc.NotifyChanged();
Call(editor, "SetTool", EditorTool.Select);
canvas.Select(null);

// The full colour picker on the box round the button.
var arrow = doc.Annotations.OfType<RectAnnotation>().First(r => r.Kind == RectKind.Rectangle);
canvas.Select(arrow);
Pump(200);
var colourRow = editor.GetVisualDescendants().OfType<Button>().Last(b => b.Classes.Contains("swatch")).Parent!;
Call(editor, "OpenColorPicker", colourRow, arrow.Color, new Action<Color>(c => Call(editor, "SetColor", c, null)));
Pump(300);
if (editor.GetVisualDescendants().OfType<ColorChooser>().FirstOrDefault() is { } chooser)
{
    chooser.SetHue(352);
    chooser.SetSaturationValue(0.84, 0.9);
}
Shot("color-picker", editor);
foreach (var popup in editor.GetVisualDescendants().OfType<Popup>()) popup.IsOpen = false;
Pump(200);
doc.Undo();
canvas.Select(null);

// Dark theme, with the speech bubble picked.
app.RequestedThemeVariant = ThemeVariant.Light;
canvas.Select(doc.Annotations.OfType<CalloutAnnotation>().First());
Shot("light", editor);
canvas.Select(null);
app.RequestedThemeVariant = ThemeVariant.Dark;
editor.Close();

// ---- Hide personal info (needs the AI models in the build output) ----
if (host.Ai.UnavailableReason(Snipium.Core.Ai.AiFeature.TextRecognition) is null)
{
    var plain = host.OpenEditor(capture);
    plain.Width = 1600;
    plain.Height = 900;
    Pump(600);
    Field<EditorCanvas>(plain, "_canvas").Fit();
    WaitTask((Task)plain.GetType().GetMethod("RedactAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, Type.EmptyTypes)!.Invoke(plain, null)!);
    Pump(300);
    var hide = plain.GetVisualDescendants().OfType<Button>().First(b => b.Flyout is not null && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Hide personal info…"));
    hide.Flyout!.ShowAt(hide);
    Shot("hide-personal-info", plain);
    hide.Flyout.Hide();
    plain.Close();
}
else Console.WriteLine("  (no AI models in the build: hide-personal-info.png skipped)");

// ---- Settings ----
{
    var settings = new SettingsWindow(host) { Width = 1100, Height = 760 };
    settings.Show();
    settings.SelectPage(2);
    Shot("settings", settings);
    settings.Close();
}

// ---- The tray menu, over the corner of the desktop ----
{
    var tray = new TrayController(host);
    var native = (NativeMenu)tray.GetType().GetMethod("BuildMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(tray, null)!;
    var menu = new StackPanel { MinWidth = 300 };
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
    var menuWin = new Window
    {
        SizeToContent = SizeToContent.WidthAndHeight,
        Content = new Border { Padding = new Thickness(4), Child = menu, Background = new SolidColorBrush(Color.Parse("#2B2D31")), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.Parse("#3A3A3A")) },
    };
    menuWin.Show();
    var menuImage = Frame(menuWin);
    menuWin.Close();
    var region = new PixelRect(DeskW - 560, DeskH - menuImage.Height - 120, 560, menuImage.Height + 120);
    Save("tray-menu", Composite(desktop.Crop(region), menuImage, 560 - menuImage.Width - 40, 24));
}

Console.WriteLine("Done.");
try { Directory.Delete(work, true); } catch (IOException) { }
return 0;

// A picture over a background, with a soft drop shadow.
static PixelImage Composite(PixelImage background, PixelImage top, int x, int y, bool shadow = true)
{
    using var bg = ImageIO.ToSkia(background);
    using var fg = ImageIO.ToSkia(top);
    using var surface = SKSurface.Create(new SKImageInfo(background.Width, background.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
    var c = surface.Canvas;
    c.DrawBitmap(bg, 0, 0);
    if (shadow)
    {
        using var shade = new SKPaint { Color = new SKColor(0, 0, 0, 90), ImageFilter = SKImageFilter.CreateBlur(18, 18), IsAntialias = true };
        c.DrawRoundRect(new SKRoundRect(new SKRect(x, y + 6, x + top.Width, y + top.Height + 6), 10), shade);
    }
    c.DrawBitmap(fg, x, y);
    using var snap = surface.Snapshot();
    using var raster = SKBitmap.FromImage(snap);
    return ImageIO.FromSkia(raster);
}

/// <summary>Capture "works" and there are no OS hooks: the windows look as they do on a real system.</summary>
internal sealed class ShowcasePlatform : IPlatform, IScreenCapture, IGlobalHotkeys, IWindowLocator, IOsIntegration
{
    public string Name => "Windows";
    public IScreenCapture Capture => this;
    public IGlobalHotkeys Hotkeys => this;
    public IWindowLocator Windows => this;
    public IOsIntegration Integration => this;

    string? IScreenCapture.UnavailableReason => null;
    string? IGlobalHotkeys.UnavailableReason => null;
    public Task<DesktopSnapshot> CaptureDesktopAsync(bool includeCursor, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
    public (int X, int Y)? GetCursorPosition() => null;

#pragma warning disable CS0067
    public event EventHandler<CaptureAction>? Pressed;
#pragma warning restore CS0067
    public IReadOnlyList<HotkeyBinding> Apply(IReadOnlyList<HotkeyBinding> bindings) => [];
    public bool Suspended { get; set; }

    public bool IsSupported => true;
    public IReadOnlyList<WindowInfo> GetVisibleWindows() => [];
    public WindowInfo? GetForegroundWindow() => null;

    public bool StartsWithOs => true;
    public bool? IsAdministrator => false;
    public void SetStartWithOs(bool enabled, string executable) { }
    public bool? OsPrintScreenDisabled => true;
    public bool TrySetOsPrintScreenDisabled(bool disabled, out string? message) { message = null; return true; }
    public void RevealInFileManager(string path) { }

    public void Dispose() { }
}
