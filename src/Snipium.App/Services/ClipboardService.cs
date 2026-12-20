using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Snipium.Core.Imaging;

namespace Snipium.App.Services;

/// <summary>
/// Clipboard access for a tray app that often has no window open: Avalonia's clipboard belongs
/// to a TopLevel, so this uses any open window, else a hidden one that is never shown.
/// </summary>
internal sealed class ClipboardService(Func<IReadOnlyList<Window>> windows)
{
    private Window? _hidden;

    private IClipboard Clipboard
    {
        get
        {
            var window = windows().FirstOrDefault(w => w.IsVisible) ?? (_hidden ??= new Window { ShowInTaskbar = false, Width = 1, Height = 1 });
            return window.Clipboard ?? throw new InvalidOperationException("The clipboard isn't available.");
        }
    }

    public async Task SetImageAsync(PixelImage image)
    {
        using var bitmap = ImageIO.ToBitmap(image);
        await Clipboard.SetBitmapAsync(bitmap);
        await Clipboard.FlushAsync();
    }

    public async Task SetTextAsync(string text)
    {
        await Clipboard.SetTextAsync(text);
        await Clipboard.FlushAsync();
    }

    /// <summary>The image on the clipboard: a bitmap, or an image file copied in the file manager.</summary>
    public async Task<PixelImage?> GetImageAsync()
    {
        var clipboard = Clipboard;
        try
        {
            if (await clipboard.TryGetBitmapAsync() is { } bitmap)
            {
                using (bitmap) return ImageIO.FromBitmap(bitmap);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            CrashLog.Write(e);
        }

        if (await clipboard.TryGetFilesAsync() is { } files)
        {
            foreach (var f in files)
            {
                if (f.TryGetLocalPath() is { } path && File.Exists(path))
                {
                    try { return ImageIO.Load(path); } catch (InvalidDataException) { }
                }
            }
        }
        return null;
    }
}
