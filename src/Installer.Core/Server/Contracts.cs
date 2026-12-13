using Installer.Core.Logging;

namespace Installer.Core.Server;

public sealed record LoginRequest(string Username, string Password, string Machine, string MachineId);
public sealed record GuestLoginRequest(string Machine, string MachineId);
/// <summary>WrappedSigningKeyB64/SigningSaltB64: only for the Admin account once it has a key (wrapped with its password; the server never sees it in clear).</summary>
public sealed record LoginResponse(string Token, AccountRole Role, string? Unit, bool MustChangePassword,
    string? WrappedSigningKeyB64 = null, string? SigningSaltB64 = null);
/// <summary>Code is "bad", "locked" or "busy".</summary>
public sealed record LoginRefusal(string Code, string Message, DateTimeOffset? Until);
public sealed record ChangePasswordRequest(string Current, string Next);
public sealed record CatalogPush(string HeaderJson, string HeaderSigB64, string SigningPublicKeyB64, Installer.Core.Model.Catalog Full);
public sealed record AccountPush(string Username, AccountRole Role, string? Unit, string Password, bool MustChange);
public sealed record LogUpload(string Id, LogEntry Entry);
public sealed record PendingDto(DateTimeOffset At, string Source, Installer.Core.Scanning.SystemMachine Machine, bool Edited);
public sealed record IgnoredDto(string Ids, DateTimeOffset At);
public sealed record RemovedDto(DateTimeOffset At, Installer.Core.Scanning.SystemMachine Machine);
/// <summary>What the background part of a workstation sends without an account: the machine is on today. Logs: its scan and device reports.</summary>
public sealed record PresenceReport(string Host, string? Unit, string Ids, LogUpload[]? Logs = null);
/// <summary>One machine's attendance: the days it was on within the last 30 (the server's days), and the last one ever.</summary>
public sealed record PresenceRow(string Ids, string Host, string? Unit, DateOnly Last, List<DateOnly> Days);
public sealed record MasterBlob(string Json, string SigB64);
public sealed record LiveSessionInfo(string Machine, DateTimeOffset Since, DateTimeOffset Beat);
public sealed record AccountInfo(string Username, AccountRole Role, string? Unit, bool MustChange, bool HasSigningKey, LiveSessionInfo? Session);
public sealed record SigningKeyPush(string WrappedB64, string SaltB64);
public sealed record UnitAccountsRequest(string Password);
public sealed record UnitAccountsResult(string[] Created);
public sealed record GuestSetting(bool Enabled);
public sealed record LogQuery(DateTimeOffset? From = null, DateTimeOffset? To = null, string? Action = null, string? User = null, string? Host = null, int Skip = 0, int Take = 200);
/// <summary>A JSON text plus its admin signature over the exact bytes of that text (app release manifest, server list).</summary>
public sealed record SignedJson(string Json, string SigB64);
