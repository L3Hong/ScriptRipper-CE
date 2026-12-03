using System;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class ElseIf : Tree
    {
        public readonly AstToken Condition;
        public readonly int EndOffset;
        public ElseIf(Function function, Tree parent, int offset, AstToken condition, int endOffset) : base(function, parent, offset)
        {
            Condition = condition;
            EndOffset = endOffset;
        }

        /// <returns>Isn't going to be called anyway</returns>
        public override bool IsTreeEnd() => true;

        internal void WriteTo(StringBuilder sb, int indent, bool skipBraces)
        {
            if (indent > 0) sb.Append('\t', indent);
            sb.Append("else if (").Append(Condition.ToString()).AppendLine(")");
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
