using Installer.Core.Model;

namespace Installer.Core.Server;

public enum AccountRole { Admin, Centre, Unit, Guest }

public static class PackageVisibility
{
    public static bool Visible(PackageEntry p, AccountRole r) => r switch
    {
        AccountRole.Admin => true,
        AccountRole.Centre => !p.Hidden,
        AccountRole.Unit => !p.Hidden && p.ForUnit,
        _ => !p.Hidden && p.ForGuest,
    };
}
