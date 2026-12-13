namespace Installer.Core.Install;

/// <summary>The part of a verbose MSI log that tells why it failed: the lines up to the first "Return value 3", else the end of the file.</summary>
public static class MsiLogExcerpt
{
    public const int MaxChars = 6000;
    const int Before = 40, After = 4, MaxLine = 400;

    /// <summary>Null when the file cannot be read; never throws.</summary>
    public static string? Read(string? path)
    {
        if (path is null) return null;
        try
        {
            var lines = new Queue<string>();
            var after = -1;
            using var f = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (after != 0 && f.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                lines.Enqueue(line.Length > MaxLine ? line[..MaxLine] + "…" : line);
                if (after > 0) after--;
                else if (line.Contains("Return value 3", StringComparison.OrdinalIgnoreCase)) after = After;
                if (lines.Count > Before + After) lines.Dequeue();
            }
            var text = string.Join(Environment.NewLine, lines);
            return text.Length == 0 ? null : text.Length > MaxChars ? text[^MaxChars..] : text;
        }
        catch (Exception) { return null; }
    }
}
