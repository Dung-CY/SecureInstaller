using System.IO.Compression;
using System.Text.Json;
using Installer.Core.Errors;
using Installer.Core.Model;

namespace Installer.Core.Updates;

public sealed record UpdateItem(string Key, string Source, string Name, string? Publisher, string Version, string File,
    string Sha256, string? Signer, bool Unsigned, string Kind, string? ProductCode, string? UpgradeCode, string? DisplayVersion);

public sealed record UpdateManifest(int Format, DateTimeOffset Created, List<UpdateItem> Items);

/// <summary>capnhat.json + files\&lt;File&gt; in a store-only zip, carried between the Updater PC and the admin PC.</summary>
public static class UpdateBundle
{
    public const string ManifestName = "capnhat.json", FilesDir = "files";

    public static string Write(string folder, DateTimeOffset now, IReadOnlyList<(UpdateItem Item, string Path)> items)
    {
        Directory.CreateDirectory(folder);
        var stamp = $"CapNhat-{now:yyyyMMdd-HHmm}";
        var final = Path.Combine(folder, stamp + ".zip");
        for (var n = 2; File.Exists(final); n++) final = Path.Combine(folder, $"{stamp}-{n}.zip");
        var tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                var man = zip.CreateEntry(ManifestName, CompressionLevel.NoCompression);
                using (var w = man.Open())
                    JsonSerializer.Serialize(w, new UpdateManifest(1, now, items.Select(i => i.Item).ToList()), Json.Options);
                foreach (var (item, path) in items)
                {
                    using var src = File.OpenRead(path);
                    using var dst = zip.CreateEntry($"{FilesDir}/{item.File}", CompressionLevel.NoCompression).Open();
                    src.CopyTo(dst);
                }
            }
            File.Move(tmp, final);
            return final;
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
    }

    public static UpdateManifest Read(string zip, string extractDir)
    {
        try
        {
            using var z = ZipFile.OpenRead(zip);
            var me = z.GetEntry(ManifestName) ?? throw new UserMessageException(Strings.ImportNotBundle);
            UpdateManifest? m;
            using (var s = me.Open()) m = JsonSerializer.Deserialize<UpdateManifest>(s, Json.Options);
            if (m is not { Format: 1, Items: not null } || m.Items.Any(i => i is null || !BareName(i.File)))
                throw new UserMessageException(Strings.ImportNotBundle);
            var entries = m.Items.Select(i => (i, e: z.GetEntry($"{FilesDir}/{i.File}"))).ToList();
            if (entries.Any(x => x.e is null)) throw new UserMessageException(Strings.ImportNotBundle);
            Directory.CreateDirectory(extractDir);
            foreach (var (i, e) in entries)
            {
                using var src = e!.Open();
                using var dst = File.Create(Path.Combine(extractDir, i.File));
                src.CopyTo(dst);
            }
            return m;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or NotSupportedException)
        {
            throw new UserMessageException(Strings.ImportNotBundle);
        }
    }

    static bool BareName(string? f) => !string.IsNullOrWhiteSpace(f) && f is not ("." or "..")
        && f.IndexOfAny(['/', '\\', ':']) < 0 && !f.Contains("..") && f.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}
