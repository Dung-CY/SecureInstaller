using Installer.Core.Vault;

namespace Installer.Core.Tests.Vault;

public class SessionLocksTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "SI_sess_" + Guid.NewGuid().ToString("N"));
    static readonly DateTimeOffset T = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);
    public SessionLocksTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Second_machine_is_refused_while_the_first_is_live()
    {
        var l = new SessionLocks(_root);
        Assert.Null(l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T));
        var holder = l.TryAcquire("NV01", "PTH-HC-02", "SER-B", T.AddMinutes(1));   // user name is case-insensitive
        Assert.NotNull(holder);
        Assert.Equal(("PTH-KT-01", T), (holder!.Machine, holder.Since));
    }

    [Fact]
    public void Same_machine_takes_its_lock_back_and_keeps_since()
    {
        var l = new SessionLocks(_root);
        l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T);
        Assert.Null(l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T.AddMinutes(1)));   // e.g. reopened after a crash
        Assert.Equal(T, Assert.Single(l.Active(T.AddMinutes(1))).Since);
    }

    [Fact]
    public void Lock_goes_stale_after_three_minutes_without_a_heartbeat()
    {
        var l = new SessionLocks(_root);
        l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T);
        Assert.NotNull(l.TryAcquire("nv01", "PTH-HC-02", "SER-B", T.AddMinutes(2.9)));
        Assert.Null(l.TryAcquire("nv01", "PTH-HC-02", "SER-B", T.AddMinutes(3)));     // stale -> taken over
        Assert.Equal("PTH-HC-02", Assert.Single(l.Active(T.AddMinutes(3))).Machine);
    }

    [Fact]
    public void Heartbeat_keeps_the_lock_alive_but_never_steals_or_recreates()
    {
        var l = new SessionLocks(_root);
        l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T);
        l.Beat("nv01", "SER-A", T.AddMinutes(2));
        Assert.NotNull(l.TryAcquire("nv01", "PTH-HC-02", "SER-B", T.AddMinutes(4)));   // beat at +2 keeps it live at +4

        l.ForceRelease("nv01");
        l.Beat("nv01", "SER-A", T.AddMinutes(5));                                     // admin removed it: beat must not recreate
        Assert.Empty(l.Active(T.AddMinutes(5)));

        l.TryAcquire("nv01", "PTH-HC-02", "SER-B", T.AddMinutes(6));
        l.Beat("nv01", "SER-A", T.AddMinutes(6));                                     // A lost it to B: no stealing
        Assert.Equal("SER-B", Assert.Single(l.Active(T.AddMinutes(6))).MachineId);
    }

    [Fact]
    public void Release_frees_only_our_own_lock()
    {
        var l = new SessionLocks(_root);
        l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T);
        l.Release("nv01", "SER-B");
        Assert.Single(l.Active(T));
        l.Release("nv01", "SER-A");
        Assert.Empty(l.Active(T));
    }

    [Fact]
    public void Unwritable_folder_lets_the_login_through()
    {
        File.WriteAllText(Path.Combine(_root, "sessions"), "block");   // a file where the folder should be
        var l = new SessionLocks(_root);
        Assert.Null(l.TryAcquire("nv01", "PTH-KT-01", "SER-A", T));
        Assert.Empty(l.Active(T));
    }
}
