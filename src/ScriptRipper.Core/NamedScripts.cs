using System.Security.Cryptography;
using System.Text;

namespace ScriptRipper.Core;

public sealed record NamedScript(ScriptEntry Entry, string RelativePath);

public static class NamedScripts
{
    public static IReadOnlyList<NamedScript> Plan(IEnumerable<ScriptEntry> entries)
    {
        var groups = entries.GroupBy(e => SafeName(e.Name), StringComparer.OrdinalIgnoreCase);
        var result = new List<NamedScript>();
        foreach (var group in groups)
        {
            foreach (var entry in group)
            {
                var path = group.Key;
                if (group.Count() > 1)
                {
                    var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Archive + "!" + entry.RelativePath))).ToLowerInvariant()[..12];
                    var container = Path.GetFileName(entry.Archive.Replace('!', '/').Replace('\\', '/'));
                    container = string.Concat(container.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    if (container.Length > 60) container = container[..60];
                    path = Path.Combine("variants", container + "-" + identity, group.Key);
                }
                result.Add(new(entry, path));
            }
        }
        if (result.Select(x => x.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new InvalidDataException("Collection has duplicate script provenance; cannot allocate unique named outputs.");
        return result;
    }

    public static string SafeName(string source)
    {
        var name = Path.GetFileName(source.Replace('\\', '/'));
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (name.Length == 0) name = "script.ysc";
        if (!name.EndsWith(".ysc", StringComparison.OrdinalIgnoreCase)) name += ".ysc";
        if (name.Length > 180) name = name[..176] + ".ysc";
        var stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase)) name = "_" + name;
        return name;
    }

    public static async Task<string> CopyAsync(NamedScript script, string root, CancellationToken token)
    {
        var entry = script.Entry;
        if (entry.Status != "ok" || !File.Exists(entry.FullPath))
            throw new InvalidDataException("This script was not extracted successfully.");
        var sourceLength = new FileInfo(entry.FullPath).Length;
        if (sourceLength > 128L * 1024 * 1024)
            throw new InvalidDataException("Script exceeds the 128 MB resource limit.");

        var target = Paths.ContainedFile(root, script.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        using var hasher = entry.Sha256.Length > 0 ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        var buffer = new byte[128 * 1024];
        try
        {
            await using (var input = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.SequentialScan))
            await using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length))
            {
                int read;
                while ((read = await input.ReadAsync(buffer, token)) > 0)
                {
                    hasher?.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                }
            }
            if (hasher is not null)
            {
                var hash = Convert.ToHexString(hasher.GetHashAndReset());
                if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Script hash differs from the collection manifest.");
            }
            await ScriptCollection.VerifyAsync(entry with { FullPath = target }, token);
            return target;
        }
        catch
        {
            try { if (File.Exists(target)) File.Delete(target); } catch { }
            throw;
        }
    }
}
