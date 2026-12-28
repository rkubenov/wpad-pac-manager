using System;
using System.Collections.Generic;

namespace WpadManager.Core.Simulate
{
    // Regular expressions with exactly the JavaScript (ES5) rules. .NET's own engine differs in
    // ways that change results: what a group holds after a repeat, repeats of empty matches,
    // "$" before a final line break. Patterns outside the common subset are not guessed at:
    // Compile returns null. A match that takes too long throws RegexTooSlow.
    internal sealed class JsRegex
    {
        public sealed class RegexTooSlow : Exception { }

        // A match: Groups[0] is the whole match, null = the group took no part.
        public sealed class Match
        {
            public int Start, End;
            public string[] Groups;
        }

        private const int MaxSteps = 500000;
        private const int MaxNesting = 4000;

        private readonly bool _ignoreCase, _multiline;
        private Item _root;
        private int _groups;     // capturing groups

        // While matching.
        private string _s;
        private int[] _caps;     // start and end of every group, -1 = not set
        private int _steps, _nesting;

        private JsRegex(string flags)
        {
            _ignoreCase = flags.IndexOf('i') >= 0;
            _multiline = flags.IndexOf('m') >= 0;
        }

        // null when the pattern is invalid or uses something not supported here.
        public static JsRegex Compile(string pattern, string flags)
        {
            JsRegex re = new JsRegex(flags);
            if (!re.CanMatch(pattern)) return null;   // needs Unicode case tables
            Reader reader = new Reader(pattern, re._ignoreCase);
            re._root = reader.ReadAll();
            re._groups = reader.Groups;
            return re._root == null ? null : re;
        }

        // Can this text be matched faithfully?
        public bool CanMatch(string s)
        {
            if (!_ignoreCase) return true;
            for (int i = 0; i < s.Length; i++) if (s[i] > 127) return false;
            return true;
        }

        // First match at or after `from`; with `only`, exactly at `from`. null = no match.
        public Match Find(string s, int from, bool only)
        {
            _s = s;
            _steps = 0;
            for (int at = from; at <= s.Length; at++)
            {
                _caps = new int[(_groups + 1) * 2];
                for (int i = 0; i < _caps.Length; i++) _caps[i] = -1;
                _nesting = 0;
                int end = -1;
                if (Run(_root, at, delegate(int e) { end = e; return true; }))
                {
                    Match m = new Match();
                    m.Start = at; m.End = end;
                    m.Groups = new string[_groups + 1];
                    m.Groups[0] = s.Substring(at, end - at);
                    for (int g = 1; g <= _groups; g++)
                        if (_caps[g * 2] >= 0) m.Groups[g] = s.Substring(_caps[g * 2], _caps[g * 2 + 1] - _caps[g * 2]);
                    return m;
                }
                if (only) break;
            }
            return null;
        }

        // ---- matching: each item calls `then` with the position after it, and tries its next
        // possibility when that says no ----

        private bool Run(Item item, int at, Func<int, bool> then)
        {
            if (++_steps > MaxSteps || ++_nesting > MaxNesting) throw new RegexTooSlow();
            bool ok = RunItem(item, at, then);
            _nesting--;
            return ok;
        }

        private bool RunItem(Item item, int at, Func<int, bool> then)
        {
            switch (item.Kind)
            {
                case Kind.Set:
                    return at < _s.Length && item.Set(_s[at]) && then(at + 1);
                case Kind.Sequence:
                    return RunFrom(item, 0, at, then);
                case Kind.Choice:
                    for (int i = 0; i < item.Items.Count; i++)
                        if (Run(item.Items[i], at, then)) return true;
                    return false;
                case Kind.Group:
                    return RunGroup(item, at, then);
                case Kind.Ahead:
                case Kind.NotAhead:
                {
                    int[] before = (int[])_caps.Clone();
                    bool found = Run(item.Items[0], at, delegate(int end) { return true; });
                    if (item.Kind == Kind.NotAhead)
                    {
                        _caps = before;
                        return !found && then(at);
                    }
                    if (found && then(at)) return true;
                    _caps = before;
                    return false;
                }
                case Kind.Start:
                    return (at == 0 || (_multiline && IsBreak(_s[at - 1]))) && then(at);
                case Kind.End:
                    return (at == _s.Length || (_multiline && IsBreak(_s[at]))) && then(at);
                case Kind.Edge:
                case Kind.NoEdge:
                {
                    bool edge = (at > 0 && IsWord(_s[at - 1])) != (at < _s.Length && IsWord(_s[at]));
                    return edge == (item.Kind == Kind.Edge) && then(at);
                }
                case Kind.Same:
                {
                    int start = _caps[item.Number * 2];
                    if (start < 0) return then(at);
                    int length = _caps[item.Number * 2 + 1] - start;
                    if (at + length > _s.Length) return false;
                    for (int i = 0; i < length; i++)
                        if (_s[start + i] != _s[at + i] &&
                            !(_ignoreCase && Upper(_s[start + i]) == Upper(_s[at + i]))) return false;
                    return then(at + length);
                }
                default:
                    return item.Items[0].Kind == Kind.Set ? RepeatSet(item, at, then) : Repeat(item, 0, at, then);
            }
        }

