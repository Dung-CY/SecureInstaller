using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Installer.Updater.Winget;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("Installer.Updater.Tests.CleaningTestFramework", "Installer.Updater.Tests")]

namespace Installer.Updater.Tests;

/// <summary>xUnit's own framework that removes the run's temp folder before it reports the run as finished
/// (disposing the framework or ProcessExit is too late: the test host is killed by then).</summary>
public sealed class CleaningTestFramework(IMessageSink sink) : XunitTestFramework(sink)
{
    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName name) => new Executor(name, SourceInformationProvider, DiagnosticMessageSink);

    sealed class Executor(AssemblyName name, ISourceInformationProvider source, IMessageSink diagnostics) : XunitTestFrameworkExecutor(name, source, diagnostics)
    {
        protected override async void RunTestCases(IEnumerable<IXunitTestCase> cases, IMessageSink sink, ITestFrameworkExecutionOptions options)
        {
            using var runner = new Runner(TestAssembly, cases, DiagnosticMessageSink, sink, options);
            await runner.RunAsync();
        }
    }

    sealed class Runner(ITestAssembly assembly, IEnumerable<IXunitTestCase> cases, IMessageSink diagnostics, IMessageSink sink, ITestFrameworkExecutionOptions options)
        : XunitTestAssemblyRunner(assembly, cases, diagnostics, sink, options)
    {
        protected override async Task BeforeTestAssemblyFinishedAsync()
        {
            await base.BeforeTestAssemblyFinishedAsync();
            Fixtures.Clean();
        }
    }
}

/// <summary>Answers every request from a function; records what was asked. No real network.</summary>
sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = new();
    public Func<HttpRequestMessage, HttpResponseMessage> Answer { get; set; } = answer;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(Answer(request));
    }
}

static class Fixtures
{
    public const string Cdn = "https://cdn.winget.microsoft.com/cache/";
    public static readonly byte[] ChromeHash = Convert.FromHexString("BB3BCDA90011223344556677889900AABBCCDDEEFF00112233445566778899AA");

