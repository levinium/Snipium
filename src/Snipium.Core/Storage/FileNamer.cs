using System.Globalization;
using System.Text;
using Snipium.Core.Settings;

namespace Snipium.Core.Storage;

public static class FileNamer
{
    public static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => ".jpg",
        ImageFormat.WebP => ".webp",
        ImageFormat.Bmp => ".bmp",
        _ => ".png",
    };

    /// <summary>Expands the pattern's tokens and makes the name safe for every file system.</summary>
    public static string Expand(string pattern, DateTime time, int width, int height, string? app = null, string? title = null, int counter = 1)
    {
        if (string.IsNullOrWhiteSpace(pattern)) pattern = "Snipium {yyyy}-{MM}-{dd} {HH}.{mm}.{ss}";
        var c = CultureInfo.InvariantCulture;
        var text = pattern
            .Replace("{yyyy}", time.ToString("yyyy", c), StringComparison.Ordinal)
            .Replace("{MM}", time.ToString("MM", c), StringComparison.Ordinal)
            .Replace("{dd}", time.ToString("dd", c), StringComparison.Ordinal)
            .Replace("{HH}", time.ToString("HH", c), StringComparison.Ordinal)
            .Replace("{mm}", time.ToString("mm", c), StringComparison.Ordinal)
            .Replace("{ss}", time.ToString("ss", c), StringComparison.Ordinal)
            .Replace("{fff}", time.ToString("fff", c), StringComparison.Ordinal)
            .Replace("{w}", width.ToString(c), StringComparison.Ordinal)
            .Replace("{h}", height.ToString(c), StringComparison.Ordinal)
            .Replace("{n}", counter.ToString(c), StringComparison.Ordinal)
            .Replace("{app}", app ?? "", StringComparison.Ordinal)
            .Replace("{title}", title ?? "", StringComparison.Ordinal);
        return Sanitize(text);
    }

    public static string Sanitize(string name)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(invalid.Contains(ch) || char.IsControl(ch) ? '_' : ch);
        }
        var result = sb.ToString().Trim().TrimEnd('.');
        if (result.Length > 150) result = result[..150].TrimEnd();
        return result.Length == 0 ? "Snipium" : result;
    }

    /// <summary>A path in the folder that doesn't exist yet: "name.png", "name (2).png", …</summary>
    public static string UniquePath(string folder, string baseName, string extension)
    {
        var path = Path.Combine(folder, baseName + extension);
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(folder, $"{baseName} ({i}){extension}");
        }
        return path;
    }
}
