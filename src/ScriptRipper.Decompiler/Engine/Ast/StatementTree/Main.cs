using System;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class Main : Tree
    {
        public Main(Function function, Tree parent = null, int offset = 0) : base(function, parent, offset)
        {
        }

        public override bool IsTreeEnd()
        {
            if (Statements.Count > 0)
            {
                if (Statements[^1] is Return)
                {
                    return true;
                }
            }

            return false;
        }

        internal override void WriteTo(StringBuilder sb, int indent)
        {
            sb.AppendLine("{");

            //write all the function variables declared by the function
            if (Properties.Settings.Default.DeclareVariables)
            {
                var temp = false;
                foreach (var s in Function.Vars.GetDeclaration())
                {
                    sb.Append('\t');
                    sb.AppendLine(s);
                    temp = true;
                }

                if (temp)
                    sb.AppendLine();
            }

            WriteStatements(sb, 0, true);
            sb.AppendLine("}");
        }
    }
}
