using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snipium.Core.Storage;

public sealed record HistoryEntry(string Id, DateTime Taken, int Width, int Height, string ImageFile, string? SavedPath, string? Source);

/// <summary>Recent captures, newest first: each kept as a PNG under the history folder with a
/// small index. Trimmed to the limit on every add. Thread-safe.</summary>
public sealed class CaptureHistory
{
    private readonly Lock _gate = new();
    private List<HistoryEntry> _entries;

    public CaptureHistory()
    {
        _entries = Load();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<HistoryEntry> Entries
    {
        get { lock (_gate) return [.. _entries]; }
    }

    public string PathOf(HistoryEntry entry) => Path.Combine(AppPaths.HistoryFolder, entry.ImageFile);

    /// <summary>Stores the PNG bytes and returns the new entry.</summary>
    public HistoryEntry Add(byte[] png, int width, int height, string? source, int limit)
    {
        Directory.CreateDirectory(AppPaths.HistoryFolder);
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6];
        var file = id + ".png";
        File.WriteAllBytes(Path.Combine(AppPaths.HistoryFolder, file), png);
        var entry = new HistoryEntry(id, DateTime.Now, width, height, file, null, source);
        lock (_gate)
        {
            _entries.Insert(0, entry);
            Trim(limit);
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    public void MarkSaved(string id, string savedPath)
    {
        lock (_gate)
        {
            var i = _entries.FindIndex(e => e.Id == id);
            if (i < 0) return;
            _entries[i] = _entries[i] with { SavedPath = savedPath };
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            var entry = _entries.Find(e => e.Id == id);
            if (entry is null) return;
            _entries.Remove(entry);
            TryDelete(PathOf(entry));
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (var e in _entries) TryDelete(PathOf(e));
            _entries.Clear();
            SaveLocked();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Trim(int limit)
    {
        lock (_gate)
        {
            while (_entries.Count > Math.Max(0, limit))
            {
                var last = _entries[^1];
                _entries.RemoveAt(_entries.Count - 1);
                TryDelete(PathOf(last));
            }
        }
    }

    private static List<HistoryEntry> Load()
    {
        try
        {
            if (File.Exists(AppPaths.HistoryIndex))
            {
                var list = JsonSerializer.Deserialize(File.ReadAllText(AppPaths.HistoryIndex), HistoryJson.Default.ListHistoryEntry) ?? [];
                return [.. list.Where(e => File.Exists(Path.Combine(AppPaths.HistoryFolder, e.ImageFile)))];
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return [];
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.HistoryFolder);
            File.WriteAllText(AppPaths.HistoryIndex, JsonSerializer.Serialize(_entries, HistoryJson.Default.ListHistoryEntry));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

[JsonSerializable(typeof(List<HistoryEntry>))]
internal sealed partial class HistoryJson : JsonSerializerContext;
