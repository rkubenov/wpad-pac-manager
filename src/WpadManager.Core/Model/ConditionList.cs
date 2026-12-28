using System;
using System.Collections.Generic;
using System.Text;
using WpadManager.Core.Generator;

namespace WpadManager.Core.Model
{
    public enum TermType { Domain, HostPattern, UrlPattern, ClientSubnet, SiteSubnet, PlainName, Other }

    // One line of the rule editor: a term of the condition with its type and value. The term
    // itself is kept, so a line that nobody touched is written back exactly as it was.
    public class ConditionTerm
    {
        public readonly TermType Type;
        public readonly string Value;      // what the user sees and types
        public readonly Condition Source;

        internal ConditionTerm(TermType type, string value, Condition source)
        {
            Type = type;
            Value = value;
            Source = source;
        }

        // Two terms with the same key are the same condition.
        public string Key() { return PacGenerator.GenCondition(Source); }
    }

    // A condition as a list of terms of which any may match: "a || b || c".
    public static class ConditionList
    {
        public static readonly string[] TypeNames = new string[]   // in the order of TermType
        {
            "Domain", "Host pattern", "URL pattern", "Client subnet", "Site subnet", "Plain name", "Other"
        };

        public const string PlainNameValue = "any name without a dot";

        // The terms, or null when the condition does not read as such a list: it is an AND, a
        // negation, or there is no term of a known type in it. Such a condition is edited as text.
        public static List<ConditionTerm> Read(Condition c)
        {
            List<ConditionTerm> list = new List<ConditionTerm>();
            if (c == null) return list;
            if (c.Kind == ConditionKind.Composite)
            {
                if (c.Negate || c.Op != CompositeOp.Or || c.Children == null) return null;
                foreach (Condition child in c.Children) list.Add(Describe(child));
            }
            else list.Add(Describe(c));
            foreach (ConditionTerm t in list) if (t.Type != TermType.Other) return list;
            return null;
        }

        public static Condition Write(List<ConditionTerm> terms)
        {
            if (terms.Count == 1) return terms[0].Source;
            List<Condition> children = new List<Condition>();
            foreach (ConditionTerm t in terms) children.Add(t.Source);
            return Condition.Composite(CompositeOp.Or, children, false);
        }

        // The type is only given to a term that is written the same way when made from its type
        // and value. Everything else is shown as it is, under "Other".
        public static ConditionTerm Describe(Condition c)
        {
            if (c.Kind == ConditionKind.Single && !c.Negate && c.Args != null)
            {
                string first = c.Args.Count > 0 ? c.Args[0] : null;
                ConditionTerm t = null;
                if (c.Fn == "isPlainHostName") t = Make(TermType.PlainName, PlainNameValue);
                else if (first == null) { }
                else if (c.Fn == "dnsDomainIs") t = Make(TermType.Domain, first);
                else if (c.Fn == "shExpMatch") t = Make(c.Subject == "url" ? TermType.UrlPattern : TermType.HostPattern, first);
                else if (c.Fn == "isInNet" && c.Args.Count == 2)
                {
                    int bits = PrefixOf(c.Args[1]);
                    t = Make(c.Subject == "host" ? TermType.SiteSubnet : TermType.ClientSubnet,
                        first + "/" + (bits >= 0 ? bits.ToString() : c.Args[1]));
                }
                if (t != null && t.Key() == PacGenerator.GenCondition(c)) return new ConditionTerm(t.Type, t.Value, c);
            }
            return new ConditionTerm(TermType.Other, PacGenerator.GenCondition(c), c);
        }

        // A term from what the user typed; null, and why, when the value does not fit the type.
        public static ConditionTerm Create(TermType type, string value, out string error)
        {
            string v = (value ?? "").Trim();
            error = Problem(type, v);
            return error == null ? Make(type, v) : null;
        }

