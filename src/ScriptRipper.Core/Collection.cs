using System.Security.Cryptography;
using System.Text.Json;

namespace ScriptRipper.Core;

public sealed record ScriptEntry(string Name, string Archive, string RelativePath, string FullPath,
    string Sha256, long Size, string Status, string AnalysisStatus, string Error)
{
    public string SourcePath { get; init; } = "";
    public string SizeLabel => Size < 1024 ? $"{Size} B" : Size < 1048576 ? $"{Size / 1024d:N1} KB" : $"{Size / 1048576d:N1} MB";
}

public sealed record ScriptCollection(string Root, string Version, IReadOnlyList<ScriptEntry> Scripts, string Summary)
{
    public static ScriptCollection Open(string location)
    {
        var root = Path.GetFullPath(File.Exists(location) ? Path.GetDirectoryName(location)! : location);
        var manifest = Path.Combine(root, "manifest.json");
        var entries = new List<ScriptEntry>();
        if (File.Exists(manifest))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            var json = doc.RootElement;
            if (json.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("Unsupported extraction manifest version.");
            foreach (var s in json.GetProperty("scripts").EnumerateArray())
            {
                var relative = Text(s, "output");
                var full = relative.Length == 0 ? "" : Paths.ContainedFile(root, relative);
                entries.Add(new(Text(s, "name"), Text(s, "archive"), Text(s, "path"), full,
                    Text(s, "sha256"), s.TryGetProperty("decodedSize", out var n) ? n.GetInt64() : 0,
                    Text(s, "status"), Text(s, "analysisStatus"), Text(s, "error") + Text(s, "analysisError")));
            }
            var errors = json.TryGetProperty("summary", out var summary) && summary.TryGetProperty("errors", out var error) ? error.GetInt32() : 0;
            var edition = Text(json, "gameEdition");
            var version = Text(json, "gameFileVersion");
            var versionLabel = edition.Length > 0
                ? (char.ToUpperInvariant(edition[0]) + edition[1..] + (version.Length > 0 ? " " + version : ""))
                : version;
            return new(root, versionLabel, entries, $"{entries.Count:N0} scripts, {errors:N0} extraction errors");
        }
        var reportPath = Path.Combine(root, "report.json");
        if (File.Exists(reportPath))
        {
            var report = JsonSerializer.Deserialize<List<BatchResult>>(File.ReadAllText(reportPath)) ?? throw new InvalidDataException("Invalid named-output report.");
            foreach (var result in report)
            {
                var script = Paths.ContainedFile(root, result.Script);
                var source = result.Source is null ? "" : Paths.ContainedFile(root, result.Source);
                entries.Add(new(result.Name, result.Archive, result.Script, script, result.Sha256,
                    File.Exists(script) ? new FileInfo(script).Length : 0, File.Exists(script) ? "ok" : "error",
                    result.Status, result.Error ?? "") { SourcePath = source });
            }
            return new(root, "Named scripts", entries, $"{entries.Count:N0} named scripts");
        }
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
        foreach (var file in Directory.EnumerateFiles(root, "*.ysc", SearchOption.TopDirectoryOnly).Order())
        {
            var safe = Paths.ContainedFile(root, Path.GetFileName(file));
            entries.Add(new(Path.GetFileName(file), "Imported folder", Path.GetFileName(file), safe, "", new FileInfo(file).Length, "ok", "Not inspected", ""));
        }
        if (entries.Count == 0) throw new InvalidDataException("Choose an extraction collection with manifest.json or a folder containing decoded .ysc files.");
        return new(root, "Imported scripts", entries, $"{entries.Count:N0} imported scripts");
    }

    private static string Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";

    public static async Task VerifyAsync(ScriptEntry entry, CancellationToken token)
    {
        if (entry.Status != "ok" || !File.Exists(entry.FullPath)) throw new InvalidDataException("This script was not extracted successfully.");
        if (new FileInfo(entry.FullPath).Length > 128L * 1024 * 1024) throw new InvalidDataException("Script exceeds the 128 MB resource limit.");
        if (entry.Sha256.Length == 0) return;
        await using var stream = File.OpenRead(entry.FullPath);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
        if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Script hash differs from the collection manifest.");
    }
}

public static class Paths
{
    public static string ContainedFile(string root, string relative)
    {
        root = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (Path.IsPathRooted(relative) || !full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Collection path escapes its root.");
        for (var at = full; at is not null; at = Path.GetDirectoryName(at))
        {
            if ((File.Exists(at) || Directory.Exists(at)) && (File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked collection paths are not supported.");
        }
        return full;
    }

    public static string NewRun(string parent, string kind)
    {
        parent = Path.GetFullPath(parent);
        for (var at = parent; at is not null; at = Path.GetDirectoryName(at))
            if (File.Exists(Path.Combine(at, "GTA5.exe")) || File.Exists(Path.Combine(at, "GTA5_Enhanced.exe")))
                throw new InvalidOperationException("Choose an output folder outside the game installation.");
        Directory.CreateDirectory(parent);
        return Path.Combine(parent, $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}");
    }
}
