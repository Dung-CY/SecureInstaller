using Installer.Core.Drivers;
using Installer.Core.Model;

namespace Installer.Core.Server;

public enum AccountRole { Admin, Centre, Unit, Guest }

public static class PackageVisibility
{
    /// <summary>Drivers (hidden packages listed in c.Drivers) are fetchable by every role; c = the full catalog.</summary>
    public static bool Visible(PackageEntry p, AccountRole r, Catalog? c = null) => r switch
    {
        _ when c is not null && DriverIds.IsDriver(c, p.Id) => true,
        AccountRole.Admin => true,
        AccountRole.Centre => !p.Hidden,
        AccountRole.Unit => !p.Hidden && p.ForUnit,
        _ => !p.Hidden && p.ForGuest,
    };
}
