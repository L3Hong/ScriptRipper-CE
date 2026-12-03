using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Decompiler
{
    public class ScriptFile
    {
        internal byte[] CodeBytes;
        public IReadOnlyList<byte> CodeTable => CodeBytes;
        public StringTable StringTable;
        public NativeTable X64NativeTable;
        public List<Function> Functions;
        private readonly Stream file;
        public ScriptHeader Header;
        internal VariableStorage Statics;
#if OS_WINDOWS
        internal ProgressBar? ProgressBar = null;
#endif // OS_WINDOWS

        public Dictionary<int, Function> FunctionAtLocation = new();
        public Dictionary<Function, int> FunctionLines = new();
        internal HashSet<string> FunctionNames = new(StringComparer.Ordinal);
        internal List<Instruction> InstructionBuilder = new(1024);

        public ScriptFile(Stream scriptStream)
        {
            file = scriptStream;
            Header = ScriptHeader.Generate(scriptStream);
            StringTable = new StringTable(scriptStream, Header.StringTableOffsets, Header.StringBlocks, Header.StringsSize);
            X64NativeTable = new NativeTable(scriptStream, Header.NativesOffset + Header.RSC7Offset, Header.NativesCount, Header.CodeLength);

            CodeBytes = new byte[Header.CodeLength];
            for (var i = 0; i < Header.CodeBlocks; i++)
            {
                var start = i * 0x4000;
                var tablesize = Math.Min(0x4000, Header.CodeLength - start);
                scriptStream.Position = Header.CodeTableOffsets[i];
                scriptStream.ReadExactly(CodeBytes, start, tablesize);
            }
            if (!Properties.Settings.Default.IsRDR2) BytecodeLayout.Normalize(CodeBytes, Header.StaticsCount);
        }

        public void DecompileSync()
        {
            GetStaticInfo();

            Functions = new List<Function>(Math.Max(16, CodeBytes.Length / 256));
            GetFunctions();

            Statics.checkvars();

            foreach (var func in Functions)
            {
                func.BuildInstructions();
                Program.FunctionDB.Visit(func);

                foreach (var hook in Program.FunctionHooks)
                    if (hook.Hashes.Contains(func.Hash))
                        func.Hook = hook;
            }

            foreach (var func in Functions)
            {
                func.Decompile();
            }
        }

#if OS_WINDOWS
        public Task Decompile(ProgressBar bar = null)
        {
            ProgressBar = bar;
            DecompileSync();
            return Task.CompletedTask;
        }
#else
        public Task Decompile()
        {
            DecompileSync();
            return Task.CompletedTask;
        }
#endif // OS_WINDOWS

        public void Save(string filename)
        {
            Stream savefile = File.Create(filename);
            Save(savefile, true);
        }

        public void Save(Stream stream, bool close = false)
        {
            var i = 1;
            using StreamWriter savestream = new(stream, new UTF8Encoding(false), 65536, leaveOpen: !close);

            if (Header.GlobalsCount > 0)
            {
                savestream.WriteLine($"// Program registers {Header.GlobalsCount & 0x3FFFF} globals at index {Header.GlobalsCount >> 18} starting from Global_{0x40000 * (Header.GlobalsCount >> 18)}");
                i++;
            }

            if (Properties.Settings.Default.DeclareVariables)
            {
                if (Header.StaticsCount > 0)
                {
                    savestream.WriteLine("#region Local Var");
                    i++;
                    foreach (var s in Statics.GetDeclaration())
                    {
                        savestream.WriteLine("\t" + s);
                        i++;
                    }

                    savestream.WriteLine("#endregion");
                    savestream.WriteLine("");
                    i += 2;
                }
            }

            var funcBuffer = new StringBuilder(4096);
            foreach (var f in Functions)
            {
                funcBuffer.Clear();
                f.WriteTo(funcBuffer);
                savestream.WriteLine(funcBuffer);
                FunctionLines.Add(f, i);
                i += f.LineCount;
            }

            savestream.Flush();
        }

        public void Close() => file.Close();

        public string[] GetStringTable()
        {
            List<string> table = new();
            foreach (var item in StringTable)
            {
                table.Add(item.Key.ToString() + ": " + item.Value);
            }

            return table.ToArray();
        }

        public string[] GetNativeTable() => X64NativeTable.GetNativeTable();

        private void AssignFunctionCodeSlices()
        {
            var code = CodeBytes;
            var count = Functions.Count;
            for (var i = 0; i < count; i++)
            {
                var func = Functions[i];
                var start = func.MaxLocation;
                var end = i + 1 < count ? Functions[i + 1].Location : code.Length;
                func.CodeStart = start;
                func.CodeLength = end - start;
                if (Instruction.MapOpcode(code[start]) != Opcode.ENTER && Instruction.MapOpcode(code[end - 3]) != Opcode.LEAVE)
                    throw new Exception("Function has incorrect start/ends");
            }
        }

        private void AddFunction(int start1, int start2, int rcount)
        {
            var code = CodeBytes;
            var namelen = code[start1 + 4];
            string name;
            if (namelen > 0)
            {
                Span<char> nameBuf = stackalloc char[namelen];
                var len = 0;
                for (var i = 0; i < namelen; i++)
                {
                    var chr = (char)code[start1 + 5 + i];
                    if (chr != '\0')
                        nameBuf[len++] = chr;
                }
                name = new string(nameBuf[..len]);

                if (name.StartsWith("__", StringComparison.Ordinal))
                    name = name.TrimStart('_');

                while (FunctionNames.Contains(name))
                    name += "_0";
            }
            else
            {
                name = start1 == 0 ? "main" : "func_" + Functions.Count.ToString();
            }
            FunctionNames.Add(name);

            int pcount = code[start1 + 1];
            int tmp1 = code[start1 + 2], tmp2 = code[start1 + 3];
            var vcount = (tmp2 << 0x8) | tmp1;
            if (vcount < 0)
            {
                throw new Exception("Invalid local count");
            }

            var func = start1 == start2
                ? new Function(this, name, pcount, vcount, rcount, start2)
                : new Function(this, name, pcount, vcount, rcount, start2, start1);
            Functions.Add(func);
            FunctionAtLocation[start2] = func;
        }

        private void GetFunctions()
        {
            var code = CodeBytes;
            var length = code.Length;
            var isRdr2 = Properties.Settings.Default.IsRDR2;
            var returnpos = -3;
            var awaitingLeave = false;
            var pendingStart1 = 0;
            var pendingStart2 = 0;
            var offset = 0;

            while (offset < length)
            {
                switch (Instruction.MapOpcode(code[offset]))
                {
                    case Opcode.PUSH_CONST_U8: offset += 1; break;
                    case Opcode.PUSH_CONST_U8_U8: offset += 2; break;
                    case Opcode.PUSH_CONST_U8_U8_U8: offset += 3; break;
                    case Opcode.PUSH_CONST_U32:
                    case Opcode.PUSH_CONST_F: offset += 4; break;
                    case Opcode.NATIVE: offset += 3; break;
                    case Opcode.ENTER:
                        if (awaitingLeave)
                            throw new Exception("Return expected");
                        pendingStart1 = offset;
                        pendingStart2 = returnpos + 3;
                        awaitingLeave = true;
                        offset += code[offset + 4] + 4;
                        break;
                    case Opcode.LEAVE:
                        if (awaitingLeave)
                        {
                            AddFunction(pendingStart1, pendingStart2, code[offset + 2]);
                            awaitingLeave = false;
                        }
                        returnpos = offset;
                        offset += 2;
                        break;
                    case Opcode.ARRAY_U8:
                    case Opcode.ARRAY_U8_LOAD:
                    case Opcode.ARRAY_U8_STORE:
                    case Opcode.LOCAL_U8:
                    case Opcode.LOCAL_U8_LOAD:
                    case Opcode.LOCAL_U8_STORE:
                    case Opcode.STATIC_U8:
                    case Opcode.STATIC_U8_LOAD:
                    case Opcode.STATIC_U8_STORE:
                    case Opcode.IADD_U8:
                    case Opcode.IMUL_U8:
                    case Opcode.IOFFSET_U8:
                    case Opcode.IOFFSET_U8_LOAD:
                    case Opcode.IOFFSET_U8_STORE: offset += 1; break;
                    case Opcode.PUSH_CONST_S16:
                    case Opcode.IADD_S16:
                    case Opcode.IMUL_S16:
                    case Opcode.IOFFSET_S16:
                    case Opcode.IOFFSET_S16_LOAD:
                    case Opcode.IOFFSET_S16_STORE:
                    case Opcode.ARRAY_U16:
                    case Opcode.ARRAY_U16_LOAD:
                    case Opcode.ARRAY_U16_STORE:
                    case Opcode.LOCAL_U16:
                    case Opcode.LOCAL_U16_LOAD:
                    case Opcode.LOCAL_U16_STORE:
                    case Opcode.STATIC_U16:
                    case Opcode.STATIC_U16_LOAD:
                    case Opcode.STATIC_U16_STORE:
                    case Opcode.GLOBAL_U16:
                    case Opcode.GLOBAL_U16_LOAD:
                    case Opcode.GLOBAL_U16_STORE:
                    case Opcode.J:
                    case Opcode.JZ:
                    case Opcode.IEQ_JZ:
                    case Opcode.INE_JZ:
                    case Opcode.IGT_JZ:
                    case Opcode.IGE_JZ:
                    case Opcode.ILT_JZ:
                    case Opcode.ILE_JZ: offset += 2; break;
                    case Opcode.CALL:
                    case Opcode.STATIC_U24:
                    case Opcode.STATIC_U24_LOAD:
                    case Opcode.STATIC_U24_STORE:
                    case Opcode.GLOBAL_U24:
                    case Opcode.GLOBAL_U24_LOAD:
                    case Opcode.GLOBAL_U24_STORE:
                    case Opcode.PUSH_CONST_U24: offset += 3; break;
                    case Opcode.SWITCH:
                        if (isRdr2)
                        {
                            int swLen = (code[offset + 2] << 8) | code[offset + 1];
                            offset += 2 + 6 * swLen;
                        }
                        else
                        {
                            offset += 1 + 6 * code[offset + 1];
                        }
                        break;
                    case Opcode.TEXT_LABEL_ASSIGN_STRING:
                    case Opcode.TEXT_LABEL_ASSIGN_INT:
                    case Opcode.TEXT_LABEL_APPEND_STRING:
                    case Opcode.TEXT_LABEL_APPEND_INT: offset += 1; break;
                }

                offset += 1;
            }

            if (awaitingLeave)
                throw new Exception("Return expected");

            AssignFunctionCodeSlices();
        }

        private void GetStaticInfo()
        {
            Statics = new VariableStorage(VariableStorage.ListType.Statics);
            Statics.SetScriptParamCount(Header.ParameterCount);
            IO.Reader reader = new(file);
            reader.BaseStream.Position = Header.StaticsOffset + Header.RSC7Offset;
            for (var count = 0; count < Header.StaticsCount; count++)
            {
                Statics.AddVar(reader.ReadInt64());
            }
        }

        public void NotifyFunctionDecompiled()
        {
#if OS_WINDOWS
            if (!Debugger.IsAttached) // Cross-thread operation not valid: Control 'progressBar1' accessed from a thread other than the thread it was created on. ???
                ProgressBar?.IncrementValue();
#endif // OS_WINDOWS
        }
    }
}
