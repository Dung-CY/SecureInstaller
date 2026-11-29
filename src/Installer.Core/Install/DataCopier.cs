using Installer.Core.Platform;

namespace Installer.Core.Install;

/// <summary>Files copied, and the listed files that were not in the data folder (names after {DonVi} is filled in).</summary>
public sealed record DataCopyResult(int Copied, List<string> Missing);

/// <summary>
/// After a package installs, copies the files listed in its <see cref="Model.DataCopy"/> from the shared, unencrypted
/// folder <c>DuLieu\&lt;package id&gt;</c> (next to the exe) into the folder the software created. Only listed files
/// are copied, so data kept for other units never reaches this machine. Line forms:
/// <c>config.ini</c> (the name after copying: the file named after the unit, whatever its extension, is copied under it),
/// the same written <c>{DonVi} =&gt; config.ini</c>, or <c>huongdan.pdf =&gt; huongdan.pdf</c> (a fixed file for every unit).
/// An extension written after {DonVi} is ignored. A line "*" copies every file of the folder as it is (no rename, no unit).
/// </summary>
public static class DataCopier
{
    public const string FolderName = "DuLieu";

    /// <summary>Null when the settings are usable, otherwise the first problem.</summary>
    public static string? Validate(Model.DataCopy d)
    {
        if (string.IsNullOrWhiteSpace(d.TargetDir)) return "Nhập thư mục nhận dữ liệu";
        var lines = (d.Files ?? new()).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return "Nhập ít nhất một file cần chép";
        foreach (var line in lines)
            if (Parse(line) is null) return $"Dòng không hợp lệ: {line} (ghi tên sau khi chép, ví dụ config.ini)";
        return null;
    }

    /// <summary>A "*" line: every file of DuLieu\&lt;id&gt; (subfolders too) goes to the target as it is.</summary>
    public const string All = "*";

    static (string From, string To)? Parse(string line)
    {
        if (line.Trim() == All) return (All, All);
        var i = line.IndexOf("=>", StringComparison.Ordinal);
        // A bare line is the name after copying: the unit's own file (DuLieu\<id>\<DonVi>.*) is copied under it.
        var from = i < 0 ? "{DonVi}" : Rel(line[..i]);
        var to = Rel(i < 0 ? line : line[(i + 2)..]);
        return from is null || to is null ? null : (from, to);
    }

    /// <summary>A relative path with forward slashes, or null when empty, rooted or climbing out with "..".</summary>
    static string? Rel(string s)
    {
        var r = s.Trim().Replace('\\', '/');
        if (r.Length == 0 || r.StartsWith('/') || r.Contains(':') || r.Split('/').Any(p => p is "" or "." or "..")) return null;
        return r;
    }

    /// <summary>Copies each listed file into the expanded target; throws on an invalid line, an unsafe target or an I/O failure.</summary>
    public static DataCopyResult Copy(string sourceDir, Model.DataCopy d, string? unit)
    {
        var (_, items, missing) = Plan(sourceDir, d, unit);
        var copied = 0;
        foreach (var (file, dest) in items)
        {
            SafePath.EnsureNoReparseAncestors(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            try
            {
                // A read-only file of the same name (common for shipped config) would refuse the overwrite.
                if (File.Exists(dest)) File.SetAttributes(dest, File.GetAttributes(dest) & ~FileAttributes.ReadOnly);
                File.Copy(file, dest, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidDataException($"Không ghi được {dest} (file đang mở hoặc bị khóa — tắt phần mềm rồi cài lại): {ex.Message}", ex);
            }
            copied++;
        }
        return new DataCopyResult(copied, missing);
    }

    /// <summary>The source files <see cref="Copy"/> would read, as paths relative to <paramref name="sourceDir"/> with
    /// <c>\</c> separators; throws exactly where Copy would. Listed files that do not exist are left out.</summary>
    public static IReadOnlyList<string> RequiredFiles(string sourceDir, Model.DataCopy d, string? unit)
    {
        var (src, items, _) = Plan(sourceDir, d, unit);
        return items.Select(i => Path.GetRelativePath(src, i.File)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The one place that turns the listed lines into (source file, destination) pairs.</summary>
    static (string Src, List<(string File, string Dest)> Items, List<string> Missing) Plan(string sourceDir, Model.DataCopy d, string? unit)
    {
        if (Validate(d) is { } err) throw new InvalidDataException(err);
        var target = Path.GetFullPath(Environment.ExpandEnvironmentVariables(d.TargetDir));
        var root = Path.TrimEndingDirectorySeparator(target) + Path.DirectorySeparatorChar;
        var src = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDir)) + Path.DirectorySeparatorChar;
        if (!Directory.Exists(src))
            throw new InvalidDataException($"Không thấy thư mục dữ liệu {Path.TrimEndingDirectorySeparator(src)} (tên thư mục phải là mã phần mềm)");
        string Fill(string s) => s.Replace("{DonVi}", unit ?? "", StringComparison.OrdinalIgnoreCase);
        var items = new List<(string File, string Dest)>();
        var missing = new List<string>();
        foreach (var line in d.Files!.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            if (line.Trim() == All)
            {
                foreach (var each in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    if ((File.GetAttributes(each) & FileAttributes.ReparsePoint) != 0) continue;
                    var into = Path.GetFullPath(Path.Combine(target, Path.GetRelativePath(src, each)));
                    if (!into.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Tên file không hợp lệ: " + each);
                    items.Add((each, into));
                }
                continue;
            }
            var (fromRaw, toRaw) = Parse(line)!.Value;
            string from = Fill(fromRaw), to = Fill(toRaw);
            if (Rel(from) is null || Rel(to) is null) throw new InvalidDataException("Tên file không hợp lệ: " + line);
            var file = Path.GetFullPath(Path.Combine(src, from));
            var dest = Path.GetFullPath(Path.Combine(target, to));
            if (!file.StartsWith(src, StringComparison.OrdinalIgnoreCase) || !dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tên file không hợp lệ: " + line);
            // A {DonVi} line takes the one file named after the unit, whatever its extension (unit names hold no dots).
            if (fromRaw.Contains("{DonVi}", StringComparison.OrdinalIgnoreCase))
            {
                if (Path.GetExtension(fromRaw).Length > 0 && !Path.GetFileName(fromRaw).EndsWith("}", StringComparison.Ordinal))
                {
                    from = from[..^Path.GetExtension(from).Length];
                    file = file[..^Path.GetExtension(file).Length];
                }
                file = AnyExtension(file, Path.GetExtension(to)) ?? file;
            }
            if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) { missing.Add(from); continue; }
            items.Add((file, dest));
        }
        return (src, items, missing);
    }

    /// <summary>The single file "name.anything" next to <paramref name="path"/>; of several, the one ending in
    /// <paramref name="preferExt"/>; throws when that still leaves several.</summary>
    static string? AnyExtension(string path, string preferExt)
    {
        var dir = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(dir)) return null;
        var name = Path.GetFileName(path);
        var hits = Directory.GetFiles(dir)
            .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count > 1 && preferExt.Length > 0 && hits.Where(f => string.Equals(Path.GetExtension(f), preferExt, StringComparison.OrdinalIgnoreCase)).ToList() is [var one])
            return one;
        if (hits.Count > 1)
            throw new InvalidDataException($"Có {hits.Count} file trùng tên {name} trong DuLieu ({string.Join(", ", hits.Select(Path.GetFileName))}); ghi rõ đuôi file.");
        return hits.FirstOrDefault();
    }
}
