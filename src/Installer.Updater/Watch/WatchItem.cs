using Installer.Core.Updates;

namespace Installer.Updater.Watch;

/// <summary>One watched program in theo-doi.json. Source is winget:&lt;id&gt;, url:&lt;link&gt;[#entry in zip] or manual.
/// Signer is the confirmed certificate subject ("CN=…, O=…"); later files must carry the same one unless Unsigned.
/// LastItem describes LastFile for the export (name, codes, kind).</summary>
public sealed record WatchItem(string Key, string Source, string Name, string? Signer, bool Unsigned, string? LastVersion, string? LastSha256,
    string? LastFile, string? LastExportedVersion, string? ETag, string? LastModified, long? Length, UpdateItem? LastItem = null);