    static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "si-capnhat-tests");
    /// <summary>Everything this run writes; removed at its end by <see cref="CleaningTestFramework"/>.</summary>
    public static readonly string RunDir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N")[..8]);

    /// <summary>Deletes this run's folder and what crashed runs left more than a day ago (a run still going keeps its own).</summary>
    public static void Clean()
    {
        SqliteConnection.ClearAllPools();
        if (!Directory.Exists(TempRoot)) return;
        foreach (var d in Directory.GetDirectories(TempRoot).Where(d => d == RunDir || Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)))
            try { Directory.Delete(d, true); } catch { }
        try { Directory.Delete(TempRoot); } catch { }   // only when empty
    }

    public static string NewDir()
    {
        var d = Path.Combine(RunDir, "Dự án " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static HttpResponseMessage Bytes(byte[] body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new ByteArrayContent(body) };

    public static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>source2.msix (a zip) holding Public/index.db with the spec §4 tables.</summary>
    public static byte[] Msix(params (string Id, string Name, string Moniker, string Latest, string Publisher, string NormName, byte[] Hash)[] rows)
    {
        var dir = NewDir();
        var db = Path.Combine(dir, "index.db");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE packages(rowid INTEGER PRIMARY KEY, id TEXT NOT NULL, name TEXT NOT NULL, moniker TEXT, latest_version TEXT NOT NULL,
                    arp_min_version TEXT, arp_max_version TEXT, hash BLOB);
                CREATE TABLE norm_names2(norm_name TEXT NOT NULL, package INT64 NOT NULL);
                CREATE TABLE norm_publishers2(norm_publisher TEXT NOT NULL, package INT64 NOT NULL);
                """;
            cmd.ExecuteNonQuery();
            var n = 0;
            foreach (var r in rows)
            {
                n++;
                var ins = c.CreateCommand();
                ins.CommandText = """
                    INSERT INTO packages(rowid,id,name,moniker,latest_version,hash) VALUES($n,$id,$name,$mon,$latest,$hash);
                    INSERT INTO norm_names2 VALUES($norm,$n);
                    INSERT INTO norm_publishers2 VALUES($pub,$n);
                    """;
                ins.Parameters.AddWithValue("$n", n);
                ins.Parameters.AddWithValue("$id", r.Id);
                ins.Parameters.AddWithValue("$name", r.Name);
                ins.Parameters.AddWithValue("$mon", r.Moniker);
                ins.Parameters.AddWithValue("$latest", r.Latest);
                ins.Parameters.AddWithValue("$hash", r.Hash);
                ins.Parameters.AddWithValue("$norm", r.NormName);
                ins.Parameters.AddWithValue("$pub", r.Publisher);
                ins.ExecuteNonQuery();
            }
        }
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            z.CreateEntryFromFile(db, "Public/index.db");
            z.CreateEntry("AppxManifest.xml");
        }
        return ms.ToArray();
    }

    public static byte[] StandardMsix() => Msix(
        ("Google.Chrome", "Google Chrome", "chrome", "143.0.7499.41", "google", "googlechrome", ChromeHash),
        ("Mozilla.Firefox", "Mozilla Firefox", "firefox", "146.0", "mozilla", "mozillafirefox", Convert.FromHexString("01020304")),
        ("Notepad++.Notepad++", "Notepad++", "notepad++", "8.8.8", "notepad++", "notepad++", Convert.FromHexString("0A0B0C0D")),
        ("Acme.Tool", "Acme 50_Tool", "acmetool", "1.0", "acme", "acmetool", Convert.FromHexString("AABBCCDD")));

    public static byte[] VersionData(params (string V, string RelativePath, string Sha)[] versions)
    {
        var sb = new StringBuilder("sV: 1.0\nvD:\n");
        foreach (var v in versions) sb.Append($"- v: {v.V}\n  rP: {v.RelativePath}\n  s256H: {v.Sha}\n");
        return Mszip.Compress(Encoding.UTF8.GetBytes(sb.ToString()));
    }

    /// <summary>A merged winget manifest in the shape of Chrome's (spec §4).</summary>
    public static string ChromeManifest(string installerUrl = "https://dl.google.com/edgedl/chrome/install/GoogleChromeStandaloneEnterprise64.msi",
        string installerSha = "1111111111111111111111111111111111111111111111111111111111111111", string version = "143.0.7499.41") => $$"""
        PackageIdentifier: Google.Chrome
        PackageVersion: {{version}}
        PackageLocale: en-US
        Publisher: Google LLC
        PackageName: Google Chrome
        License: Freeware
        ShortDescription: A fast, secure, and free web browser built for the modern web.
        InstallerType: wix
        Scope: machine
        AppsAndFeaturesEntries:
        - DisplayVersion: 143.0.7499.41
          UpgradeCode: '{C1DFDF69-5945-32F2-A35E-EE94C99C7CF4}'
        Installers:
        - Architecture: x86
          InstallerUrl: https://dl.google.com/edgedl/chrome/install/GoogleChromeStandaloneEnterprise.msi
          InstallerSha256: 2222222222222222222222222222222222222222222222222222222222222222
          ProductCode: '{AAAAAAAA-0000-0000-0000-000000000086}'
        - Architecture: x64
          InstallerUrl: {{installerUrl}}
          InstallerSha256: {{installerSha}}
          ProductCode: '{AAAAAAAA-0000-0000-0000-000000000064}'
          InstallerSwitches:
            Silent: /qn
        - Architecture: arm64
          InstallerUrl: https://dl.google.com/edgedl/chrome/install/GoogleChromeStandaloneEnterprise_Arm64.msi
          InstallerSha256: 3333333333333333333333333333333333333333333333333333333333333333
        ManifestType: merged
        ManifestVersion: 1.10.0
        """;
}
