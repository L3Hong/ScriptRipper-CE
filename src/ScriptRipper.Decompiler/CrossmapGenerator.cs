using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Decompiler
{
    public sealed record CrossmapReport(
        int ScriptsCompared,
        int MatchedWholeScripts,
        int MatchedFunctions,
        int MappedNatives,
        int DirectNatives,
        int AmbiguousSkipped,
        int UnmappedTargetNatives,
        string OutputPath);

    public static class CrossmapGenerator
    {
        private sealed record DecodedIns(int Offset, int Size, byte Opcode, int NativeIndex, byte NativeByte, int[] Targets);

        private sealed record FunctionSpan(string StructuralHash, List<(int NativeIndex, byte NativeByte)> NativeCalls);

        private sealed record DecodedScriptData(
            string Name,
            ulong[] RotatedNatives,
            string FlowFingerprint,
            List<DecodedIns> Instructions,
            List<FunctionSpan> Functions);

        public static CrossmapReport GenerateFromScripts(
            IEnumerable<(string Name, string FullPath)> referenceScripts,
            IEnumerable<(string Name, string FullPath)> targetScripts,
            string outputPath,
            string? referenceCrossmapPath = null)
        {
            DecompilerEngine.WarmUp(referenceCrossmapPath);
            var refCrossmap = Program.Crossmap;
            var nativeDb = Program.NativeDB;

            var refByName = referenceScripts
                .Where(s => !string.IsNullOrEmpty(s.FullPath) && File.Exists(s.FullPath))
                .GroupBy(s => Path.GetFileName(s.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

            var targetByName = targetScripts
                .Where(s => !string.IsNullOrEmpty(s.FullPath) && File.Exists(s.FullPath))
                .GroupBy(s => Path.GetFileName(s.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Select(x => x.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);

            var allTargetHashes = new HashSet<ulong>();
            var votes = new Dictionary<(ulong Canonical, ulong Target), int>();
            var scriptsCompared = 0;
            var matchedWhole = 0;
            var matchedFuncs = 0;

            foreach (var (name, targetPaths) in targetByName)
            {
                var decodedTargets = new List<DecodedScriptData>();
                foreach (var path in targetPaths)
                {
                    if (TryDecodeScript(name, path, out var decoded))
                    {
                        decodedTargets.Add(decoded);
                        foreach (var h in decoded.RotatedNatives)
                            allTargetHashes.Add(h);
                    }
                }

                if (decodedTargets.Count == 0 || !refByName.TryGetValue(name, out var refPaths))
                    continue;

                var decodedRefs = new List<DecodedScriptData>();
                foreach (var path in refPaths)
                {
                    if (TryDecodeScript(name, path, out var decoded))
                        decodedRefs.Add(decoded);
                }
                if (decodedRefs.Count == 0)
                    continue;

                // Match variants by whole-script fingerprint first; fall back to single-variant pairing.
                var pairs = PairVariants(decodedRefs, decodedTargets);
                foreach (var (left, right) in pairs)
                {
                    scriptsCompared++;
                    if (left.FlowFingerprint == right.FlowFingerprint && left.Instructions.Count == right.Instructions.Count)
                    {
                        matchedWhole++;
                        for (int i = 0; i < left.Instructions.Count; i++)
                        {
                            var a = left.Instructions[i];
                            var b = right.Instructions[i];
                            if (a.Opcode != 44 || b.Opcode != 44)
                                continue;
                            RecordVote(votes, refCrossmap, left.RotatedNatives[a.NativeIndex], right.RotatedNatives[b.NativeIndex]);
                        }
                        continue;
                    }

                    // Per-function structural match for modified scripts.
                    var leftSpans = left.Functions.GroupBy(f => f.StructuralHash)
                        .Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First());
                    var rightSpans = right.Functions.GroupBy(f => f.StructuralHash)
                        .Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First());

                    foreach (var (hash, leftSpan) in leftSpans)
                    {
                        if (!rightSpans.TryGetValue(hash, out var rightSpan))
                            continue;
                        if (leftSpan.NativeCalls.Count != rightSpan.NativeCalls.Count)
                            continue;
                        matchedFuncs++;
                        for (int i = 0; i < leftSpan.NativeCalls.Count; i++)
                        {
                            var a = leftSpan.NativeCalls[i];
                            var b = rightSpan.NativeCalls[i];
                            if (a.NativeByte != b.NativeByte)
                                continue;
                            RecordVote(votes, refCrossmap, left.RotatedNatives[a.NativeIndex], right.RotatedNatives[b.NativeIndex]);
                        }
                    }
                }
            }

            // Enforce strict 1:1 consensus between canonical and target hashes.
            var byCanonical = new Dictionary<ulong, HashSet<ulong>>();
            var byTarget = new Dictionary<ulong, HashSet<ulong>>();
            foreach (var (canonical, target) in votes.Keys)
            {
                if (!byCanonical.TryGetValue(canonical, out var targets))
                    byCanonical[canonical] = targets = new HashSet<ulong>();
                targets.Add(target);

                if (!byTarget.TryGetValue(target, out var canonicals))
                    byTarget[target] = canonicals = new HashSet<ulong>();
                canonicals.Add(canonical);
            }

            var finalMap = new SortedDictionary<ulong, ulong>();
            var mappedTargets = new HashSet<ulong>();
            var ambiguous = 0;

            foreach (var (canonical, target) in votes.Keys)
            {
                if (byCanonical[canonical].Count != 1 || byTarget[target].Count != 1)
                {
                    ambiguous++;
                    continue;
                }
                finalMap[canonical] = target;
                mappedTargets.Add(target);
            }

            // Preserve direct identity hits already present in NativeDB.
            var direct = 0;
            foreach (var target in allTargetHashes)
            {
                if (mappedTargets.Contains(target))
                    continue;
                if (nativeDb.GetEntry(target) != null && !finalMap.ContainsKey(target))
                {
                    finalMap[target] = target;
                    mappedTargets.Add(target);
                    direct++;
                }
            }

            var unmapped = allTargetHashes.Count(h => !mappedTargets.Contains(h));
            WriteCrossmap(outputPath, finalMap);

            return new CrossmapReport(
                scriptsCompared,
                matchedWhole,
                matchedFuncs,
                finalMap.Count - direct,
                direct,
                ambiguous,
                unmapped,
                Path.GetFullPath(outputPath));
        }

        public static int ChainTables(IEnumerable<string> tablePaths, string outputPath)
        {
            var files = tablePaths.Select(Path.GetFullPath).ToList();
            if (files.Count == 0)
                throw new ArgumentException("At least one translation table file is required.");

            // Order by starting build number when filenames follow the bXXX-bYYY.* convention.
            if (files.All(f => TryParseBuildPrefix(Path.GetFileName(f), out _)))
                files.Sort((a, b) => GetBuildPrefix(Path.GetFileName(a)).CompareTo(GetBuildPrefix(Path.GetFileName(b))));

            var stages = new List<Dictionary<ulong, ulong>>(files.Count);
            var origins = new List<ulong>();
            var seenOrigins = new HashSet<ulong>();

            foreach (var file in files)
            {
                if (!File.Exists(file))
                    throw new FileNotFoundException("Translation table not found.", file);
                using var reader = File.OpenText(file);
                var pairs = Crossmap.ParsePairs(reader);
                var stage = new Dictionary<ulong, ulong>(pairs.Count);
                foreach (var (oldHash, newHash) in pairs)
                {
                    stage[oldHash] = newHash;
                    if (stages.Count == 0 && seenOrigins.Add(oldHash))
                        origins.Add(oldHash);
                }
                stages.Add(stage);
            }

            // Track hashes introduced in later stages as well.
            var reachable = new HashSet<ulong>();
            var result = new SortedDictionary<ulong, ulong>();
            foreach (var origin in origins)
            {
                var current = origin;
                reachable.Add(current);
                foreach (var stage in stages)
                {
                    if (stage.TryGetValue(current, out var next) && next != 0)
                        current = next;
                    reachable.Add(current);
                }
                result[origin] = current;
            }

            for (int s = 1; s < stages.Count; s++)
            {
                foreach (var origin in stages[s].Keys)
                {
                    if (reachable.Contains(origin) || result.ContainsKey(origin))
                        continue;
                    var current = origin;
                    for (int k = s; k < stages.Count; k++)
                    {
                        if (stages[k].TryGetValue(current, out var next) && next != 0)
                            current = next;
                        reachable.Add(current);
                    }
                    result[origin] = current;
                }
            }

            WriteCrossmap(outputPath, result);
            return result.Count;
        }

        private static void WriteCrossmap(string outputPath, SortedDictionary<ulong, ulong> entries)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            using var writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(false));
            foreach (var (canonical, target) in entries)
                writer.WriteLine($"{canonical:X16}:{target:X16}");
        }

        private static void RecordVote(
            Dictionary<(ulong Canonical, ulong Target), int> votes,
            Crossmap refCrossmap,
            ulong refRotated,
            ulong targetRotated)
        {
            var canonical = refCrossmap.TranslateHash(refRotated);
            var key = (canonical, targetRotated);
            votes[key] = votes.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        private static List<(DecodedScriptData Left, DecodedScriptData Right)> PairVariants(
            List<DecodedScriptData> leftList,
            List<DecodedScriptData> rightList)
        {
            var pairs = new List<(DecodedScriptData, DecodedScriptData)>();
            if (leftList.Count == 1 && rightList.Count == 1)
            {
                pairs.Add((leftList[0], rightList[0]));
                return pairs;
            }

            var usedLeft = new HashSet<int>();
            var usedRight = new HashSet<int>();

            // First pair variants with unique matching flow fingerprints.
            for (int i = 0; i < leftList.Count; i++)
            {
                var matches = new List<int>();
                for (int j = 0; j < rightList.Count; j++)
                {
                    if (!usedRight.Contains(j) && leftList[i].FlowFingerprint == rightList[j].FlowFingerprint)
                        matches.Add(j);
                }
                if (matches.Count == 1)
                {
                    usedLeft.Add(i);
                    usedRight.Add(matches[0]);
                    pairs.Add((leftList[i], rightList[matches[0]]));
                }
            }

            // If exactly one unmatched variant remains on each side, pair them for function-level diffing.
            var remLeft = Enumerable.Range(0, leftList.Count).Where(i => !usedLeft.Contains(i)).ToList();
            var remRight = Enumerable.Range(0, rightList.Count).Where(j => !usedRight.Contains(j)).ToList();
            if (remLeft.Count == 1 && remRight.Count == 1)
                pairs.Add((leftList[remLeft[0]], rightList[remRight[0]]));

            return pairs;
        }

        private static bool TryDecodeScript(string name, string path, out DecodedScriptData data)
        {
            data = null!;
            try
            {
                var bytes = File.ReadAllBytes(path);
                ResourceValidator.Validate(bytes);

                var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
                var start = magic == 0x37435352 || magic == 0x38435352 ? 16 : 0;

                uint Field(int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(start + at, 4));
                int Pointer(int at) => start + (int)(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at, 8)) & 0xffffff);

                var codeSize = (int)Field(0x1c);
                var staticsCount = (int)Field(0x24);
                var nativeCount = (int)Field(0x2c);

                // Assemble code pages
                var code = new byte[codeSize];
                var pageCount = (codeSize + 0x3fff) / 0x4000;
                var pageTable = Pointer(start + 0x10);
                var written = 0;
                for (int p = 0; p < pageCount; p++)
                {
                    var pageOffset = Pointer(pageTable + p * 8);
                    var chunk = Math.Min(0x4000, codeSize - written);
                    Buffer.BlockCopy(bytes, pageOffset, code, written, chunk);
                    written += chunk;
                }

                // Read and rotate native table
                var natives = new ulong[nativeCount];
                if (nativeCount > 0)
                {
                    var nativeTable = Pointer(start + 0x40);
                    for (int i = 0; i < nativeCount; i++)
                    {
                        var stored = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(nativeTable + i * 8, 8));
                        natives[i] = BitOperations.RotateLeft(stored, (codeSize + i) & 63);
                    }
                }

                BytecodeLayout.Normalize(code, staticsCount);
                var instructions = DecodeInstructions(code, nativeCount);
                if (instructions is null)
                    return false;

                var offsetToOrdinal = new Dictionary<int, int>(instructions.Count);
                for (int i = 0; i < instructions.Count; i++)
                    offsetToOrdinal[instructions[i].Offset] = i;

                var flow = ComputeFlowHash(instructions, 0, instructions.Count, offsetToOrdinal);
                var functions = BuildFunctionSpans(instructions, offsetToOrdinal);

                data = new DecodedScriptData(name, natives, flow, instructions, functions);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static List<DecodedIns>? DecodeInstructions(byte[] code, int nativeCount)
        {
            var result = new List<DecodedIns>(code.Length / 2);
            var count = code.Length;
            for (int at = 0; at < count;)
            {
                var op = code[at];
                if (op > 130)
                    return null;
                int size;
                if (op <= 36 || op is 42 or 43 or 63 or 102 or 103 || op is >= 47 and <= 51 || op >= 108) size = 1;
                else if (op == 37 || op is >= 52 and <= 62 || op is >= 64 and <= 66 || op is >= 104 and <= 107) size = 2;
                else if (op is 38 or 46 || op is >= 67 and <= 92) size = 3;
                else if (op is 39 or 44 || op is >= 93 and <= 100) size = 4;
                else if (op is 40 or 41 or 45) size = 5;
                else size = 2;

                if (size > count - at)
                    return null;
                if (op == 45)
                    size += code[at + 4];
                if (op == 101)
                    size += 6 * code[at + 1];
                if (size > count - at)
                    return null;

                int nativeIndex = -1;
                byte nativeByte = 0;
                int[] targets = Array.Empty<int>();

                if (op == 44)
                {
                    nativeByte = code[at + 1];
                    nativeIndex = (code[at + 2] << 8) | code[at + 3];
                    if (nativeIndex >= nativeCount)
                        return null;
                }
                else if (op is >= 85 and <= 92)
                {
                    var delta = (short)(code[at + 1] | (code[at + 2] << 8));
                    targets = [at + size + delta];
                }
                else if (op == 93)
                {
                    targets = [code[at + 1] | (code[at + 2] << 8) | (code[at + 3] << 16)];
                }
                else if (op == 101)
                {
                    var cases = code[at + 1];
                    targets = new int[cases];
                    for (int n = 0; n < cases; n++)
                    {
                        var operand = at + 2 + n * 6 + 4;
                        var delta = (short)(code[operand] | (code[operand + 1] << 8));
                        targets[n] = operand + 2 + delta;
                    }
                }

                result.Add(new DecodedIns(at, size, op, nativeIndex, nativeByte, targets));
                at += size;
            }
            return result;
        }

        private static string ComputeFlowHash(
            List<DecodedIns> instructions,
            int startIndex,
            int endIndex,
            Dictionary<int, int> offsetToOrdinal)
        {
            var sb = new StringBuilder((endIndex - startIndex) * 6);
            for (int i = startIndex; i < endIndex; i++)
            {
                var ins = instructions[i];
                sb.Append(ins.Opcode).Append(':').Append(ins.Size);
                if (ins.Opcode == 44)
                    sb.Append(':').Append(ins.NativeByte);
                foreach (var target in ins.Targets)
                {
                    if (offsetToOrdinal.TryGetValue(target, out var ord) && ord >= startIndex && ord < endIndex)
                        sb.Append(':').Append(ord - startIndex);
                    else
                        sb.Append(":ext");
                }
                sb.Append(';');
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }

        private static List<FunctionSpan> BuildFunctionSpans(
            List<DecodedIns> instructions,
            Dictionary<int, int> offsetToOrdinal)
        {
            var entries = new List<int>();
            for (int i = 0; i < instructions.Count; i++)
                if (instructions[i].Opcode == 45)
                    entries.Add(i);
            entries.Add(instructions.Count);

            var spans = new List<FunctionSpan>(entries.Count);
            for (int e = 0; e + 1 < entries.Count; e++)
            {
                var start = entries[e];
                var end = entries[e + 1];
                var nativeCalls = new List<(int NativeIndex, byte NativeByte)>();
                for (int i = start; i < end; i++)
                {
                    if (instructions[i].Opcode == 44)
                        nativeCalls.Add((instructions[i].NativeIndex, instructions[i].NativeByte));
                }
                if (nativeCalls.Count == 0)
                    continue;
                var hash = ComputeFlowHash(instructions, start, end, offsetToOrdinal);
                spans.Add(new FunctionSpan(hash, nativeCalls));
            }
            return spans;
        }

        private static bool TryParseBuildPrefix(string fileName, out uint build)
        {
            build = 0;
            if (fileName.Length < 3 || (fileName[0] != 'b' && fileName[0] != 'B'))
                return false;
            var dash = fileName.IndexOf('-');
            if (dash <= 1)
                return false;
            return uint.TryParse(fileName.AsSpan(1, dash - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out build);
        }

        private static uint GetBuildPrefix(string fileName)
        {
            TryParseBuildPrefix(fileName, out var build);
            return build;
        }
    }
}
