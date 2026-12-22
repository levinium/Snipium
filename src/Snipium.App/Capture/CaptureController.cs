using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Snipium.App.Editor;
using Snipium.App.Services;
using Snipium.App.Views;
using Snipium.Core.Ai;
using Snipium.Core.Hotkeys;
using Snipium.Core.Imaging;
using Snipium.Core.Platform;
using Snipium.Core.Settings;

using PixelRect = Snipium.Core.Imaging.PixelRect;

namespace Snipium.App.Capture;

/// <summary>
/// Runs a capture from start to finish: freeze the desktop, let the user pick (overlay), crop,
/// then hand the picture on as the settings say (preview, clipboard, folder, editor).
/// </summary>
internal sealed class CaptureController(AppHost host)
{
    private bool _busy;
    private PixelRect? _lastRegion;
    private Window? _screensHelper;

    private AppSettings Settings => host.Settings;

    public async Task RunAsync(CaptureAction action)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (action == CaptureAction.EditClipboard)
            {
                await host.OpenClipboardInEditorAsync();
                return;
            }

            if (host.Platform.Capture.UnavailableReason is { } why)
            {
                host.Toasts.Show("Snipium can't capture the screen", why, important: true);
                return;
            }

            if (action == CaptureAction.DelayedRegion) await CountdownAsync(Settings.DelaySeconds);
            if (Settings.PlaySound && action != CaptureAction.TextRegion) Safe(host.Platform.Integration.PrepareCaptureSound);

            var locator = host.Platform.Windows;
            var wantsWindows = action is CaptureAction.Region or CaptureAction.DelayedRegion or CaptureAction.TextRegion or CaptureAction.LastRegion
                && Settings.DetectWindows && locator.IsSupported;
            var windows = wantsWindows ? Safe(locator.GetVisibleWindows, []) : [];
            var foreground = action == CaptureAction.Window && locator.IsSupported ? Safe(locator.GetForegroundWindow, null) : null;

            var snapshot = await host.Platform.Capture.CaptureDesktopAsync(Settings.IncludeCursor);

            PixelRect area;
            WindowInfo? window = null;
            PixelImage? windowPixels = null;
            switch (action)
            {
                case CaptureAction.FullScreen:
                    area = snapshot.Bounds;
                    break;
                case CaptureAction.ActiveMonitor:
                    var cursor = host.Platform.Capture.GetCursorPosition();
                    area = cursor is { } c ? snapshot.ScreenAt(c.X, c.Y).Bounds : snapshot.Screens.First(s => s.IsPrimary).Bounds;
                    break;
                case CaptureAction.LastRegion when _lastRegion is { } last && !last.Intersect(snapshot.Bounds).IsEmpty:
                    area = last.Intersect(snapshot.Bounds);
                    break;
                case CaptureAction.Window when foreground is not null:
                    window = foreground;
                    area = foreground.Bounds.Intersect(snapshot.Bounds);
                    // The window's own pixels, even where something covers it.
                    windowPixels = Safe(() => locator.CaptureWindow(foreground), null);
                    break;
                default:
                    var purpose = action == CaptureAction.TextRegion ? OverlayPurpose.Text : OverlayPurpose.Image;
                    if (await PickAsync(snapshot, windows, purpose) is not { } picked) return;
                    if (picked.PickedColor is { } hex)
                    {
                        await host.Clipboard.SetTextAsync(hex);
                        host.Toasts.Show($"Colour {hex} copied", null);
                        return;
                    }
                    area = picked.Area;
                    window = picked.Window;
                    if (window is null) _lastRegion = area;
                    break;
            }

            if (area.IsEmpty) return;
            var image = windowPixels ?? snapshot.Image.Crop(area.Offset(-snapshot.Bounds.X, -snapshot.Bounds.Y));
            var near = new PixelPoint(area.X + area.Width / 2, area.Y + area.Height / 2);

            if (action == CaptureAction.TextRegion)
            {
                await CopyTextAsync(image, near);
                return;
            }

