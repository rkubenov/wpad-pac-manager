using System;
using System.Collections.Generic;
using System.Text;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Analyze
{
    // What the code between the rules does to the variables the rules look at. A PAC file may
    // contain "host = host.substring(4);" or "var ip = dnsResolve(host);", and the rules after
    // it then see another value than the rules before it.
    internal static class Assignments
    {
        // The names a preserved block may assign, wherever in the block (it may be conditional).
        // "host = host.toLowerCase()" does not count: browsers pass the host in lower case.
        public static HashSet<string> NamesIn(UnparsedBlock ub)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            List<Token> t = Tokens(ub.RawText);
            if (t == null) { names.Add("host"); names.Add("url"); return names; }   // unreadable: assume the worst
            if (Text(t).TrimEnd(';') == "host=host.toLowerCase()") return names;
            for (int i = 0; i < t.Count; i++)
            {
                if (t[i].Kind != TokKind.Ident || IsPunc(t, i - 1, ".")) continue;
                if (IsPunc(t, i + 1, "=") || IsPunc(t, i + 1, "+=") || IsPunc(t, i + 1, "-=") || IsPunc(t, i + 1, "*=") ||
                    IsPunc(t, i + 1, "/=") || IsPunc(t, i + 1, "++") || IsPunc(t, i + 1, "--") ||
                    (i + 1 < t.Count && t[i + 1].Kind == TokKind.Ident && t[i + 1].Text == "in") ||   // for (x in list)
                    IsPunc(t, i - 1, "++") || IsPunc(t, i - 1, "--"))
                    names.Add(t[i].Text);
            }
            return names;
        }

        // Statements inside FindProxyForURL that run between the rules.
        public static bool RunsBetweenRules(UnparsedBlock ub)
        {
            return ub.RawText != null && !ub.AfterDefault && (ub.Reason == null ||
                !(ub.Reason.StartsWith("Top-level", StringComparison.Ordinal) ||
                  ub.Reason.StartsWith("Unreachable", StringComparison.Ordinal)));
        }

        internal static List<Token> Tokens(string code)
        {
            try { return new Lexer(code).Tokenize(); }
            catch (LexError) { return null; }
        }

        internal static bool IsPunc(List<Token> t, int i, string text)
        {
            return i >= 0 && i < t.Count && t[i].Kind == TokKind.Punc && t[i].Text == text;
        }

        // The code without whitespace and comments.
        private static string Text(List<Token> t)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < t.Count; i++) sb.Append(t[i].Text);
            return sb.ToString();
        }
    }

    // The variables of FindProxyForURL while the simulator walks through it, each as an
    // expression over the original host and url ("host", "dnsResolve(host)", ...). A variable
    // that is not in here has a value we do not know.
    internal sealed class SimVariables
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public SimVariables() { _values["host"] = "host"; _values["url"] = "url"; }

        // Take the assignments of a preserved block into account.
        public void Run(UnparsedBlock ub)
        {
            HashSet<string> assigned = Assignments.NamesIn(ub);
            if (assigned.Count == 0) return;

            // One plain "x = value" or "var x = value" can be followed; anything more
            // (conditions, several statements) leaves the variables unknown.
            string name = null, value = null;
            try
            {
                Program p = JsParser.ParseSource(ub.RawText);
                Node expr = null;
                if (p.Body.Count == 1)
                {
                    VarStatement vs = p.Body[0] as VarStatement;
                    if (vs != null && vs.Names.Count == 1) { name = vs.Names[0]; expr = vs.Inits[0]; }
                    ExpressionStatement es = p.Body[0] as ExpressionStatement;
                    BinaryExpr be = es != null ? es.Expr as BinaryExpr : null;
                    if (be != null && be.Op == "=" && be.Left is Identifier) { name = ((Identifier)be.Left).Name; expr = be.Right; }
                }
                if (expr != null && (expr is Identifier || expr is CallExpr))
                    value = Resolve(ub.RawText.Substring(expr.Start, expr.End - expr.Start));
            }
            catch (ParseError) { }
            catch (LexError) { }

            foreach (string n in assigned) _values.Remove(n);
            if (value != null && assigned.Count == 1 && assigned.Contains(name)) _values[name] = value;
        }

        // A rule's subject as an expression over the original host and url; null = unknown.
        public string Resolve(string subject)
        {
            string v;
            if (string.IsNullOrEmpty(subject)) subject = "host";
            if (_values.TryGetValue(subject, out v)) return v;

            List<Token> t = Assignments.Tokens(subject);
            if (t == null) return null;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < t.Count; i++)
            {
                bool variable = t[i].Kind == TokKind.Ident && !Assignments.IsPunc(t, i - 1, ".") && !Assignments.IsPunc(t, i + 1, "(");
                if (!variable) { sb.Append(t[i].Text); continue; }
                if (!_values.TryGetValue(t[i].Text, out v)) return null;
                sb.Append(v);
            }
            string s = sb.ToString();
            while (s.Contains("host.toLowerCase()")) s = s.Replace("host.toLowerCase()", "host");   // it already is
            return s;
        }
    }
}
