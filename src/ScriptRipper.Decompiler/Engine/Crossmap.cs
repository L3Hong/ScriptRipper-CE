using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Decompiler
{
    internal class Crossmap
    {
        public Dictionary<ulong, ulong> TranslationTable = new();

        public ulong TranslateHash(ulong hash)
        {
            return (!Properties.Settings.Default.IsRDR2 && TranslationTable.TryGetValue(hash, out var newHash)) ? newHash : hash;
        }

        public Crossmap()
            : this(null, null)
        {
        }

        public Crossmap(string? customPath, NativeDB? nativeDb = null)
        {
            List<(ulong First, ulong Second)> pairs;
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                if (!File.Exists(customPath))
                    throw new FileNotFoundException("Crossmap file not found.", customPath);
                using var reader = File.OpenText(customPath);
                pairs = ParsePairs(reader);
                if (pairs.Count == 0)
                    throw new InvalidDataException("Crossmap file contained no valid hash pairs.");
            }
            else
            {
                using var reader = new StreamReader(new MemoryStream(Properties.Resources.CrossmapFile));
                pairs = ParsePairs(reader);
            }

            // Default format is canonical:current (matching crossmap.txt).
            // When loading a custom file, inspect both columns against NativeDB so flipped
            // current:canonical files work automatically.
            var reverse = false;
            if (!string.IsNullOrWhiteSpace(customPath) && nativeDb is not null)
            {
                int firstHits = 0;
                int secondHits = 0;
                foreach (var (first, second) in pairs)
                {
                    if (first == second)
                        continue;
                    if (nativeDb.GetEntry(first) != null)
                        firstHits++;
                    if (nativeDb.GetEntry(second) != null)
                        secondHits++;
                }
                if (secondHits > firstHits)
                    reverse = true;
            }

            foreach (var (first, second) in pairs)
            {
                var canonical = reverse ? second : first;
                var current = reverse ? first : second;
                TranslationTable[current] = canonical;
            }
        }

        internal static List<(ulong First, ulong Second)> ParsePairs(TextReader reader)
        {
            var result = new List<(ulong First, ulong Second)>();
            while (reader.ReadLine() is { } raw)
            {
                var line = raw.AsSpan();
                var slashComment = line.IndexOf("//");
                if (slashComment >= 0)
                    line = line[..slashComment];
                var hashComment = line.IndexOf('#');
                if (hashComment >= 0)
                    line = line[..hashComment];

                line = line.Trim();
                if (line.Length < 3)
                    continue;

                if (TryExtractTwoHex(line, out var first, out var second))
                    result.Add((first, second));
            }
            return result;
        }

        private static bool TryExtractTwoHex(ReadOnlySpan<char> line, out ulong first, out ulong second)
        {
            first = 0;
            second = 0;
            int found = 0;
            int i = 0;
            while (i < line.Length && found < 2)
            {
                while (i < line.Length && IsDelimiter(line[i]))
                    i++;
                if (i >= line.Length)
                    break;

                int start = i;
                while (i < line.Length && !IsDelimiter(line[i]))
                    i++;

                var token = line[start..i];
                if (TryParseHexToken(token, out var value))
                {
                    if (found == 0)
                        first = value;
                    else
                        second = value;
                    found++;
                }
            }
            return found == 2;
        }

        private static bool IsDelimiter(char c)
        {
            return char.IsWhiteSpace(c) || c is ':' or ',' or '=' or '{' or '}' or ';' or '-' or '>' or '(' or ')' or '[' or ']';
        }

        private static bool TryParseHexToken(ReadOnlySpan<char> token, out ulong value)
        {
            value = 0;
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                token = token[2..];

            while (token.Length > 0 && token[^1] is 'u' or 'U' or 'l' or 'L')
                token = token[..^1];

            if (token.Length == 0 || token.Length > 16)
                return false;

            return ulong.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
    }
}
