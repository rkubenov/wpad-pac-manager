using System;
using System.Collections.Generic;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Validate
{
    // Where the values in a PAC file come from. Safety uses it to answer two questions that
    // cannot be answered by looking at names, since a value can travel through variables and
    // helper functions first:
    //   - may this value be sent to a DNS server? Only a constant, the visited host itself or
    //     an IP address. Anything computed from the request (h + ".evil") can leak it.
    //   - may this value be returned as the proxy? Only a constant.
    //   - can this value only be a number? Then a[value] cannot reach a property by name.
    // It fails closed: what it cannot trace is Computed. A variable has the union of
    // everything ever assigned to it, regardless of order.
    //
    // A constant picked by a condition on the host is still a constant: a file has only so many
    // of them. Code that runs repeatedly could however spell out the host letter by letter
    // (out += "abc..."[n]), so a value that keeps growing there is not trusted either. The same
    // goes for text put together from elements whose positions come from the request.
    internal sealed class DataFlow
    {
        [Flags]
        public enum Origin
        {
            Constant = 0,   // literals and yes/no answers
            Host = 1,       // the visited host, unchanged
            Address = 2,    // result of dnsResolve() / myIpAddress()
            Computed = 4,   // anything else that depends on the request, or is not traceable
            // Remarks on top of the above:
            Built = 8,      // calculated or put together by the file
            Text = 16,      // may be something else than a number
            Grown = 32,     // keeps growing in code that runs repeatedly
            Picked = 64     // element of a constant list, at a position calculated from the request
        }

        private const Origin Request = Origin.Host | Origin.Address | Origin.Computed;
        private const Origin FromRequest = Request | Origin.Grown;

        // Does the value carry something about the request (or cannot be traced)?
        public static bool IsFromRequest(Origin o) { return (o & FromRequest) != 0; }

        public sealed class Variable { public Origin Origin; }

        public sealed class Scope
        {
            public Scope Parent;
            public FunctionDecl Function;   // null for the global scope
            public Dictionary<string, Variable> Vars = new Dictionary<string, Variable>(StringComparer.Ordinal);

            public Variable Find(string name)
            {
                for (Scope s = this; s != null; s = s.Parent)
                {
                    Variable v;
                    if (s.Vars.TryGetValue(name, out v)) return v;
                }
                return null;
            }
        }

        private sealed class Function
        {
            public List<Variable> Params = new List<Variable>();
            public Origin Returns;
            public bool Repeats;   // called from a loop, or calls itself
            public List<CallSite> Calls = new List<CallSite>();
        }

        // "value flows into a variable" / "value is returned by a function"
        private sealed class Flow
        {
            public Node Value;
            public Scope Scope;
            public Variable Into;
            public Function ReturnedBy;
            public bool Appended;   // += and friends: the result is computed from the old value
            public bool Grows;      // see FindGrowing
            public object Target { get { return (object)Into ?? ReturnedBy; } }
        }

        private sealed class CallSite { public CallExpr Call; public Scope Scope; public bool Repeats; }

        // One place where a variable gets a new value.
        private sealed class Assignment { public Variable Variable; public Node Node; public FunctionDecl Function; }

        // Names that stand for a plain value. The other globals are objects that can give out
        // more than a constant: RegExp["$1"] is the text the last regular expression found.
        private static readonly HashSet<string> PlainGlobals = new HashSet<string>(new string[] {
            "true", "false", "null", "undefined", "NaN", "Infinity" }, StringComparer.Ordinal);

        private static readonly HashSet<string> KnownGlobals = new HashSet<string>(new string[] {
            "true", "false", "null", "undefined", "NaN", "Infinity", "Math", "String", "Number", "Boolean",
            "Date", "Array", "Object", "RegExp", "JSON", "parseInt", "parseFloat", "isNaN", "isFinite",
            "escape", "unescape", "encodeURI", "encodeURIComponent", "decodeURI", "decodeURIComponent" },
            StringComparer.Ordinal);

        private readonly Scope _global = new Scope();
        private readonly Dictionary<Node, Scope> _scopeOf = new Dictionary<Node, Scope>();         // by declaration
        private readonly Dictionary<Node, Function> _functionOf = new Dictionary<Node, Function>(); // by declaration
        private readonly Dictionary<string, List<Function>> _functions =
            new Dictionary<string, List<Function>>(StringComparer.Ordinal);
        private readonly List<Flow> _flows = new List<Flow>();
        private readonly List<CallSite> _calls = new List<CallSite>();
        private readonly List<Node> _loops = new List<Node>();
        private readonly List<Assignment> _assignments = new List<Assignment>();
        private HashSet<object> _circular;   // variables and functions whose value is made from itself
        private bool _growing;               // the expression being traced makes such a value, repeatedly

        public DataFlow(Program prog, Func<Node, List<Node>> children)
        {
            Walk(prog, children, Declare);
            Walk(prog, children, Collect);
            FindGrowing(children);
            Solve();
        }

        public Scope Global { get { return _global; } }

        // The scope of a function's body.
        public Scope ScopeOf(FunctionDecl fd) { return _scopeOf[fd]; }

        // False when reading `name` would throw "not defined" in the browser.
        public bool IsDefined(string name, Scope scope)
        {
            return scope.Find(name) != null || _functions.ContainsKey(name) || KnownGlobals.Contains(name);
        }

        // Visit every node with the scope it is in; `visit` returns the scope for its children.
        private void Walk(Node root, Func<Node, List<Node>> children, Func<Node, Scope, Scope> visit)
        {
            Stack<KeyValuePair<Node, Scope>> pending = new Stack<KeyValuePair<Node, Scope>>();
            pending.Push(new KeyValuePair<Node, Scope>(root, _global));
            while (pending.Count > 0)
            {
                KeyValuePair<Node, Scope> it = pending.Pop();
                Scope inner = visit(it.Key, it.Value);
                List<Node> kids = children(it.Key);
                for (int i = 0; i < kids.Count; i++) pending.Push(new KeyValuePair<Node, Scope>(kids[i], inner));
            }
        }

        // Pass 1: functions, parameters and var declarations (var belongs to the function).
        private Scope Declare(Node n, Scope scope)
        {
            VarStatement vs = n as VarStatement;
            if (vs != null)
                for (int i = 0; i < vs.Names.Count; i++)
                    if (!scope.Vars.ContainsKey(vs.Names[i])) scope.Vars[vs.Names[i]] = new Variable();

            FunctionDecl fd = n as FunctionDecl;
            if (fd == null) return scope;

            Scope inner = new Scope();
            inner.Parent = scope;
            inner.Function = fd;
            _scopeOf[fd] = inner;
            bool entry = fd.Name == "FindProxyForURL" || fd.Name == "FindProxyForURLEx";
            Function f = new Function();
            for (int i = 0; i < fd.Params.Count; i++)
            {
                Variable p = new Variable();
                // The browser calls the entry points with (url, host).
                if (entry && i == 0) p.Origin = Origin.Computed | Origin.Text;
                if (entry && i == 1) p.Origin = Origin.Host | Origin.Text;
                inner.Vars[fd.Params[i]] = p;
                f.Params.Add(p);
            }
            _functionOf[fd] = f;
            List<Function> same;
            string name = fd.Name ?? "";
            if (!_functions.TryGetValue(name, out same)) _functions[name] = same = new List<Function>();
            same.Add(f);
            return inner;
        }

        // Pass 2: assignments, returns and calls.
        private Scope Collect(Node n, Scope scope)
        {
            FunctionDecl fd = n as FunctionDecl;
            if (fd != null) return _scopeOf[fd];

            VarStatement vs = n as VarStatement;
            if (vs != null)
                for (int i = 0; i < vs.Names.Count; i++)
                    if (vs.Inits[i] != null)
                    {
                        AddFlow(vs.Inits[i], scope, scope.Find(vs.Names[i]), null, false);
                        AddAssignment(vs, scope, vs.Names[i]);
                    }

            if (n is ForStatement || n is ForInStatement) _loops.Add(n);
            ForInStatement fi = n as ForInStatement;
            if (fi != null)
            {
                // The variable gets the positions in the list ("0", "1", ...), which are as good
                // as numbers: there are no object literals whose names it could get instead.
                if (scope.Find(fi.Name) == null) _global.Vars[fi.Name] = new Variable();
                AddAssignment(fi.Target, scope, fi.Name);
            }

            UpdateExpr up = n as UpdateExpr;
            Identifier counted = up != null ? up.Arg as Identifier : null;
            if (counted != null)
            {
                if (scope.Find(counted.Name) == null) _global.Vars[counted.Name] = new Variable();
                AddFlow(up, scope, scope.Find(counted.Name), null, false);
                AddAssignment(up, scope, counted.Name);
            }

            BinaryExpr bin = n as BinaryExpr;
            Identifier target = bin != null && IsAssignment(bin.Op) ? bin.Left as Identifier : null;
            if (target != null)
            {
                Variable v = scope.Find(target.Name);
                if (v == null) _global.Vars[target.Name] = v = new Variable();   // implicit global
                AddFlow(bin.Op == "=" ? bin.Right : bin, scope, v, null, bin.Op != "=");
                AddAssignment(bin, scope, target.Name);
            }

            ReturnStatement ret = n as ReturnStatement;
            if (ret != null && ret.Argument != null && scope.Function != null)
                AddFlow(ret.Argument, scope, null, _functionOf[scope.Function], false);

            CallExpr call = n as CallExpr;
            if (call != null && call.Callee is Identifier)
            {
                CallSite c = new CallSite();
                c.Call = call; c.Scope = scope;
                _calls.Add(c);
                if (scope.Function != null) _functionOf[scope.Function].Calls.Add(c);
            }
            return scope;
        }

        private void AddAssignment(Node node, Scope scope, string name)
        {
            Assignment a = new Assignment();
            a.Node = node; a.Variable = scope.Find(name); a.Function = scope.Function;
            _assignments.Add(a);
        }

        private static bool Inside(Node inner, Node outer)
        {
            return outer != null && inner.Start >= outer.Start && inner.End <= outer.End;
        }

        private bool InLoop(Node n)
        {
            for (int i = 0; i < _loops.Count; i++) if (Inside(n, _loops[i])) return true;
            return false;
        }

        // Find the values that can grow without limit: they are put together from themselves
        // (directly or through other variables and functions) in code that runs repeatedly.
        private void FindGrowing(Func<Node, List<Node>> children)
        {
            Dictionary<object, HashSet<object>> calls = new Dictionary<object, HashSet<object>>();
            foreach (Function f in _functionOf.Values) calls[f] = new HashSet<object>(Targets(f).ToArray());
            Queue<Function> pending = new Queue<Function>();
            foreach (object f in OnCycles(calls)) { ((Function)f).Repeats = true; pending.Enqueue((Function)f); }
            for (int i = 0; i < _calls.Count; i++)
                if (InLoop(_calls[i].Call)) MarkRepeated(_calls[i], pending);
            while (pending.Count > 0)
            {
                Function f = pending.Dequeue();
                for (int i = 0; i < f.Calls.Count; i++) MarkRepeated(f.Calls[i], pending);
            }

            // What each variable and function result is made from.
            Dictionary<object, HashSet<object>> madeFrom = new Dictionary<object, HashSet<object>>();
            for (int i = 0; i < _flows.Count; i++)
            {
                Flow f = _flows[i];
                Mentions(f.Value, f.Scope, children, EntryOf(madeFrom, f.Target));
            }
            for (int i = 0; i < _calls.Count; i++)
            {
                List<Function> targets;
                if (!_functions.TryGetValue(((Identifier)_calls[i].Call.Callee).Name, out targets)) continue;
                for (int t = 0; t < targets.Count; t++)
                    for (int p = 0; p < targets[t].Params.Count && p < _calls[i].Call.Args.Count; p++)
                        Mentions(_calls[i].Call.Args[p], _calls[i].Scope, children, EntryOf(madeFrom, targets[t].Params[p]));
            }
            _circular = OnCycles(madeFrom);
            HashSet<object> globals = new HashSet<object>(_global.Vars.Values);
            for (int i = 0; i < _flows.Count; i++)
            {
                Flow f = _flows[i];
                f.Grows = _circular.Contains(f.Target) &&
                    (InLoop(f.Value) || (f.Scope.Function != null && (_functionOf[f.Scope.Function].Repeats ||
                    globals.Contains(f.Into))));   // a global keeps its value from one request to the next
            }
        }

        private static HashSet<object> EntryOf(Dictionary<object, HashSet<object>> map, object key)
        {
            HashSet<object> set;
            if (!map.TryGetValue(key, out set)) map[key] = set = new HashSet<object>();
            return set;
        }

        // Add the variables and functions of this file that an expression uses.
        private void Mentions(Node root, Scope scope, Func<Node, List<Node>> children, HashSet<object> into)
        {
            Stack<Node> pending = new Stack<Node>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                Node n = pending.Pop();
                Identifier id = n as Identifier;
                if (id != null)
                {
                    Variable v = scope.Find(id.Name);
                    List<Function> own;
                    if (v != null) into.Add(v);
                    else if (_functions.TryGetValue(id.Name, out own)) into.UnionWith(own.ToArray());
                }
                List<Node> kids = children(n);
                for (int i = 0; i < kids.Count; i++) pending.Push(kids[i]);
            }
        }

        // The items that are on a cycle (or between two): what remains after taking away, one by
        // one, every item that points to nothing or that nothing points to.
        private static HashSet<object> OnCycles(Dictionary<object, HashSet<object>> to)
        {
            HashSet<object> left = new HashSet<object>(to.Keys);
            Dictionary<object, HashSet<object>> from = new Dictionary<object, HashSet<object>>();
            foreach (object x in to.Keys)
                foreach (object y in to[x]) { EntryOf(from, y).Add(x); left.Add(y); }
            Dictionary<object, int> outs = new Dictionary<object, int>(), ins = new Dictionary<object, int>();
            Queue<object> ends = new Queue<object>();
            foreach (object x in left)
            {
                outs[x] = to.ContainsKey(x) ? to[x].Count : 0;
                ins[x] = from.ContainsKey(x) ? from[x].Count : 0;
                if (outs[x] == 0 || ins[x] == 0) ends.Enqueue(x);
            }
            while (ends.Count > 0)
            {
                object x = ends.Dequeue();
                if (!left.Remove(x)) continue;
                if (to.ContainsKey(x)) foreach (object y in to[x]) if (--ins[y] == 0) ends.Enqueue(y);
                if (from.ContainsKey(x)) foreach (object y in from[x]) if (--outs[y] == 0) ends.Enqueue(y);
            }
            return left;
        }

        private void MarkRepeated(CallSite c, Queue<Function> pending)
        {
            c.Repeats = true;
            List<Function> targets;
            if (!_functions.TryGetValue(((Identifier)c.Call.Callee).Name, out targets)) return;
            for (int i = 0; i < targets.Count; i++)
                if (!targets[i].Repeats) { targets[i].Repeats = true; pending.Enqueue(targets[i]); }
        }

        private List<Function> Targets(Function f)
        {
            List<Function> all = new List<Function>(), targets;
            for (int i = 0; i < f.Calls.Count; i++)
                if (_functions.TryGetValue(((Identifier)f.Calls[i].Call.Callee).Name, out targets)) all.AddRange(targets);
            return all;
        }

        // Can we tell that this loop comes to an end? It has to count one of its variables up or
        // down to a limit, and nothing in the loop may change that variable or the limit.
        public bool Ends(ForStatement loop, Scope scope)
        {
            Stack<Node> tests = new Stack<Node>();   // of "a && b" one is enough
            if (loop.Test != null) tests.Push(loop.Test);
            while (tests.Count > 0)
            {
                Node test = tests.Pop();
                if (CountsToZero(loop, test as UpdateExpr, scope)) return true;
                LogicalExpr lg = test as LogicalExpr;
                if (lg != null && lg.Op == "&&") { tests.Push(lg.Left); tests.Push(lg.Right); }
                BinaryExpr cmp = test as BinaryExpr;
                if (cmp == null) continue;
                bool less = cmp.Op == "<" || cmp.Op == "<=";
                if (!less && cmp.Op != ">" && cmp.Op != ">=") continue;
                if (Counts(loop, cmp.Left, less, cmp.Right, scope) || Counts(loop, cmp.Right, !less, cmp.Left, scope)) return true;
            }
            return false;
        }

        // for (i = list.length; i--; )
        private bool CountsToZero(ForStatement loop, UpdateExpr test, Scope scope)
        {
            Identifier id = test != null && test.Op == "--" ? test.Arg as Identifier : null;
            if (id == null) return false;
            for (int i = 0; i < loop.Init.Count; i++)
            {
                VarStatement vs = loop.Init[i] as VarStatement;
                BinaryExpr set = loop.Init[i] as BinaryExpr;
                int at = vs != null ? vs.Names.LastIndexOf(id.Name) : -1;
                Node start = at >= 0 ? vs.Inits[at] : set != null && set.Op == "=" && IsName(set.Left, id.Name) ? set.Right : null;
                MemberExpr length = start as MemberExpr;
                if (length != null && length.Index == null && length.Prop == "length" && length.Obj is Identifier)
                    return !Changes(scope.Find(id.Name), loop, test, scope);
            }
            return false;
        }

        // Is a variable ever set to infinity or to a number too large to count to?
        private bool MayBeHuge(Variable v)
        {
            for (int i = 0; i < _flows.Count; i++)
            {
                if (_flows[i].Into != v) continue;
                Node value = _flows[i].Value;
                UnaryExpr un = value as UnaryExpr;
                if (un != null) value = un.Arg;
                double d;
                NumberLit num = value as NumberLit;
                if (IsName(value, "Infinity") || (num != null && (!TryNumber(num, out d) || d > 100000))) return true;
            }
            return false;
        }

        private bool Counts(ForStatement loop, Node counter, bool up, Node limit, Scope scope)
        {
            Identifier id = counter as Identifier;
            Variable v = id != null ? scope.Find(id.Name) : null;
            if (v == null || MayBeHuge(v) || !IsFixed(limit, loop, scope)) return false;
            Node step = null;
            for (int i = 0; i < loop.Update.Count; i++)
            {
                if (StepOf(loop.Update[i], id.Name) == (up ? 1 : -1)) step = loop.Update[i];
            }
            return step != null && !Changes(v, loop, step, scope);
        }

        // +1 when the expression makes the variable larger, -1 when smaller, 0 when unclear.
        private static int StepOf(Node n, string name)
        {
            UpdateExpr up = n as UpdateExpr;
            if (up != null) return IsName(up.Arg, name) ? (up.Op == "++" ? 1 : -1) : 0;
            BinaryExpr b = n as BinaryExpr;
            if (b == null || !IsName(b.Left, name)) return 0;
            string op = b.Op;
            Node by = b.Right;
            if (op == "=")
            {
                b = b.Right as BinaryExpr;
                if (b == null || !IsName(b.Left, name)) return 0;
                op = b.Op + "=";
                by = b.Right;
            }
            double d;
            NumberLit num = by as NumberLit;
            if (num == null || !TryNumber(num, out d) || d < 1) return 0;
            return op == "+=" ? 1 : op == "-=" ? -1 : 0;
        }

        private static bool IsName(Node n, string name)
        {
            Identifier id = n as Identifier;
            return id != null && id.Name == name;
        }

        private static bool TryNumber(NumberLit n, out double value)
        {
            return double.TryParse(n.Raw, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        // A limit is a reasonable number, a variable or the length of one, plus or minus a number.
        private bool IsFixed(Node limit, ForStatement loop, Scope scope)
        {
            UnaryExpr un = limit as UnaryExpr;
            if (un != null && un.Op == "-") return un.Arg is NumberLit;
            BinaryExpr b = limit as BinaryExpr;
            if (b != null && (b.Op == "-" || b.Op == "+") && b.Right is NumberLit && !(b.Left is BinaryExpr))
                return IsFixed(b.Left, loop, scope) && IsFixed(b.Right, loop, scope);
            double d;
            NumberLit num = limit as NumberLit;
            if (num != null) return TryNumber(num, out d) && d <= 100000;
            MemberExpr length = limit as MemberExpr;
            Identifier id = (length != null && length.Index == null && length.Prop == "length" ? length.Obj : limit) as Identifier;
            Variable v = id != null ? scope.Find(id.Name) : null;
            return v != null && !MayBeHuge(v) && !Changes(v, loop, null, scope);
        }

        // May the variable get a new value while the loop runs, other than by `step`?
        private bool Changes(Variable v, ForStatement loop, Node step, Scope scope)
        {
            bool calls = false;   // does the loop call functions of this file?
            for (int i = 0; i < _calls.Count && !calls; i++)
                calls = Inside(_calls[i].Call, loop) && _functions.ContainsKey(((Identifier)_calls[i].Call.Callee).Name);
            for (int i = 0; i < _assignments.Count; i++)
            {
                Assignment a = _assignments[i];
                if (a.Variable != v || a.Node == step) continue;
                bool before = false;
                for (int k = 0; k < loop.Init.Count; k++) before |= Inside(a.Node, loop.Init[k]);
                if (!before && Inside(a.Node, loop)) return true;
                if (calls && a.Function != null && a.Function != scope.Function) return true;
            }
            return false;
        }

        private void AddFlow(Node value, Scope scope, Variable into, Function returnedBy, bool appended)
        {
            Flow f = new Flow();
            f.Value = value; f.Scope = scope; f.Into = into; f.ReturnedBy = returnedBy; f.Appended = appended;
            _flows.Add(f);
        }

        // Origins only ever grow, so repeating until nothing changes terminates.
        private void Solve()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < _flows.Count; i++)
                {
                    Flow f = _flows[i];
                    _growing = f.Grows;
                    Origin o = Of(f.Value, f.Scope);
                    if (f.Grows && (o & Origin.Built) != 0) o |= Origin.Grown;
                    if (f.Into != null) changed |= Grow(ref f.Into.Origin, o);
                    else changed |= Grow(ref f.ReturnedBy.Returns, o);
                }
                for (int i = 0; i < _calls.Count; i++)
                {
                    CallSite c = _calls[i];
                    List<Function> targets;
                    if (!_functions.TryGetValue(((Identifier)c.Call.Callee).Name, out targets)) continue;
                    for (int a = 0; a < c.Call.Args.Count; a++)
                        for (int t = 0; t < targets.Count; t++)
                        {
                            if (a >= targets[t].Params.Count) continue;
                            _growing = c.Repeats && _circular.Contains(targets[t].Params[a]);
                            Origin o = Of(c.Call.Args[a], c.Scope);
                            if (_growing && (o & Origin.Built) != 0) o |= Origin.Grown;
                            changed |= Grow(ref targets[t].Params[a].Origin, o);
                        }
                }
            }
            _growing = false;
        }

        private static bool Grow(ref Origin into, Origin more)
        {
            Origin joined = into | more;
            if (joined == into) return false;
            into = joined;
            return true;
        }

        private static bool IsAssignment(string op)
        {
            return op == "=" || op == "+=" || op == "-=" || op == "*=" || op == "/=";
        }

        private static bool IsArithmetic(string op)
        {
            return op == "+" || op == "-" || op == "*" || op == "/" || op == "%";
        }

        // The result of a calculation with these values. Text is decided by the operation.
        private static Origin Calculated(Origin inputs)
        {
            return ((inputs & (Request | Origin.Picked)) != 0 ? Origin.Computed : Origin.Built) | (inputs & Origin.Grown);
        }

        // Origin of an expression's value. "a || b || ..." and "a + b + ..." are left-deep
        // trees that can be thousands of levels deep, so those are walked with a stack; all
        // other nesting is limited by the parser.
        public Origin Of(Node n, Scope scope)
        {
            if (n is NumberLit) return Origin.Constant;
            if (n is StringLit || n is RegexLit) return Origin.Text;

            ArrayLit list = n as ArrayLit;
            if (list != null)
            {
                Origin all = Origin.Text;
                for (int i = 0; i < list.Items.Count; i++)
                {
                    Node item = list.Items[i];
                    all |= Of(item, scope);
                    // [list, next] in a loop collects values just like "+" does
                    if (_growing && !(item is StringLit || item is NumberLit || item is ArrayLit)) all |= Origin.Built;
                }
                return (all & Origin.Picked) != 0 ? all | Origin.Computed : all;
            }

            Identifier id = n as Identifier;
            if (id != null)
            {
                Variable v = scope.Find(id.Name);
                if (v != null) return v.Origin;
                // A function used as a value cannot be followed any further.
                return PlainGlobals.Contains(id.Name) ? Origin.Constant : Origin.Computed | Origin.Text;
            }

            if (n is LogicalExpr)
            {
                Origin all = Origin.Constant;
                Stack<Node> pending = new Stack<Node>();
                pending.Push(n);
                while (pending.Count > 0)
                {
                    Node x = pending.Pop();
                    LogicalExpr lg = x as LogicalExpr;
                    if (lg != null) { pending.Push(lg.Left); pending.Push(lg.Right); }
                    else all |= Of(x, scope);
                }
                return all;
            }

            BinaryExpr bin = n as BinaryExpr;
            if (bin != null)
            {
                if (bin.Op == "=") return Of(bin.Right, scope);
                if (!IsArithmetic(bin.Op) && !IsAssignment(bin.Op)) return Origin.Constant;   // comparison: yes/no
                Origin all = Origin.Constant;
                Stack<Node> pending = new Stack<Node>();       // operands whose text ends up in the result
                Stack<Node> numbers = new Stack<Node>();       // operands that are turned into numbers
                bool adds = bin.Op == "+" || bin.Op == "+=";   // only "+" can give text
                (adds ? pending : numbers).Push(bin.Left); (adds ? pending : numbers).Push(bin.Right);
                while (pending.Count + numbers.Count > 0)
                {
                    bool text = pending.Count > 0;
                    Node x = text ? pending.Pop() : numbers.Pop();
                    BinaryExpr b = x as BinaryExpr;
                    if (b != null && IsArithmetic(b.Op))
                    {
                        Stack<Node> into = text && b.Op == "+" ? pending : numbers;
                        into.Push(b.Left); into.Push(b.Right);
                    }
                    else
                    {
                        Origin o = Of(x, scope);
                        all |= text ? o : o & ~Origin.Text;
                    }
                }
                return Calculated(all) | (all & Origin.Text);
            }

            UnaryExpr un = n as UnaryExpr;
            if (un != null)
                return un.Op == "!" ? Origin.Constant : Calculated(Of(un.Arg, scope));

            UpdateExpr up = n as UpdateExpr;
            if (up != null) return Calculated(Of(up.Arg, scope));

            ConditionalExpr ce = n as ConditionalExpr;
            if (ce != null) return Of(ce.Consequent, scope) | Of(ce.Alternate, scope);

            CallExpr call = n as CallExpr;
            if (call != null) return OfCall(call, scope);

            MemberExpr mem = n as MemberExpr;
            if (mem != null && mem.Index != null)   // an element of a constant list is a constant
            {
                Origin o = Of(mem.Obj, scope);
                if ((o & Request) != 0) return o | Origin.Computed | Origin.Text;
                return ((Of(mem.Index, scope) & Request) != 0 ? o | Origin.Picked : o) | Origin.Text;
            }
            if (mem != null && mem.Prop == "length") return Calculated(Of(mem.Obj, scope));

            return Origin.Computed | Origin.Text;   // other properties and anything new
        }

        private Origin OfCall(CallExpr call, Scope scope)
        {
            // host.toLowerCase() is still just the host.
            MemberExpr me = call.Callee as MemberExpr;
            if (me != null && call.Args.Count == 0 && (me.Prop == "toLowerCase" || me.Prop == "toUpperCase"))
                return Of(me.Obj, scope);
            if (me != null && PacFunctions.IsStringMethod(me.Prop))
            {
                if (me.Prop == "test") return Origin.Constant;   // yes/no
                Origin all = Of(me.Obj, scope);   // part of a constant is a constant
                for (int i = 0; i < call.Args.Count; i++) all |= Of(call.Args[i], scope);
                if (PacFunctions.IsNumericMethod(me.Prop)) return Calculated(all);
                if (PacFunctions.IsBuildingMethod(me.Prop)) return Calculated(all) | Origin.Text;
                return ((all & Request) != 0 ? all | Origin.Computed : all) | Origin.Text;
            }

            Identifier callee = call.Callee as Identifier;
            if (callee == null || scope.Find(callee.Name) != null) return Origin.Computed | Origin.Text;   // method, or a variable

            List<Function> own;
            if (_functions.TryGetValue(callee.Name, out own))
            {
                Origin o = Origin.Constant;
                for (int i = 0; i < own.Count; i++) o |= own[i].Returns;
                return o;
            }
            switch (callee.Name)
            {
                case "dnsResolve": case "dnsResolveEx": case "myIpAddress": case "myIpAddressEx":
                    return Origin.Address | Origin.Text;
                case "getClientVersion":
                    return Origin.Text;
                case "sortIpAddressList":
                    return call.Args.Count > 0 ? Of(call.Args[0], scope) | Origin.Text : Origin.Text;
            }
            // The remaining PAC helpers answer yes/no or give a small number.
            return PacFunctions.IsKnown(callee.Name) ? Origin.Constant : Origin.Computed | Origin.Text;
        }
    }
}