        private bool RunGroup(Item item, int at, Func<int, bool> then)
        {
            int g = item.Number * 2;
            return Run(item.Items[0], at, delegate(int end)
            {
                int oldStart = _caps[g], oldEnd = _caps[g + 1];
                _caps[g] = at; _caps[g + 1] = end;
                if (then(end)) return true;
                _caps[g] = oldStart; _caps[g + 1] = oldEnd;
                return false;
            });
        }

        private bool RunFrom(Item sequence, int index, int at, Func<int, bool> then)
        {
            if (index == sequence.Items.Count) return then(at);
            return Run(sequence.Items[index], at, delegate(int next) { return RunFrom(sequence, index + 1, next, then); });
        }

        // The common case (".*", "[^/]+"): no nesting per character.
        private bool RepeatSet(Item item, int at, Func<int, bool> then)
        {
            Func<char, bool> set = item.Items[0].Set;
            int count = 0;
            if (item.Lazy)
            {
                while (true)
                {
                    if (count >= item.Min && then(at + count)) return true;
                    if (count >= item.Max || at + count >= _s.Length || !set(_s[at + count])) return false;
                    count++;
                    if (++_steps > MaxSteps) throw new RegexTooSlow();
                }
            }
            while (count < item.Max && at + count < _s.Length && set(_s[at + count])) count++;
            _steps += count;
            for (; count >= item.Min; count--) if (then(at + count)) return true;
            return false;
        }

        private bool Repeat(Item item, int count, int at, Func<int, bool> then)
        {
            if (count >= item.Max) return then(at);
            if (item.Lazy && count >= item.Min && then(at)) return true;

            // Every round starts with its groups empty; a round that matches nothing does not
            // count once the minimum is reached.
            int[] before = (int[])_caps.Clone();
            for (int g = item.FirstGroup; g < item.LastGroup; g++) _caps[g * 2] = _caps[g * 2 + 1] = -1;
            if (Run(item.Items[0], at, delegate(int next)
                {
                    if (count >= item.Min && next == at) return false;
                    return Repeat(item, count + 1, next, then);
                })) return true;
            _caps = before;
            return !item.Lazy && count >= item.Min && then(at);
        }

        private static bool IsBreak(char c) { return c == '\n' || c == '\r' || c == '\u2028' || c == '\u2029'; }

        private static bool IsDigit(char c) { return c >= '0' && c <= '9'; }

        private static bool IsWord(char c)
        {
            return IsDigit(c) || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';
        }

        public static bool IsSpace(char c)
        {
            return (c >= '\t' && c <= '\r') || c == '\u00a0' || c == '\ufeff' || IsBreak(c) ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.SpaceSeparator;
        }

        private static char Upper(char c) { return c >= 'a' && c <= 'z' ? (char)(c - 32) : c; }
        private static char Lower(char c) { return c >= 'A' && c <= 'Z' ? (char)(c + 32) : c; }

        // ---- the pattern ----

        private enum Kind { Set, Sequence, Choice, Group, Ahead, NotAhead, Start, End, Edge, NoEdge, Same, Repeat }

        private sealed class Item
        {
            public Kind Kind;
            public Func<char, bool> Set;
            public List<Item> Items = new List<Item>();
            public int Number;                       // Group, Same
            public int Min, Max;                     // Repeat
            public bool Lazy;
            public int FirstGroup, LastGroup;        // Repeat: the groups inside, last exclusive

