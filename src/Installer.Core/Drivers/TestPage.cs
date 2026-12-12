using System.Management;
using Installer.Core.Errors;

namespace Installer.Core.Drivers;

/// <summary>"In thử"; tests use a fake.</summary>
public interface ITestPage
{
    /// <summary>Sends Windows' own test page to this print queue. Slow (WMI): never on the UI thread. Throws when Windows refuses.</summary>
    void Print(string printer);
}

public sealed class WindowsTestPage : ITestPage
{
    public void Print(string printer)
    {
        using var searcher = new ManagementObjectSearcher(Query(printer));
        using var found = searcher.Get();
        using var queue = found.Cast<ManagementObject>().FirstOrDefault() ?? throw new UserMessageException(Strings.TestPageGone);
        Check(Convert.ToUInt32(queue.InvokeMethod("PrintTestPage", null)));
    }

    internal static string Query(string printer) =>
        $"SELECT * FROM Win32_Printer WHERE Name = '{printer.Replace(@"\", @"\\").Replace("'", @"\'")}'";

    /// <summary>Win32_Printer.PrintTestPage: 0 = sent, 5 = access denied, anything else is a Windows error.</summary>
    internal static void Check(uint code)
    {
        if (code != 0) throw new UserMessageException(code == 5 ? Strings.TestPageDenied : string.Format(Strings.TestPageFailed, "0x" + code.ToString("X")));
    }
}
