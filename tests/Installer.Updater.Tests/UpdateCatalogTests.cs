using Installer.Updater.Drivers;

namespace Installer.Updater.Tests;

public class UpdateCatalogTests
{
    static readonly Guid A = Guid.Parse("0cea6c52-6ecd-4936-b0cc-b48fdddb9a87"), B = Guid.Parse("1978a9f2-1941-4f2c-99b6-3cb8b427294e");

    [Fact]
    public void ParseSearch_reads_rows()
    {
        var html = CatalogPages.Search(
            CatalogPages.Row(A, "Canon - Printer - 20.3.0.0", "Windows 10 and later drivers,Windows 10 S and Later Servicing Drivers", "5/14/2021", "20.3.0.0", 0),
            CatalogPages.Row(B, "Hewlett-Packard Company - Printers &amp; Scanners", "Windows 2000, Windows XP", "10/13/2003", "n/a", 1));
        var hits = UpdateCatalog.ParseSearch(html);
        Assert.Equal(2, hits.Count);
        Assert.Equal(new CatalogHit(A, "Canon - Printer - 20.3.0.0", "Windows 10 and later drivers,Windows 10 S and Later Servicing Drivers",
            new DateTime(2021, 5, 14), "20.3.0.0"), hits[0]);
        Assert.Equal("Hewlett-Packard Company - Printers & Scanners", hits[1].Title);
        Assert.Equal(new DateTime(2003, 10, 13), hits[1].Date);
        Assert.Null(hits[1].Version);
        Assert.Empty(UpdateCatalog.ParseSearch(CatalogPages.NoResults));
        Assert.True(UpdateCatalog.IsNoResult(CatalogPages.NoResults));
        Assert.False(UpdateCatalog.IsNoResult(CatalogPages.Error));
        Assert.False(UpdateCatalog.IsNoResult(html));
    }

    [Fact]
    public void ParseDownloadUrl_reads_first_file()
    {
        Assert.Equal("https://catalog.s.download.windowsupdate.com/msdownload/update/a.cab",
            UpdateCatalog.ParseDownloadUrl(CatalogPages.Download(A, "https://catalog.s.download.windowsupdate.com/msdownload/update/a.cab")));
        Assert.Null(UpdateCatalog.ParseDownloadUrl("<html>no script</html>"));
    }

    [Fact]
    public void SafeDownloadUri_rewrites_http_and_refuses_other_hosts()
    {
        Assert.Equal("https://catalog.s.download.windowsupdate.com/msdownload/a.cab",
            UpdateCatalog.SafeDownloadUri("http://catalog.s.download.windowsupdate.com/msdownload/a.cab")!.ToString());
        Assert.Equal("https://dl.download.microsoft.com/x/b.cab", UpdateCatalog.SafeDownloadUri("https://dl.download.microsoft.com/x/b.cab")!.ToString());
        Assert.Null(UpdateCatalog.SafeDownloadUri("https://evil.example/a.cab"));
        Assert.Null(UpdateCatalog.SafeDownloadUri("https://download.windowsupdate.com.evil.example/a.cab"));
        Assert.Null(UpdateCatalog.SafeDownloadUri("https://evilwindowsupdate.com/a.cab"));
        Assert.Null(UpdateCatalog.SafeDownloadUri("ftp://catalog.s.download.windowsupdate.com/a.cab"));
        Assert.Null(UpdateCatalog.SafeDownloadUri("https://user@catalog.s.download.windowsupdate.com/a.cab"));
        Assert.Null(UpdateCatalog.SafeDownloadUri("not a link"));
    }
}
