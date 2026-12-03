using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace ScriptRipper.Core;

public sealed record BatchResult(string Name, string Archive, string Sha256, string Status, string Script, string? Source, string? Error);

public static class BatchProcessor
{
    private static readonly JsonSerializerOptions ReportJsonOptions = new() { WriteIndented = true };

    public static int DefaultWorkers => Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    public static async Task<IReadOnlyList<BatchResult>> RunAsync(IEnumerable<ScriptEntry> entries, string output,
        Func<string, string, CancellationToken, Task> decompile, Action<int, int, BatchResult> progress,
        CancellationToken token, int workers = 0, bool generateSource = true)
    {
        var planned = NamedScripts.Plan(entries);
        if (Directory.Exists(output)) throw new IOException("Batch output already exists. Choose a new run.");
        Directory.CreateDirectory(output);
        var scripts = Path.Combine(output, "scripts");
        Directory.CreateDirectory(scripts);
        var results = new ConcurrentBag<BatchResult>();
        using var reportLock = new SemaphoreSlim(1);
        var complete = 0;
        var unsaved = 0;
        var lastSave = Stopwatch.GetTimestamp();

        async Task SaveReport()
        {
            var snapshot = results.OrderBy(r => r.Name).ThenBy(r => r.Archive).ToArray();
            var temp = Path.Combine(output, "report.json.tmp");
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(snapshot, ReportJsonOptions), CancellationToken.None);
            File.Move(temp, Path.Combine(output, "report.json"), overwrite: true);
            unsaved = 0;
            lastSave = Stopwatch.GetTimestamp();
        }

        // Process larger scripts first so long jobs start early.
        var ordered = planned.OrderByDescending(p => p.Entry.Size).ToArray();

        try
        {
            await Parallel.ForEachAsync(ordered, new ParallelOptions { MaxDegreeOfParallelism = workers > 0 ? workers : DefaultWorkers, CancellationToken = token }, async (plan, ct) =>
            {
                BatchResult result;
                string? sourceRelative = null;
                try
                {
                    var input = await NamedScripts.CopyAsync(plan, scripts, ct);
                    if (generateSource)
                    {
                        sourceRelative = Path.Combine("c", Path.ChangeExtension(plan.RelativePath, ".c"));
                        var target = Paths.ContainedFile(output, sourceRelative);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        // Write to a .partial file and rename once complete.
                        var partial = target + ".partial";
                        await decompile(input, partial, ct);
                        if (!File.Exists(partial) || new FileInfo(partial).Length == 0) throw new InvalidDataException("Decompiler produced no source.");
                        File.Move(partial, target);
                    }
                    result = new(plan.Entry.Name, plan.Entry.Archive, plan.Entry.Sha256, generateSource ? "decompiled" : "exported", Path.Combine("scripts", plan.RelativePath), sourceRelative, null);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    result = new(plan.Entry.Name, plan.Entry.Archive, plan.Entry.Sha256, "failed", Path.Combine("scripts", plan.RelativePath), null, ex.Message);
                }
                results.Add(result);
                await reportLock.WaitAsync(CancellationToken.None);
                try
                {
                    var done = ++complete;
                    unsaved++;
                    if (unsaved >= 32 || Stopwatch.GetElapsedTime(lastSave).TotalSeconds >= 1.5)
                        await SaveReport();
                    progress(done, planned.Count, result);
                }
                finally { reportLock.Release(); }
            });
        }
        finally
        {
            await reportLock.WaitAsync(CancellationToken.None);
            try { await SaveReport(); }
            finally { reportLock.Release(); }
        }
        return results.OrderBy(r => r.Name).ThenBy(r => r.Archive).ToArray();
    }
}