        // Splits pasted text into values. A pattern may contain a comma or a semicolon.
        public static string[] Split(TermType type, string text)
        {
            char[] at = type == TermType.UrlPattern || type == TermType.HostPattern
                ? new char[] { ' ', '\t', '\r', '\n', '\u00a0' }
                : new char[] { ' ', '\t', '\r', '\n', '\u00a0', ',', ';' };
            return (text ?? "").Split(at, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string Problem(TermType type, string v)
        {
            if (type == TermType.PlainName) return null;
            if (type == TermType.Other) return "Edit this condition as text.";
            if (v.Length == 0) return "Enter a value first.";
            if (v.IndexOf('"') >= 0 || v.IndexOf('\'') >= 0) return "Write the value without quotes: " + v;
            foreach (char ch in v)
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) return "Write one value without spaces: " + v;
            if (type == TermType.Domain)
            {
                if (v.IndexOf('*') >= 0 || v.IndexOf('?') >= 0) return "For * and ? choose the type Host pattern: " + v;
                if (v.IndexOf('/') >= 0 || v.IndexOf(':') >= 0) return "Write only the domain, such as .example.com: " + v;
            }
            else if (type == TermType.HostPattern)
            {
                if (v.IndexOf('/') >= 0) return "For a whole address choose the type URL pattern: " + v;
            }
            else if (type != TermType.UrlPattern)
            {
                string net, mask;
                if (!ParseSubnet(v, out net, out mask)) return "Write a subnet like 10.0.0.0/24: " + v;
            }
            return null;
        }

        private static ConditionTerm Make(TermType type, string v)
        {
            Condition c;
            switch (type)
            {
                case TermType.Domain: c = Call("dnsDomainIs", "host", v); break;
                case TermType.HostPattern: c = Call("shExpMatch", "host", v); break;
                case TermType.UrlPattern: c = Call("shExpMatch", "url", v); break;
                case TermType.PlainName: c = Call("isPlainHostName", "host"); v = PlainNameValue; break;
                default:
                    string net, mask;
                    if (!ParseSubnet(v, out net, out mask)) return null;
                    c = Call("isInNet", type == TermType.SiteSubnet ? "host" : "myIpAddress()", net, mask);
                    break;
            }
            return new ConditionTerm(type, v, c);
        }

        private static Condition Call(string fn, string subject, params string[] args)
        {
            Condition c = Condition.Single(fn, new List<string>(args), false);
            c.Subject = subject;
            return c;
        }

        // Accepts "10.0.0.0/24", "10.0.0.0/255.255.255.0" or a single address.
        public static bool ParseSubnet(string s, out string net, out string mask)
        {
            mask = null;
            int slash = s.IndexOf('/');
            net = slash < 0 ? s : s.Substring(0, slash);
            string rest = slash < 0 ? "32" : s.Substring(slash + 1);
            if (rest.IndexOf('.') >= 0) mask = rest;
            else
            {
                int bits = Number(rest, 32);
                if (bits < 0) return false;
                mask = MaskOf(bits);
            }
            return IsAddress(net) && IsAddress(mask);
        }

        public static bool IsAddress(string s)
        {
            string[] parts = s.Split('.');
            if (parts.Length != 4) return false;
            foreach (string part in parts) if (Number(part, 255) < 0) return false;
            return true;
        }

        // Digits only and no leading zero, which some browsers read as octal.
        private static int Number(string s, int most)
        {
            if (s.Length == 0 || s.Length > 3 || (s.Length > 1 && s[0] == '0')) return -1;
            int n = 0;
            foreach (char ch in s)
            {
                if (ch < '0' || ch > '9') return -1;
                n = n * 10 + (ch - '0');
            }
            return n <= most ? n : -1;
        }

        private static string MaskOf(int bits)
        {
            uint m = bits == 0 ? 0u : 0xFFFFFFFFu << (32 - bits);
            return (m >> 24) + "." + ((m >> 16) & 255) + "." + ((m >> 8) & 255) + "." + (m & 255);
        }

        // -1 when the mask is not a plain prefix.
        private static int PrefixOf(string mask)
        {
            for (int bits = 0; bits <= 32; bits++) if (MaskOf(bits) == mask) return bits;
            return -1;
        }
    }
}
