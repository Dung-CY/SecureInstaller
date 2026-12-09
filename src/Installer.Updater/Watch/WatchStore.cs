using System.Text.Encodings.Web;
using System.Text.Json;

namespace Installer.Updater.Watch;

/// <summary>theo-doi.json next to the exe (plain JSON, nothing secret). Saving writes a temp file and then replaces the list,
/// so a crash mid-write leaves the previous list whole.</summary>
public sealed class WatchStore(string path)
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "theo-doi.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A null entry (hand-edited file) is skipped.</summary>
    public List<WatchItem> Load() =>
        File.Exists(path) ? (JsonSerializer.Deserialize<List<WatchItem?>>(File.ReadAllText(path), Json) ?? new()).OfType<WatchItem>().ToList() : new();

    public void Save(IEnumerable<WatchItem> items)
    {
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(f, items.ToList(), Json);
            f.Flush(true);
        }
        File.Move(tmp, path, true);
    }
}