            await DeliverAsync(image, window, near);
        }
        catch (Exception e)
        {
            CrashLog.Write(e);
            host.Toasts.Show("The capture didn't work", e.Message, important: true);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>The overlay on every monitor; null if cancelled.</summary>
    private async Task<OverlayResult?> PickAsync(DesktopSnapshot snapshot, IReadOnlyList<WindowInfo> windows, OverlayPurpose purpose)
    {
        using var session = new OverlaySession(snapshot, windows, purpose);
        var screens = (_screensHelper ??= new Window()).Screens.All;
        var map = ScreenMapping.Map(screens, snapshot);
        if (host.Platform.Capture.GetCursorPosition() is { } c) session.MoveCursor(c.X, c.Y);
        using var stage = OverlayStage.Create(session, Settings, screens, map, host.Platform.Capture.GetCursorPosition);
        var overlays = stage.Windows;

        foreach (var o in overlays) o.Show();
        var active = overlays.FirstOrDefault(o => session.CursorScreen is { } cs && o.DesktopOrigin == new PixelPoint(cs.Bounds.X, cs.Bounds.Y)) ?? overlays[0];
        active.TakeFocus();
        // The other overlays closing (Alt+Tab, another app stealing focus) shouldn't strand the user.
        foreach (var o in overlays) o.Closed += (_, _) => session.Cancel();

        var result = await session.Result;
        foreach (var o in overlays) o.Close();
        // Let the compositor take the overlays off screen before anything else happens.
        await Task.Delay(30);
        return result;
    }

    private async Task CountdownAsync(int seconds)
    {
        if (seconds <= 0) return;
        var countdown = new CountdownWindow(seconds);
        countdown.Show();
        await countdown.Done;
        await Task.Delay(120); // the countdown must not be in the picture
    }

    public async Task DeliverAsync(PixelImage image, WindowInfo? window, PixelPoint near)
    {
        if (Settings.PlaySound) Safe(host.Platform.Integration.PlayCaptureSound);

        if (Settings.AutoBlurFaces && Settings.AiEnabled && host.Ai.UnavailableReason(AiFeature.FaceDetection) is null)
        {
            var faces = await host.Ai.DetectFacesAsync(image);
            if (faces.Count > 0) image = await Task.Run(() => ImageEffects.ApplyPixelate(image, faces.Select(f => f.Bounds), Settings.BlurStrength));
        }

        string? historyId = null;
        if (Settings.KeepHistory)
        {
            var png = await Task.Run(() => ImageIO.Encode(image, ImageFormat.Png));
            historyId = host.History.Add(png, image.Width, image.Height, window?.Title, Settings.HistoryLimit).Id;
        }

        var after = Settings.AfterCapture;
        if (Settings.AlwaysCopyToClipboard || after is AfterCapture.CopyToClipboard or AfterCapture.CopyAndSave)
        {
            await host.CopyAsync(image, toast: after == AfterCapture.CopyToClipboard);
        }

        switch (after)
        {
            case AfterCapture.ShowPreview:
                new PreviewWindow(host, image, historyId, window, near).Show();
                break;
            case AfterCapture.SaveToFolder or AfterCapture.CopyAndSave:
                await host.SaveToFolderAsync(image, historyId, window?.ProcessName, window?.Title);
                break;
            case AfterCapture.OpenEditor:
                host.OpenEditor(image, null, historyId);
                break;
        }
    }

    private async Task CopyTextAsync(PixelImage image, PixelPoint near)
    {
        if (host.Ai.UnavailableReason(AiFeature.TextRecognition) is { } why)
        {
            host.Toasts.Show("Text recognition isn't available", why, important: true);
            return;
        }
        var lines = await host.Ai.RecognizeTextAsync(image);
        var text = OcrText.Join(lines);
        if (text.Length == 0)
        {
            host.Toasts.Show("No text found", "Try a larger area, or zoom in on small text first.", near: near);
            return;
        }
        await host.Clipboard.SetTextAsync(text);
        host.Toasts.Show("Text copied", text.Length > 300 ? text[..300] + "…" : text, near: near);
    }

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch (Exception e) { CrashLog.Write(e); return fallback; }
    }

    private static void Safe(Action f)
    {
        try { f(); } catch (Exception e) { CrashLog.Write(e); }
    }
}

/// <summary>
/// Which part of the captured desktop each Avalonia screen shows. On Windows and Linux X11 the
/// platform reports the same rectangles Avalonia does. On macOS Avalonia measures in points and
/// the capture in pixels, and on Wayland the capture is one image of all outputs, so the
/// screens are paired by position, or scaled proportionally when the counts differ.
/// </summary>
internal static class ScreenMapping
{
    public static Dictionary<Screen, PixelRect> Map(IReadOnlyList<Screen> screens, DesktopSnapshot snapshot)
    {
        var result = new Dictionary<Screen, PixelRect>();
        var infos = snapshot.Screens;
        static PixelRect Of(Avalonia.PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

        if (screens.All(s => infos.Any(i => i.Bounds == Of(s.Bounds))))
        {
            foreach (var s in screens) result[s] = Of(s.Bounds);
            return result;
        }

        if (screens.Count == infos.Count)
        {
            var a = screens.OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToList();
            var b = infos.OrderBy(i => i.Bounds.X).ThenBy(i => i.Bounds.Y).ToList();
            for (var i = 0; i < a.Count; i++) result[a[i]] = b[i].Bounds;
            return result;
        }

        var union = screens.Select(s => Of(s.Bounds)).Aggregate(default(PixelRect), (u, r) => u.Union(r));
        var fx = (double)snapshot.Bounds.Width / Math.Max(1, union.Width);
        var fy = (double)snapshot.Bounds.Height / Math.Max(1, union.Height);
        foreach (var s in screens)
        {
            result[s] = new PixelRect(
                snapshot.Bounds.X + (int)Math.Round((s.Bounds.X - union.X) * fx),
                snapshot.Bounds.Y + (int)Math.Round((s.Bounds.Y - union.Y) * fy),
                (int)Math.Round(s.Bounds.Width * fx),
                (int)Math.Round(s.Bounds.Height * fy));
        }
        return result;
    }
}

/// <summary>Turns OCR lines into text in reading order: top to bottom, left to right within a row.</summary>
internal static class OcrText
{
    public static string Join(IReadOnlyList<TextLine> lines)
    {
        if (lines.Count == 0) return "";
        var sorted = lines.OrderBy(l => l.Bounds.Y).ToList();
        var rows = new List<List<TextLine>>();
        foreach (var line in sorted)
        {
            var row = rows.LastOrDefault();
            var mid = line.Bounds.Y + line.Bounds.Height / 2;
            if (row is not null && mid >= row[0].Bounds.Y && mid <= row[0].Bounds.Bottom) row.Add(line);
            else rows.Add([line]);
        }
        return string.Join(Environment.NewLine, rows.Select(r => string.Join("  ", r.OrderBy(l => l.Bounds.X).Select(l => l.Text.Trim())))).Trim();
    }
}