            public Item(Kind kind) { Kind = kind; }
        }

        private sealed class Unsupported : Exception { }

        private sealed class Reader
        {
            private const int MaxDepth = 100;

            private readonly string _p;
            private readonly bool _ignoreCase;
            private int _i, _depth, _total;
            public int Groups;

            public Reader(string pattern, bool ignoreCase) { _p = pattern; _ignoreCase = ignoreCase; }

            public Item ReadAll()
            {
                bool inClass = false;
                for (int i = 0; i < _p.Length; i++)
                {
                    if (_p[i] == '\\') i++;
                    else if (_p[i] == '[') inClass = true;
                    else if (_p[i] == ']') inClass = false;
                    else if (_p[i] == '(' && !inClass && !(i + 1 < _p.Length && _p[i + 1] == '?')) _total++;
                }
                try
                {
                    Item all = ReadChoice();
                    return _i == _p.Length ? all : null;
                }
                catch (Unsupported) { return null; }
            }

            private bool Take(string text)
            {
                if (string.CompareOrdinal(_p, _i, text, 0, text.Length) != 0) return false;
                _i += text.Length;
                return true;
            }

            private Item ReadChoice()
            {
                if (++_depth > MaxDepth) throw new Unsupported();
                Item choice = new Item(Kind.Choice);
                do
                {
                    Item sequence = new Item(Kind.Sequence);
                    while (_i < _p.Length && _p[_i] != '|' && _p[_i] != ')') sequence.Items.Add(ReadTerm());
                    choice.Items.Add(sequence);
                } while (Take("|"));
                _depth--;
                return choice.Items.Count == 1 ? choice.Items[0] : choice;
            }

            private Item ReadTerm()
            {
                int firstGroup = Groups + 1;
                Item item = ReadAtom();
                int min, max;
                if (!ReadCount(out min, out max)) return item;
                if (item.Kind == Kind.Start || item.Kind == Kind.End || item.Kind == Kind.Edge || item.Kind == Kind.NoEdge ||
                    item.Kind == Kind.Ahead || item.Kind == Kind.NotAhead) throw new Unsupported();
                Item repeat = new Item(Kind.Repeat);
                repeat.Items.Add(item);
                repeat.Min = min; repeat.Max = max;
                repeat.Lazy = Take("?");
                repeat.FirstGroup = firstGroup; repeat.LastGroup = Groups + 1;
                if (ReadCount(out min, out max)) throw new Unsupported();   // "a**"
                return repeat;
            }

            private bool ReadCount(out int min, out int max)
            {
                min = 0; max = int.MaxValue;
                if (Take("*")) return true;
                if (Take("+")) { min = 1; return true; }
                if (Take("?")) { max = 1; return true; }
                if (_i >= _p.Length || _p[_i] != '{') return false;
                int start = _i++;
                int a = ReadInt(), b = a;
                if (a >= 0 && Take(",")) { b = ReadInt(); if (b < 0) b = int.MaxValue; }
                if (a < 0 || !Take("}")) { _i = start; return false; }   // an ordinary "{"
                if (b < a) throw new Unsupported();
                min = a; max = b;
                return true;
            }

            private int ReadInt()
            {
                int start = _i;
                while (_i < _p.Length && IsDigit(_p[_i])) _i++;
                if (_i == start) return -1;
                if (_i - start > 6) throw new Unsupported();
                return int.Parse(_p.Substring(start, _i - start));
            }

            private Item ReadAtom()
            {
                int min, max;
                if (ReadCount(out min, out max)) throw new Unsupported();   // nothing to repeat
                if (Take("^")) return new Item(Kind.Start);
                if (Take("$")) return new Item(Kind.End);
                if (Take(".")) return SetOf(delegate(char c) { return !IsBreak(c); });
                if (Take("[")) return ReadClass();
                if (Take("(")) return ReadParens();
                if (_p[_i] != '\\') return CharItem(_p[_i++]);
                if (Take("\\b")) return new Item(Kind.Edge);
                if (Take("\\B")) return new Item(Kind.NoEdge);
                if (_i + 1 < _p.Length && _p[_i + 1] >= '1' && _p[_i + 1] <= '9')
                {
                    _i++;
                    Item same = new Item(Kind.Same);
                    same.Number = ReadInt();
                    if (same.Number > _total) throw new Unsupported();   // an octal escape
                    return same;
                }
                char one;
                Func<char, bool> set = ReadEscape(false, out one);
                return set != null ? SetOf(set) : CharItem(one);
            }

