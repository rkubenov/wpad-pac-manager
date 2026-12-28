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
    // It fails closed: what it cannot trace is Computed. A variable has the union of
    // everything ever assigned to it, regardless of order.
    internal sealed class DataFlow
    {
        [Flags]
        public enum Origin
        {
            Constant = 0,   // literals and yes/no answers
            Host = 1,       // the visited host, unchanged
            Address = 2,    // result of dnsResolve() / myIpAddress()
            Computed = 4    // anything else that depends on the request, or is not traceable
        }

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
        }

        // "value flows into a variable" / "value is returned by a function"
        private sealed class Flow
        {
            public Node Value;
            public Scope Scope;
            public Variable Into;
            public Function ReturnedBy;
            public bool Appended;   // += and friends: the result is computed from the old value
        }

        private sealed class CallSite { public CallExpr Call; public Scope Scope; }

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

        public DataFlow(Program prog, Func<Node, List<Node>> children)
        {
            Walk(prog, children, Declare);
            Walk(prog, children, Collect);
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
                if (entry && i == 0) p.Origin = Origin.Computed;
                if (entry && i == 1) p.Origin = Origin.Host;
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
                    if (vs.Inits[i] != null) AddFlow(vs.Inits[i], scope, scope.Find(vs.Names[i]), null, false);

            BinaryExpr bin = n as BinaryExpr;
            Identifier target = bin != null && IsAssignment(bin.Op) ? bin.Left as Identifier : null;
            if (target != null)
            {
                Variable v = scope.Find(target.Name);
                if (v == null) _global.Vars[target.Name] = v = new Variable();   // implicit global
                AddFlow(bin.Right, scope, v, null, bin.Op != "=");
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
            }
            return scope;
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
                    Origin o = Of(f.Value, f.Scope);
                    if (f.Appended && (o | f.Into.Origin) != Origin.Constant) o = Origin.Computed;
                    if (f.Into != null) changed |= Grow(ref f.Into.Origin, o);
                    else changed |= Grow(ref f.ReturnedBy.Returns, o);
                }
                for (int i = 0; i < _calls.Count; i++)
                {
                    CallSite c = _calls[i];
                    List<Function> targets;
                    if (!_functions.TryGetValue(((Identifier)c.Call.Callee).Name, out targets)) continue;
                    for (int a = 0; a < c.Call.Args.Count; a++)
                    {
                        Origin o = Of(c.Call.Args[a], c.Scope);
                        for (int t = 0; t < targets.Count; t++)
                            if (a < targets[t].Params.Count) changed |= Grow(ref targets[t].Params[a].Origin, o);
                    }
                }
            }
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

        // Origin of an expression's value. "a || b || ..." and "a + b + ..." are left-deep
        // trees that can be thousands of levels deep, so those are walked with a stack; all
        // other nesting is limited by the parser.
        public Origin Of(Node n, Scope scope)
        {
            if (n is StringLit || n is NumberLit) return Origin.Constant;

            Identifier id = n as Identifier;
            if (id != null)
            {
                Variable v = scope.Find(id.Name);
                if (v != null) return v.Origin;
                // A function used as a value cannot be followed any further.
                return KnownGlobals.Contains(id.Name) ? Origin.Constant : Origin.Computed;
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
                Stack<Node> pending = new Stack<Node>();
                pending.Push(bin.Left); pending.Push(bin.Right);
                while (pending.Count > 0)
                {
                    Node x = pending.Pop();
                    BinaryExpr b = x as BinaryExpr;
                    if (b != null && IsArithmetic(b.Op)) { pending.Push(b.Left); pending.Push(b.Right); }
                    else if (Of(x, scope) != Origin.Constant) return Origin.Computed;
                }
                return Origin.Constant;
            }

            UnaryExpr un = n as UnaryExpr;
            if (un != null)
                return un.Op == "!" || Of(un.Arg, scope) == Origin.Constant ? Origin.Constant : Origin.Computed;

            ConditionalExpr ce = n as ConditionalExpr;
            if (ce != null) return Of(ce.Consequent, scope) | Of(ce.Alternate, scope);

            CallExpr call = n as CallExpr;
            if (call != null) return OfCall(call, scope);

            return Origin.Computed;   // property access and anything new
        }

        private Origin OfCall(CallExpr call, Scope scope)
        {
            // host.toLowerCase() is still just the host.
            MemberExpr me = call.Callee as MemberExpr;
            if (me != null && call.Args.Count == 0 && (me.Prop == "toLowerCase" || me.Prop == "toUpperCase"))
                return Of(me.Obj, scope);
            if (me != null && PacFunctions.IsStringMethod(me.Prop))
            {
                Origin all = Of(me.Obj, scope);   // part of a constant is a constant
                for (int i = 0; i < call.Args.Count; i++) all |= Of(call.Args[i], scope);
                return all == Origin.Constant ? Origin.Constant : Origin.Computed;
            }

            Identifier callee = call.Callee as Identifier;
            if (callee == null || scope.Find(callee.Name) != null) return Origin.Computed;   // method, or a variable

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
                    return Origin.Address;
                case "sortIpAddressList":
                    return call.Args.Count > 0 ? Of(call.Args[0], scope) : Origin.Constant;
            }
            // The remaining PAC helpers answer yes/no or give a small number.
            return PacFunctions.IsKnown(callee.Name) ? Origin.Constant : Origin.Computed;
        }
    }
}
