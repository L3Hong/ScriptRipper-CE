using System;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class Else : Tree
    {
        public readonly int EndOffset;
        public Else(Function function, Tree parent, int offset, int endOffset) : base(function, parent, offset) => EndOffset = endOffset;

        public override bool IsTreeEnd()
        {
            if (Offset < Function.Instructions.Length && Function.Instructions[Offset].Offset >= EndOffset)
                return true;

            if (Statements.Count > 0)
            {
                if (Statements[^1] is Break /*|| Statements[^1] is Ast.Return*/ or Jump)
                {
                    return true;
                }
            }

            return false;
        }

        internal void WriteTo(StringBuilder sb, int indent, bool skipBraces)
        {
            if (indent > 0) sb.Append('\t', indent);
            sb.AppendLine("else");
            if (skipBraces)
            {
                WriteStatements(sb, indent, false);
            }
            else
            {
                if (indent > 0) sb.Append('\t', indent);
                sb.AppendLine("{");
                WriteStatements(sb, indent, true);
                if (indent > 0) sb.Append('\t', indent);
                sb.Append('}');
            }
        }

        internal override void WriteTo(StringBuilder sb, int indent) => WriteTo(sb, indent, (Parent as If).CanSkipBraces());
    }
}
