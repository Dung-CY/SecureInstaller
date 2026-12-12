using System.ServiceProcess;
using Installer.Core.Drivers;
using Installer.Core.Errors;
using Xunit;

namespace Installer.Core.Tests.Drivers;

public class ServiceRestartTests
{
    /// <summary>Stops after a number of polls; never = stays in StopPending.</summary>
    sealed class FakeService(TimeSpan stopTakes) : WindowsDeviceRepairPlatform.IService
    {
        public List<string> Calls { get; } = new();
        public TimeSpan Waited;
        ServiceControllerStatus _s = ServiceControllerStatus.Running;
        public ServiceControllerStatus Status => _s == ServiceControllerStatus.StopPending && Waited >= stopTakes ? _s = ServiceControllerStatus.Stopped : _s;
        public void Stop() { Calls.Add("stop"); _s = ServiceControllerStatus.StopPending; }
        public void Start() { Calls.Add("start"); _s = ServiceControllerStatus.Running; }
        public void Continue() => Calls.Add("continue");
        public Task Delay(TimeSpan t, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Waited += t; return Task.CompletedTask; }
    }

    [Fact]
    public async Task A_slow_stop_is_still_followed_by_the_start()
    {
        var s = new FakeService(TimeSpan.FromMinutes(5));
        await WindowsDeviceRepairPlatform.RestartAsync(s, s.Delay, default);
        Assert.Equal(new[] { "stop", "start" }, s.Calls);
    }

    [Fact]
    public async Task Cancelled_after_the_stop_it_still_starts_cancelled_before_it_never_stops()
    {
        var s = new FakeService(TimeSpan.FromMinutes(1));
        using var cts = new CancellationTokenSource();
        await WindowsDeviceRepairPlatform.RestartAsync(s, (t, ct) => { cts.Cancel(); return s.Delay(t, ct); }, cts.Token);
        Assert.Equal(new[] { "stop", "start" }, s.Calls);
        s = new FakeService(TimeSpan.Zero);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsDeviceRepairPlatform.RestartAsync(s, s.Delay, cts.Token));
        Assert.Empty(s.Calls);
    }

    [Fact]
    public async Task A_service_that_never_stops_is_given_up_after_a_long_wait()
    {
        var s = new FakeService(TimeSpan.MaxValue);
        var ex = await Assert.ThrowsAsync<UserMessageException>(() => WindowsDeviceRepairPlatform.RestartAsync(s, s.Delay, default));
        Assert.Equal(Strings.RepairServiceStuck, ex.Message);
        Assert.InRange(s.Waited, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(11));
    }
}
