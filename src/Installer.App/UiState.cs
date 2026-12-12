using System.IO;
using System.Text.Json;

namespace Installer.App;

/// <summary>What the window remembers on this machine (%LOCALAPPDATA%\SecureInstaller\ui.json). Never throws: a missing, broken or
/// unwritable file means the default, an open side panel.</summary>
public sealed record UiState(bool SidePanelOpen = true)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SecureInstaller", "ui.json");

    public static UiState Load(string? path = null)
    {
        try { return JsonSerializer.Deserialize<UiState>(File.ReadAllText(path ?? FilePath), Options) ?? new(); }
        catch (Exception) { return new(); }
    }

    public void Save(string? path = null)
    {
        try
        {
            var p = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception) { }
    }
}
