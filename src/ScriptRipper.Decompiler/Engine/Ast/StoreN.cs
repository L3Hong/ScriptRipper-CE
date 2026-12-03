using System.Collections.Generic;

namespace Decompiler.Ast
{
    internal class StoreN : AstToken
    {
        private readonly AstToken Pointer;
        private readonly AstToken Count;
        private readonly IReadOnlyList<AstToken> Values;

        public StoreN(Function func, AstToken pointer, AstToken count, IReadOnlyList<AstToken> values) : base(func)
        {
            Pointer = pointer;
            Count = count;
            Values = values;

            if (pointer is Local localPtr && values.Count == 1 && values[0] is NativeCall nc && count is ConstantInt ci && ci.GetValue() == 3)
            {
                pointer.HintType(ref Types.VEC3.GetPointerVersion().GetContainer()); // almost always true

                if (nc.Entry?.CachedReturnAutoName is { } returnAutoName)
                    function.SetFrameVarAutoName(localPtr.Index, returnAutoName);
            }

            //if (values.Count == 1 && values[0].GetType() != Stack.DataType.Unk)
            //{
            //if (Types.HasPointerVersion(values[0].GetType()))
            //    pointer.HintType(Types.GetPointerVersion(values[0].GetType()));
            //}
        }

        public override bool IsStatement() => true;

        public override string ToString()
        {
            var res = (Pointer.IsPointer() ? Pointer.ToPointerString() : ("*" + Pointer.ToString())) + " = { ";
            foreach (var value in Values)
                res += value + ", ";
            return res.Remove(res.Length - 2) + " };";
        }
    }
}
