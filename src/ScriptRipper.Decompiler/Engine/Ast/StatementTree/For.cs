using System;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class For : Tree
    {
        public readonly AstToken Initializer;
        public readonly AstToken Condition;
        public readonly AstToken Increment; // well it doesn't have to be an increment but couldn't find a better name for this
        public For(Function function, Tree parent, int offset, AstToken initializer, AstToken condition, AstToken increment) : base(function, parent, offset)
        {
            Initializer = initializer;
            Condition = condition;
            Increment = increment;
        }

        /// <returns>Isn't going to be called anyway</returns>
        public override bool IsTreeEnd() => true;

        internal override void WriteTo(StringBuilder sb, int indent)
        {
            var increment = Increment.ToString();
            if (indent > 0) sb.Append('\t', indent);
            sb.Append("for (").Append(Initializer.ToString()).Append(' ').Append(Condition.ToString()).Append("; ");
            if (increment.Length > 0) sb.Append(increment, 0, increment.Length - 1);
            sb.AppendLine(")");
            if (indent > 0) sb.Append('\t', indent);
            sb.AppendLine("{");
            WriteStatements(sb, indent, true);
            if (indent > 0) sb.Append('\t', indent);
            sb.Append('}');
        }
    }
}
