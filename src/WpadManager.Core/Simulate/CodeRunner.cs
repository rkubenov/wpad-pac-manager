using System;
using System.Collections.Generic;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Simulate
{
    // Evaluates the JavaScript subset the parser knows, for one request. No code is run by a
    // JavaScript engine. A condition that depends on something unknown (live DNS, the time) is
    // followed both ways; afterwards every variable the two ways leave different is unknown.
    // So a value reported as known is what every browser would get.
    internal sealed class CodeRunner
    {
        private const int MaxWork = 5000000;
        private const int MaxNesting = 4000;
        private const int MaxUnsureRounds = 300;   // rounds of a loop that may already have ended

        // Names to positions in the state. Function and variable names are known up front, so
        // the names are fixed and only the state differs between two ways through the code.
        public sealed class Scope
        {
            public readonly Dictionary<string, int> Names = new Dictionary<string, int>(StringComparer.Ordinal);
            public readonly Scope Parent;
            public Scope(Scope parent) { Parent = parent; }
        }

        // The return statements that may have been reached in the current call.
        private sealed class Frame
        {
            public object Value;      // null = none reached
            public object[] State;    // the variables at that point
        }

        private sealed class LoopEnd
        {
            public object[] Exit;     // the variables where the loop may have ended, null = nowhere yet
            public object[] Next;     // ... and where the next round may start
        }

        // What running one block of the file came to.
        public sealed class Outcome
        {
            public object Returned;       // null = no return reached; may be a JsUnknown
            public bool GoesOn;           // the code after it may run
            public bool MayFail;          // may throw, depending on something unknown
            public string Error;          // it throws for certain
            public string NotEvaluated;   // why the code could not be followed
        }

        private readonly Builtins _builtins;
        private readonly Scope _global = new Scope(null);
        private readonly Scope _main;
        private readonly HashSet<int> _created = new HashSet<int>();         // globals made by assigning to them
        private readonly HashSet<FunctionDecl> _unreadable = new HashSet<FunctionDecl>();
        private readonly HashSet<FunctionDecl> _hoisted = new HashSet<FunctionDecl>();
        private readonly Dictionary<RegexLit, JsRegex> _patterns = new Dictionary<RegexLit, JsRegex>();
        private object[] _state = new object[64];   // null = not there (yet)
        private int _next;
        private Scope _scope;
        private Frame _frame;
        private LoopEnd _loop;
        private bool _mayFail, _strict;
        private int _work, _nesting;

        public CodeRunner(SimInput input)
        {
            _builtins = new Builtins(input);
            _main = new Scope(_global);
            Declare(_main, "url", _builtins.Url);
            Declare(_main, "host", _builtins.Host);
        }

        // ---- blocks ----

        // Make the functions and variables of a block known, as JavaScript does before
        // anything runs.
        public void Prepare(Program code, bool topLevel)
        {
            foreach (Node n in code.Body)
            {
                FunctionDecl fd = n as FunctionDecl;
                if (fd == null) continue;
                foreach (int at in code.Unsupported)
                    if (at >= fd.Start && at < fd.End) _unreadable.Add(fd);
            }
            Hoist(code.Body, topLevel ? _global : _main);
        }

        public Outcome Run(Program code, bool topLevel)
        {
            foreach (Node n in code.Body)
            {
                if (n is FunctionDecl) continue;
                foreach (int at in code.Unsupported)
                    if (at >= n.Start && at < n.End) return Failed("it uses JavaScript this program does not know");
            }
            return Guard(topLevel ? _global : _main, delegate
            {
                foreach (Node n in code.Body) if (!Exec(n)) return false;
                return true;
            });
        }

        // Global variables keep their values from one request to the next, and we do not know
        // which requests came before. So what the code of a request may assign is unknown at its
        // start, whichever way this request goes. Call once the top-level code has run.
        public void StartRequest(Program code, bool topLevel)
        {
            Stack<KeyValuePair<Node, HashSet<string>>> pending = new Stack<KeyValuePair<Node, HashSet<string>>>();
            foreach (Node n in code.Body)
                if (!topLevel) pending.Push(new KeyValuePair<Node, HashSet<string>>(n, new HashSet<string>(_main.Names.Keys)));
                else if (n is FunctionDecl) pending.Push(new KeyValuePair<Node, HashSet<string>>(n, new HashSet<string>()));
            while (pending.Count > 0)
            {
                Node n = pending.Peek().Key;
                HashSet<string> locals = pending.Pop().Value;
                FunctionDecl fd = n as FunctionDecl;
                BinaryExpr be = n as BinaryExpr;
                UpdateExpr up = n as UpdateExpr;
                ForInStatement fi = n as ForInStatement;
                if (fd != null)
                {
                    List<string> own = new List<string>(fd.Params);
                    VariablesIn(fd.Body.Body, own);
                    foreach (Node inner in fd.Body.Body) if (inner is FunctionDecl) own.Add(((FunctionDecl)inner).Name);
                    locals = new HashSet<string>(locals);
                    locals.UnionWith(own);
                }
                Identifier target = be != null && IsAssignment(be) ? be.Left as Identifier : up != null ? up.Arg as Identifier : null;
                string name = target != null ? target.Name : fi != null ? fi.Name : null;
                if (name != null && !locals.Contains(name)) MarkChanged(name);
                foreach (Node child in Validate.Safety.Children(n)) pending.Push(new KeyValuePair<Node, HashSet<string>>(child, locals));
            }
        }

        // The same for code that cannot be read: only the names are known.
        public void MarkChanged(string name)
        {
            int at;
            if (!_global.Names.TryGetValue(name, out at))
            {
                if (!PacFunctions.IsKnown(name)) return;   // not there before it is assigned
                at = CreateGlobal(name);
            }
            if (Get(at) != null || PacFunctions.IsKnown(name)) Set(at, JsUnknown.Any);
        }

        // The condition of a rule.
        public Tri Test(Node condition, out Outcome outcome)
        {
            Tri result = Tri.Unknown;
            outcome = Guard(_main, delegate { result = Js.Truth(Eval(condition)); return true; });
            return outcome.Error == null && outcome.NotEvaluated == null ? result : Tri.Unknown;
        }

        private static Outcome Failed(string why)
        {
            Outcome o = new Outcome();
            o.GoesOn = true;
            o.NotEvaluated = why;
            return o;
        }

        private Outcome Guard(Scope scope, Func<bool> run)
        {
            object[] before = Copy();
            _scope = scope; _loop = null; _frame = new Frame();
            _mayFail = false; _nesting = 0; _work = 0;
            Outcome o = new Outcome();
            try
            {
                o.GoesOn = run();
                o.Returned = _frame.Value;
                o.MayFail = _mayFail;
                if (!o.GoesOn) _state = before;   // the rules after it are only looked at as a best guess
            }
            catch (JsError e)
            {
                // It fails, unless one of the ways through it has returned before.
                o.Returned = _frame.Value;
                if (o.Returned == null) o.Error = e.Message; else o.MayFail = true;
                _state = before;
            }
            catch (NotEvaluated e)
            {
                o = Failed(e.Message);
                _state = before;
            }
            return o;
        }

        // Code that could not be followed may have assigned these variables, and changed any array.
        public void Forget(IEnumerable<string> names, bool globalsOnly)
        {
            foreach (string name in names)
            {
                int at;
                if (globalsOnly || !_main.Names.TryGetValue(name, out at))
                    if (!_global.Names.TryGetValue(name, out at)) at = CreateGlobal(name);
                Set(at, JsUnknown.Any);
            }
            for (int i = 0; i < _state.Length; i++) if (_state[i] is JsArray) _state[i] = JsUnknown.Any;
        }

        // ---- variables ----

        private void Set(int at, object value)
        {
            if (at >= _state.Length) Array.Resize(ref _state, Math.Max(at + 1, _state.Length * 2));
            _state[at] = value;
        }

        private object Get(int at) { return at < _state.Length ? _state[at] : null; }

        private int Declare(Scope scope, string name, object value)
        {
            int at;
            if (!scope.Names.TryGetValue(name, out at))
            {
                scope.Names[name] = at = _next++;
                Set(at, value);
            }
            return at;
        }

        private int CreateGlobal(string name)
        {
            int at = _next++;
            _global.Names[name] = at;
            _created.Add(at);
            return at;
        }

        private object[] Copy()
        {
            Work(_next / 8);
            object[] copy = new object[_state.Length];
            Array.Copy(_state, copy, Math.Min(_next, _state.Length));
            return copy;
        }

        // The variables after two ways that meet again. null = that way is not possible.
        private object[] Join(object[] a, object[] b)
        {
            if (a == null) return b;
            if (b == null) return a;
            Work(_next / 8);
            object[] both = new object[Math.Max(a.Length, b.Length)];
            for (int i = 0; i < _next && i < both.Length; i++)
            {
                object x = i < a.Length ? a[i] : null, y = i < b.Length ? b[i] : null;
                if (ReferenceEquals(x, y)) both[i] = x;
                else if (x != null && y != null) both[i] = Js.Join(x, y);
                else if (!_created.Contains(i)) both[i] = x ?? y;
                else { both[i] = JsUnknown.Any; _mayFail = true; }   // may not exist
            }
            return both;
        }

        private bool SameState(object[] a, object[] b)
        {
            for (int i = 0; i < _next; i++)
                if (!Js.Same(i < a.Length ? a[i] : null, i < b.Length ? b[i] : null)) return false;
            return true;
        }

        private void Hoist(List<Node> body, Scope scope)
        {
            List<string> names = new List<string>();
            VariablesIn(body, names);
            foreach (string name in names)
                // "var isInNet;" outside the functions leaves the built-in as it is.
                Declare(scope, name, scope == _global && PacFunctions.IsKnown(name) ? (object)new JsBuiltin(name) : JsNothing.Undefined);
            foreach (Node n in body)
            {
                FunctionDecl fd = n as FunctionDecl;
                if (fd == null || fd.Name == null) continue;
                JsFunction f = new JsFunction();
                f.Declaration = fd;
                f.Scope = scope;
                Set(Declare(scope, fd.Name, f), f);
                _hoisted.Add(fd);
            }
        }

        // The variables declared by these statements, not counting functions inside them.
        private static void VariablesIn(IEnumerable<Node> nodes, List<string> names)
        {
            foreach (Node n in nodes)
            {
                VarStatement vs = n as VarStatement;
                if (vs != null) names.AddRange(vs.Names);
                IfStatement s = n as IfStatement;
                ForStatement f = n as ForStatement;
                ForInStatement fi = n as ForInStatement;
                if (n is Block) VariablesIn(((Block)n).Body, names);
                else if (s != null) VariablesIn(new Node[] { s.Then, s.Else }, names);
                else if (f != null) { VariablesIn(f.Init, names); VariablesIn(new Node[] { f.Body }, names); }
                else if (fi != null) VariablesIn(new Node[] { fi.Target, fi.Body }, names);
            }
        }

        // Where a name is stored, -1 = nowhere.
        private int Find(string name)
        {
            for (Scope s = _scope; s != null; s = s.Parent)
            {
                int at;
                if (s.Names.TryGetValue(name, out at) && Get(at) != null) return at;
            }
            return -1;
        }

        private object Lookup(string name)
        {
            switch (name)
            {
                case "true": return true;
                case "false": return false;
                case "null": return JsNothing.Null;
            }
            int at = Find(name);
            if (at >= 0) return Get(at);
            switch (name)
            {
                case "undefined": return JsNothing.Undefined;
                case "NaN": return double.NaN;
                case "Infinity": return double.PositiveInfinity;
            }
            if (PacFunctions.IsKnown(name)) return new JsBuiltin(name);
            throw new NotEvaluated("'" + name + "' is not defined in the file");
        }

        private void Assign(string name, object value)
        {
            int at = Find(name);
            if (at < 0)
            {
                if (_strict || name == "true" || name == "false" || name == "null" || name == "undefined" || name == "NaN" || name == "Infinity")
                    throw new NotEvaluated("assignment to '" + name + "'");
                if (!_global.Names.TryGetValue(name, out at)) at = CreateGlobal(name);
            }
            Set(at, value);
        }

        private void Work(int amount)
        {
            _work += amount + 1;
            if (_work > MaxWork) throw new NotEvaluated("it takes too long, or never ends");
        }

        // ---- both ways ----

        // Follow two ways through the code. Each says whether the code after it is reached.
        private bool Both(Func<bool> one, Func<bool> other)
        {
            object[] before = Copy();
            bool goesOn1 = false, goesOn2 = false;
            JsError error1 = null, error2 = null;
            int nesting = _nesting;
            try { goesOn1 = one(); }
            catch (JsError e) { error1 = e; _nesting = nesting; }
            object[] after1 = _state;
            _state = before;
            try { goesOn2 = other(); }
            catch (JsError e) { error2 = e; _nesting = nesting; }
            if (error1 != null && error2 != null) throw error1;
            if (error1 != null || error2 != null) _mayFail = true;
            if (goesOn1) _state = goesOn2 ? Join(after1, _state) : after1;
            return goesOn1 || goesOn2;
        }

        // ---- statements: false = the code after it is not reached ----

        private bool Exec(Node n)
        {
            if (n == null) return true;
            Work(0);
            if (++_nesting > MaxNesting) throw new NotEvaluated("the calls are nested too deeply");
            bool goesOn = ExecInner(n);
            _nesting--;
            return goesOn;
        }

        private bool ExecInner(Node n)
        {
            Block block = n as Block;
            if (block != null)
            {
                foreach (Node s in block.Body) if (!Exec(s)) return false;
                return true;
            }
            IfStatement choice = n as IfStatement;
            if (choice != null)
            {
                Tri t = Js.Truth(Eval(choice.Test));
                if (t == Tri.True) return Exec(choice.Then);
                if (t == Tri.False) return Exec(choice.Else);
                return Both(delegate { return Exec(choice.Then); }, delegate { return Exec(choice.Else); });
            }
            ExpressionStatement es = n as ExpressionStatement;
            if (es != null)
            {
                StringLit text = es.Expr as StringLit;
                if (text != null && text.Value == "use strict") _strict = true;
                Eval(es.Expr);
                return true;
            }
            VarStatement vs = n as VarStatement;
            if (vs != null)
            {
                for (int i = 0; i < vs.Names.Count; i++)
                    if (vs.Inits[i] != null) Assign(vs.Names[i], Eval(vs.Inits[i]));
                return true;
            }
            ReturnStatement rs = n as ReturnStatement;
            if (rs != null)
            {
                object value = rs.Argument != null ? Eval(rs.Argument) : JsNothing.Undefined;
                _frame.Value = _frame.Value == null ? value : Js.Join(_frame.Value, value);
                _frame.State = Join(_frame.State, _state);
                return false;
            }
            JumpStatement jump = n as JumpStatement;
            if (jump != null)
            {
                if (jump.IsBreak) _loop.Exit = Join(_loop.Exit, _state);
                else _loop.Next = Join(_loop.Next, _state);
                return false;
            }
            ForStatement f = n as ForStatement;
            if (f != null)
            {
                foreach (Node init in f.Init)
                    if (init is VarStatement) Exec(init); else Eval(init);
                return Loop(delegate { return f.Test == null ? Tri.True : Js.Truth(Eval(f.Test)); }, null, f.Body,
                    delegate { foreach (Node u in f.Update) Eval(u); });
            }
            ForInStatement fi = n as ForInStatement;
            if (fi != null) return ForIn(fi);
            FunctionDecl fd = n as FunctionDecl;
            if (fd != null && _hoisted.Contains(fd)) return true;
            throw new NotEvaluated("a function declared inside a block");
        }

        private bool ForIn(ForInStatement loop)
        {
            VarStatement vs = loop.Target as VarStatement;
            if (vs != null) Exec(vs);
            object over = Eval(loop.Obj);
            if (over is JsUnknown)
                return Loop(delegate { return Tri.Unknown; }, delegate { Assign(loop.Name, JsUnknown.Any); }, loop.Body, null);
            JsArray a = over as JsArray;
            string s = over as string;
            if ((a != null && a.MatchIndex >= 0) || over is JsPattern || over is JsFunction || over is JsBuiltin)
                throw new NotEvaluated("for...in over this value");
            int count = a != null ? a.Items.Length : s != null ? s.Length : 0, at = 0;
            return Loop(delegate { return at < count ? Tri.True : Tri.False; },
                delegate { Assign(loop.Name, Js.Text((double)at)); }, loop.Body, delegate { at++; });
        }

        private bool Loop(Func<Tri> test, Action enter, Node body, Action update)
        {
            LoopEnd outer = _loop, loop = new LoopEnd();
            int nesting = _nesting;
            _loop = loop;
            try
            {
                int unsure = 0;
                object[] seen = null;
                while (true)
                {
                    Work(0);
                    if (unsure > MaxUnsureRounds)
                    {
                        // It would go on forever: take all further rounds together, until one
                        // more round adds nothing new.
                        object[] all = Join(seen, Copy());
                        if (seen != null && SameState(all, seen)) break;
                        seen = all;
                        _state = all;
                        _state = Copy();
                    }
                    Tri t = test();
                    if (t != Tri.True) loop.Exit = Join(loop.Exit, t == Tri.False ? _state : Copy());
                    if (t == Tri.False) break;
                    if (t == Tri.Unknown) unsure++;
                    if (enter != null) enter();
                    loop.Next = null;
                    try { if (Exec(body)) loop.Next = Join(loop.Next, _state); }
                    catch (JsError)
                    {
                        if (loop.Next == null) throw;   // else one of the ways has gone on to the next round
                        _mayFail = true;
                        _nesting = nesting;
                    }
                    if (loop.Next == null) break;
                    _state = loop.Next;
                    if (update != null) update();
                }
            }
            catch (JsError)
            {
                if (loop.Exit == null) throw;   // else the loop may have ended before
                _mayFail = true;
                _nesting = nesting;
            }
            finally { _loop = outer; }
            if (loop.Exit == null) return false;
            _state = loop.Exit;
            return true;
        }

        // ---- expressions ----

        private object Eval(Node n)
        {
            Work(0);
            if (++_nesting > MaxNesting) throw new NotEvaluated("the calls are nested too deeply");
            object value = EvalInner(n);
            string s = value as string;
            if (s != null) Work(s.Length / 64);
            _nesting--;
            return value;
        }

        private object EvalInner(Node n)
        {
            StringLit text = n as StringLit;
            if (text != null) return text.Value;
            Identifier id = n as Identifier;
            if (id != null) return Lookup(id.Name);
            BinaryExpr be = n as BinaryExpr;
            if (be != null) return IsAssignment(be) ? EvalAssignment(be) : EvalBinary(be);
            LogicalExpr le = n as LogicalExpr;
            if (le != null) return EvalLogical(le);
            CallExpr call = n as CallExpr;
            if (call != null) return EvalCall(call);
            MemberExpr mem = n as MemberExpr;
            if (mem != null)
            {
                object v = Eval(mem.Obj);
                object index = mem.Index != null ? Eval(mem.Index) : null;
                if (!CheckOwner(v, mem.Index != null ? "[...]" : mem.Prop)) return JsUnknown.Any;
                return mem.Index != null ? Js.Element(v, index) : Js.Property(v, mem.Prop);
            }
            UnaryExpr un = n as UnaryExpr;
            if (un != null)
            {
                object v = Eval(un.Arg);
                if (un.Op == "!") return Js.Bool(Js.Not(Js.Truth(v)));
                double d;
                if (v is JsUnknown || !Js.Number(v, out d)) return JsUnknown.Any;
                return un.Op == "-" ? -d : d;
            }
            UpdateExpr up = n as UpdateExpr;
            if (up != null)
            {
                Identifier target = up.Arg as Identifier;
                if (target == null) throw new NotEvaluated("it changes a part of a value");
                object v = Lookup(target.Name);
                double d;
                if (v is JsUnknown || !Js.Number(v, out d)) { Assign(target.Name, JsUnknown.Any); return JsUnknown.Any; }
                double changed = up.Op == "++" ? d + 1 : d - 1;
                Assign(target.Name, changed);
                return up.Start < up.Arg.Start ? changed : d;
            }
            ConditionalExpr ce = n as ConditionalExpr;
            if (ce != null)
            {
                Tri t = Js.Truth(Eval(ce.Test));
                if (t != Tri.Unknown) return Eval(t == Tri.True ? ce.Consequent : ce.Alternate);
                object a = null, b = null;
                Both(delegate { a = Eval(ce.Consequent); return true; }, delegate { b = Eval(ce.Alternate); return true; });
                return a == null ? b : b == null ? a : Js.Join(a, b);
            }
            NumberLit num = n as NumberLit;
            if (num != null)
            {
                double d;
                if (!Js.ParseLiteral(num.Raw, out d)) throw new NotEvaluated("the number " + num.Raw);
                return d;
            }
            ArrayLit list = n as ArrayLit;
            if (list != null) return new JsArray(EvalAll(list.Items));
            RegexLit re = n as RegexLit;
            if (re != null)
            {
                JsPattern p = new JsPattern();
                if (!_patterns.TryGetValue(re, out p.Regex)) _patterns[re] = p.Regex = JsRegex.Compile(re.Pattern, re.Flags);
                p.Global = re.Flags.IndexOf('g') >= 0;
                return p;
            }
            throw new NotEvaluated(n.GetType().Name);
        }

        private object[] EvalAll(List<Node> nodes)
        {
            object[] values = new object[nodes.Count];
            for (int i = 0; i < values.Length; i++) values[i] = Eval(nodes[i]);
            return values;
        }

        private static bool IsAssignment(BinaryExpr be)
        {
            return be.Op == "=" || be.Op == "+=" || be.Op == "-=" || be.Op == "*=" || be.Op == "/=";
        }

        private object EvalAssignment(BinaryExpr be)
        {
            Identifier target = be.Left as Identifier;
            if (target == null) throw new NotEvaluated("it changes a part of a value");
            object old = be.Op != "=" ? Lookup(target.Name) : null;
            object value = Eval(be.Right);
            if (old != null) value = Js.Binary(be.Op.Substring(0, 1), old, value);
            Assign(target.Name, value);
            return value;
        }

        // "a + b + c ..." can be thousands of terms long, and is nested to the left.
        private object EvalBinary(BinaryExpr be)
        {
            Stack<BinaryExpr> chain = new Stack<BinaryExpr>();
            Node first = be;
            for (BinaryExpr b = be; b != null && !IsAssignment(b); b = b.Left as BinaryExpr) { chain.Push(b); first = b.Left; }
            object value = Eval(first);
            while (chain.Count > 0)
            {
                BinaryExpr b = chain.Pop();
                value = Js.Binary(b.Op, value, Eval(b.Right));
                string s = value as string;
                Work(s != null ? s.Length / 64 : 0);
            }
            return value;
        }

        // So can "a || b || c ...".
        private object EvalLogical(LogicalExpr le)
        {
            Stack<LogicalExpr> chain = new Stack<LogicalExpr>();
            Node first = le;
            for (LogicalExpr l = le; l != null; l = l.Left as LogicalExpr) { chain.Push(l); first = l.Left; }
            object value = Eval(first);
            while (chain.Count > 0)
            {
                LogicalExpr l = chain.Pop();
                bool and = l.Op == "&&";
                Tri t = Js.Truth(value);
                if (t == (and ? Tri.False : Tri.True)) continue;   // decided: the right side is not evaluated
                if (t != Tri.Unknown) { value = Eval(l.Right); continue; }
                object right = null;
                Both(delegate { right = Eval(l.Right); return true; }, delegate { return true; });
                object kept = and ? JsUnknown.Falsy : JsUnknown.Truthy;
                value = right == null ? kept : Js.Join(kept, right);
            }
            return value;
        }

        // Reading a property: false = the owner is unknown. That fails if it turns out to be null.
        private bool CheckOwner(object owner, string property)
        {
            if (owner is JsNothing)
                throw new JsError("cannot read " + property + " of " + ((JsNothing)owner).Name);
            if (!(owner is JsUnknown)) return true;
            _mayFail = true;
            return false;
        }

        private object EvalCall(CallExpr call)
        {
            MemberExpr mem = call.Callee as MemberExpr;
            if (mem != null && mem.Index == null)
            {
                object owner = Eval(mem.Obj);
                bool known = CheckOwner(owner, mem.Prop);
                object[] given = EvalAll(call.Args);
                foreach (object x in given) if (x is JsFunction) throw new NotEvaluated("a function passed to " + mem.Prop + "()");
                if (!known)
                {
                    // It may be an array, which e.g. push() changes.
                    if (!PacFunctions.IsStringMethod(mem.Prop)) throw new NotEvaluated("method " + mem.Prop + "()");
                    return JsUnknown.Any;
                }
                if (!PacFunctions.IsStringMethod(mem.Prop)) _mayFail = true;
                return Js.Method(owner, mem.Prop, given);
            }
            object callee = Eval(call.Callee);
            object[] args = EvalAll(call.Args);
            JsFunction f = callee as JsFunction;
            if (f != null) return CallFunction(f, args);
            JsBuiltin b = callee as JsBuiltin;
            if (b != null) return _builtins.Call(b.Name, args, ref _mayFail);
            if (callee is JsUnknown) throw new NotEvaluated("a call of an unknown function");
            throw new JsError("a value that is not a function is called");
        }

        private object CallFunction(JsFunction f, object[] args)
        {
            FunctionDecl fd = f.Declaration;
            if (_unreadable.Contains(fd)) throw new NotEvaluated("function " + fd.Name + "() uses JavaScript this program does not know");
            Scope callerScope = _scope;
            Frame callerFrame = _frame, frame = new Frame();
            LoopEnd callerLoop = _loop;
            int first = _next, nesting = _nesting;
            bool strict = _strict;
            Scope scope = new Scope(f.Scope);
            for (int i = 0; i < fd.Params.Count; i++)
                Set(Declare(scope, fd.Params[i], null), i < args.Length ? args[i] : JsNothing.Undefined);
            Hoist(fd.Body.Body, scope);
            bool simple = _next == first + scope.Names.Count;
            _scope = scope; _frame = frame; _loop = null;
            try
            {
                if (Exec(fd.Body))
                {
                    frame.Value = frame.Value == null ? JsNothing.Undefined : Js.Join(frame.Value, JsNothing.Undefined);
                    frame.State = Join(frame.State, _state);
                }
            }
            catch (JsError)
            {
                if (frame.Value == null) throw;   // else one of the ways through it has returned before
                _mayFail = true;
                _nesting = nesting;
            }
            finally { _scope = callerScope; _frame = callerFrame; _loop = callerLoop; _strict = strict; }
            if (frame.Value == null) throw new NotEvaluated("function " + fd.Name + "() does not end");
            _state = frame.State;

            // Its variables are gone, unless a function declared inside may still use them.
            foreach (Node n in fd.Body.Body) if (n is FunctionDecl) simple = false;
            if (simple && _next == first + scope.Names.Count)
            {
                for (int i = first; i < _next && i < _state.Length; i++) _state[i] = null;
                _next = first;
            }
            return frame.Value;
        }
    }
}
