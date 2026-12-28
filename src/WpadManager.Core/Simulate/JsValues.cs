using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Simulate
{
    // JavaScript values while a file is simulated: string, double and bool are themselves,
    // the rest are the classes below.

    // A value we do not know (it depends on DNS, the time, ...). For "a || b" we may still
    // know whether it counts as true.
    internal sealed class JsUnknown
    {
        public readonly Tri Truth;
        private JsUnknown(Tri truth) { Truth = truth; }

        public static readonly JsUnknown Any = new JsUnknown(Tri.Unknown);
        public static readonly JsUnknown Truthy = new JsUnknown(Tri.True);
        public static readonly JsUnknown Falsy = new JsUnknown(Tri.False);
    }

    internal sealed class JsNothing
    {
        public readonly string Name;
        private JsNothing(string name) { Name = name; }

        public static readonly JsNothing Undefined = new JsNothing("undefined");
        public static readonly JsNothing Null = new JsNothing("null");
    }

    // Never changed once made: code that changes an array is not evaluated.
    internal sealed class JsArray
    {
        public readonly object[] Items;
        public int MatchIndex = -1;    // for the result of match() and exec()
        public string MatchInput;
        public JsArray(object[] items) { Items = items; }
    }

    internal sealed class JsPattern
    {
        public JsRegex Regex;          // null = not supported
        public bool Global;
    }

    internal sealed class JsBuiltin
    {
        public readonly string Name;
        public JsBuiltin(string name) { Name = name; }
    }

    // The code throws: a browser stops evaluating the file here.
    internal sealed class JsError : Exception
    {
        public JsError(string message) : base(message) { }
    }

    // Something this evaluator does not do. What the code does from here on is unknown.
    internal sealed class NotEvaluated : Exception
    {
        public NotEvaluated(string message) : base(message) { }
    }

    internal static class Js
    {
        private const int MaxText = 1000000;

        public static object Bool(Tri t)
        {
            return t == Tri.Unknown ? (object)JsUnknown.Any : t == Tri.True;
        }

        public static Tri Truth(object v)
        {
            JsUnknown u = v as JsUnknown;
            if (u != null) return u.Truth;
            if (v is JsNothing) return Tri.False;
            if (v is bool) return (bool)v ? Tri.True : Tri.False;
            if (v is double) return (double)v == 0 || double.IsNaN((double)v) ? Tri.False : Tri.True;
            string s = v as string;
            return s != null && s.Length == 0 ? Tri.False : Tri.True;
        }

        // What two possible values have in common.
        public static object Join(object a, object b)
        {
            if (Same(a, b)) return a;
            Tri t = Truth(a);
            if (t != Truth(b)) t = Tri.Unknown;
            return t == Tri.True ? JsUnknown.Truthy : t == Tri.False ? JsUnknown.Falsy : JsUnknown.Any;
        }

        public static bool Same(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            return (a is string || a is double || a is bool) && a.Equals(b);
        }

        // ---- conversions; null / false = not known ----

        public static string Text(object v)
        {
            string s = v as string;
            if (s != null) return s;
            if (v is JsNothing) return ((JsNothing)v).Name;
            if (v is bool) return (bool)v ? "true" : "false";
            if (v is double) return NumberText((double)v);
            JsArray a = v as JsArray;
            return a != null ? JoinItems(a, ",") : null;
        }

        private static string JoinItems(JsArray a, string separator)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < a.Items.Length; i++)
            {
                if (i > 0) sb.Append(separator);
                if (a.Items[i] is JsNothing) continue;
                string s = Text(a.Items[i]);
                if (s == null) return null;
                sb.Append(s);
                if (sb.Length > MaxText) throw new NotEvaluated("the text gets too long");
            }
            return sb.ToString();
        }

        private static string NumberText(double d)
        {
            if (double.IsNaN(d)) return "NaN";
            if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
            double size = Math.Abs(d);
            if (d == Math.Floor(d) && size < 1e15) return ((long)d).ToString(CultureInfo.InvariantCulture);
            if (size < 1e-4 || size >= 1e15) return null;   // written with an exponent, or nearly
            // With more digits than that, .NET does not always pick the same last one.
            string s = d.ToString("G15", CultureInfo.InvariantCulture);
            return double.Parse(s, CultureInfo.InvariantCulture) == d ? s : null;
        }

        public static bool Number(object v, out double d)
        {
            d = double.NaN;
            if (v is double) { d = (double)v; return true; }
            if (v is bool) { d = (bool)v ? 1 : 0; return true; }
            if (v == JsNothing.Null) { d = 0; return true; }
            if (v == JsNothing.Undefined) return true;
            string s = Text(v);
            return s != null && ParseText(s, out d);
        }

        private static bool ParseText(string s, out double d)
        {
            int from = 0, to = s.Length;
            while (from < to && JsRegex.IsSpace(s[from])) from++;
            while (to > from && JsRegex.IsSpace(s[to - 1])) to--;
            s = s.Substring(from, to - from);
            d = double.NaN;
            if (s.Length == 0) { d = 0; return true; }
            if (s.Length > 2 && s[0] == '0' && !(s[1] >= '0' && s[1] <= '9') && s[1] != '.' && s[1] != 'e' && s[1] != 'E')
                return ParseLiteral(s, out d) || s[1] == 'x' || s[1] == 'X';   // "0b1", "0o7" depend on the engine
            string digits = s[0] == '+' || s[0] == '-' ? s.Substring(1) : s;
            if (digits == "Infinity") { d = s[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity; return true; }
            bool any = false;
            for (int i = 0; i < digits.Length; i++)
            {
                char c = digits[i];
                if (c >= '0' && c <= '9') any = true;
                else if (!(c == '.' || (any && (c == 'e' || c == 'E')) || ((c == '+' || c == '-') && i > 0))) return true;   // NaN
            }
            double value;
            if (any && double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out value)) d = value;
            else if (any && digits.IndexOfAny(new char[] { 'e', 'E' }) >= 0) return false;   // may be too large for .NET only
            return true;
        }

        // A number as written in the code.
        public static bool ParseLiteral(string raw, out double d)
        {
            d = double.NaN;
            bool hex = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            bool octal = raw.Length > 1 && raw[0] == '0';
            for (int i = hex ? 2 : 0; i < raw.Length; i++)
            {
                if (hex ? !Uri.IsHexDigit(raw[i]) : !(raw[i] >= '0' && raw[i] <= '7')) octal = false;
                if (hex && !Uri.IsHexDigit(raw[i])) return false;
            }
            if (hex || octal)
            {
                if (raw.Length > 14) return false;
                d = Convert.ToInt64(hex ? raw.Substring(2) : raw, hex ? 16 : 8);
                return true;
            }
            return double.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out d);
        }

        // ---- operators ----

        public static object Binary(string op, object a, object b)
        {
            switch (op)
            {
                case "==": return Bool(Equal(a, b));
                case "!=": return Bool(Not(Equal(a, b)));
                case "===": return Bool(Identical(a, b));
                case "!==": return Bool(Not(Identical(a, b)));
            }
            if (a is JsUnknown || b is JsUnknown) return JsUnknown.Any;
            string s = AsText(a), t = AsText(b);
            if (op == "+" && (s != null || t != null))
            {
                s = Text(a); t = Text(b);
                if (s == null || t == null) return JsUnknown.Any;
                if (s.Length + t.Length > MaxText) throw new NotEvaluated("the text gets too long");
                return s + t;
            }
            if (s != null && t != null)
            {
                int order = string.CompareOrdinal(s, t);
                if (op == "<") return order < 0;
                if (op == ">") return order > 0;
                if (op == "<=") return order <= 0;
                if (op == ">=") return order >= 0;
            }
            double x, y;
            if (!Number(a, out x) || !Number(b, out y)) return JsUnknown.Any;
            switch (op)
            {
                case "<": return x < y;
                case ">": return x > y;
                case "<=": return x <= y;
                case ">=": return x >= y;
                case "+": return x + y;
                case "-": return x - y;
                case "*": return x * y;
                case "/": return x / y;
                case "%": return x % y;
            }
            throw new NotEvaluated("operator " + op);
        }

        // Values that take part in "+" and "<" as text.
        private static string AsText(object v) { return v is string || v is JsArray ? Text(v) : null; }

        public static Tri Not(Tri t) { return t == Tri.Unknown ? t : t == Tri.True ? Tri.False : Tri.True; }

        private static Tri Is(bool b) { return b ? Tri.True : Tri.False; }

        private static bool IsObject(object v) { return !(v is string || v is double || v is bool || v is JsNothing || v is JsUnknown); }

        public static Tri Identical(object a, object b)
        {
            if (a is JsUnknown || b is JsUnknown) return Tri.Unknown;
            if (a is double && b is double) return Is((double)a == (double)b);   // NaN is not equal to itself
            return Is(Same(a, b));
        }

        private static Tri Equal(object a, object b)
        {
            if (a is JsUnknown || b is JsUnknown) return Tri.Unknown;
            if (a is JsNothing || b is JsNothing) return Is(a is JsNothing && b is JsNothing);
            if (a.GetType() == b.GetType() || (IsObject(a) && IsObject(b))) return Identical(a, b);
            if ((IsObject(a) && !(a is JsArray)) || (IsObject(b) && !(b is JsArray))) return Tri.Unknown;
            // An array is compared as its text; any other mix as numbers.
            string s = a as string ?? (a is JsArray ? Text(a) : null), t = b as string ?? (b is JsArray ? Text(b) : null);
            if (s != null && t != null) return Is(s == t);
            double x, y;
            if (!Number(a, out x) || !Number(b, out y)) return Tri.Unknown;
            return Is(x == y);
        }

        // ---- properties and methods ----

        public static object Property(object v, string name)
        {
            JsArray a = v as JsArray;
            string s = v as string;
            if (name == "length" && a != null) return (double)a.Items.Length;
            if (name == "length" && s != null) return (double)s.Length;
            if (a != null && a.MatchIndex >= 0 && name == "index") return (double)a.MatchIndex;
            if (a != null && a.MatchIndex >= 0 && name == "input") return a.MatchInput;
            throw new NotEvaluated("property " + name);
        }

        public static object Element(object v, object index)
        {
            JsArray a = v as JsArray;
            string s = v as string;
            if (index is JsUnknown) return JsUnknown.Any;
            string key = Text(index);
            if (key == null) return JsUnknown.Any;
            double d;
            if ((a == null && s == null) || !ParseText(key, out d) || NumberText(d) != key)
                return Property(v, key);
            int length = a != null ? a.Items.Length : s.Length;
            if (d != Math.Floor(d) || !(d >= 0 && d < length)) return JsNothing.Undefined;
            return a != null ? a.Items[(int)d] : s[(int)d].ToString();
        }

        // A method of a known value. Arguments are never functions.
        public static object Method(object v, string name, object[] args)
        {
            bool known = PacFunctions.IsStringMethod(name);
            string s = v as string;
            JsArray a = v as JsArray;
            JsPattern p = v as JsPattern;
            if (!known && (s != null || v is double || v is bool)) return JsUnknown.Any;
            if (!known) throw new NotEvaluated("method " + name + "()");

            bool has = s != null ? name != "test" && name != "exec" && name != "join" :
                a != null ? name == "concat" || name == "join" || name == "slice" || name == "indexOf" || name == "lastIndexOf" :
                p != null && (name == "test" || name == "exec");
            if (!has) throw new JsError(name + " is not a function here");
            for (int i = 0; i < args.Length; i++) if (args[i] is JsUnknown) return JsUnknown.Any;
            try
            {
                if (s != null) return StringMethod(s, name, args) ?? JsUnknown.Any;
                if (a != null) return ArrayMethod(a, name, args) ?? JsUnknown.Any;
                string subject = Text(Arg(args, 0));
                // With the g flag the pattern remembers where it stopped.
                if (p.Regex == null || p.Global || subject == null || !p.Regex.CanMatch(subject)) return JsUnknown.Any;
                JsRegex.Match m = p.Regex.Find(subject, 0, false);
                return name == "test" ? m != null : MatchResult(m, subject);
            }
            catch (JsRegex.RegexTooSlow) { throw new NotEvaluated("the regular expression takes too long"); }
        }

        private static object Arg(object[] args, int i) { return i < args.Length ? args[i] : JsNothing.Undefined; }

        // An argument as a whole number; `missing` when it is left out.
        private static bool Whole(object[] args, int i, double missing, out double d)
        {
            d = missing;
            if (Arg(args, i) == JsNothing.Undefined) return true;
            if (!Number(args[i], out d)) return false;
            d = double.IsNaN(d) ? 0 : d < 0 ? Math.Ceiling(d) : Math.Floor(d);
            return true;
        }

        private static int Clamp(double d, int max) { return d < 0 ? 0 : d > max ? max : (int)d; }

        // A position that counts from the end when negative.
        private static int FromEnd(double d, int max) { return Clamp(d < 0 ? d + max : d, max); }

        // null = not known.
        private static object StringMethod(string s, string name, object[] args)
        {
            int n = s.Length;
            double a, b;
            string t;
            switch (name)
            {
                case "toLowerCase":
                case "toUpperCase":
                    for (int i = 0; i < n; i++) if (s[i] > 127) return null;
                    return name == "toLowerCase" ? s.ToLowerInvariant() : s.ToUpperInvariant();
                case "charAt":
                    if (!Whole(args, 0, 0, out a)) return null;
                    return a >= 0 && a < n ? s[(int)a].ToString() : "";
                case "charCodeAt":
                    if (!Whole(args, 0, 0, out a)) return null;
                    return a >= 0 && a < n ? (double)s[(int)a] : double.NaN;
                case "substring":
                {
                    if (!Whole(args, 0, 0, out a) || !Whole(args, 1, n, out b)) return null;
                    int from = Clamp(a, n), to = Clamp(b, n);
                    return s.Substring(Math.Min(from, to), Math.Abs(to - from));
                }
                case "substr":
                {
                    if (!Whole(args, 0, 0, out a) || !Whole(args, 1, n, out b)) return null;
                    int from = FromEnd(a, n);
                    return s.Substring(from, Clamp(b, n - from));
                }
                case "slice":
                {
                    if (!Whole(args, 0, 0, out a) || !Whole(args, 1, n, out b)) return null;
                    int from = FromEnd(a, n), to = FromEnd(b, n);
                    return to > from ? s.Substring(from, to - from) : "";
                }
                case "indexOf":
                    t = Text(Arg(args, 0));
                    if (t == null || !Whole(args, 1, 0, out a)) return null;
                    return (double)s.IndexOf(t, Clamp(a, n), StringComparison.Ordinal);
                case "lastIndexOf":
                {
                    t = Text(Arg(args, 0));
                    double from;
                    if (t == null || !Number(Arg(args, 1), out from)) return null;
                    int at = Math.Min(double.IsNaN(from) ? n : Clamp(from, n), n - t.Length);
                    while (at >= 0 && string.CompareOrdinal(s, at, t, 0, t.Length) != 0) at--;
                    return (double)Math.Max(at, -1);
                }
                case "concat":
                    foreach (object x in args)
                    {
                        t = Text(x);
                        if (t == null) return null;
                        s += t;
                        if (s.Length > MaxText) throw new NotEvaluated("the text gets too long");
                    }
                    return s;
                case "split": return Split(s, args);
                case "replace": return Replace(s, args);
                default: return MatchOrSearch(s, name, Arg(args, 0));
            }
        }

        private static object MatchOrSearch(string s, string name, object what)
        {
            JsPattern p = what as JsPattern;
            if (p == null)
            {
                string source = Text(what);
                if (source == null || what == JsNothing.Undefined) return null;
                p = new JsPattern();
                p.Regex = JsRegex.Compile(source, "");
            }
            if (p.Regex == null || !p.Regex.CanMatch(s)) return null;
            if (name == "search" || !p.Global)
            {
                JsRegex.Match m = p.Regex.Find(s, 0, false);
                if (name == "search") return m != null ? (double)m.Start : -1.0;
                return MatchResult(m, s);
            }
            List<JsRegex.Match> all = AllMatches(p.Regex, s);
            if (all.Count == 0) return JsNothing.Null;
            object[] found = new object[all.Count];
            for (int i = 0; i < found.Length; i++) found[i] = all[i].Groups[0];
            return new JsArray(found);
        }

        private static List<JsRegex.Match> AllMatches(JsRegex re, string s)
        {
            List<JsRegex.Match> all = new List<JsRegex.Match>();
            for (int at = 0; at <= s.Length; )
            {
                JsRegex.Match m = re.Find(s, at, false);
                if (m == null) break;
                all.Add(m);
                at = m.End > m.Start ? m.End : m.End + 1;
            }
            return all;
        }

        private static object MatchResult(JsRegex.Match m, string input)
        {
            if (m == null) return JsNothing.Null;
            object[] items = new object[m.Groups.Length];
            for (int i = 0; i < items.Length; i++) items[i] = (object)m.Groups[i] ?? JsNothing.Undefined;
            JsArray a = new JsArray(items);
            a.MatchIndex = m.Start;
            a.MatchInput = input;
            return a;
        }

        private static object Split(string s, object[] args)
        {
            object by = Arg(args, 0);
            double limit;
            if (!Whole(args, 1, uint.MaxValue, out limit) || limit < 0) return null;
            List<object> parts = new List<object>();
            JsPattern p = by as JsPattern;
            string sep = p == null ? Text(by) : null;
            if (by == JsNothing.Undefined) parts.Add(s);
            else if (p != null)
            {
                if (p.Regex == null || !p.Regex.CanMatch(s)) return null;
                if (s.Length == 0)
                {
                    if (p.Regex.Find(s, 0, true) == null) parts.Add(s);
                }
                else
                {
                    int start = 0;
                    for (int at = 0; at < s.Length; )
                    {
                        JsRegex.Match m = p.Regex.Find(s, at, true);
                        if (m == null || m.End == start) { at++; continue; }
                        parts.Add(s.Substring(start, at - start));
                        for (int g = 1; g < m.Groups.Length; g++) parts.Add((object)m.Groups[g] ?? JsNothing.Undefined);
                        at = start = m.End;
                    }
                    parts.Add(s.Substring(start));
                }
            }
            else if (sep == null) return null;
            else if (sep.Length == 0) foreach (char c in s) parts.Add(c.ToString());
            else foreach (string part in s.Split(new string[] { sep }, StringSplitOptions.None)) parts.Add(part);
            if (limit < parts.Count) parts.RemoveRange((int)limit, parts.Count - (int)limit);
            return new JsArray(parts.ToArray());
        }

        private static object Replace(string s, object[] args)
        {
            string with = Text(Arg(args, 1));
            if (with == null) return null;
            List<JsRegex.Match> all = new List<JsRegex.Match>();
            JsPattern p = Arg(args, 0) as JsPattern;
            if (p != null)
            {
                if (p.Regex == null || !p.Regex.CanMatch(s)) return null;
                if (p.Global) all = AllMatches(p.Regex, s);
                else
                {
                    JsRegex.Match first = p.Regex.Find(s, 0, false);
                    if (first != null) all.Add(first);
                }
            }
            else
            {
                string what = Text(Arg(args, 0));
                if (what == null) return null;
                int at = s.IndexOf(what, StringComparison.Ordinal);
                if (at >= 0)
                {
                    JsRegex.Match m = new JsRegex.Match();
                    m.Start = at; m.End = at + what.Length; m.Groups = new string[] { what };
                    all.Add(m);
                }
            }
            StringBuilder sb = new StringBuilder();
            int from = 0;
            for (int i = 0; i < all.Count; i++)
            {
                sb.Append(s, from, all[i].Start - from);
                Expand(sb, with, s, all[i]);
                from = all[i].End;
                if (sb.Length > MaxText) throw new NotEvaluated("the text gets too long");
            }
            return sb.Append(s, from, s.Length - from).ToString();
        }

        // The replacement text: "$1", "$&" and so on stand for parts of the match.
        private static void Expand(StringBuilder sb, string with, string s, JsRegex.Match m)
        {
            for (int i = 0; i < with.Length; i++)
            {
                char next = with[i] == '$' && i + 1 < with.Length ? with[i + 1] : '\0';
                int group = next >= '0' && next <= '9' ? next - '0' : -1, used = 1;
                if (group >= 0 && i + 2 < with.Length && with[i + 2] >= '0' && with[i + 2] <= '9')
                {
                    int two = group * 10 + with[i + 2] - '0';
                    if (two > 0 && two < m.Groups.Length) { group = two; used = 2; }
                }
                if (next == '$') sb.Append('$');
                else if (next == '&') sb.Append(m.Groups[0]);
                else if (next == '`') sb.Append(s, 0, m.Start);
                else if (next == '\'') sb.Append(s, m.End, s.Length - m.End);
                else if (group > 0 && group < m.Groups.Length) sb.Append(m.Groups[group]);
                else { sb.Append(with[i]); continue; }
                i += used;
            }
        }

        private static object ArrayMethod(JsArray v, string name, object[] args)
        {
            object[] items = v.Items;
            int n = items.Length;
            double a, b;
            switch (name)
            {
                case "join":
                {
                    string separator = Arg(args, 0) == JsNothing.Undefined ? "," : Text(args[0]);
                    return separator == null ? null : JoinItems(v, separator);
                }
                case "slice":
                {
                    if (!Whole(args, 0, 0, out a) || !Whole(args, 1, n, out b)) return null;
                    int from = FromEnd(a, n), count = Math.Max(0, FromEnd(b, n) - from);
                    object[] part = new object[count];
                    Array.Copy(items, from, part, 0, count);
                    return new JsArray(part);
                }
                case "concat":
                {
                    List<object> all = new List<object>(items);
                    foreach (object x in args)
                    {
                        JsArray more = x as JsArray;
                        if (more != null) all.AddRange(more.Items); else all.Add(x);
                        if (all.Count > MaxText) throw new NotEvaluated("the array gets too long");
                    }
                    return new JsArray(all.ToArray());
                }
                default:   // indexOf, lastIndexOf
                {
                    if (args.Length > 1) return null;
                    bool last = name == "lastIndexOf";
                    for (int i = last ? n - 1 : 0; last ? i >= 0 : i < n; i += last ? -1 : 1)
                    {
                        Tri same = Identical(items[i], Arg(args, 0));
                        if (same == Tri.Unknown) return null;
                        if (same == Tri.True) return (double)i;
                    }
                    return -1.0;
                }
            }
        }
    }

    // A function of the file together with the variables around it.
    internal sealed class JsFunction
    {
        public FunctionDecl Declaration;
        public CodeRunner.Scope Scope;
    }
}
