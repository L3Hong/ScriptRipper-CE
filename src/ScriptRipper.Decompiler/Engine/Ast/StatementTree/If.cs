using System;
using System.Collections.Generic;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class If : Tree
    {
        public readonly AstToken Condition;
        public readonly int EndOffset;
        public Else? ElseTree;
        public List<ElseIf> ElseIfTrees = new();
        public If(Function function, Tree parent, int offset, AstToken condition, int endOffset) : base(function, parent, offset)
        {
            Condition = condition;
            EndOffset = endOffset;
        }

        public override bool IsTreeEnd()
        {
            if (ElseTree != null)
                return true;

            if (Offset < Function.Instructions.Length && Function.Instructions[Offset].Offset >= EndOffset)
                return true;

            if (Statements.Count > 0)
            {
                // TODO: Ast.Return breaks else tree when if statement returns
                return Statements[^1] is Break /*|| Statements[^1] is Ast.Return*/ or Jump;
            }

            return false;
        }

        // TODO: wtf did i just write?
        public bool CanSkipBraces()
        {
            if (Statements.Count != 1 || (Statements[0] is not AstToken && (Statements[0] is not If || !(Statements[0] as If).CanSkipBraces())))
                return false;

            if (ElseTree != null && (ElseTree.Statements.Count != 1 || (ElseTree.Statements[0] is not AstToken && (ElseTree.Statements[0] is not If || !(ElseTree.Statements[0] as If).CanSkipBraces()))))
                return false;

            foreach (var elseIf in ElseIfTrees)
            {
                if (elseIf.Statements.Count != 1 || (elseIf.Statements[0] is not AstToken && (elseIf.Statements[0] is not If || !(elseIf.Statements[0] as If).CanSkipBraces())))
                    return false;
            }

            return true;
        }

        internal override void WriteTo(StringBuilder sb, int indent)
        {
            var skip = CanSkipBraces();
            if (indent > 0) sb.Append('\t', indent);
            sb.Append("if (").Append(Condition.ToString()).AppendLine(")");
            if (skip)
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
            foreach (var elseIf in ElseIfTrees)
            {
                sb.AppendLine();
                elseIf.WriteTo(sb, indent, skip);
            }

            if (ElseTree != null)
            {
                sb.AppendLine();
                ElseTree.WriteTo(sb, indent, skip);
            }
        }
    }
}
