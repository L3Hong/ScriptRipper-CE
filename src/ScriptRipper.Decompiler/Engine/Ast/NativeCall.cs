using System.Collections.Generic;

namespace Decompiler.Ast
{
    internal class NativeCall : FunctionCallBase
    {
        public readonly string Name;
        public readonly NativeDBEntry? Entry;
        public readonly int ReturnCount;

        public NativeCall(Function func, IReadOnlyList<AstToken> arguments, string name, ulong hash, int returnCount) : base(func, arguments)
        {
            Name = name;
            Entry = Program.NativeDB.GetEntry(hash);
            ReturnCount = returnCount;

            int i = 0;

            // TODO move this somewhere else!!!!
            foreach (AstToken arg in arguments)
            {
                if (arg.GetStackCount() == 1)
                {
                    Types.TypeInfo type = Entry?.GetParamType(i) ?? Types.UNKNOWN;
                    arg.HintType(ref type.GetContainer());

                    var param = Entry?.GetParam(i);
                    if (param?.CachedParamAutoName is { } cachedAutoName)
                    {
                        if (arg is LocalLoad ll)
                            function.SetFrameVarAutoName(ll.Index, cachedAutoName);
                        else if (arg is Local l)
                            function.SetFrameVarAutoName(l.Index, cachedAutoName);
                    }
                }
                else if (arg.GetStackCount() == 3)
                {
                    if (arg is LoadN && (arg as LoadN).Pointer is Local && (Entry?.GetParam(i)?.AutoName ?? false))
                    {
                        function.GetFrameVar(((arg as LoadN).Pointer as Local).Index).HintType(ref Types.VEC3.GetContainer());
                    }

                    arg.HintType(ref Types.VEC3.GetContainer());
                }

                i += arg.GetStackCount();
            }
        }

        public override ref TypeContainer GetTypeContainer()
        {
            Types.TypeInfo type = Entry?.GetReturnType() ?? Types.UNKNOWN;

            return ref type == Types.VOID ? ref Types.UNKNOWN.GetContainer() : ref type.GetContainer();
        }

        public override string GetName()
        {
            return Name;
        }

        public override int GetReturnCount()
        {
            return ReturnCount;
        }
    }
}
