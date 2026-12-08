using Installer.Core.Updates;
using Installer.Core.Versioning;
using Installer.Updater.Winget;

namespace Installer.Updater.Watch;

/// <summary>Asks whether a watched program has a newer version, without downloading it.</summary>
public sealed class Checker(HttpClient http, WingetIndex? index)
{
    /// <summary>"?" = the vendor link changed or tells nothing: download to know ("tải để biết").</summary>
    public const string Unknown = "?";

    /// <summary>The newer version, <see cref="Unknown"/>, or null when nothing is newer (or the source is manual).
    /// Network failures of the HEAD request propagate: the caller catches and reports them.</summary>
    public async Task<string?> NewerVersionAsync(WatchItem w, CancellationToken ct)
    {
        switch (UpdateSources.KindOf(w.Source))
        {
            case UpdateSourceKind.Winget:
                var latest = index?.LatestVersion(Fetcher.WingetId(w.Source));
                if (latest is null) return null;
                if (w.LastVersion is null) return latest;
                return (VersionComparer.Compare(latest, w.LastVersion) ?? (latest == w.LastVersion ? 0 : 1)) > 0 ? latest : null;
            case UpdateSourceKind.Url:
                using (var req = new HttpRequestMessage(HttpMethod.Head, Fetcher.Split(w.Source).Link))
                using (var r = await http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!r.IsSuccessStatusCode) return Unknown;   // many vendor servers refuse HEAD
                    var etag = r.Headers.ETag?.ToString();
                    var modified = r.Content.Headers.LastModified?.ToString("R");
                    var length = r.Content.Headers.ContentLength;
                    if (etag is null && modified is null && length is null) return Unknown;
                    var changed = etag is not null && etag != w.ETag || modified is not null && modified != w.LastModified
                        || length is not null && length != w.Length;
                    return changed ? Unknown : null;
                }
            default:
                return null;
        }
    }
}
