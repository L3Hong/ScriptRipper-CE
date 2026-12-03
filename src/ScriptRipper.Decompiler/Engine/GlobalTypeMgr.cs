using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Decompiler
{
    internal class GlobalTypeMgr
    {
        private readonly Dictionary<int, TypeContainer> GlobalTypes = new();

        public GlobalTypeMgr()
        {
        }

        public ref TypeContainer GetGlobalType(int idx)
        {
            ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(GlobalTypes, idx, out var exists);
            if (!exists)
                slot = new TypeContainer();
            return ref slot!;
        }

        public void HintGlobalType(int idx, ref TypeContainer container)
        {
            ref var curType = ref GetGlobalType(idx);
            curType.HintType(ref container);
        }

        public void Reset()
        {
            GlobalTypes.Clear();
        }
    }
}
