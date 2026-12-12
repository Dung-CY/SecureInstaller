namespace Installer.Updater.Tests;

/// <summary>Microsoft Update Catalog pages written by hand from the real markup (Search.aspx result rows, DownloadDialog.aspx script).</summary>
static class CatalogPages
{
    public static string Row(Guid id, string title, string products, string date, string version, int n = 0) => $"""
        	</tr><tr id="{id}_R{n}">
        		<td class="resultsbottomBorder resultspadding resultsIconWidth " id="{id}_C0_R{n}">
                            </td><td class="resultsbottomBorder resultspadding" id="{id}_C1_R{n}">
                                <a id='{id}_link' href= "javascript:void(0);" onclick='goToDetails("{id}");' class="contentTextItemSpacerNoBreakLink">
                                    {title}
                                </a>
                            </td><td class="resultsbottomBorder resultspadding" id="{id}_C2_R{n}">
                                {products}
                            </td><td class="resultsbottomBorder resultspadding" id="{id}_C3_R{n}">
                                Drivers (Printers)
                            </td><td class="resultsbottomBorder resultspadding " id="{id}_C4_R{n}">
                                {date}
                            </td><td class="resultsbottomBorder resultspadding" id="{id}_C5_R{n}">
                                {version}
                            </td><td class="resultsbottomBorder resultspadding resultsSizeWidth" id="{id}_C6_R{n}">
                               <span id="{id}_size">1.7 MB</span>
                               <span class="noDisplay" id="{id}_originalSize">1747628</span>
                            </td><td class="resultsbottomBorder resultsButtonWidth" id="{id}_C7_R{n}">
                                    <input id="{id}" class="flatBlueButtonDownload focus-only" type="button" value='Download' />
                                </td>
        """;

    public static string Search(params string[] rows) => $"""
        <html><body><table class="resultsBorderSpacing" id="ctl00_catalogBody_updateMatches">
        	<tr id="headerRow"><th class="resultsHeader">Title</th></tr>
        {string.Join("\n", rows)}
        	</tr>
        </table></body></html>
        """;

    public const string NoResults = """
        <html><body>
        <span id="ctl00_catalogBody_noResultText">We did not find any results for </span>
        <div id="ctl00_catalogBody_noResults" class="noResultsSpacing"></div>
        </body></html>
        """;

    /// <summary>The catalog's busy page: HTTP 200, neither rows nor the no-result marker.</summary>
    public const string Error = """
        <html><body><div id="ctl00_catalogBody_errorPanel">
        <span>The website has encountered a problem</span><span>[Error number: 8DDD0010]</span></div></body></html>
        """;

    public static string Download(Guid id, string url) => $$"""
        <html><head><script type="text/javascript">
        var downloadInformation = new Array();
        downloadInformation[0] = new Object();
        downloadInformation[0].updateID ='{{id}}';
        downloadInformation[0].isHotFix =false;
        downloadInformation[0].enTitle ='Canon - Printer';
        downloadInformation[0].files = new Array();
        downloadInformation[0].files[0] = new Object();
        downloadInformation[0].files[0].url = '{{url}}';
        downloadInformation[0].files[0].digest = 'J/O4GCHPvbSYgD/2zcKFugs4cCg=';
        downloadInformation[0].files[1] = new Object();
        downloadInformation[0].files[1].url = 'https://catalog.s.download.windowsupdate.com/second.cab';
        </script></head></html>
        """;
}
