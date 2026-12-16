using System.IO;
using Installer.App.Converters;
using Installer.Core.Drivers;
using Installer.Core.Install;
using Installer.Core.Platform;
using Installer.Core.Scanning;
using Installer.Core.Server;
using Installer.Core.Vault;
using Installer.Core.Versioning;

namespace Installer.App;

/// <summary>The starts without a window: "--background" (by the scheduled task, as SYSTEM) and "--register-background" (by the MSI).</summary>
internal static class Background
{
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SecureInstaller");

    static void Log(Exception ex) => CrashLog.Append(ex, Path.Combine(DataDir, "logs", "chay-ngam.log"));

    public static int Run()
    {
        try
        {
            if (!ClientInstall.IsInstalledCopy(AppContext.BaseDirectory, ClientInstall.DefaultInstallDir)
                || ServerConfig.TryLoad(AppContext.BaseDirectory) is not { IsUsable: true } cfg) return 1;
            ServerClient client;
            try { client = ServerClient.Connect(cfg); }
            catch (ServerUnreachableException) { return 0; }   // server off or the PC not on the network: the next run tries again
            var (wmi, reg, events) = (new Wmi(), new RegistryReader(), new EventLogReader());
            var key = MachineKey.Get();
            var pc = new BackgroundPc(() => new HardwareScanner(wmi, new SystemInfo(), new DeviceDates()).Scan(),
                c => MachineScanner.ForThisPc().ScanAsync(c, null, default), () => UsbDevices.Scan(wmi), new DeviceHealth(wmi, reg, events).Read,
                ComputerName.PendingName, DisplayText.Of, new LastScanCache(cfg.VaultId, key), new BackgroundSettings(cfg.VaultId, key),
                Path.Combine(DataDir, DriverReports.StateFile),
                new InstalledAppsScanner(reg, new InstallMarker(reg, new RegistryWriter())).FindForPackage, DataDir);
            using (client) BackgroundRun.RunAsync(client, cfg, pc, UpdateHost.Real(Log), Log).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Log(ex); return 1; }
    }

    /// <summary>False when a task could not be registered; the next start of the program tries again.</summary>
    public static bool Register()
    {
        var ok = true;
        try { BackgroundTask.Ensure(Path.Combine(ClientInstall.DefaultInstallDir, ClientInstall.ExeName)); }
        catch (Exception ex) { Log(ex); ok = false; }
        try { NoticeTask.Ensure(Path.Combine(ClientInstall.DefaultInstallDir, "SecureInstaller.ThongBao.exe")); }
        catch (Exception ex) { Log(ex); ok = false; }
        return ok;
    }
}
