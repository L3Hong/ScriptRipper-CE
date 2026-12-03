using System;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class While : Tree
    {
        public readonly int BreakOffset;
        public readonly AstToken Condition;

        public While(Function function, Tree parent, int offset, AstToken condition, int breakOffset) : base(function, parent, offset)
        {
            BreakOffset = breakOffset;
            Condition = condition;
        }

        public override bool IsTreeEnd()
        {
            return Offset < Function.Instructions.Length && Function.Instructions[Offset].Offset >= BreakOffset
                ? true
                : Statements.Count > 0 ? Statements[^1] is Break /*|| Statements[^1] is Ast.Return*/ or Jump : false;
        }

        internal override void WriteTo(StringBuilder sb, int indent)
        {
            if (indent > 0) sb.Append('\t', indent);
            sb.Append("while (").Append(Condition.ToString()).AppendLine(")");
            if (indent > 0) sb.Append('\t', indent);
            sb.AppendLine("{");
            WriteStatements(sb, indent, true);
            if (indent > 0) sb.Append('\t', indent);
            sb.Append('}');
        }
    }
}
