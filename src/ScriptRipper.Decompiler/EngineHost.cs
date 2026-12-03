using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Decompiler.Hooks;

namespace Decompiler
{
    internal static class Program
    {
        public static Crossmap Crossmap;
        public static NativeDB NativeDB;
        public static FunctionDB FunctionDB;
        public static TextDB TextDB;
        public static GlobalTypeMgr GlobalTypeMgr;
        public static Hashes Hashes;
        public static FunctionHook[] FunctionHooks = FunctionHook.GetHooks();
        public static NativeHook[] NativeHooks = NativeHook.GetHooks();
        public static bool ShouldShiftVariables = false;
        public static bool ShouldReverseHashes = true;
        public static int EnumDisplayTypeCache = 1;
        public enum IntType { _int, _uint, _hex }
        public static IntType getIntType { get; } = IntType._int;
    }

    public static class DecompilerEngine
    {
        private static readonly object InitLock = new();
        private static bool initialized;
        private static string? loadedCrossmapPath;

        public static void WarmUp(string? crossmapPath = null)
        {
            var normalized = string.IsNullOrWhiteSpace(crossmapPath) ? null : Path.GetFullPath(crossmapPath);
            if (initialized && string.Equals(loadedCrossmapPath, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            lock (InitLock)
            {
                if (!initialized)
                {
                    System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
                    Program.Hashes = new Hashes();
                    Program.NativeDB = new NativeDB();
                    Program.NativeDB.LoadData();
                    Program.FunctionDB = new FunctionDB();
                    Program.TextDB = new TextDB();
                    Program.GlobalTypeMgr = new GlobalTypeMgr();
                    Program.Crossmap = new Crossmap(normalized, Program.NativeDB);
                    loadedCrossmapPath = normalized;
                    initialized = true;
                    return;
                }

                if (!string.Equals(loadedCrossmapPath, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    Program.Crossmap = new Crossmap(normalized, Program.NativeDB);
                    loadedCrossmapPath = normalized;
                }
            }
        }

        public static void Decompile(string input, string output, string? crossmapPath = null)
        {
            if (new FileInfo(input).Length > 128L * 1024 * 1024)
                throw new InvalidDataException("Script resource exceeds the 128 MB limit.");
            var resource = File.ReadAllBytes(input);
            ResourceValidator.Validate(resource);
            WarmUp(crossmapPath);
            Program.GlobalTypeMgr = new GlobalTypeMgr();
            using var stream = new MemoryStream(resource, writable: false);
            var script = new ScriptFile(stream);
            script.DecompileSync();
            using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
            using (var writer = new StreamWriter(target, new UTF8Encoding(false), 65536, leaveOpen: true))
            {
                writer.WriteLine("// ScriptRipper-CE: reconstructed C-like output. Types and native names are inferred.");
            }
            script.Save(target);
        }

        public static Task DecompileAsync(string input, string output, string? crossmapPath = null)
        {
            Decompile(input, output, crossmapPath);
            return Task.CompletedTask;
        }
    }
}

namespace Decompiler.Properties
{
    internal sealed class Settings
    {
        public static Settings Default { get; } = new Settings();
        public string IntStyle { get; set; } = "int";
        public bool ShowArraySize { get; set; } = true;
        public bool ReverseHashes { get; set; } = true;
        public bool DeclareVariables { get; set; } = true;
        public bool ShiftVariables { get; set; }
        public bool ShowFunctionPointers { get; set; } = true;
        public bool UseMultithreading { get; set; } = true;
        public bool IncludeFunctionPosition { get; set; } = true;
        public bool UppercaseNatives { get; set; } = true;
        public bool ShowNativeNamespace { get; set; } = true;
        public bool IncludeFunctionHash { get; set; }
        public int LocalizedTextType { get; set; }
        public int EnumDisplayType { get; set; } = 1;
        public bool IsRDR2 { get; set; }
    }

    internal static class Resources
    {
        private static byte[] Load(string name)
        {
            using var stream = typeof(Resources).Assembly.GetManifestResourceStream("Decompiler.Engine.Resources." + name)
                ?? throw new FileNotFoundException("Missing embedded decompiler resource", name);
            using var buffer = new MemoryStream((int)Math.Min(stream.Length, int.MaxValue));
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        public static byte[] CrossmapFile => Load("crossmap.txt");
        public static byte[] Functions => Load("functions.db");
        public static byte[] native_db_json => Load("natives.json");
        public static byte[] native_db_json_rdr => Load("natives_rdr.json");
        // Optional entity names and GXT2 text tables are omitted.
        public static byte[] Entities => Array.Empty<byte>();
        public static byte[] globalText => new byte[] { 0x32, 0x54, 0x58, 0x47, 0, 0, 0, 0, 0x32, 0x54, 0x58, 0x47, 16, 0, 0, 0 };
    }
}
