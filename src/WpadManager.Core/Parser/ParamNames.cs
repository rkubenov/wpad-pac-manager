using System;
using System.Collections.Generic;
using System.Text;

namespace WpadManager.Core.Parser
{
    // A PAC file may name the parameters of FindProxyForURL as it likes: (u, h) is as valid
    // as (url, host). The rest of the tool — model, simulator, generator — knows them as url
    // and host, and the generator always writes that signature, so other names are renamed
    // on import, throughout the function. Without this a saved file would keep using "h"
    // under a (url, host) signature and fail with "h is not defined" on every request.
    internal static class ParamNames
    {
        // Returns the source with url/host as parameter names (the same string when nothing
        // needs renaming). Throws ParseError when renaming would change what the code means.
        // Line numbers do not change.
        public static string Normalize(string source, Program prog)
        {
            FunctionDecl fn = null;
            for (int i = 0; i < prog.Body.Count; i++)
            {
                FunctionDecl f = prog.Body[i] as FunctionDecl;
                if (f != null && f.Name == "FindProxyForURL") fn = f;   // the last one wins, as in JS
            }
            if (fn == null) return source;

            List<string> ps = fn.Params;
            if (ps.Count == 2 && ps[0] == "url" && ps[1] == "host") return source;
            if (ps.Count > 2) throw Refuse(fn, "it has more than two parameters");
            if (ps.Count == 2 && ps[0] == ps[1]) throw Refuse(fn, "both parameters have the same name");

            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (ps.Count > 0) map[ps[0]] = "url";
            if (ps.Count > 1) map[ps[1]] = "host";

            StringBuilder sb = new StringBuilder(source.Length + 64);
            int copied = 0;
            List<Token> toks = new Lexer(source).Tokenize();
            for (int i = 0; i < toks.Count; i++)
            {
                Token t = toks[i];
                if (t.Kind != TokKind.Ident || t.Start < fn.Start || t.End > fn.End) continue;
                if (i > 0 && toks[i - 1].Kind == TokKind.Punc && toks[i - 1].Text == ".") continue;   // a.prop

                string to;
                if (map.TryGetValue(t.Text, out to))
                {
                    sb.Append(source, copied, t.Start - copied).Append(to);
                    copied = t.End;
                }
                else if (t.Text == "url" || t.Text == "host")
                    throw Refuse(fn, "'" + t.Text + "' is already used for something else in it");
            }
            sb.Append(source, copied, source.Length - copied);
            return sb.ToString();
        }

        private static ParseError Refuse(FunctionDecl fn, string why)
        {
            return new ParseError("Cannot bring FindProxyForURL(" + string.Join(", ", fn.Params.ToArray()) +
                ") to the form FindProxyForURL(url, host): " + why, fn.Start, fn.Line);
        }
    }
}
