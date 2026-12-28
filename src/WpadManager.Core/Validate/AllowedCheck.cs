using System;
using System.Collections.Generic;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Validate
{
    // Compares the text of a PAC file with the allowed domains and proxies. It reads the code, not
    // the rule table, so rules and the code around them are treated alike. What a value can be is
    // followed through variables, lists, functions and "+". A returned proxy that cannot be
    // followed is reported, never passed over. One exception: a missing value joined to text
    // ("PROXY " + list[i] past the end gives "PROXY undefined") is not considered, because any
    // list[i] could be one.
    public class AllowedCheck
    {
        public class Item
        {
            public string Text;   // as written in the file; for a proxy "PROXY host:port"
            public int Line;
        }

        public readonly List<Item> Domains = new List<Item>();
        public readonly List<Item> Proxies = new List<Item>();
        private readonly List<Item> _openDomains = new List<Item>();   // cannot be followed
        private readonly List<Item> _openProxies = new List<Item>();
        private readonly List<Item> _regexes = new List<Item>();

        public static Report Analyze(string pac, AllowedLists allowed)
        {
            Report rep = new Report();
            if (allowed == null || allowed.IsEmpty) return rep;
            if (allowed.Problem != null)
            {
                rep.Add(Finding.Make(Severity.Error, "ALLOWED_UNREADABLE", allowed.Problem, null, -1));
                return rep;
            }
            AllowedCheck found = Scan(pac);
            if (allowed.Proxies.Count > 0)
            {
                foreach (Item p in found.Proxies)
                    if (!allowed.AllowsProxy(ActionText.Parse(p.Text)[0]))
                        Add(rep, Severity.Error, "PROXY_NOT_ALLOWED", "'" + p.Text + "' is not in the list of allowed proxies.", p.Line);
                foreach (Item p in found._openProxies)
                    Add(rep, Severity.Error, "PROXY_UNCHECKED", "The returned proxy is put together by code, so it cannot be compared " +
                        "with the allowed proxies. Write it whole, such as \"PROXY host:port\".", p.Line);
            }
            if (allowed.Domains.Count > 0)
            {
                foreach (Item d in found.Domains)
                    if (!allowed.AllowsDomain(d.Text))
                        Add(rep, Severity.Error, "DOMAIN_NOT_ALLOWED", "'" + d.Text + "' is not in the list of allowed domains.", d.Line);
                foreach (Item d in found._openDomains)
                    Add(rep, Severity.Error, "DOMAIN_UNCHECKED", "The domain is put together by code, so it cannot be compared " +
                        "with the allowed domains.", d.Line);
                foreach (Item d in found._regexes)
                    Add(rep, Severity.Info, "DOMAIN_REGEX", "Regular expressions are not compared with the allowed domains: " + d.Text, d.Line);
            }
            return rep;
        }

        // Everything the file names, whether allowed or not. Empty for a file that does not parse
        // (the safety pass reports that).
        public static AllowedCheck Scan(string pac)
        {
            AllowedCheck found = new AllowedCheck();
            Program p;
            try { p = JsParser.ParseSource(pac); }
            catch (ParseError) { return found; }
            catch (LexError) { return found; }
            found.Collect(p);
            found.Look();
            return found;
        }

        private static void Add(Report rep, Severity sev, string code, string message, int line)
        {
            Finding f = Finding.Make(sev, code, message, null, -1);
            f.Line = line;
            rep.Add(f);
        }

        // ---- reading the program ----

        // What may be assigned to a variable. Expr null = something that is not followed.
        private class Source
        {
            public Node Expr;
            public Scope Scope;
        }

        private class Scope
        {
            public Scope Parent;
            public FunctionDecl Function;
            public Dictionary<string, List<Source>> Names = new Dictionary<string, List<Source>>(StringComparer.Ordinal);
        }

        private readonly Scope _global = new Scope();
        private readonly Dictionary<string, List<Scope>> _functions = new Dictionary<string, List<Scope>>(StringComparer.Ordinal);
        private readonly Dictionary<FunctionDecl, List<Source>> _returns = new Dictionary<FunctionDecl, List<Source>>();
        private readonly List<Source> _calls = new List<Source>();
        private readonly List<Source> _compares = new List<Source>();
        // A list is changed somewhere (list[0] = x, list.push(x)). Several names can stand for the
        // same list, so what any list holds is then not known.
        private bool _listsChange;
        private static readonly string[] Changing = { "push", "unshift", "pop", "shift", "splice", "reverse", "sort", "fill", "copyWithin" };
        private readonly HashSet<string> _urlNames = new HashSet<string>(StringComparer.Ordinal);

        private static bool IsEntry(FunctionDecl f)
        {
            return f != null && (f.Name == "FindProxyForURL" || f.Name == "FindProxyForURLEx");
        }

        private void Collect(Program p)
        {
            Declare(_global, p);
            Stack<Source> pending = new Stack<Source>();
            pending.Push(Make(p, _global));
            HashSet<Node> direct = new HashSet<Node>();        // f in f(x)
            HashSet<string> passed = new HashSet<string>(StringComparer.Ordinal);   // names used in any other way
            while (pending.Count > 0)
            {
                Source at = pending.Pop();
                Node n = at.Expr;
                Scope scope = at.Scope;

                FunctionDecl fd = n as FunctionDecl;
                if (fd != null)
                {
                    scope = new Scope();
                    scope.Parent = at.Scope;
                    scope.Function = fd;
                    foreach (string name in fd.Params) scope.Names[name] = new List<Source>();
                    if (fd.Body != null) Declare(scope, fd.Body);
                    _returns[fd] = new List<Source>();
                    if (fd.Name != null)
                    {
                        List<Scope> same;
                        if (!_functions.TryGetValue(fd.Name, out same)) _functions[fd.Name] = same = new List<Scope>();
                        same.Add(scope);
                    }
                    if (IsEntry(fd))
                    {
                        // The browser calls it: its parameters can be anything.
                        foreach (string name in fd.Params) scope.Names[name].Add(Make(null, scope));
                        if (fd.Params.Count > 0) _urlNames.Add(fd.Params[0]);
                    }
                }

                ReturnStatement ret = n as ReturnStatement;
                if (ret != null && ret.Argument != null && scope.Function != null) _returns[scope.Function].Add(Make(ret.Argument, scope));

                VarStatement vs = n as VarStatement;
                if (vs != null)
                    for (int i = 0; i < vs.Names.Count; i++)
                        if (i < vs.Inits.Count && vs.Inits[i] != null) Assign(vs.Names[i], vs.Inits[i], scope);

                BinaryExpr be = n as BinaryExpr;
                if (be != null)
                {
                    if (be.Op == "==" || be.Op == "===" || be.Op == "!=" || be.Op == "!==") _compares.Add(at);
                    else if (be.Op.EndsWith("=", StringComparison.Ordinal) && be.Op != "<=" && be.Op != ">=")
                    {
                        Identifier to = be.Left as Identifier;
                        if (to != null) Assign(to.Name, be.Op == "=" ? be.Right : null, scope);
                        else _listsChange = true;
                    }
                }
                UpdateExpr up = n as UpdateExpr;
                if (up != null && up.Arg is Identifier) Assign(((Identifier)up.Arg).Name, null, scope);
                else if (up != null) _listsChange = true;
                ForInStatement fi = n as ForInStatement;
                if (fi != null) Assign(fi.Name, null, scope);

                CallExpr made = n as CallExpr;
                if (made != null)
                {
                    _calls.Add(at);
                    MemberExpr method = made.Callee as MemberExpr;
                    if (method != null && Array.IndexOf(Changing, method.Prop) >= 0) _listsChange = true;
                    if (made.Callee is Identifier) direct.Add(made.Callee);
                }
                Identifier used = n as Identifier;
                if (used != null && !direct.Contains(used)) passed.Add(used.Name);
                if (used != null && used.Name == "arguments" && scope.Function != null)   // another way to its parameters
                    foreach (string name in scope.Function.Params) Assign(name, null, scope);
                RegexLit re = n as RegexLit;
                if (re != null) _regexes.Add(MakeItem("/" + re.Pattern + "/" + re.Flags, re.Line));

                foreach (Node child in Safety.Children(n)) pending.Push(Make(child, scope));
            }

            // A function used as a value (var g = f) can be called with anything.
            foreach (string name in passed)
            {
                List<Scope> targets;
                if (!_functions.TryGetValue(name, out targets)) continue;
                foreach (Scope f in targets)
                    foreach (string param in f.Function.Params) f.Names[param].Add(Make(null, f));
            }

            // Arguments of calls to the file's own functions.
            foreach (Source call in _calls)
            {
                CallExpr c = (CallExpr)call.Expr;
                Identifier callee = c.Callee as Identifier;
                List<Scope> targets;
                if (callee == null || !_functions.TryGetValue(callee.Name, out targets)) continue;
                foreach (Scope f in targets)
                    for (int i = 0; i < f.Function.Params.Count && i < c.Args.Count; i++)
                        f.Names[f.Function.Params[i]].Add(Make(c.Args[i], call.Scope));
            }
        }

        // The variables of this function (or of the top level), without those of inner functions.
        private static void Declare(Scope scope, Node body)
        {
            Stack<Node> pending = new Stack<Node>();
            pending.Push(body);
            while (pending.Count > 0)
            {
                Node n = pending.Pop();
                if (n is FunctionDecl) continue;
                VarStatement vs = n as VarStatement;
                if (vs != null) foreach (string name in vs.Names) if (!scope.Names.ContainsKey(name)) scope.Names[name] = new List<Source>();
                foreach (Node child in Safety.Children(n)) pending.Push(child);
            }
        }

        private void Assign(string name, Node value, Scope scope)
        {
            Scope owner = scope;
            while (owner != _global && !owner.Names.ContainsKey(name)) owner = owner.Parent;
            List<Source> sources;
            if (!owner.Names.TryGetValue(name, out sources)) owner.Names[name] = sources = new List<Source>();
            sources.Add(Make(value, scope));
        }

        private static Source Make(Node expr, Scope scope)
        {
            Source s = new Source();
            s.Expr = expr; s.Scope = scope;
            return s;
        }

        private static Item MakeItem(string text, int line)
        {
            Item i = new Item();
            i.Text = text; i.Line = line;
            return i;
        }

        // ---- what the file names ----

        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);

        private void Put(List<Item> into, string kind, string text, int line)
        {
            if (_seen.Add(kind + line + " " + text)) into.Add(MakeItem(text, line));
        }

        private void Look()
        {
            bool entry = false;
            foreach (KeyValuePair<FunctionDecl, List<Source>> f in _returns)
            {
                if (!IsEntry(f.Key)) continue;
                entry = true;
                foreach (Source r in f.Value)
                {
                    Values v = Follow(r.Expr, r.Scope);
                    foreach (Item text in v.Texts)
                        foreach (ProxyEntry e in ActionText.Parse(text.Text))
                            if (e.Kind != ProxyKind.Direct) Put(Proxies, "P", ProxyText(e), text.Line);
                    if (v.Open) Put(_openProxies, "p", "", r.Expr.Line);
                }
            }

            if (!entry || _global.Names.ContainsKey("FindProxyForURL") || _global.Names.ContainsKey("FindProxyForURLEx"))
                Put(_openProxies, "p", "", 1);   // what the browser will call is not known

            foreach (Source call in _calls)
            {
                CallExpr c = (CallExpr)call.Expr;
                Identifier callee = c.Callee as Identifier;
                MemberExpr method = c.Callee as MemberExpr;
                if (callee != null && c.Args.Count > 1 &&
                    (callee.Name == "dnsDomainIs" || callee.Name == "localHostOrDomainIs" || callee.Name == "shExpMatch"))
                {
                    Values v = Follow(c.Args[1], call.Scope);
                    foreach (Item text in v.Texts)
                        if (text.Text.Length > 0 && !AllowedLists.IsAddressPattern(text.Text)) Put(Domains, "D", text.Text, text.Line);
                    if (v.Open) Put(_openDomains, "d", "", c.Line);
                }
                else if (method != null && method.Index == null && c.Args.Count > 0)
                {
                    bool url = NamesUrl(method.Obj) || NamesUrl(c.Args[0]);   // indexOf, search, ...
                    LookLikeDomain(Follow(c.Args[0], call.Scope), url);
                    LookLikeDomain(method.Obj is StringLit ? Follow(method.Obj, call.Scope) : Elements(method.Obj, call.Scope), url);
                }
            }

            foreach (Source s in _compares)
            {
                BinaryExpr be = (BinaryExpr)s.Expr;
                bool url = NamesUrl(be.Left) || NamesUrl(be.Right);
                LookLikeDomain(Follow(be.Left, s.Scope), url);
                LookLikeDomain(Follow(be.Right, s.Scope), url);
            }
            Domains.Sort(ByLine);
            Proxies.Sort(ByLine);
        }

        private static int ByLine(Item a, Item b)
        {
            return a.Line != b.Line ? a.Line.CompareTo(b.Line) : string.CompareOrdinal(a.Text, b.Text);
        }

        private static string ProxyText(ProxyEntry e)
        {
            // An unknown keyword is kept whole in Host.
            return e.Host != null && e.Host.IndexOf(' ') >= 0 ? e.Host : ActionText.FormatEntry(e);
        }

        // Text compared with something. It can be anything, so only what looks like a full domain
        // counts; next to the URL, where "setup.exe" is as likely, only a whole address does.
        private void LookLikeDomain(Values v, bool url)
        {
            foreach (Item text in v.Texts)
            {
                string s = text.Text.Trim();
                bool address = s.IndexOf("://", StringComparison.Ordinal) > 0;
                if (!address && (url || !AllowedLists.IsName(s.TrimStart('.')))) continue;
                string name = AllowedLists.DomainIn(s);
                if (AllowedLists.IsAddressPattern(s) || (address && name == null && s.EndsWith("://", StringComparison.Ordinal))) continue;
                if (!address)
                {
                    int dot = name.LastIndexOf('.');
                    if (dot < 0 || name.Length - dot < 3 || !char.IsLetter(name[dot + 1])) continue;
                }
                Put(Domains, "D", s, text.Line);
            }
        }

        private bool NamesUrl(Node n)
        {
            Stack<Node> pending = new Stack<Node>();
            pending.Push(n);
            while (pending.Count > 0)
            {
                Node at = pending.Pop();
                if (at is Identifier && _urlNames.Contains(((Identifier)at).Name)) return true;
                foreach (Node child in Safety.Children(at)) pending.Push(child);
            }
            return false;
        }

        // ---- following values ----

        private class Values
        {
            public List<Item> Texts = new List<Item>();
            public bool Open;   // it can also be something that is not followed

            public void Take(Values other)
            {
                Texts.AddRange(other.Texts);
                Open |= other.Open;
            }
        }

        private const int MaxDepth = 200;        // names that lead to other names
        private const int MaxWork = 2000000;
        private const int MaxJoined = 1000;      // texts one "+" can make
        private const int MaxLength = 100000;

        private int _depth;
        private int _work;
        private readonly Dictionary<List<Source>, Values> _known = new Dictionary<List<Source>, Values>();
        private readonly HashSet<List<Source>> _busy = new HashSet<List<Source>>();

        private Values Follow(Node start, Scope scope)
        {
            Values all = new Values();
            if (_depth >= MaxDepth) { all.Open = true; return all; }
            _depth++;
            Stack<Node> pending = new Stack<Node>();   // the ways this value can go
            pending.Push(start);
            while (pending.Count > 0)
            {
                Node n = pending.Pop();
                if (++_work > MaxWork) { all.Open = true; break; }

                StringLit text = n as StringLit;
                if (text != null) { all.Texts.Add(MakeItem(text.Value, text.Line)); continue; }
                ConditionalExpr ce = n as ConditionalExpr;
                if (ce != null) { pending.Push(ce.Alternate); pending.Push(ce.Consequent); continue; }
                LogicalExpr le = n as LogicalExpr;
                if (le != null)
                {
                    pending.Push(le.Right);
                    if (le.Op == "||") pending.Push(le.Left);
                    else all.Texts.Add(MakeItem("", le.Line));   // "a && b" gives a only when a is empty
                    continue;
                }
                BinaryExpr be = n as BinaryExpr;
                if (be != null && be.Op == "=") { pending.Push(be.Right); continue; }
                if (be != null && be.Op == "+") { all.Take(Join(be, scope)); continue; }
                NumberLit number = n as NumberLit;
                if (number != null && IsPlain(number.Raw)) { all.Texts.Add(MakeItem(number.Raw, number.Line)); continue; }
                Identifier id = n as Identifier;
                if (id != null) { all.Take(FollowName(id.Name, scope)); continue; }
                MemberExpr m = n as MemberExpr;
                if (m != null && m.Index != null)
                {
                    List<Source> items = Items(m, scope);
                    if (items == null) all.Open = true;
                    else foreach (Source s in items) all.Take(Follow(s.Expr, s.Scope));
                    continue;
                }
                CallExpr call = n as CallExpr;
                Identifier callee = call != null ? call.Callee as Identifier : null;
                List<Scope> functions;
                if (callee != null && _functions.TryGetValue(callee.Name, out functions) && Find(callee.Name, scope) == null)
                {
                    foreach (Scope f in functions) all.Take(FollowAll(_returns[f.Function]));
                    continue;
                }
                all.Open = true;
            }
            _depth--;
            return all;
        }

        private static bool IsPlain(string number)
        {
            if (number.Length > 9 || (number.Length > 1 && number[0] == '0')) return false;
            foreach (char c in number) if (c < '0' || c > '9') return false;
            return true;
        }

        private static List<Source> Find(string name, Scope scope)
        {
            List<Source> sources = null;
            for (; scope != null && !scope.Names.TryGetValue(name, out sources); scope = scope.Parent) { }
            return sources;
        }

        private Values FollowName(string name, Scope scope)
        {
            List<Source> sources = Find(name, scope);
            if (sources != null) return FollowAll(sources);
            Values v = new Values();
            v.Open = name != "null" && name != "undefined";
            return v;
        }

        private Values FollowAll(List<Source> sources)
        {
            Values v;
            if (_known.TryGetValue(sources, out v)) return v;
            v = new Values();
            if (!_busy.Add(sources)) { v.Open = true; return v; }   // it depends on itself
            foreach (Source s in sources)
                if (s.Expr == null) v.Open = true;
                else v.Take(Follow(s.Expr, s.Scope));
            _busy.Remove(sources);
            _known[sources] = v;
            return v;
        }

        // a + b + c ... is a left-deep tree that can be thousands of levels deep.
        private Values Join(BinaryExpr plus, Scope scope)
        {
            List<Node> parts = new List<Node>();
            Node n = plus;
            while (n is BinaryExpr && ((BinaryExpr)n).Op == "+")
            {
                parts.Add(((BinaryExpr)n).Right);
                n = ((BinaryExpr)n).Left;
            }
            parts.Add(n);
            parts.Reverse();

            Values result = new Values();
            List<string> texts = new List<string>();
            texts.Add("");
            // 1 + 2 + "a" is "3a", so one of the first two must be text.
            bool isText = parts[0] is StringLit || parts[1] is StringLit || AllText(parts[0], scope) || AllText(parts[1], scope);
            for (int i = 0; i < parts.Count; i++)
            {
                Values v = Follow(parts[i], scope);
                // No text at all: null or undefined, which "+" writes out as a word.
                if (!isText || v.Open || v.Texts.Count == 0 || (long)texts.Count * v.Texts.Count > MaxJoined)
                {
                    result.Open = true;
                    return result;
                }
                List<string> longer = new List<string>();
                foreach (string a in texts)
                    foreach (Item b in v.Texts)
                    {
                        _work += 1 + (a.Length + b.Text.Length) / 100;
                        if (a.Length + b.Text.Length > MaxLength || _work > MaxWork) { result.Open = true; return result; }
                        longer.Add(a + b.Text);
                    }
                texts = longer;
            }
            foreach (string s in texts) result.Texts.Add(MakeItem(s, plus.Line));
            return result;
        }

        // Not a number, going by what it can be.
        private bool AllText(Node n, Scope scope)
        {
            Values v = Follow(n, scope);
            foreach (Item i in v.Texts) if (IsPlain(i.Text) || i.Text.Length == 0) return false;
            return v.Texts.Count > 0;
        }

        // The elements a[i] can be; null when the list is not known.
        private List<Source> Items(MemberExpr m, Scope scope)
        {
            List<Source> lists = Lists(m.Obj, scope);
            if (lists == null) return null;
            int at = -1;
            NumberLit number = m.Index as NumberLit;
            if (number != null && IsPlain(number.Raw)) at = int.Parse(number.Raw);
            List<Source> items = new List<Source>();
            foreach (Source list in lists)
            {
                List<Node> all = ((ArrayLit)list.Expr).Items;
                _work += all.Count;
                for (int i = at < 0 ? 0 : at; i < (at < 0 ? all.Count : Math.Min(at + 1, all.Count)); i++)
                    items.Add(Make(all[i], list.Scope));
            }
            return items;
        }

        // The array literals this can be; null when it can be something else.
        private List<Source> Lists(Node n, Scope scope)
        {
            if (_listsChange || _depth >= MaxDepth || ++_work > MaxWork) return null;
            List<Source> found = new List<Source>();
            if (n is ArrayLit) { found.Add(Make(n, scope)); return found; }

            List<Source> from = null;
            MemberExpr m = n as MemberExpr;
            _depth++;
            if (m != null && m.Index != null) from = Items(m, scope);
            else if (n is Identifier) from = Find(((Identifier)n).Name, scope);
            if (from == null || !_busy.Add(from)) { _depth--; return null; }
            foreach (Source s in from)
            {
                List<Source> more = s.Expr == null ? null : Lists(s.Expr, s.Scope);
                if (more == null) { found = null; break; }
                found.AddRange(more);
            }
            _busy.Remove(from);
            _depth--;
            return found;
        }

        // What a list in the code holds, for list.indexOf(host).
        private Values Elements(Node n, Scope scope)
        {
            Values all = new Values();
            List<Source> lists = Lists(n, scope);
            if (lists != null)
                foreach (Source list in lists)
                    foreach (Node item in ((ArrayLit)list.Expr).Items) all.Take(Follow(item, list.Scope));
            return all;
        }
    }
}
