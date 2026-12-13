namespace Installer.Core.Logging;

/// <summary>AppVersion, Windows: of the PC, on entries that tell of an error. Excerpt: the part of a failed MSI log that says why.
/// All three are null in entries written before plan 3d.</summary>
public record LogEntry(DateTimeOffset Ts, string Username, string Hostname, string? BiosSerial, string Action,
    string? PackageId, string? PackageVersion, string Status, int? ExitCode, string? Detail, string? ScanReportJson = null,
    string? AppVersion = null, string? Windows = null, string? Excerpt = null);
