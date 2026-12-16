using System.Text.RegularExpressions;
using Installer.Core.Errors;
using Installer.Core.Logging;
using Installer.Core.Model;
using Installer.Core.Platform;
using Installer.Core.Repository;
using Installer.Core.Scanning;
using Installer.Core.Versioning;

namespace Installer.Core.Install;

public sealed class UninstallService(IRepositorySource repo, InstallMarker marker, Func<InstallerType, IInstallerRunner> exeRunner,
    Func<InstalledApp, bool>? keyExists = null, Func<TimeSpan, CancellationToken, Task>? delay = null,
    Func<TempWorkspace>? workspaceFactory = null, string? bcuConsole = null)
{
    /// <summary>Where the app ships Bulk Crap Uninstaller (portable): tools\BCU\BCU-console.exe next to the exe.</summary>
    public static string DefaultBcuConsole => Path.Combine(AppContext.BaseDirectory, "tools", "BCU", "BCU-console.exe");

    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(2);

    private static readonly Regex GuidRx = new(@"^\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}\z", RegexOptions.Compiled);

    private abstract record Plan;
    private sealed record ZipPlan(string Dir) : Plan;
    private sealed record MsiPlan(string ProductCode) : Plan;
    private sealed record CmdPlan(string Exe, string Args, InstalledApp? Row = null) : Plan;
    private sealed record ScriptPlan : Plan;
    /// <summary>An app with a machine-wide (HKLM) Uninstall entry: Bulk Crap Uninstaller removes it and its leftovers.</summary>
    private sealed record BcuPlan(InstalledApp Row) : Plan;


    /// <summary>True exactly when a valid plan exists (all validation happens in <see cref="Resolve"/>).</summary>
    public bool CanUninstall(PackageEntry pkg, IReadOnlyList<InstalledApp> installed) => Resolve(pkg, installed) != null;

    /// <summary>
    /// Picks and validates the first applicable strategy; null when none applies or validation fails.
    /// Order: an explicit manifest <c>Uninstall.Type</c> (zip, msi, command) yields only its own plan or null (never falls through);
    /// then a script package (its uninstall_script), a zip package (its folder), and otherwise the app's machine-wide (HKLM)
    /// Uninstall entry, which Bulk Crap Uninstaller removes. HKCU (PerUser) data and marker rows are never used.
    /// </summary>
    private Plan? Resolve(PackageEntry pkg, IReadOnlyList<InstalledApp> installed)
    {
        string? recorded = null;
        try { recorded = marker.ReadTargetDir(pkg.Id); } catch (Exception) { }
        try { return ResolveCore(pkg, installed, recorded); }
        catch (Exception) { return null; }
    }

    private static Plan? ResolveCore(PackageEntry pkg, IReadOnlyList<InstalledApp> installed, string? recordedDir)
    {
        // The folder actually installed to wins: target_dir may have been edited since (e.g. to a shared parent).
        Plan? ZipFor(PackageEntry p) => !string.IsNullOrWhiteSpace(recordedDir) ? new ZipPlan(recordedDir) : UninstallService.ZipFor(p);
        var type = pkg.Uninstall?.Type;
        bool Is(string t) => string.Equals(type, t, StringComparison.OrdinalIgnoreCase);

        if (Is("zip")) return ZipFor(pkg);
        if (Is("msi")) return MsiFor(pkg, installed);
        if (Is("command"))
            return string.IsNullOrWhiteSpace(pkg.Uninstall!.Command) ? null
                : ValidExe(pkg.Uninstall.Command!, pkg.Uninstall.Args ?? "");

        if (!string.IsNullOrWhiteSpace(type)) return null; // explicit but unknown type: never fall through

        // Without an uninstall_script nothing would run: its Uninstall entry (BCU) or no plan, never a "Đã gỡ" that removed nothing.
        if (pkg.InstallerType == InstallerType.Script && !string.IsNullOrEmpty(pkg.UninstallScript)) return new ScriptPlan();
        if (pkg.InstallerType == InstallerType.Zip) return ZipFor(pkg);

        // The visible entry (a bundle's hidden SystemComponent children go with it).
        var rows = installed.Where(a => !a.PerUser && !a.IsMarker && !string.IsNullOrWhiteSpace(a.KeyName))
            .OrderBy(a => a.SystemComponent).ToList();
        // The name rule can match several versions installed side by side (PN 2 and PN 3): then only the entry of this
        // package's version is removed, and none when no entry has it. A single entry is the app, whatever its version
        // (package versions are often written differently from the Uninstall entry's).
        var visible = rows.Where(a => !a.SystemComponent).ToList();
        var row = visible.Count <= 1 ? rows.FirstOrDefault()
            : visible.FirstOrDefault(a => VersionComparer.Check(new[] { a }, pkg.Version).Status == VersionStatus.Equal);
        return row == null ? null : new BcuPlan(row);
    }

    /// <summary>
    /// A Bulk Crap Uninstaller list (.bcul, its XmlSerializer format) selecting exactly this entry: registry key name AND
    /// display name must both be equal.
    /// </summary>
    internal static string BcuList(InstalledApp row)
    {
        var settings = new System.Xml.XmlWriterSettings { Indent = true, Encoding = new System.Text.UnicodeEncoding(false, true) };
        var sb = new System.Text.StringBuilder();
        using (var w = System.Xml.XmlWriter.Create(new StringWriter(sb), settings))
        {
            void Condition(string target, string text)
            {
                w.WriteStartElement("FilterCondition");
                w.WriteElementString("InvertResults", "false");
                w.WriteElementString("ComparisonMethod", "Equals");
                w.WriteElementString("FilterText", text);
                w.WriteElementString("TargetPropertyId", target);
                w.WriteElementString("Enabled", "true");
                w.WriteEndElement();
            }
            w.WriteStartElement("UninstallList");
            w.WriteStartElement("Filters");
            w.WriteStartElement("Filter");
            w.WriteElementString("Name", "SecureInstaller");
            w.WriteElementString("Exclude", "false");
            w.WriteStartElement("ComparisonEntries");
            Condition("RegistryKeyName", row.KeyName);
            Condition("DisplayName", row.DisplayName);
            w.WriteEndElement();
            w.WriteElementString("Enabled", "true");
            w.WriteEndElement();
            w.WriteEndElement();
            w.WriteElementString("Enabled", "true");
            w.WriteEndElement();
        }
        return sb.ToString();
    }

    private static Plan? ZipFor(PackageEntry pkg) =>
        string.IsNullOrWhiteSpace(pkg.TargetDir) ? null : new ZipPlan(pkg.TargetDir);

    private static Plan? MsiFor(PackageEntry pkg, IReadOnlyList<InstalledApp> installed)
    {
        var code = pkg.Detect?.ProductCode?.Trim();
        if (string.IsNullOrEmpty(code) || !GuidRx.IsMatch(code))
            code = installed.FirstOrDefault(a => !a.PerUser && !a.IsMarker && GuidRx.IsMatch(a.KeyName ?? ""))?.KeyName;
        return string.IsNullOrEmpty(code) ? null : new MsiPlan(code);
    }

    private static Plan? ValidExe(string command, string args)
    {
        if (command.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null; // before expansion: it truncates at NUL
        var exe = Environment.ExpandEnvironmentVariables(command.Trim());
        if (exe.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        if (!Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\") || exe.StartsWith("//")
            || exe.StartsWith(@"\/") || exe.StartsWith(@"/\")) return null;
        try { SafePath.EnsureNoReparseAncestors(Path.GetFullPath(exe)); }
        catch (Exception) { return null; }
        return new CmdPlan(exe, args);
    }

    private async Task<bool> WaitGoneAsync(InstalledApp? target, IReadOnlyList<InstalledApp> installed, TimeSpan budget, CancellationToken ct)
    {
        // Only the row the plan targets: other matched rows (e.g. a bundle's children) may legitimately stay.
        var rows = target != null ? new List<InstalledApp> { target } : installed.Where(a => !a.PerUser && !a.IsMarker).ToList();
        for (var waited = TimeSpan.Zero; ; waited += PollEvery)
        {
            if (!rows.Any(keyExists!)) return true;
            if (waited >= budget) return false;
            await (delay ?? Task.Delay)(PollEvery, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Decrypts the package into a protected workspace (always deleted) and runs its uninstall script; no script means nothing to run.</summary>
    private async Task<(InstallOutcome, string?)> RunUninstallScriptAsync(PackageEntry pkg, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(pkg.UninstallScript)) return (new InstallOutcome(InstallStatus.Success, 0, Strings.Uninstalled), null);
        TempWorkspace? ws = null;
        try
        {
            ws = (workspaceFactory ?? (() => TempWorkspace.Create()))();
            if (!await InstallService.ExtractAsync(repo, pkg, ws, progress, ct).ConfigureAwait(false))
                return (new InstallOutcome(InstallStatus.Failed, null, Strings.PackageCorrupt), null);
            var dir = Path.GetFullPath(Path.Combine(ws.Path, "pkg", "scripts")) + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(dir, pkg.UninstallScript));
            if (!path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                return (new InstallOutcome(InstallStatus.Failed, null, Strings.PackageCorrupt), null);
            var o = await new ScriptRunner().RunAsync(
                new InstallRequest(InstallerType.Script, path, "", null, TimeSpan.FromSeconds(pkg.ScriptTimeoutSec)), new Relabel(progress, Removing), ct).ConfigureAwait(false);
            return (o, null);
        }
        finally
        {
            try { ws?.Dispose(); } catch { }
        }
    }

    const string Removing = "Đang gỡ…";

    private sealed class Relabel(IProgress<InstallProgress> inner, string step) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => inner.Report(value with { Step = step });
    }

    /// <summary>
    /// Runs BCU-console on a one-entry list: quiet uninstaller where one exists (/Q), no prompts (/U), then leftover files
    /// and registry entries at its safest confidence (/J=VeryGood). Through a PowerShell script so non-ASCII paths are
    /// safe and BCU's output lands in the log. Success = the Uninstall entry is gone (BCU returns 0 even on failures).
    /// </summary>
    private async Task<InstallOutcome> RunBcuAsync(InstalledApp row, IReadOnlyList<InstalledApp> installed, TimeSpan timeout,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var bcu = bcuConsole ?? DefaultBcuConsole;
        if (!File.Exists(bcu)) return new InstallOutcome(InstallStatus.Failed, null, Strings.BcuMissing, bcu);
        using var ws = (workspaceFactory ?? (() => TempWorkspace.Create()))();
        var list = Path.Combine(ws.Path, "go.bcul");
        File.WriteAllText(list, BcuList(row), new System.Text.UnicodeEncoding(false, true));
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var script = Path.Combine(ws.Path, "go-bcu.ps1");
        // Start-Process joins -ArgumentList with spaces unquoted (5.1), so the list path carries its own quotes; output goes to files and is echoed back for the log.
        File.WriteAllText(script, $"$o = Join-Path $PSScriptRoot 'bcu-out.txt'; $e = Join-Path $PSScriptRoot 'bcu-err.txt'\r\n" +
            $"$p = Start-Process -FilePath {Q(bcu)} -ArgumentList @('uninstall', ('\"' + {Q(list)} + '\"'), '/Q', '/U', '/J=VeryGood') -RedirectStandardOutput $o -RedirectStandardError $e -WindowStyle Hidden -Wait -PassThru\r\n" +
            "Get-Content -LiteralPath $o, $e -ErrorAction SilentlyContinue\r\nexit $p.ExitCode\r\n", new System.Text.UTF8Encoding(true));
        progress.Report(new InstallProgress(null, Removing));
        // ScriptRunner says "Đang chạy script"; the user is removing a program, so every runner report shows the same text.
        var o = await exeRunner(InstallerType.Script).RunAsync(new InstallRequest(InstallerType.Script, script, "", null, timeout),
                new Relabel(progress, Removing), ct).ConfigureAwait(false);
        if (keyExists == null || o.Status == InstallStatus.Timeout) return o;
        progress.Report(new InstallProgress(null, "Đang dọn file còn sót…"));
        return await WaitGoneAsync(row, installed, TimeSpan.FromSeconds(Math.Min(timeout.TotalSeconds, 120)), ct).ConfigureAwait(false)
            ? new InstallOutcome(InstallStatus.Success, o.ExitCode, Strings.Uninstalled)   // BCU's English console text helps only with a failure
            : new InstallOutcome(InstallStatus.Failed, o.ExitCode, Strings.UninstallIncomplete, o.Detail);
    }

    /// <summary>Removes exactly this visible HKLM Uninstall row through BCU (success = its key disappeared); logged as "uninstall".</summary>
    public Task<InstallOutcome> RemoveEntryAsync(PackageEntry pkg, InstalledApp row, string username, HardwareInfo hw,
        IProgress<InstallProgress> progress, CancellationToken ct) =>
        RemoveRowAsync(pkg.Id, row.DisplayVersion ?? pkg.Version, pkg.TimeoutSec, row, username, hw, progress, ct);

    /// <summary>Removes a program that is not in the vault (the Gỡ tab); logged as "uninstall" under the program's own name.</summary>
    public Task<InstallOutcome> RemoveProgramAsync(InstalledApp row, string username, HardwareInfo hw,
        IProgress<InstallProgress> progress, CancellationToken ct) =>
        RemoveRowAsync(row.DisplayName, row.DisplayVersion, 1800, row, username, hw, progress, ct);

    private async Task<InstallOutcome> RemoveRowAsync(string logId, string? logVersion, int timeoutSec, InstalledApp row, string username,
        HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        InstallOutcome outcome;
        string? detail = null;
        OperationCanceledException? cancelled = null;
        try
        {
            // keyExists cannot see HKCU or a marker row, so it would report them gone without removing anything.
            if (row.PerUser || row.IsMarker) outcome = new InstallOutcome(InstallStatus.Blocked, null, Strings.NoUninstall);
            else
            {
                outcome = await RunBcuAsync(row, new[] { row }, TimeSpan.FromSeconds(timeoutSec), progress, ct).ConfigureAwait(false);
                if (outcome.Status == InstallStatus.Success) outcome = outcome with { Message = Strings.Uninstalled };
                else if (outcome.Status == InstallStatus.Timeout) outcome = outcome with { Message = Strings.UninstallTimeout };
            }
        }
        catch (OperationCanceledException ex) { cancelled = ex; outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.Cancelled); }
        catch (Exception ex)
        {
            outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.ForUser(ex));
            detail = ex.ToString();
        }
        // the message first, as in every install entry
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(outcome.Message)) parts.Add(outcome.Message);
        parts.Add($"{row.DisplayName} {row.DisplayVersion}".Trim());
        if (detail != null) parts.Add(detail);
        if (!string.IsNullOrEmpty(outcome.Detail)) parts.Add(outcome.Detail);
        try
        {
            repo.WriteLog(new LogEntry(Clock.Now, username, hw.Hostname, hw.BiosSerial, "uninstall",
                logId, logVersion, outcome.Status.ToString(), outcome.ExitCode, string.Join("; ", parts)));
        }
        catch { }
        if (cancelled != null) throw cancelled;
        return outcome;
    }

    public async Task<InstallOutcome> UninstallAsync(PackageEntry pkg, IReadOnlyList<InstalledApp> installed, string username,
        HardwareInfo hw, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        InstallOutcome outcome;
        string? detail = null;
        try
        {
            var plan = Resolve(pkg, installed);
            var timeout = TimeSpan.FromSeconds(pkg.TimeoutSec);
            switch (plan)
            {
                case null:
                    outcome = new InstallOutcome(InstallStatus.Blocked, null, Strings.NoUninstall);
                    break;
                case ZipPlan z:
                    {
                        // A zip package may need cleanup the folder delete cannot do (a startup task, a shortcut).
                        (outcome, detail) = await RunUninstallScriptAsync(pkg, progress, ct).ConfigureAwait(false);
                        if (outcome.Status != InstallStatus.Success) break;
                        // A program still running from the folder (UniKey in the tray) locks its exe: stop it first.
                        FolderProcesses.Stop(Environment.ExpandEnvironmentVariables(z.Dir));
                        var r = PostActionRunner.Run(new[] { new PostAction("delete", null, z.Dir) }, "")[0];
                        outcome = r.Ok ? new InstallOutcome(InstallStatus.Success, 0, Strings.Uninstalled)
                            : new InstallOutcome(InstallStatus.Failed, null, Strings.UninstallFolderFailed, r.Error);
                        break;
                    }
                case MsiPlan m:
                    {
                        var code = m.ProductCode;
                        outcome = await MsiInstaller.RunMsiAsync(
                            () => MsiNative.MsiConfigureProductExW(code, 0, MsiNative.INSTALLSTATE_ABSENT, "REBOOT=ReallySuppress"),
                            timeout, progress, ct).ConfigureAwait(false);
                        if (outcome.ExitCode == 1605) // product not installed: already gone
                            outcome = new InstallOutcome(InstallStatus.Success, 1605, Strings.Uninstalled);
                        break;
                    }
                case CmdPlan c:
                    outcome = await exeRunner(InstallerType.Exe).RunAsync(
                        new InstallRequest(InstallerType.Exe, c.Exe, c.Args, null, timeout), progress, ct).ConfigureAwait(false);
                    // The Uninstall key disappearing is the real proof: some uninstallers (e.g. RustDesk --uninstall)
                    // return a nonzero exit code but still uninstall, and Inno/NSIS relaunch from %TEMP% and return at once.
                    if (keyExists != null && outcome.Status != InstallStatus.Timeout)
                        outcome = await WaitGoneAsync(c.Row, installed, TimeSpan.FromSeconds(Math.Min(pkg.TimeoutSec, 120)), ct).ConfigureAwait(false)
                            ? new InstallOutcome(InstallStatus.Success, outcome.ExitCode, Strings.Uninstalled)
                            : new InstallOutcome(InstallStatus.Failed, outcome.ExitCode, Strings.UninstallIncomplete);
                    break;
                case ScriptPlan:
                    (outcome, detail) = await RunUninstallScriptAsync(pkg, progress, ct).ConfigureAwait(false);
                    break;
                case BcuPlan b:
                    outcome = await RunBcuAsync(b.Row, installed, timeout, progress, ct).ConfigureAwait(false);
                    break;
                default:
                    throw new InvalidOperationException();
            }
            if (plan != null)
                outcome = outcome.Status switch
                {
                    InstallStatus.Success => outcome with { Message = Strings.Uninstalled },
                    InstallStatus.Timeout => outcome with { Message = Strings.UninstallTimeout },
                    _ => outcome,
                };
        }
        catch (OperationCanceledException) { outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.Cancelled); }
        catch (Exception ex)
        {
            outcome = new InstallOutcome(InstallStatus.Failed, null, ErrorText.ForUser(ex));
            detail = ex.ToString();
        }

        string? markerError = null;
        if (outcome.Status is InstallStatus.Success or InstallStatus.RebootRequired)
        {
            try { marker.Remove(pkg.Id); }
            catch (Exception ex) { markerError = "Không xóa được dấu cài đặt: " + ex.Message; }
        }

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(outcome.Message)) parts.Add(outcome.Message);
        if (detail != null) parts.Add(detail);
        if (!string.IsNullOrEmpty(outcome.Detail)) parts.Add(outcome.Detail);
        if (markerError != null) parts.Add(markerError);
        try
        {
            repo.WriteLog(new LogEntry(Clock.Now, username, hw.Hostname, hw.BiosSerial, "uninstall",
                pkg.Id, pkg.Version, outcome.Status.ToString(), outcome.ExitCode,
                parts.Count > 0 ? string.Join("; ", parts) : null));
        }
        catch { }
        return outcome;
    }
}