            private Item ReadParens()
            {
                Item item;
                if (Take("?:")) item = new Item(Kind.Sequence);   // one item to whatever follows it
                else if (Take("?=")) item = new Item(Kind.Ahead);
                else if (Take("?!")) item = new Item(Kind.NotAhead);
                else if (Take("?")) throw new Unsupported();
                else { item = new Item(Kind.Group); item.Number = ++Groups; }
                item.Items.Add(ReadChoice());
                if (!Take(")")) throw new Unsupported();
                return item;
            }

            private Item CharItem(char one) { return SetOf(delegate(char c) { return c == one; }); }

            private Item SetOf(Func<char, bool> set)
            {
                Item item = new Item(Kind.Set);
                item.Set = !_ignoreCase ? set : delegate(char c) { return set(c) || set(Upper(c)) || set(Lower(c)); };
                return item;
            }

            // One "\x" escape: a set of characters, or (null) a single character.
            private Func<char, bool> ReadEscape(bool inClass, out char one)
            {
                one = '\0';
                if (_i + 1 >= _p.Length) throw new Unsupported();
                char e = _p[_i + 1];
                _i += 2;
                switch (e)
                {
                    case 'd': return IsDigit;
                    case 'D': return delegate(char c) { return !IsDigit(c); };
                    case 'w': return IsWord;
                    case 'W': return delegate(char c) { return !IsWord(c); };
                    case 's': return IsSpace;
                    case 'S': return delegate(char c) { return !IsSpace(c); };
                    case 't': one = '\t'; return null;
                    case 'n': one = '\n'; return null;
                    case 'r': one = '\r'; return null;
                    case 'v': one = '\v'; return null;
                    case 'f': one = '\f'; return null;
                    case 'x': one = ReadHex(2); return null;
                    case 'u': one = ReadHex(4); return null;
                    case '0':
                        if (_i < _p.Length && IsDigit(_p[_i])) throw new Unsupported();
                        return null;
                    case 'b':
                        if (!inClass) throw new Unsupported();
                        one = '\b';
                        return null;
                }
                if (IsWord(e) && e != '_') throw new Unsupported();
                one = e;
                return null;
            }

            private char ReadHex(int digits)
            {
                int value = 0;
                for (int k = 0; k < digits; k++, _i++)
                {
                    int d = _i < _p.Length ? "0123456789abcdef".IndexOf(Lower(_p[_i])) : -1;
                    if (d < 0) throw new Unsupported();
                    value = value * 16 + d;
                }
                if (value > 127 && _ignoreCase) throw new Unsupported();
                return (char)value;
            }

            private Item ReadClass()
            {
                bool negated = Take("^");
                List<Func<char, bool>> parts = new List<Func<char, bool>>();
                while (!Take("]"))
                {
                    char from, to;
                    Func<char, bool> set = ReadClassAtom(out from);
                    if (_i + 1 < _p.Length && _p[_i] == '-' && _p[_i + 1] != ']')
                    {
                        _i++;
                        if (set != null || ReadClassAtom(out to) != null) throw new Unsupported();   // "[\w-x]"
                        if (to < from) throw new Unsupported();
                        parts.Add(Between(from, to));
                    }
                    else parts.Add(set ?? Between(from, from));
                }
                Item item = SetOf(delegate(char c)
                {
                    for (int i = 0; i < parts.Count; i++) if (parts[i](c)) return true;
                    return false;
                });
                if (negated)
                {
                    Func<char, bool> inside = item.Set;
                    item.Set = delegate(char c) { return !inside(c); };
                }
                return item;
            }

            private Func<char, bool> ReadClassAtom(out char one)
            {
                if (_i >= _p.Length) throw new Unsupported();
                if (_p[_i] == '\\') return ReadEscape(true, out one);
                one = _p[_i++];
                return null;
            }

            private static Func<char, bool> Between(char from, char to)
            {
                return delegate(char c) { return c >= from && c <= to; };
            }
        }
    }
}
