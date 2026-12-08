using Installer.Core.Model;
using Installer.Core.Versioning;

namespace Installer.Core.Updates;

public enum UpdateSourceKind { Manual, Winget, Url, External, Pinned }

/// <summary>Where a package's newer versions come from (stored as a string in <see cref="PackageEntry.UpdateSource"/>; null = manual).</summary>
public static class UpdateSources
{
    public const string Manual = "manual", External = "external", Pinned = "pinned";

    public static string Winget(string id) => "winget:" + id;
    public static string Url(string link, string? zipEntry) => "url:" + link + (string.IsNullOrEmpty(zipEntry) ? "" : "#" + zipEntry);

    public static UpdateSourceKind KindOf(string? source) => source switch
    {
        External => UpdateSourceKind.External,
        Pinned => UpdateSourceKind.Pinned,
        { } s when s.StartsWith("winget:", StringComparison.Ordinal) => UpdateSourceKind.Winget,
        { } s when s.StartsWith("url:", StringComparison.Ordinal) => UpdateSourceKind.Url,
        _ => UpdateSourceKind.Manual,
    };

    public static bool Updatable(PackageEntry p) => KindOf(p.UpdateSource) is not (UpdateSourceKind.External or UpdateSourceKind.Pinned);

    /// <summary>External and pinned packages are never offered as updates: an older or newer vault version reads as installed.</summary>
    public static VersionStatus Effective(PackageEntry p, VersionStatus s) =>
        s is VersionStatus.Older or VersionStatus.Newer && !Updatable(p) ? VersionStatus.Equal : s;
}
