using System;
using System.Collections.Generic;
using System.IO;

namespace Decompiler;

// Older scripts omit the three STATIC_U24 opcodes inserted at 94.
internal static class BytecodeLayout
{
    internal static void Normalize(byte[] code, int staticCount)
    {
        if (TryDecode(code, staticCount, false, out _)) return;
        if (!TryDecode(code, staticCount, true, out var offsets))
            throw new InvalidDataException("Unsupported or malformed script bytecode layout.");
        foreach (var at in offsets!)
            if (code[at] >= 94) code[at] += 3;
    }

    private static bool TryDecode(byte[] code, int staticCount, bool older, out List<int>? offsets)
    {
        var count = code.Length;
        offsets = older ? new List<int>(count / 2) : null;
        var targets = new List<int>(count / 16);
        var boundaries = new bool[count];
        for (int at = 0; at < count;)
        {
            var op = (int)code[at];
            if (older && op >= 94) op += 3;
            if (op > 130) return false;
            int size;
            if (op <= 36 || op is 42 or 43 or 63 or 102 or 103 || op is >= 47 and <= 51 || op >= 108) size = 1;
            else if (op == 37 || op is >= 52 and <= 62 || op is >= 64 and <= 66 || op is >= 104 and <= 107) size = 2;
            else if (op is 38 or 46 || op is >= 67 and <= 92) size = 3;
            else if (op is 39 or 44 || op is >= 93 and <= 100) size = 4;
            else if (op is 40 or 41 or 45) size = 5;
            else size = 2; // SWITCH
            if (size > count - at) return false;
            if (op == 45) size += code[at + 4];
            if (op == 101) size += 6 * code[at + 1];
            if (size > count - at) return false;
            if (op is >= 58 and <= 60 or >= 79 and <= 81 or >= 94 and <= 96)
            {
                var value = (int)code[at + 1];
                if (size >= 3) value |= code[at + 2] << 8;
                if (size >= 4) value |= code[at + 3] << 16;
                if (value >= staticCount) return false;
            }
            boundaries[at] = true;
            offsets?.Add(at);
            int Signed16(int index) => (short)(code[index] | code[index + 1] << 8);
            if (op is >= 85 and <= 92) targets.Add(at + size + Signed16(at + 1));
            else if (op == 93) targets.Add(code[at + 1] | code[at + 2] << 8 | code[at + 3] << 16);
            else if (op == 101)
                for (int n = 0; n < code[at + 1]; n++)
                {
                    var operand = at + 2 + n * 6 + 4;
                    targets.Add(operand + 2 + Signed16(operand));
                }
            at += size;
        }
        // Allow unreachable jumps targeting the end of the code buffer.
        foreach (var target in targets)
            if (target != count && ((uint)target >= (uint)count || !boundaries[target])) return false;
        return true;
    }
}
