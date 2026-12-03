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
        if (args.Length == 1 && args[0] == "--decompile-pool")
            return RunDecompilePool();

        if (args.Length == 3 && args[0] == "--decompile-worker")
            return RunSingleWorker(args[1], args[2]);

        if (args.Length == 3 && args[0] == "--convert-collection")
            return RunConvertCollection(args[1], args[2]);

        return RunGui();
    }

    private static int RunDecompilePool()
    {
        try
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            Decompiler.DecompilerEngine.WarmUp();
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
                    Decompiler.DecompilerEngine.Decompile(req.Input, req.Output);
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

    private static int RunSingleWorker(string input, string output)
    {
        try
        {
            Decompiler.DecompilerEngine.Decompile(input, output);
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(output + ".error.txt", ex.ToString());
            return 1;
        }
    }

    private static int RunConvertCollection(string collectionPath, string outputPath)
    {
        try
        {
            return RunConvertCollectionAsync(collectionPath, outputPath).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static async Task<int> RunConvertCollectionAsync(string collectionPath, string outputPath)
    {
        var collection = await Task.Run(() => ScriptRipper.Core.ScriptCollection.Open(collectionPath));
        await using var pool = new DecompilerPool();
        var results = await ScriptRipper.Core.BatchProcessor.RunAsync(collection.Scripts, outputPath, pool.RunAsync,
            (done, total, result) => Console.WriteLine($"{done}/{total} {result.Status}: {result.Name}"), CancellationToken.None);
        return results.Any(r => r.Status == "failed") ? 2 : 0;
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
