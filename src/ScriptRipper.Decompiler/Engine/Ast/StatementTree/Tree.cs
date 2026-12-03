using System;
using System.Collections.Generic;
using System.Text;

namespace Decompiler.Ast.StatementTree
{
    internal class Tree
    {
        public readonly Function Function;
        public List<object> Statements;
        public int Offset;
        public Tree? Parent;

        public Tree(Function function, Tree? parent = null, int offset = 0)
        {
            Function = function;
            Statements = new();
            Offset = offset;
            Parent = parent;
        }

        public virtual bool IsTreeEnd() => false;

        internal void WriteStatements(StringBuilder sb, int indent, bool newlines)
        {
            var startLen = sb.Length;
            var lastIsTree = false;
            var first = true;

            foreach (var statement in Statements)
            {
                if (statement is AstToken)
                {
                    if (lastIsTree && (this is not Case || statement is not Break))
                    {
                        if (indent > 0) sb.Append('\t', indent);
                        sb.AppendLine();
                    }

                    var repr = statement.ToString();
                    if (!string.IsNullOrEmpty(repr))
                    {
                        sb.Append('\t', indent + 1);
                        sb.AppendLine(repr);
                    }
                }
                else if (statement is Tree child)
                {
                    if (!first)
                    {
                        if (indent > 0) sb.Append('\t', indent);
                        sb.AppendLine();
                    }

                    child.WriteTo(sb, indent + 1);
                    sb.AppendLine();
                }
                else
                {
                    if (!first)
                    {
                        if (indent > 0) sb.Append('\t', indent);
                        sb.AppendLine();
                    }

                    var nl = Environment.NewLine;
                    var text = statement.ToString().AsSpan();
                    while (true)
                    {
                        var idx = text.IndexOf(nl.AsSpan());
                        if (idx < 0)
                        {
                            sb.Append('\t', indent + 1);
                            sb.Append(text);
                            sb.Append(nl);
                            break;
                        }
                        sb.Append('\t', indent + 1);
                        sb.Append(text[..idx]);
                        sb.Append(nl);
                        text = text[(idx + nl.Length)..];
                    }
                }

                lastIsTree = statement is Tree;
                first = false;
            }

            if (!newlines)
            {
                while (sb.Length > startLen && char.IsWhiteSpace(sb[^1]))
                    sb.Length--;
            }
        }

        internal virtual void WriteTo(StringBuilder sb, int indent) => WriteStatements(sb, indent, true);

        public string ToString(bool newlines)
        {
            var sb = new StringBuilder(256);
            WriteStatements(sb, 0, newlines);
            return sb.ToString();
        }

        public override string ToString()
        {
            var sb = new StringBuilder(256);
            WriteTo(sb, 0);
            return sb.ToString();
        }
    }
}
