using Decompiler.Hooks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Decompiler
{
    [Serializable]
    public class DecompilingException : Exception
    {
        public DecompilingException(string Message) : base(Message)
        {
        }
    }

    public class Function
    {
        public string Name { get; set; }
        public int NumParams { get; private set; }
        public int NumLocals { get; private set; }
        public int NumReturns { get; private set; }
        public int Xrefs { get; set; }
        public int Location { get; private set; }
        public int MaxLocation { get; private set; }

        internal int CodeStart;
        internal int CodeLength;

        internal Instruction[] Instructions = System.Array.Empty<Instruction>();

        private readonly Stack Stack;
        private int Offset = 0;

        public ScriptFile ScriptFile;

        public TypeContainer ReturnType;

        public bool ReturnTypeSealed { get; private set; }

        internal bool Decoded { get; private set; }

        internal bool DecodeStarted = false;

        public VariableStorage Vars { get; private set; }
        public VariableStorage Params { get; private set; }

        public int LineCount = 0;

        public Comments comments = new();

        internal Ast.StatementTree.Main MainTree { get; private set; }

        public uint Hash { get; private set; }
        public uint Mk2Hash { get; private set; }

        internal FunctionHook? Hook = null;

        public Function(ScriptFile Owner, string name, int pcount, int vcount, int rcount, int location, int locmax = -1)
        {
            ScriptFile = Owner;
            Name = name;
            NumParams = pcount;
            NumLocals = vcount;
            NumReturns = rcount;
            Location = location;
            MaxLocation = locmax != -1 ? locmax : Location;
            Decoded = false;
            Vars = new VariableStorage(VariableStorage.ListType.Vars, vcount - 2);
            Params = new VariableStorage(VariableStorage.ListType.Params, pcount);
            Stack = new(this);
            MainTree = new(this);
            ReturnType = new(Types.UNKNOWN);
        }

        private static readonly string[] OpcodeNames = Enum.GetNames<Opcode>();

        private struct JoaatHasher
        {
            private uint _hash;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private void AddChar(char ch)
            {
                _hash += char.ToLowerInvariant(ch);
                _hash += _hash << 10;
                _hash ^= _hash >> 6;
            }

            public void Add(string s)
            {
                foreach (var ch in s) AddChar(ch);
            }

            public void Add(ReadOnlySpan<char> s)
            {
                foreach (var ch in s) AddChar(ch);
            }

            public void AddInt(int value)
            {
                Span<char> buf = stackalloc char[16];
                value.TryFormat(buf, out var written, provider: CultureInfo.InvariantCulture);
                Add(buf[..written]);
            }

            public void AddUInt(uint value)
            {
                Span<char> buf = stackalloc char[16];
                value.TryFormat(buf, out var written, provider: CultureInfo.InvariantCulture);
                Add(buf[..written]);
            }

            public void AddULong(ulong value)
            {
                Span<char> buf = stackalloc char[24];
                value.TryFormat(buf, out var written, provider: CultureInfo.InvariantCulture);
                Add(buf[..written]);
            }

            public uint Finish()
            {
                var h = _hash;
                h += h << 3;
                h ^= h >> 11;
                h += h << 15;
                return h;
            }
        }

        /// <summary>
        /// Computes Hash and Mk2Hash for the function.
        /// DO NOT call this after function decode as things get nopped.
        /// </summary>
        private void ComputeFunctionHashes(byte[] code)
        {
            JoaatHasher h1 = default;
            JoaatHasher h2 = default;
            h1.AddInt(NumParams); h1.AddInt(NumReturns);
            h2.AddInt(NumParams); h2.AddInt(NumReturns);

            var i = 0;
            var hasLast = false;
            Instruction lastIns = default;
            var instructions = Instructions;

            for (var idx = 0; idx < instructions.Length; idx++)
            {
                ref readonly var ins = ref instructions[idx];
                if (ins.OriginalOpcode == Opcode.ENTER)
                    continue;

                var op = ins.Opcode;
                var opIdx = (int)op;
                var opName = (uint)opIdx < (uint)OpcodeNames.Length ? OpcodeNames[opIdx] : op.ToString();
                h1.Add(opName);
                h2.Add(opName);
                i++;

                switch (op)
                {
                    case Opcode.LOCAL_U8:
                    case Opcode.LOCAL_U16:
                    case Opcode.LOCAL_U8_LOAD:
                    case Opcode.LOCAL_U16_LOAD:
                    case Opcode.LOCAL_U8_STORE:
                    case Opcode.LOCAL_U16_STORE:
                        {
                            var v = ins.GetOperandsAsUInt(code);
                            h1.AddUInt(v);
                            h2.AddUInt(v);
                            break;
                        }
                    case Opcode.IOFFSET_U8:
                    case Opcode.IOFFSET_U8_LOAD:
                    case Opcode.IOFFSET_U8_STORE:
                        h2.AddUInt(ins.GetOperandsAsUInt(code));
                        break;
                    case Opcode.PUSH_CONST_U8:
                        {
                            var b = ins.GetOperand(code, 0);
                            h1.AddUInt(b);
                            h2.AddUInt(b);
                            break;
                        }
                    case Opcode.PUSH_CONST_S16:
                    case Opcode.PUSH_CONST_U24:
                    case Opcode.PUSH_CONST_U32:
                        h2.AddUInt(ins.GetOperandsAsUInt(code));
                        break;
                    case Opcode.PUSH_CONST_U8_U8:
                        {
                            var b0 = ins.GetOperand(code, 0);
                            var b1 = ins.GetOperand(code, 1);
                            h1.AddUInt(b0); h1.AddUInt(b1);
                            h2.AddUInt(b0); h2.AddUInt(b1);
                            break;
                        }
                    case Opcode.PUSH_CONST_U8_U8_U8:
                        {
                            var b0 = ins.GetOperand(code, 0);
                            var b1 = ins.GetOperand(code, 1);
                            var b2 = ins.GetOperand(code, 2);
                            h1.AddUInt(b0); h1.AddUInt(b1); h1.AddUInt(b2);
                            h2.AddUInt(b0); h2.AddUInt(b1); h2.AddUInt(b2);
                            break;
                        }
                    case Opcode.NATIVE:
                        {
                            var np = ins.GetNativeParams(code);
                            var nr = ins.GetNativeReturns(code);
                            h1.AddUInt(np); h1.AddUInt(nr);
                            h2.AddUInt(np); h2.AddUInt(nr);
                            h2.AddULong(ScriptFile.X64NativeTable.GetNativeHashFromIndex(ins.GetNativeIndex(code)));
                            break;
                        }
                    case Opcode.STRING:
                        if (hasLast && (lastIns.Opcode == Opcode.PUSH_CONST_U8 || lastIns.Opcode == Opcode.PUSH_CONST_U24 || lastIns.Opcode == Opcode.PUSH_CONST_U32))
                        {
                            var s = ScriptFile.StringTable[lastIns.GetOperandsAsInt(code)];
                            h1.Add(s);
                            h2.Add(s);
                        }
                        break;
                }

                if (i > 22)
                    break;

                lastIns = ins;
                hasLast = true;
            }

            Hash = h1.Finish();
            Mk2Hash = h2.Finish();
        }

        internal void HintReturnType(ref TypeContainer container) => ReturnType.HintType(ref container);

        public void WriteTo(StringBuilder sb)
        {
            WriteFunctionHeader(sb);
            sb.AppendLine();
            MainTree.WriteTo(sb, 0);
            var lines = 1;
            foreach (var chunk in sb.GetChunks())
                lines += chunk.Span.Count('\n');
            LineCount = lines;
        }

        public override string ToString()
        {
            var sb = new StringBuilder(256);
            WriteTo(sb);
            return sb.ToString();
        }

        /// <summary>
        /// Gets the first line of the function Declaration
        /// return type + name + params
        /// </summary>
        public string FunctionHeader()
        {
            StringBuilder working = new(128);
            WriteFunctionHeader(working);
            return working.ToString();
        }

        public void WriteFunctionHeader(StringBuilder working)
        {
            //extract return type of function
            foreach (var comment in comments)
            {
                working.AppendLine("// " + comment);
            }

            if (NumReturns == 0)
                working.Append("void ");
            else if (NumReturns == 1)
            {
                working.Append(ReturnType.Type.ReturnType);
            }
            else if (NumReturns == 3)
                working.Append("Vector3 ");
            else if (NumReturns > 1)
            {
                if (ReturnType.Type == Types.STRING)
                {
                    working.Append("char[" + (NumReturns * 4).ToString() + "] ");
                }
                else
                {
                    working.Append("struct<" + NumReturns.ToString() + "> ");
                }
            }
            else
                throw new DecompilingException("Unexpected return count");

            Params.checkvars();

            working.Append(Name);
            working.Append("(" + Params.GetPDec() + ")");
            if (Properties.Settings.Default.IncludeFunctionPosition || Properties.Settings.Default.IncludeFunctionHash)
                working.Append(" //");

            if (Properties.Settings.Default.IncludeFunctionPosition)
                working.Append($" Position - 0x{Location.ToString("X")} ({Location.ToString()})");

            if (Properties.Settings.Default.IncludeFunctionHash)
                working.Append($" Hash - 0x{Hash.ToString("X")} ^0x{Mk2Hash.ToString("X")}");
        }

        public string GetFrameVarName(uint index)
        {
            if (index < NumParams)
                return Params.GetVarName(index);
            else if (index < NumParams + 2)
                throw new Exception("Unexpected fvar");
            return Vars.GetVarName((uint)(index - 2 - NumParams));
        }

        public Variable GetFrameVar(uint index)
        {
            if (index < NumParams)
                return Params.GetVarAtIndex(index);
            else if (index < NumParams + 2)
                throw new Exception("Unexpected fvar");
            return Vars.GetVarAtIndex((uint)(index - 2 - NumParams));
        }

        internal void SetFrameVarAutoName(uint index, AutoName name)
        {
            if (index < NumParams)
                return; // don't apply autonames to parameters
            else if (index < NumParams + 2)
                throw new Exception("Unexpected fvar");
            else
                Vars.GetVarAtIndex((uint)(index - 2 - NumParams)).SetAutoName(name);
        }

        public void ApplyVarAutoNames(VariableStorage storage, string prefix = "")
        {
            var vars = storage.Vars;
            var count = vars.Count;
            if (count == 0) return;

            if (count == 1)
            {
                var single = vars[0];
                if (single.Name.Length == 0)
                    single.Name = prefix.Length == 0 ? single.GetAutoName() : prefix + single.GetAutoName();
                return;
            }

            Dictionary<string, int> setNames = new(count);

            for (var idx = 0; idx < count; idx++)
            {
                var local = vars[idx];
                if (local.Name.Length != 0)
                    continue;

                var autoName = local.GetAutoName();
                var name = prefix.Length == 0 ? autoName : prefix + autoName;

                if (setNames.TryGetValue(name, out var seen))
                {
                    if (local.GetAutoNameCollisionBehavior() == AutoName.NameCollisionBehavior.IncrementCharacter && (name[^1] + (seen - 1)) < 'z')
                    {
                        seen++;
                        setNames[name] = seen;
                        var chr = (char)(name[^1] + (seen - 1));
                        name = chr.ToString(); // TODO
                    }
                    else
                    {
                        seen++;
                        setNames[name] = seen;
                        name += seen;
                    }
                }
                else
                {
                    setNames[name] = 1;
                }

                local.Name = name;
            }
        }

        public void SetName(string name)
        {
            if (name == Name) return;
            ScriptFile.FunctionNames.Remove(Name);
            while (ScriptFile.FunctionNames.Contains(name))
                name += "_0";
            Name = name;
            ScriptFile.FunctionNames.Add(name);
        }

        public Function GetFunctionFromOffset(int offset)
        {
            var funcs = ScriptFile.Functions;
            int lo = 0, hi = funcs.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                var f = funcs[mid];
                if (offset < f.Location) hi = mid - 1;
                else if (offset > f.MaxLocation) lo = mid + 1;
                else return f;
            }
            foreach (var f in funcs)
            {
                if (f.Location <= offset && offset <= f.MaxLocation)
                    return f;
            }

            throw new Exception("Function Not Found");
        }

        public void Decompile()
        {
            if (DecodeStarted)
                return;

            DecodeStarted = true;
            if (Decoded)
                return;

            DecodeStatementTree(MainTree);
            ApplyVarAutoNames(Vars);
            // ApplyVarAutoNames(Params, "a_"); currently makes code less readable

            Decoded = true;
            ScriptFile.NotifyFunctionDecompiled();
        }

        private void IsJumpWithinFunctionBounds(byte[] code, List<Instruction> list)
        {
            var cur = Offset;
            var operandStart = CodeStart + Offset + 1;
            Offset += 2;
            var temp = new Instruction(Instruction.MapOpcode(code[CodeStart + cur]), operandStart, 2, cur);
            var jumpOffset = temp.GetJumpOffset(code);
            if (jumpOffset <= 0 || jumpOffset >= CodeLength)
                temp.NopInstruction();
            list.Add(temp);
        }

        private void CheckDupForInstruction(byte[] code, List<Instruction> list)
        {
            var off = 0;
            var dupIndex = list.Count;
            list.Add(new Instruction(Instruction.MapOpcode(code[CodeStart + Offset]), Offset));

        Start:
            off += 1;
            var nextOp = Instruction.MapOpcode(code[CodeStart + Offset + off]);
            if (nextOp == Opcode.NOP)
            {
                list.Add(new Instruction(nextOp, Offset + off)); // add nop so it shows up in diassembler
                goto Start;
            }
            if (nextOp == Opcode.JZ)
            {
                var jz = new Instruction(nextOp, CodeStart + Offset + off + 1, 2, Offset + off);
                jz.NopInstruction();
                list.Add(jz);
                CollectionsMarshal.AsSpan(list)[dupIndex].NopInstruction();
                Offset = Offset + off + 2;
                return;
            }
            if (nextOp == Opcode.INOT)
            {
                var inot = new Instruction(nextOp, Offset + off);
                inot.NopInstruction();
                list.Add(inot);
                goto Start;
            }

            if (off != 1)
                Offset += (off - 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int ConsumeOperands(int items)
        {
            var start = CodeStart + Offset + 1;
            Offset += items;
            return start;
        }

        private void HandleSwitch(Ast.StatementTree.Tree tree, byte[] code)
        {
            Dictionary<int, List<Ast.AstToken>> cases = new();
            ref readonly var switchIns = ref Instructions[tree.Offset];
            var caseCount = switchIns.GetOperand(code, 0);

            for (var i = 0; i < caseCount; i++)
            {
                var switchTarget = switchIns.GetSwitchOffset(code, i);
                if (CodeOffsetToFunctionOffset(switchTarget) <= tree.Offset)
                    throw new InvalidOperationException("Switch case offset goes backwards???");

                var case_val = new Ast.ConstantInt(this, (ulong)switchIns.GetSwitchCase(code, i));

                if (!cases.TryGetValue(switchTarget, out var caseList))
                {
                    cases.Add(switchTarget, [case_val]);
                }
                else
                {
                    caseList.Add(case_val);
                }
            }

            var sorted = new List<int>(cases.Keys);
            sorted.Sort();

            var tempoff = 0;
            while (Instructions[tree.Offset + 1 + tempoff].OriginalOpcode == Opcode.NOP)
                tempoff++;

            var defaultloc = Instructions[tree.Offset + 1 + tempoff].GetJumpOffset(code);
            Instructions[tree.Offset + 1 + tempoff].NopInstruction(); // TODO nopping stuff seems strange

            var breakloc = defaultloc;
            var usedefault = true;

            for (var i = 0; i <= sorted.Count; i++)
            {
                var index = i == sorted.Count ? CodeOffsetToFunctionOffset(defaultloc) - 1 : CodeOffsetToFunctionOffset(sorted[i]) - 1;
                if (index - 1 == tree.Offset)
                {
                    continue;
                }

                ref readonly var temp = ref Instructions[index];
                if (temp.Opcode != Opcode.J)
                {
                    continue;
                }

                var jumpTarget = temp.GetJumpOffset(code);
                if (jumpTarget == defaultloc)
                {
                    usedefault = false;
                    breakloc = defaultloc;
                    break;
                }

                breakloc = jumpTarget;
            }

            if (usedefault)
            {
                if (cases.TryGetValue(defaultloc, out var defaultList))
                {
                    defaultList.Add(new Ast.Default(this));
                }
                else
                {
                    cases.Add(defaultloc, new List<Ast.AstToken>([new Ast.Default(this)]));
                }
            }

            if (CodeOffsetToFunctionOffset(breakloc) <= tree.Offset)
                throw new InvalidOperationException("Switch break offset goes backwards???");

            var @switch = new Ast.StatementTree.Switch(this, tree, tree.Offset, cases, breakloc, Stack.Pop());

            foreach (var statement in @switch.Statements)
            {
                DecodeStatementTree(statement as Ast.StatementTree.Tree);
            }

            tree.Statements.Add(@switch);
            tree.Offset = CodeOffsetToFunctionOffset(breakloc) - 1;
        }

        /// <summary>
        /// Decodes the function's bytecode slice into instructions.
        /// </summary>
        public void BuildInstructions()
        {
            var code = ScriptFile.CodeBytes;
            var codeStart = CodeStart;
            var codeLength = CodeLength;
            var isRdr2 = Properties.Settings.Default.IsRDR2;
            var list = ScriptFile.InstructionBuilder;
            list.Clear();
            Offset = 0;

            while (Offset < codeLength)
            {
                var curoff = Offset;
                var op = Instruction.MapOpcode(code[codeStart + curoff]);
                switch (op)
                {
                    case Opcode.PUSH_CONST_U8:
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
                    case Opcode.IOFFSET_U8_STORE:
                    case Opcode.TEXT_LABEL_ASSIGN_STRING:
                    case Opcode.TEXT_LABEL_ASSIGN_INT:
                    case Opcode.TEXT_LABEL_APPEND_STRING:
                    case Opcode.TEXT_LABEL_APPEND_INT:
                        list.Add(new Instruction(op, ConsumeOperands(1), 1, curoff));
                        break;
                    case Opcode.PUSH_CONST_U8_U8:
                    case Opcode.LEAVE:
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
                    case Opcode.JZ:
                    case Opcode.IEQ_JZ:
                    case Opcode.INE_JZ:
                    case Opcode.IGT_JZ:
                    case Opcode.IGE_JZ:
                    case Opcode.ILT_JZ:
                    case Opcode.ILE_JZ:
                        list.Add(new Instruction(op, ConsumeOperands(2), 2, curoff));
                        break;
                    case Opcode.PUSH_CONST_U8_U8_U8:
                    case Opcode.NATIVE:
                    case Opcode.CALL:
                    case Opcode.STATIC_U24:
                    case Opcode.STATIC_U24_LOAD:
                    case Opcode.STATIC_U24_STORE:
                    case Opcode.GLOBAL_U24:
                    case Opcode.GLOBAL_U24_LOAD:
                    case Opcode.GLOBAL_U24_STORE:
                    case Opcode.PUSH_CONST_U24:
                        list.Add(new Instruction(op, ConsumeOperands(3), 3, curoff));
                        break;
                    case Opcode.PUSH_CONST_U32:
                    case Opcode.PUSH_CONST_F:
                        list.Add(new Instruction(op, ConsumeOperands(4), 4, curoff));
                        break;
                    case Opcode.DUP:
                        CheckDupForInstruction(code, list);
                        break;
                    case Opcode.ENTER:
                        var nameLen = code[codeStart + curoff + 4];
                        var enterLen = 4 + nameLen;
                        var ins = new Instruction(op, ConsumeOperands(enterLen), enterLen, curoff);
                        ins.NopInstruction();
                        list.Add(ins);
                        break;
                    case Opcode.J:
                        IsJumpWithinFunctionBounds(code, list);
                        break;
                    case Opcode.SWITCH:
                        if (isRdr2)
                        {
                            int length = (code[codeStart + curoff + 2] << 8) | code[codeStart + curoff + 1];
                            var swLen = length * 6 + 2;
                            list.Add(new Instruction(op, ConsumeOperands(swLen), swLen, curoff));
                        }
                        else
                        {
                            int temp = code[codeStart + curoff + 1];
                            var swLen = temp * 6 + 1;
                            list.Add(new Instruction(op, ConsumeOperands(swLen), swLen, curoff));
                        }
                        break;
                    default:
                        list.Add(new Instruction(op, curoff));
                        break;
                }

                Offset++;
            }

            Instructions = list.ToArray();
            ComputeFunctionHashes(code);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int CodeOffsetToFunctionOffset(int codeOffset)
        {
            var arr = Instructions;
            int lo = 0, hi = arr.Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                int off = arr[mid].Offset;
                if (off == codeOffset) return mid;
                if (off < codeOffset) lo = mid + 1;
                else hi = mid - 1;
            }
            throw new KeyNotFoundException($"Instruction offset {codeOffset} not found.");
        }

        internal int FunctionOffsetToCodeOffset(int funcOffset) => Instructions[funcOffset].Offset;

        internal const Opcode CONDITIONAL_JUMP = (Opcode)255;
        internal void DecodeStatementTree(Ast.StatementTree.Tree tree)
        {
            var code = ScriptFile.CodeBytes;
            var instructions = Instructions;
            Stack<Ast.StatementTree.Tree> treeStack = new(8);
            treeStack.Push(tree);

            while (true)
            {
                ref readonly var ins = ref instructions[tree.Offset];
                switch (ins.Opcode)
                {
                    case Opcode.NOP:
                        break;
                    case Opcode.IADD:
                        Stack.Push(new Ast.IntegerAdd(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.ISUB:
                        Stack.Push(new Ast.IntegerSub(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IMUL:
                        Stack.Push(new Ast.IntegerMul(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IDIV:
                        Stack.Push(new Ast.IntegerDiv(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IMOD:
                        Stack.Push(new Ast.IntegerMod(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.INOT:
                        Stack.Push(new Ast.IntegerNot(this, Stack.Pop()));
                        break;
                    case Opcode.INEG:
                        Stack.Push(new Ast.IntegerNeg(this, Stack.Pop()));
                        break;
                    case Opcode.IEQ:
                        Stack.Push(new Ast.IntegerEq(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.INE:
                        Stack.Push(new Ast.IntegerNe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IGT:
                        Stack.Push(new Ast.IntegerGt(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IGE:
                        Stack.Push(new Ast.IntegerGe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.ILT:
                        Stack.Push(new Ast.IntegerLt(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.ILE:
                        Stack.Push(new Ast.IntegerLe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FADD:
                        Stack.Push(new Ast.FloatAdd(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FSUB:
                        Stack.Push(new Ast.FloatSub(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FMUL:
                        Stack.Push(new Ast.FloatMul(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FDIV:
                        Stack.Push(new Ast.FloatDiv(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FMOD:
                        Stack.Push(new Ast.FloatMod(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FNEG:
                        Stack.Push(new Ast.FloatNeg(this, Stack.Pop()));
                        break;
                    case Opcode.FEQ:
                        Stack.Push(new Ast.FloatEq(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FNE:
                        Stack.Push(new Ast.FloatNe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FGT:
                        Stack.Push(new Ast.FloatGt(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FGE:
                        Stack.Push(new Ast.FloatGe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FLT:
                        Stack.Push(new Ast.FloatLt(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.FLE:
                        Stack.Push(new Ast.FloatLe(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.VADD:
                        Stack.Push(new Ast.VectorAdd(this, Stack.PopVector(), Stack.PopVector()));
                        break;
                    case Opcode.VSUB:
                        Stack.Push(new Ast.VectorSub(this, Stack.PopVector(), Stack.PopVector()));
                        break;
                    case Opcode.VMUL:
                        Stack.Push(new Ast.VectorMul(this, Stack.PopVector(), Stack.PopVector()));
                        break;
                    case Opcode.VDIV:
                        Stack.Push(new Ast.VectorDiv(this, Stack.PopVector(), Stack.PopVector()));
                        break;
                    case Opcode.VNEG:
                        Stack.Push(new Ast.VectorNeg(this, Stack.PopVector()));
                        break;
                    case Opcode.IAND:
                        Stack.Push(new Ast.IntegerAnd(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IOR:
                        Stack.Push(new Ast.IntegerOr(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.IXOR:
                        Stack.Push(new Ast.IntegerXor(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.I2F:
                        Stack.Push(new Ast.IntToFloat(this, Stack.Pop()));
                        break;
                    case Opcode.F2I:
                        Stack.Push(new Ast.FloatToInt(this, Stack.Pop()));
                        break;
                    case Opcode.F2V:
                        var val = Stack.Pop();
                        if (val.HasSideEffects())
                            Stack.Push(new Ast.FloatToVec(this, val));
                        else
                            Stack.Push(new Ast.Vector(this, val, val, val));
                        break;
                    case Opcode.PUSH_CONST_U8:
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 0)));
                        break;
                    case Opcode.PUSH_CONST_U8_U8:
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 0)));
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 1)));
                        break;
                    case Opcode.PUSH_CONST_U8_U8_U8:
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 0)));
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 1)));
                        Stack.Push(new Ast.ConstantInt(this, ins.GetOperand(code, 2)));
                        break;
                    case Opcode.PUSH_CONST_U32:
                    case Opcode.PUSH_CONST_S16:
                    case Opcode.PUSH_CONST_U24:
                        Stack.Push(new Ast.ConstantInt(this, (ulong)ins.GetOperandsAsInt(code)));
                        break;
                    case Opcode.PUSH_CONST_F:
                        Stack.Push(new Ast.ConstantFloat(this, ins.GetFloat(code)));
                        break;
                    case Opcode.DUP:
                        var _val = Stack.Pop();
                        if (_val.HasSideEffects())
                            throw new InvalidOperationException("Cannot dup token with side effects");
                        Stack.Push(_val);
                        Stack.Push(_val);
                        break;
                    case Opcode.DROP:
                        if (Stack.Peek().GetStackCount() > 1)
                        {
                            if (Stack.Peek() is Ast.FunctionCallBase fcb)
                            {
                                fcb.DropReturn();
                                break;
                            }
                            else
                            {
                                comments.Add(new("DROP: Dropped token with GetStackCount() > 1 && Peek() is not Ast.FunctionCallBase, not sure what to do, defaulting to incorrect behavior"));
                            }
                        }

                        var dropped = Stack.Pop(true);
                        if (dropped.HasSideEffects())
                            tree.Statements.Add(new Ast.Drop(this, dropped));
                        break;
                    case Opcode.NATIVE:
                        {
                            var nativeIdx = ins.GetNativeIndex(code);
                            var native = new Ast.NativeCall(this, Stack.PopCount(ins.GetNativeParams(code)),
                                ScriptFile.X64NativeTable.GetNativeFromIndex(nativeIdx),
                                ScriptFile.X64NativeTable.GetNativeHashFromIndex(nativeIdx),
                                ins.GetNativeReturns(code));

                            if (native.Entry != null && native.Entry.NativeHook != null && native.Entry.NativeHook.Hook(this, native.Arguments, Stack))
                                break;

                            if (native.IsStatement())
                                tree.Statements.Add(native);
                            else
                                Stack.Push(native);
                            break;
                        }
                    case Opcode.ENTER:
                        throw new InvalidOperationException("Should not find an ENTER here");
                    case Opcode.LEAVE:
                        tree.Statements.Add(new Ast.Return(this, Stack.PopCount(ins.GetOperand(code, 1))));
                        break;
                    case Opcode.LOAD:
                        Stack.Push(new Ast.Load(this, Stack.Pop()));
                        break;
                    case Opcode.STORE:
                        tree.Statements.Add(new Ast.Store(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.STORE_REV:
                        var value = Stack.Pop();
                        tree.Statements.Add(new Ast.Store(this, Stack.Peek(), value));
                        break;
                    case Opcode.LOAD_N:
                        Stack.Push(new Ast.LoadN(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.STORE_N:
                        var pointer = Stack.Pop();
                        var count = Stack.Pop();
                        if (count is not Ast.ConstantInt countInt)
                            throw new InvalidOperationException("Cannot handle non-constant STORE_N count");
                        tree.Statements.Add(new Ast.StoreN(this, pointer, count, Stack.PopCount((int)countInt.GetValue())));
                        break;
                    case Opcode.ARRAY_U8:
                    case Opcode.ARRAY_U16:
                        Stack.Push(new Ast.Array(this, ins.GetOperandsAsUInt(code), Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.ARRAY_U8_LOAD:
                    case Opcode.ARRAY_U16_LOAD:
                        Stack.Push(new Ast.ArrayLoad(this, ins.GetOperandsAsUInt(code), Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.ARRAY_U8_STORE:
                    case Opcode.ARRAY_U16_STORE:
                        tree.Statements.Add(new Ast.ArrayStore(this, ins.GetOperandsAsUInt(code), Stack.Pop(), Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.LOCAL_U8:
                    case Opcode.LOCAL_U16:
                        Stack.Push(new Ast.Local(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.LOCAL_U8_LOAD:
                    case Opcode.LOCAL_U16_LOAD:
                        Stack.Push(new Ast.LocalLoad(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.LOCAL_U8_STORE:
                    case Opcode.LOCAL_U16_STORE:
                        tree.Statements.Add(new Ast.LocalStore(this, ins.GetOperandsAsUInt(code), Stack.Pop()));
                        break;
                    case Opcode.STATIC_U8:
                    case Opcode.STATIC_U16:
                    case Opcode.STATIC_U24:
                        Stack.Push(new Ast.Static(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.STATIC_U8_LOAD:
                    case Opcode.STATIC_U16_LOAD:
                    case Opcode.STATIC_U24_LOAD:
                        Stack.Push(new Ast.StaticLoad(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.STATIC_U8_STORE:
                    case Opcode.STATIC_U16_STORE:
                    case Opcode.STATIC_U24_STORE:
                        tree.Statements.Add(new Ast.StaticStore(this, ins.GetOperandsAsUInt(code), Stack.Pop()));
                        break;
                    case Opcode.IADD_U8:
                    case Opcode.IADD_S16:
                        Stack.Push(new Ast.IntegerAdd(this, new Ast.ConstantInt(this, ins.GetOperandsAsUInt(code)), Stack.Pop()));
                        break;
                    case Opcode.IMUL_U8:
                    case Opcode.IMUL_S16:
                        Stack.Push(new Ast.IntegerMul(this, new Ast.ConstantInt(this, ins.GetOperandsAsUInt(code)), Stack.Pop()));
                        break;
                    case Opcode.IOFFSET:
                        var offset = Stack.Pop();
                        Stack.Push(new Ast.Offset(this, Stack.Pop(), offset));
                        break;
                    case Opcode.IOFFSET_U8:
                    case Opcode.IOFFSET_S16:
                        Stack.Push(new Ast.Offset(this, Stack.Pop(), new Ast.ConstantInt(this, ins.GetOperandsAsUInt(code))));
                        break;
                    case Opcode.IOFFSET_U8_LOAD:
                    case Opcode.IOFFSET_S16_LOAD:
                        Stack.Push(new Ast.OffsetLoad(this, Stack.Pop(), (int)ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.IOFFSET_U8_STORE:
                    case Opcode.IOFFSET_S16_STORE:
                        tree.Statements.Add(new Ast.OffsetStore(this, Stack.Pop(), (int)ins.GetOperandsAsUInt(code), Stack.Pop()));
                        break;
                    case Opcode.GLOBAL_U16:
                    case Opcode.GLOBAL_U24:
                        Stack.Push(new Ast.Global(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.GLOBAL_U16_LOAD:
                    case Opcode.GLOBAL_U24_LOAD:
                        Stack.Push(new Ast.GlobalLoad(this, ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.GLOBAL_U16_STORE:
                    case Opcode.GLOBAL_U24_STORE:
                        tree.Statements.Add(new Ast.GlobalStore(this, ins.GetOperandsAsUInt(code), Stack.Pop()));
                        break;
                    case Opcode.CALL:
                        {
                            var loc = ins.GetOperandsAsInt(code);

                            if (!ScriptFile.FunctionAtLocation.TryGetValue(loc, out var function))
                                throw new InvalidOperationException("Cannot find function");

                            if (function.Hook != null)
                                if (function.Hook.Hook(function, Stack.PopCount(function.NumParams), Stack))
                                    break;

                            var call = new Ast.FunctionCall(this, Stack.PopCount(function.NumParams), function);
                            function.Decompile(); // this is a very bad idea that will break everything but can give better type inference??? TODO: find better way to propagate type info

                            if (call.IsStatement())
                                tree.Statements.Add(call);
                            else
                                Stack.Push(call);

                            function.Xrefs++;
                            break;
                        }
                    case Opcode.STRING:
                        Stack.Push(new Ast.String(this, Stack.Pop()));
                        break;
                    case Opcode.STRINGHASH:
                        Stack.Push(new Ast.StringHash(this, Stack.Pop()));
                        break;
                    case Opcode.TEXT_LABEL_ASSIGN_STRING:
                        tree.Statements.Add(new Ast.TextLabelAssignString(this, Stack.Pop(), Stack.Pop(), (int)ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.TEXT_LABEL_ASSIGN_INT:
                        tree.Statements.Add(new Ast.TextLabelAssignInt(this, Stack.Pop(), Stack.Pop(), (int)ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.TEXT_LABEL_APPEND_STRING:
                        tree.Statements.Add(new Ast.TextLabelAppendString(this, Stack.Pop(), Stack.Pop(), (int)ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.TEXT_LABEL_APPEND_INT:
                        tree.Statements.Add(new Ast.TextLabelAppendInt(this, Stack.Pop(), Stack.Pop(), (int)ins.GetOperandsAsUInt(code)));
                        break;
                    case Opcode.TEXT_LABEL_COPY:
                        var ptr = Stack.Pop();
                        var _value = Stack.Pop();
                        var _count = Stack.Pop();

                        if (_count is not Ast.ConstantInt countVal)
                            throw new InvalidOperationException("Cannot handle non-constant TEXT_LABEL_COPY count");

                        tree.Statements.Add(new Ast.TextLabelCopy(this, ptr, Stack.PopCount((int)countVal.GetValue()), _value));
                        break;
                    case Opcode.CATCH:
                    case Opcode.THROW:
                        throw new NotImplementedException();
                    case Opcode.CALLINDIRECT:
                        var location = Stack.Pop();
                        tree.Statements.Add(new Ast.IndirectCall(this, Stack.PopCount(Stack.GetCount()), location));
                        break;
                    case Opcode.PUSH_CONST_M1:
                    case Opcode.PUSH_CONST_0:
                    case Opcode.PUSH_CONST_1:
                    case Opcode.PUSH_CONST_2:
                    case Opcode.PUSH_CONST_3:
                    case Opcode.PUSH_CONST_4:
                    case Opcode.PUSH_CONST_5:
                    case Opcode.PUSH_CONST_6:
                    case Opcode.PUSH_CONST_7:
                        Stack.Push(new Ast.ConstantInt(this, (ulong)ins.GetImmBytePush));
                        break;
                    case Opcode.PUSH_CONST_FM1:
                    case Opcode.PUSH_CONST_F0:
                    case Opcode.PUSH_CONST_F1:
                    case Opcode.PUSH_CONST_F2:
                    case Opcode.PUSH_CONST_F3:
                    case Opcode.PUSH_CONST_F4:
                    case Opcode.PUSH_CONST_F5:
                    case Opcode.PUSH_CONST_F6:
                    case Opcode.PUSH_CONST_F7:
                        Stack.Push(new Ast.ConstantFloat(this, ins.GetImmFloatPush));
                        break;
                    case Opcode.IS_BIT_SET:
                        Stack.Push(new Ast.BitTest(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.LOCAL_LOAD_S:
                    case Opcode.STATIC_LOAD_S:
                    case Opcode.GLOBAL_LOAD_S:
                        Stack.Push(new Ast.SecureLoad(this, Stack.Pop()));
                        break;
                    case Opcode.LOCAL_STORE_S:
                    case Opcode.LOCAL_STORE_SR:
                    case Opcode.STATIC_STORE_S:
                    case Opcode.STATIC_STORE_SR:
                    case Opcode.GLOBAL_STORE_S:
                    case Opcode.GLOBAL_STORE_SR:
                        tree.Statements.Add(new Ast.SecureStore(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.STORE_N_S:
                    case Opcode.STORE_N_SR:
                        tree.Statements.Add(new Ast.SecureMemcpy(this, Stack.Pop(), Stack.Pop()));
                        break;
                    case Opcode.LOAD_N_S: // unused
                        tree.Statements.Add(new Ast.Attribute(this, ins.Opcode.ToString()));
                        break;
                    case Opcode.SWITCH:
                        HandleSwitch(tree, code);
                        break;
                    case Opcode.J:
                        {
                            var jumpOffset = ins.GetJumpOffset(code);
                            var t = tree;

                            while (t != null)
                            {
                                if (t is Ast.StatementTree.Case c)
                                {
                                    if (jumpOffset == c.BreakOffset)
                                    {
                                        tree.Statements.Add(new Ast.Break(this));
                                        goto DONE;
                                    }
                                }

                                if (t is Ast.StatementTree.While w)
                                {
                                    if (jumpOffset == w.BreakOffset)
                                    {
                                        tree.Statements.Add(new Ast.Break(this));
                                        goto DONE;
                                    }
                                }

                                t = t.Parent;
                            }

                            if (tree is Ast.StatementTree.If ifTree && instructions[tree.Offset + 1].Offset == ifTree.EndOffset && jumpOffset != instructions[tree.Offset + 1].Offset)
                            {
                                var @else = new Ast.StatementTree.Else(this, tree, tree.Offset + 1, jumpOffset);
                                ifTree.ElseTree = @else;
                                treeStack.Push(@else);

                                var endFuncOff = CodeOffsetToFunctionOffset(@else.EndOffset);
                                tree.Parent.Offset = endFuncOff;
                                tree.Offset = endFuncOff;
                                break;
                            }

                            var tempoff = 0;
                        start:
                            if (jumpOffset != instructions[tree.Offset + 1 + tempoff].Offset)
                            {
                                var nextOp = instructions[tree.Offset + 1 + tempoff].Opcode;
                                if (nextOp == Opcode.NOP)
                                {
                                    tempoff++;
                                    goto start;
                                }
                                else if (nextOp == Opcode.J && instructions[tree.Offset + 1 + tempoff].GetOperandsAsInt(code) == 0)
                                {
                                    tempoff++;
                                    goto start;
                                }

                                tree.Statements.Add(new Ast.Jump(this, jumpOffset));
                                comments.Add(new("Unhandled jump detected. Output should be considered invalid"));
                                break;
                            }

                        DONE:
                            break;
                        }
                    case Opcode.JZ:
                        goto case CONDITIONAL_JUMP;
                    case Opcode.IEQ_JZ:
                        Stack.Push(new Ast.IntegerEq(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case Opcode.INE_JZ:
                        Stack.Push(new Ast.IntegerNe(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case Opcode.IGT_JZ:
                        Stack.Push(new Ast.IntegerGt(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case Opcode.IGE_JZ:
                        Stack.Push(new Ast.IntegerGe(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case Opcode.ILT_JZ:
                        Stack.Push(new Ast.IntegerLt(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case Opcode.ILE_JZ:
                        Stack.Push(new Ast.IntegerLe(this, Stack.Pop(), Stack.Pop()));
                        goto case CONDITIONAL_JUMP;
                    case CONDITIONAL_JUMP:
                        {
                            var condition = Stack.Pop();
                            condition.HintType(ref Types.BOOL.GetContainer());

                            if (ins.GetOperandsAsUInt(code) == 0)
                            {
                                tree.Statements.Add(new Ast.Drop(this, condition));
                                break;
                            }

                            var jumpOffset = ins.GetJumpOffset(code);
                            var jumpFuncOffset = CodeOffsetToFunctionOffset(jumpOffset);

                            if (jumpFuncOffset == tree.Offset + 1)
                            {
                                tree.Statements.Add(new Ast.Drop(this, condition));
                                break;
                            }

                            var tr = tree;
                            while (tr != null)
                            {
                                if (tr is Ast.StatementTree.While w && jumpOffset == w.BreakOffset)
                                {
                                    var condBreak = new Ast.StatementTree.If(this, tree, -1, condition, -1);
                                    condBreak.Statements.Add(new Ast.Break(this));
                                    tree.Statements.Add(condBreak);
                                    goto DONE_COND;
                                }

                                tr = tr.Parent;
                            }

                            ref var jumpLoc = ref instructions[jumpFuncOffset - 1];
                            if (jumpLoc.IsWhileJump(code) && jumpLoc.GetJumpOffset(code) < ins.Offset)
                            {
                                if (jumpFuncOffset <= tree.Offset)
                                    throw new InvalidOperationException("Break offset <= Current offset");

                                jumpLoc.NopInstruction(); // is this really required?
                                var @while = new Ast.StatementTree.While(this, tree, tree.Offset + 1, condition, jumpOffset);
                                treeStack.Push(@while);
                                tree.Statements.Add(@while);
                                tree.Offset = jumpFuncOffset;
                                break;
                            }
                            else
                            {
                                if (jumpOffset <= ins.Offset)
                                {
                                    throw new InvalidOperationException("Do while loops are not supported");
                                }

                                var @if = new Ast.StatementTree.If(this, tree, tree.Offset + 1, condition, jumpOffset);
                                treeStack.Push(@if);
                                tree.Statements.Add(@if);
                                tree.Offset = jumpFuncOffset;
                                break;
                            }

                        DONE_COND:
                            break;
                        }
                    default:
                        throw new InvalidOperationException("Opcode not handled: " + ins.Opcode);
                }

                if (tree == treeStack.Peek())
                    tree.Offset++;
                else
                    tree = treeStack.Peek();

                while (tree.IsTreeEnd())
                {
                    treeStack.Pop();

                    if (treeStack.Count == 0)
                        return;
                    tree = treeStack.Peek();
                    TryOptimizeTree(tree);
                }
            }
        }

        internal static bool IsForLoopPair(Ast.AstToken tk1, Ast.AstToken tk2)
        {
            if (tk1 is Ast.GlobalStore g1 && tk2 is Ast.GlobalStore g2)
                return g1.Index == g2.Index;
            if (tk1 is Ast.LocalStore l1 && tk2 is Ast.LocalStore l2)
                return l1.Index == l2.Index;
            if (tk1 is Ast.StaticStore s1 && tk2 is Ast.StaticStore s2)
                return s1.Index == s2.Index;

            return false;
        }

        internal void TryOptimizeTree(Ast.StatementTree.Tree tree)
        {
            if (tree.Statements.Count == 0)
                return;

            var lastTree = tree.Statements[^1];
            if (lastTree is Ast.StatementTree.If lastIf)
            {
                if (lastIf.ElseTree != null)
                {
                    var @else = lastIf.ElseTree;
                    if (@else.Statements.Count == 1 && @else.Statements[^1] is Ast.StatementTree.If insideIf)
                    {
                        var newElseif = new Ast.StatementTree.ElseIf(this, lastIf, -1, insideIf.Condition, -1)
                        {
                            Statements = insideIf.Statements
                        };
                        lastIf.ElseIfTrees.Add(newElseif);
                        foreach (var elseIf in insideIf.ElseIfTrees)
                        {
                            elseIf.Parent = lastIf;
                            lastIf.ElseIfTrees.Add(elseIf);
                        }

                        lastIf.ElseTree = insideIf.ElseTree;
                        if (lastIf.ElseTree != null)
                            lastIf.ElseTree.Parent = lastIf;
                    }
                }
            }
            else if (lastTree is Ast.StatementTree.While lastWhile && tree.Statements.Count > 1)
            {
                var lastSet = tree.Statements[^2];
                if (lastWhile.Statements.Count >= 1 && lastWhile.Statements[^1] is Ast.AstToken lastStmtInWhile && lastSet is Ast.AstToken setToken)
                {
                    if (IsForLoopPair(setToken, lastStmtInWhile))
                    {
                        var @for = new Ast.StatementTree.For(this, tree, -1, setToken, lastWhile.Condition, lastStmtInWhile);
                        lastWhile.Statements.RemoveAt(lastWhile.Statements.Count - 1);
                        tree.Statements.RemoveRange(tree.Statements.Count - 2, 2);
                        @for.Statements = lastWhile.Statements;
                        tree.Statements.Add(@for);
                        // TODO add support for continue statements (fix jumps)

                        if (setToken is Ast.LocalStore ls)
                        {
                            SetFrameVarAutoName(ls.Index, LoopIndexAutoName.Instance);
                        }
                    }
                }
            }
        }
    }
}
