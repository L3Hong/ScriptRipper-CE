using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ScriptRipper.Core;

if (args.FirstOrDefault() == "--wait")
{
    await Task.Delay(30000);
    return 0;
}

if (args.FirstOrDefault() == "--echo")
{
    Console.WriteLine(args[1]);
    Console.Error.WriteLine("stderr captured");
    return 7;
}

var root = Path.Combine(Path.GetTempPath(), "ScriptRipper-CE-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var passed = 0;

void Check(bool condition, string label)
{
    if (!condition)
        throw new Exception(label);
    Console.WriteLine("PASS " + label);
    passed++;
}

void Reject(Action action, string label)
{
    try
    {
        action();
    }
    catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
    {
        Check(true, label);
        return;
    }
    throw new Exception("Expected rejection: " + label);
}

try
{
    var resource = new byte[512];
    void Put(int at, ulong value, int width = 4)
    {
        for (int i = 0; i < width; i++)
            resource[at + i] = (byte)(value >> (i * 8));
    }

    Put(0x10, 0x50000080, 8);
    Put(0x1c, 8);
    Put(0x60, 0x50000090, 8);
    Put(0x80, 0x50000100, 8);
    "fixture\0"u8.CopyTo(resource.AsSpan(0x90));
    new byte[] { 45, 0, 2, 0, 0, 46, 0, 0 }.CopyTo(resource, 0x100);

    var input = Path.Combine(root, "fixture.ysc");
    await File.WriteAllBytesAsync(input, resource);
    Decompiler.ResourceValidator.Validate(resource);

    var badPointer = (byte[])resource.Clone();
    badPointer[0x13] = 0x60;
    Reject(() => Decompiler.ResourceValidator.Validate(badPointer), "Reject unknown resource pointer tags");

    var badCount = (byte[])resource.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(badCount.AsSpan(0x24), uint.MaxValue);
    Reject(() => Decompiler.ResourceValidator.Validate(badCount), "Reject out-of-bounds static tables");

    var hash = Convert.ToHexString(SHA256.HashData(resource)).ToLowerInvariant();
    var folder = ScriptCollection.Open(root);
    Check(folder.Scripts.Count == 1 && folder.Scripts[0].Name == "fixture.ysc", "Import decoded YSC folder");

    var manifest = new
    {
        schema = 1,
        gameFileVersion = "SYNTHETIC",
        scripts = new[]
        {
            new { name = "fixture.ysc", archive = "a.rpf", path = "nested/fixture.ysc", output = "fixture.ysc", status = "ok", analysisStatus = "metadata-only", sha256 = hash, decodedSize = 512 },
            new { name = "fixture.ysc", archive = "b.rpf", path = "fixture.ysc", output = "fixture.ysc", status = "ok", analysisStatus = "see-duplicate-analysis", sha256 = hash, decodedSize = 512 }
        },
        summary = new { errors = 1 }
    };
    await File.WriteAllTextAsync(Path.Combine(root, "manifest.json"), JsonSerializer.Serialize(manifest));

    var collection = ScriptCollection.Open(root);
    Check(collection.Scripts.Count == 2 && collection.Scripts[1].Archive == "b.rpf" && collection.Summary.Contains("1 extraction errors"),
        "Preserve duplicate provenance and extraction errors");

    await ScriptCollection.VerifyAsync(collection.Scripts[0], default);
    Check(true, "Verify manifest SHA-256");

    await File.WriteAllBytesAsync(input, [0]);
    try
    {
        await ScriptCollection.VerifyAsync(collection.Scripts[0], default);
        throw new Exception("Expected hash failure");
    }
    catch (InvalidDataException)
    {
        Check(true, "Reject changed script payload");
    }

    await File.WriteAllBytesAsync(input, resource);
    Reject(() => Paths.ContainedFile(root, "../outside.ysc"), "Reject manifest path traversal");
    Reject(() => Paths.ContainedFile(root, input), "Reject absolute manifest paths");

    var link = Path.Combine(root, "linked");
    Directory.CreateSymbolicLink(link, root);
    Reject(() => Paths.ContainedFile(root, "linked/fixture.ysc"), "Reject linked script paths");
    Directory.Delete(link);

    var game = Path.Combine(root, "game");
    Directory.CreateDirectory(game);
    await File.WriteAllTextAsync(Path.Combine(game, "GTA5.exe"), "placeholder");
    Reject(() => Paths.NewRun(Path.Combine(game, "subfolder"), "run"), "Reject output in installation");
    Check(Paths.NewRun(root, "run") != Paths.NewRun(root, "run"), "Generate unique output runs");

    var plans = NamedScripts.Plan(collection.Scripts);
    Check(plans.Count == 2 && plans.All(p => Path.GetFileName(p.RelativePath) == "fixture.ysc") && plans[0].RelativePath != plans[1].RelativePath,
        "Keep duplicate script names in separate provenance folders");

    var uniquePlan = NamedScripts.Plan([collection.Scripts[0] with { Name = "abigail1.ysc" }]);
    Check(uniquePlan[0].RelativePath == "abigail1.ysc", "Export original script name without hash or GUID folders");

    var batchOutput = Path.Combine(root, "named-batch");
    var active = 0;
    var peak = 0;
    var batch = await BatchProcessor.RunAsync(collection.Scripts, batchOutput, async (inputFile, sourceFile, token) =>
    {
        var count = Interlocked.Increment(ref active);
        Interlocked.Exchange(ref peak, Math.Max(peak, count));
        await Task.Delay(100, token);
        await File.WriteAllTextAsync(sourceFile, "void fixture() {}", token);
        Interlocked.Decrement(ref active);
    }, (_, _, _) => { }, default, workers: 2);

    Check(batch.All(r => r.Status == "decompiled" && r.Source!.EndsWith("fixture.c")) && peak == 2,
        "Run parallel workers and publish named C source");
    Check(batch.All(r => File.Exists(Path.Combine(batchOutput, r.Script)) && File.Exists(Path.Combine(batchOutput, r.Source!))),
        "Keep named YSC and C in separate output folders");

    var reopened = ScriptCollection.Open(batchOutput);
    Check(reopened.Scripts.Count == 2 && reopened.Scripts.All(s => File.Exists(s.SourcePath)),
        "Reopen named output with C previews retained");

    var failedOutput = Path.Combine(root, "failed-batch");
    var failedBatch = await BatchProcessor.RunAsync([collection.Scripts[0]], failedOutput, async (_, sourceFile, token) =>
    {
        await File.WriteAllTextAsync(sourceFile, "incomplete", token);
        throw new InvalidDataException("test decompiler failure");
    }, (_, _, _) => { }, default);
    Check(failedBatch.Single().Status == "failed" && !Directory.GetFiles(failedOutput, "*.c", SearchOption.AllDirectories).Any() && File.Exists(Path.Combine(failedOutput, "report.json")),
        "Report worker failures without presenting partial C as complete");

    var text = new List<string>();
    var exit = await ToolRunner.RunAsync(Environment.ProcessPath!, ["--echo", "spaces & special ; characters"], root, line => { lock (text) text.Add(line); }, default);
    Check(exit == 7 && text.Contains("spaces & special ; characters") && text.Contains("stderr captured"),
        "Preserve arguments, stderr and exit status");

    using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await ToolRunner.RunAsync(Environment.ProcessPath!, ["--wait"], root, _ => { }, cancel.Token);
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException)
        {
            Check(watch.Elapsed < TimeSpan.FromSeconds(10), "Cancel and reap worker process");
        }
    }

    var source = Path.Combine(root, "fixture.c");
    await Decompiler.DecompilerEngine.DecompileAsync(input, source);
    var output = await File.ReadAllTextAsync(source);
    Check(output.Contains("ScriptRipper-CE") && output.Contains("void main()") && output.Contains("return;"),
        "Internal decompiler reconstructs a fixture function");

    async Task<string> DecodeFixture(string name, byte[] code, bool hasStatic = false)
    {
        var bytes = (byte[])resource.Clone();
        bytes.AsSpan(0x100, 128).Clear();
        code.CopyTo(bytes, 0x100);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x1c), code.Length);
        if (hasStatic)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x24), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x30), 0x50000180);
        }
        var fixture = Path.Combine(root, name + ".ysc");
        var decoded = Path.Combine(root, name + ".c");
        await File.WriteAllBytesAsync(fixture, bytes);
        await Decompiler.DecompilerEngine.DecompileAsync(fixture, decoded);
        return await File.ReadAllTextAsync(decoded);
    }

    var staticSource = await DecodeFixture("static24",
        [45, 0, 2, 0, 0, 94, 0, 0, 0, 43, 95, 0, 0, 0, 43, 114, 96, 0, 0, 0, 46, 0, 0], true);
    Check(staticSource.Contains("Local_0 = 1;") && !staticSource.Contains("Var0"),
        "Decode 24-bit static address/load/store without allocating function locals");

    var olderSource = await DecodeFixture("older-layout",
        [45, 0, 2, 0, 0, 113, 96, 3, 2, 1, 46, 0, 0]);
    Check(olderSource.Contains("Global_66051 = 3;"),
        "Decode older opcode layout with original global and constant semantics");

    // DUP + JZ short-circuit pattern
    var dupSource = await DecodeFixture("dup-jz",
        [45, 0, 2, 0, 0, 114, 42, 86, 2, 0, 115, 31, 43, 46, 0, 0]);
    Check(dupSource.Contains("void main()") && !dupSource.Contains("StackVal"),
        "Nop DUP+JZ short-circuit conditional instructions in place");

    Reject(() => new Decompiler.VariableStorage(Decompiler.VariableStorage.ListType.Vars, 0).GetVarAtIndex(uint.MaxValue),
        "Reject impossible frame index without unbounded allocation");

    var page = new byte[0x4100];
    resource.CopyTo(page, 0);
    BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(0x1c), 0x4000);
    using (var pageStream = new MemoryStream(page))
        Check(new Decompiler.ScriptFile(pageStream).CodeTable.Count == 0x4000, "Preserve a full final code page");

    using (var stringStream = new MemoryStream(new byte[0x4000]))
        Check(new Decompiler.StringTable(stringStream, [0], 1, 0x4000).Keys.Length == 0x4000, "Read a full final string page");

    using (var shortStream = new MemoryStream(new byte[12]))
    {
        try
        {
            _ = new Decompiler.ScriptFile(shortStream);
            throw new Exception("Expected short input rejection");
        }
        catch (EndOfStreamException)
        {
            Check(true, "Reject truncated decompiler input");
        }
    }

    var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    var extractor = Path.Combine(repo, "build/native/ScriptRipper.Extractor.exe");
    if (!File.Exists(extractor))
        throw new FileNotFoundException("Build the native extractor before running tests.", extractor);

    byte[] packed;
    using (var buffer = new MemoryStream())
    {
        using (var zip = new DeflateStream(buffer, CompressionLevel.Fastest, true))
            zip.Write(resource);
        packed = buffer.ToArray();
    }

    var archive = new byte[512 + 16 + packed.Length];
    void Rpf(int at, uint value, int width = 4)
    {
        for (int i = 0; i < width; i++)
            archive[at + i] = (byte)(value >> (i * 8));
    }

    Rpf(0, 0x52504637);
    Rpf(4, 2);
    Rpf(8, 13);
    Rpf(12, 0x4e45504f);
    Rpf(20, 0x7fffff00);
    Rpf(24, 1);
    Rpf(28, 1);
    Rpf(32, 1, 2);
    Rpf(34, (uint)(16 + packed.Length), 3);
    Rpf(37, 0x800001, 3);
    Rpf(40, 0x08000000);
    "\0fixture.ysc\0"u8.CopyTo(archive.AsSpan(48));
    Rpf(512, 0x37435352);
    Rpf(520, 0x08000000);
    packed.CopyTo(archive, 528);

    var archivePath = Path.Combine(game, "fixture.rpf");
    await File.WriteAllBytesAsync(archivePath, archive);

    var extracted = Path.Combine(root, "extracted");
    exit = await ToolRunner.RunAsync(extractor, ["--gta", game, "--output", extracted, "--analyze"], root, Console.WriteLine, default);
    var ripped = ScriptCollection.Open(extracted);
    Check(exit == 0 && ripped.Scripts.Count == 1 && ripped.Scripts[0].Sha256 == hash, "Extract test RPF to a browsable collection");
    Check((await File.ReadAllBytesAsync(archivePath)).SequenceEqual(archive), "Preserve input archive bytes");

    var fastOutput = Path.Combine(root, "fast-extracted");
    exit = await ToolRunner.RunAsync(extractor, ["--gta", game, "--output", fastOutput, "--skip-archive-hashes"], root, Console.WriteLine, default);
    using (var fastManifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(fastOutput, "manifest.json"))))
    {
        Check(exit == 0 &&
              fastManifest.RootElement.GetProperty("archiveHashPolicy").GetString() == "not-requested" &&
              fastManifest.RootElement.GetProperty("archives")[0].GetProperty("sha256").GetString() == "" &&
              ScriptCollection.Open(fastOutput).Scripts.Single().Sha256 == hash,
              "Skip whole-archive hashing while preserving script fingerprints");
    }

    var appExe = Path.Combine(repo, "src/ScriptRipper.App/bin/Release/net10.0-windows/ScriptRipper-CE.exe");
    if (File.Exists(appExe))
    {
        var converted = Path.Combine(root, "converted-via-pool");
        exit = await ToolRunner.RunAsync(appExe, ["--convert-collection", fastOutput, converted], root, _ => { }, default);
        var convertedCollection = ScriptCollection.Open(converted);
        Check(exit == 0 &&
              convertedCollection.Scripts.Count == 1 &&
              File.Exists(convertedCollection.Scripts[0].SourcePath) &&
              (await File.ReadAllTextAsync(convertedCollection.Scripts[0].SourcePath)).Contains("void main()"),
              "Convert collection through worker pool");
    }

    Console.WriteLine($"PASS {passed} managed/integration checks. Temp output: {root}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Console.Error.WriteLine("Temp output: " + root);
    return 1;
}
