using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Installer.Core.Platform;

namespace Installer.Core.Notices;

/// <summary>thong-bao.json: what the separate notifier exe shows. Its property names are fixed (the notifier reads them with DataContractJsonSerializer).</summary>
public static class NoticeFile
{
    public const string FileName = "thong-bao.json", MarksDir = "thong-bao-da-doc";

    static SecurityIdentifier Sid(WellKnownSidType t) => new(t, null);

    public static void Write(string dir, IReadOnlyList<(string Name, string Version)> updates, IReadOnlyList<Notice> notices)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("at", Clock.Now.ToString("o"));
            w.WriteStartArray("updates");
            foreach (var (name, version) in updates) { w.WriteStartObject(); w.WriteString("name", name); w.WriteString("version", version); w.WriteEndObject(); }
            w.WriteEndArray();
            w.WriteStartArray("notices");
            foreach (var n in notices)
            {
                w.WriteStartObject();
                w.WriteString("id", n.Id); w.WriteString("title", n.Title); w.WriteString("body", n.Body); w.WriteBoolean("important", n.Important);
                w.WriteString("to", n.To.ToString("yyyy-MM-dd")); w.WriteString("sent", DateOnly.FromDateTime(n.SentAt.DateTime).ToString("yyyy-MM-dd"));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        AtomicCopy.Write(path, ms.ToArray());
        try
        {
            var sec = new FileSecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.AddAccessRule(new(Sid(WellKnownSidType.LocalSystemSid), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinAdministratorsSid), FileSystemRights.FullControl, AccessControlType.Allow));
            sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinUsersSid), FileSystemRights.Read, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(sec);
        }
        catch (Exception) { }
    }

    public static void EnsureMarksDir(string dir)
    {
        var path = Path.Combine(dir, MarksDir);
        Directory.CreateDirectory(path);
        try
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            const InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new(Sid(WellKnownSidType.LocalSystemSid), FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinAdministratorsSid), FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinUsersSid), FileSystemRights.ReadAndExecute | FileSystemRights.CreateFiles, inh, PropagationFlags.None, AccessControlType.Allow));
            // whoever made a mark may delete it (the pruning also runs as an ordinary user in tests)
            sec.AddAccessRule(new(Sid(WellKnownSidType.CreatorOwnerSid), FileSystemRights.FullControl, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
            new DirectoryInfo(path).SetAccessControl(sec);
        }
        catch (Exception) { }
    }

    /// <summary>Where thong-bao.json and the marks folder live (the background task, the notifier and the program share it).</summary>
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller");

    public const int MarkDays = 60;

    /// <summary>Drops .doc / .hien marks last written over <see cref="MarkDays"/> days ago (a notice lives 30 days on the page at most).</summary>
    public static void PruneMarks(string dir, DateTimeOffset now)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, MarksDir)))
                if ((f.EndsWith(".doc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".hien", StringComparison.OrdinalIgnoreCase))
                    && now - new DateTimeOffset(File.GetLastWriteTimeUtc(f), TimeSpan.Zero) > TimeSpan.FromDays(MarkDays))
                    try { File.Delete(f); } catch (Exception) { }
        }
        catch (Exception) { }
    }

    public static IReadOnlyList<string> ReadMarks(string dir)
    {
        try { return Directory.EnumerateFiles(Path.Combine(dir, MarksDir), "*.doc").Select(f => Path.GetFileNameWithoutExtension(f)).ToList(); }
        catch (Exception) { return Array.Empty<string>(); }
    }
}
