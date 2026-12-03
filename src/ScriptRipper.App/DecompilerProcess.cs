using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ScriptRipper.Core;

namespace ScriptRipper.App;

internal static class DecompilerProcess
{
    public static async Task RunAsync(string input, string output, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var exit = await ToolRunner.RunAsync(Path.Combine(AppContext.BaseDirectory, "ScriptRipper-CE.exe"),
                ["--decompile-worker", input, output], Path.GetDirectoryName(input)!, _ => { }, timeout.Token);
            if (exit == 0) return;
            var errorFile = output + ".error.txt";
            var error = File.Exists(errorFile) ? await File.ReadAllTextAsync(errorFile, token) : $"Decompiler worker exit {exit}";
            throw new InvalidDataException(error);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Decompiler exceeded the three-minute limit for this script. Other scripts will continue.");
        }
    }
}

// Reuses worker processes so native/function databases stay loaded between scripts.
internal sealed class DecompilerPool : IAsyncDisposable
{
    private sealed record WorkerRequest(string Input, string Output);
    private sealed record WorkerResponse(bool Ok, string? Error, bool Recycle);

    private sealed class Worker : IDisposable
    {
        public Process Process { get; }
        public StreamWriter Stdin { get; }
        public StreamReader Stdout { get; }
        private readonly Task<string> stderrTask;

        private Worker(Process process)
        {
            Process = process;
            Stdin = process.StandardInput;
            Stdout = process.StandardOutput;
            stderrTask = process.StandardError.ReadToEndAsync();
        }

        public static async Task<Worker> StartAsync(string exePath, CancellationToken token)
        {
            var start = new ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                WorkingDirectory = AppContext.BaseDirectory
            };
            start.ArgumentList.Add("--decompile-pool");
            var process = new Process { StartInfo = start };
            if (!process.Start())
            {
                process.Dispose();
                throw new InvalidOperationException("Could not start decompiler worker.");
            }
            var worker = new Worker(process);
            try
            {
                using var reg = token.Register(() => worker.KillSafe());
                var ready = await worker.Stdout.ReadLineAsync(token);
                if (ready != "READY")
                {
                    var err = await worker.TryReadStderrAsync();
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "Decompiler worker failed to initialize." : err);
                }
                return worker;
            }
            catch
            {
                worker.Dispose();
                throw;
            }
        }

        public async Task<string> TryReadStderrAsync()
        {
            try
            {
                var finished = await Task.WhenAny(stderrTask, Task.Delay(250));
                return finished == stderrTask ? stderrTask.Result.Trim() : "";
            }
            catch { return ""; }
        }

        public void KillSafe()
        {
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
            catch { }
        }

        public void Dispose()
        {
            try { Stdin.Close(); } catch { }
            try
            {
                if (!Process.HasExited && !Process.WaitForExit(300))
                    Process.Kill(entireProcessTree: true);
            }
            catch { }
            Process.Dispose();
        }
    }

    private readonly string exePath;
    private readonly ConcurrentStack<Worker> idle = new();
    private readonly ConcurrentDictionary<Worker, byte> live = new();
    private volatile bool disposed;

    public DecompilerPool(string? executablePath = null)
    {
        exePath = executablePath ?? Path.Combine(AppContext.BaseDirectory, "ScriptRipper-CE.exe");
    }

    public async Task RunAsync(string input, string output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (disposed) throw new ObjectDisposedException(nameof(DecompilerPool));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));

        Worker? worker = null;
        while (idle.TryPop(out var candidate))
        {
            if (!candidate.Process.HasExited)
            {
                worker = candidate;
                break;
            }
            live.TryRemove(candidate, out _);
            candidate.Dispose();
        }

        try
        {
            if (worker is null)
            {
                worker = await Worker.StartAsync(exePath, timeout.Token);
                live.TryAdd(worker, 0);
            }

            using var killRegistration = timeout.Token.Register(() => worker.KillSafe());
            var payload = JsonSerializer.Serialize(new WorkerRequest(input, output));
            await worker.Stdin.WriteLineAsync(payload.AsMemory(), timeout.Token);
            await worker.Stdin.FlushAsync(timeout.Token);

            var line = await worker.Stdout.ReadLineAsync(timeout.Token);
            if (line is null)
            {
                var err = await worker.TryReadStderrAsync();
                Discard(worker);
                worker = null;
                throw new InvalidDataException(string.IsNullOrWhiteSpace(err) ? "Decompiler worker exited unexpectedly." : err);
            }

            var response = JsonSerializer.Deserialize<WorkerResponse>(line)
                ?? throw new InvalidDataException("Invalid decompiler worker response.");

            if (response.Recycle || !response.Ok || disposed || worker.Process.HasExited)
            {
                Discard(worker);
                worker = null;
            }
            else
            {
                idle.Push(worker);
                worker = null;
            }

            if (!response.Ok)
                throw new InvalidDataException(response.Error ?? "Decompiler worker failed.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            if (worker is not null) Discard(worker);
            throw new TimeoutException("Decompiler exceeded the three-minute limit for this script. Other scripts will continue.");
        }
        catch
        {
            if (worker is not null) Discard(worker);
            throw;
        }
    }

    private void Discard(Worker worker)
    {
        live.TryRemove(worker, out _);
        worker.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        disposed = true;
        foreach (var worker in live.Keys)
        {
            if (live.TryRemove(worker, out _))
                worker.Dispose();
        }
        while (idle.TryPop(out var worker))
            worker.Dispose();
        return ValueTask.CompletedTask;
    }
}
