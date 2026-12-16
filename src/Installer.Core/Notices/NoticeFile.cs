using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Installer.Core.Platform;

namespace Installer.Core.Notices;

/// <summary>thong-bao.json: what the separate notifier exe shows. Its property names are fixed (the notifier reads them with DataContractJsonSerializer).</summary>
public static class NoticeFile
{
    public const string FileName = "thong-bao.json", MarksDir = "thong-bao-da-doc", ReadExt = ".doc", ShownExt = ".hien";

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
                w.WriteString("to", n.To.ToString("yyyy-MM-dd")); w.WriteString("sent", DateOnly.FromDateTime(n.SentAt.ToLocalTime().DateTime).ToString("yyyy-MM-dd"));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        Directory.CreateDirectory(dir);
        if (!SecureDirectory.VerifyChain(dir, SecureDirectory.IsElevated())) return;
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

    static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception) { return false; }
    }

    /// <summary>The marks folder is real, not a junction or link, and owned by Administrators, SYSTEM or the user running this process. A standard user can
    /// make the folder first (or a junction to elsewhere); the SYSTEM task must neither read nor delete through it.</summary>
    public static bool MarksDirTrusted(string path)
    {
        try
        {
            if (!Directory.Exists(path) || IsLink(path)) return false;
            var owner = new DirectoryInfo(path).GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            return owner != null && (owner.Equals(Sid(WellKnownSidType.BuiltinAdministratorsSid)) || owner.Equals(Sid(WellKnownSidType.LocalSystemSid))
                || owner.Equals(WindowsIdentity.GetCurrent().User));
        }
        catch (Exception) { return false; }
    }

    /// <param name="trusted">test seam: the verdict on an existing folder (default <see cref="MarksDirTrusted"/>).</param>
    public static void EnsureMarksDir(string dir, Func<string, bool>? trusted = null)
    {
        try
        {
            var path = Path.Combine(dir, MarksDir);
            if (Directory.Exists(path))
            {
                if (IsLink(path)) Directory.Delete(path);   // without recursion: removes the link itself, never what it points to
                else if ((trusted ?? MarksDirTrusted)(path)) return;   // the ACL is set once, when the folder is made
                // never re-secured in place (its owner could swap it for a junction meanwhile): a move takes it as it is, and is left aside
                else Directory.Move(path, path + ".cu-" + Guid.NewGuid().ToString("N"));
            }
            Directory.CreateDirectory(path);
            if (MarksDirTrusted(path)) Secure(path);   // made by us a moment ago, so nobody else owns it
        }
        catch (Exception) { }
    }

    static void Secure(string path)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        const InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        sec.AddAccessRule(new(Sid(WellKnownSidType.LocalSystemSid), FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinAdministratorsSid), FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new(Sid(WellKnownSidType.BuiltinUsersSid), FileSystemRights.ReadAndExecute | FileSystemRights.CreateFiles, inh, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(sec);
    }

    /// <summary>Where thong-bao.json and the marks folder live (the background task, the notifier and the program share it).</summary>
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller");

    public const int MarkDays = 60;

    /// <summary>Drops .doc / .hien marks last written over <see cref="MarkDays"/> days ago, except the marks of <paramref name="active"/> notices
    /// (nothing caps a notice's From..To, and a dropped read mark would bring its banner back).</summary>
    public static void PruneMarks(string dir, DateTimeOffset now, IReadOnlySet<string> active)
    {
        try
        {
            var marks = Path.Combine(dir, MarksDir);
            if (!MarksDirTrusted(marks)) return;
            foreach (var f in Directory.EnumerateFiles(marks))
                if (!active.Contains(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".doc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".hien", StringComparison.OrdinalIgnoreCase))
                    && now - new DateTimeOffset(File.GetLastWriteTimeUtc(f), TimeSpan.Zero) > TimeSpan.FromDays(MarkDays))
                    try { File.Delete(f); } catch (Exception) { }
        }
        catch (Exception) { }
    }

    /// <summary>The path of a mark file, or null when the id is not a plain file name (the notifier keeps its own copy of this rule).</summary>
    public static string? MarkPath(string dir, string id, string ext) =>
        string.IsNullOrEmpty(id) || id != Path.GetFileName(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : Path.Combine(dir, MarksDir, id + ext);

    public static IReadOnlyList<string> ReadMarks(string dir)
    {
        try { return !MarksDirTrusted(Path.Combine(dir, MarksDir)) ? Array.Empty<string>() : Directory.EnumerateFiles(Path.Combine(dir, MarksDir), "*.doc").Select(f => Path.GetFileNameWithoutExtension(f)).ToList(); }
        catch (Exception) { return Array.Empty<string>(); }
    }
}
