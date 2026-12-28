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
}
