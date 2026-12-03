using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace ScriptRipper.App;

internal static class Program
{
    private sealed record WorkerRequest(string Input, string Output);
    private sealed record WorkerResponse(bool Ok, string? Error, bool Recycle);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--decompile-pool")
            return RunDecompilePool(ParseOptionalFlag(args, 1, "--crossmap"));

        if (args.Length >= 3 && args[0] == "--decompile-worker")
            return RunSingleWorker(args[1], args[2], ParseOptionalFlag(args, 3, "--crossmap"));

        if (args.Length >= 3 && args[0] == "--convert-collection")
            return RunConvertCollection(args[1], args[2], ParseOptionalFlag(args, 3, "--crossmap"));

        if (args.Length >= 4 && args[0] == "--generate-crossmap")
            return RunGenerateCrossmap(args[1], args[2], args[3], ParseOptionalFlag(args, 4, "--ref-crossmap"));

        if (args.Length >= 3 && args[0] == "--chain-crossmap")
            return RunChainCrossmap(args[1], args[2..]);

        return RunGui();
    }

    private static string? ParseOptionalFlag(string[] args, int startIndex, string flagName)
    {
        for (int i = startIndex; i < args.Length; i++)
        {
            if (args[i] == flagName && i + 1 < args.Length)
                return args[i + 1];
        }
        return null;
    }

    private static int RunDecompilePool(string? crossmapPath)
    {
        try
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            Decompiler.DecompilerEngine.WarmUp(crossmapPath);
            Console.Out.WriteLine("READY");
            Console.Out.Flush();

            while (Console.In.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                WorkerResponse response;
                try
                {
                    var req = JsonSerializer.Deserialize<WorkerRequest>(line)
                        ?? throw new InvalidDataException("Invalid worker request.");
                    Decompiler.DecompilerEngine.Decompile(req.Input, req.Output, crossmapPath);
                    var recycle = false;
                    if (GC.GetTotalMemory(false) > 512L * 1024 * 1024 || Environment.WorkingSet > 1536L * 1024 * 1024)
                    {
                        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                        recycle = Environment.WorkingSet > 1536L * 1024 * 1024;
                    }
                    response = new WorkerResponse(true, null, recycle);
                }
                catch (Exception ex)
                {
                    response = new WorkerResponse(false, ex.Message, true);
                }

                Console.Out.WriteLine(JsonSerializer.Serialize(response));
                Console.Out.Flush();
                if (response.Recycle) return 0;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static int RunSingleWorker(string input, string output, string? crossmapPath)
    {
        try
        {
            Decompiler.DecompilerEngine.Decompile(input, output, crossmapPath);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(output + ".error.txt", ex.ToString());
            return 1;
        }
    }

    private static int RunConvertCollection(string collectionPath, string outputPath, string? crossmapPath)
    {
        try
        {
            return RunConvertCollectionAsync(collectionPath, outputPath, crossmapPath).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static async Task<int> RunConvertCollectionAsync(string collectionPath, string outputPath, string? crossmapPath)
    {
        var collection = await Task.Run(() => ScriptRipper.Core.ScriptCollection.Open(collectionPath));
        await using var pool = new DecompilerPool(crossmapPath: crossmapPath);
        var results = await ScriptRipper.Core.BatchProcessor.RunAsync(collection.Scripts, outputPath, pool.RunAsync,
            (done, total, result) => Console.WriteLine($"{done}/{total} {result.Status}: {result.Name}"), CancellationToken.None);
        return results.Any(r => r.Status == "failed") ? 2 : 0;
    }

    private static int RunGenerateCrossmap(string refPath, string targetPath, string outputPath, string? refCrossmapPath)
    {
        try
        {
            var reference = ScriptRipper.Core.ScriptCollection.Open(refPath);
            var target = ScriptRipper.Core.ScriptCollection.Open(targetPath);
            var report = Decompiler.CrossmapGenerator.GenerateFromScripts(
                reference.Scripts.Where(s => s.Status == "ok").Select(s => (s.Name, s.FullPath)),
                target.Scripts.Where(s => s.Status == "ok").Select(s => (s.Name, s.FullPath)),
                outputPath,
                refCrossmapPath);
            Console.WriteLine(
                $"Generated {report.OutputPath}: {report.MappedNatives} mapped, {report.DirectNatives} direct, " +
                $"{report.AmbiguousSkipped} ambiguous skipped, {report.UnmappedTargetNatives} unmapped " +
                $"({report.MatchedWholeScripts}/{report.ScriptsCompared} whole scripts, {report.MatchedFunctions} functions matched).");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static int RunChainCrossmap(string outputPath, string[] tablePaths)
    {
        try
        {
            var count = Decompiler.CrossmapGenerator.ChainTables(tablePaths, outputPath);
            Console.WriteLine($"Wrote {count} crossmap entries to {Path.GetFullPath(outputPath)}.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    // Keep WPF types out of Main so CLI/worker modes don't load WPF assemblies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunGui()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
