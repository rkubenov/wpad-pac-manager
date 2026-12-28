using System;
using System.Collections.Generic;
using System.Threading;
using WpadManager.Core.Analyze;
using WpadManager.Core.Generator;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;

namespace WpadManager.Core.Simulate
{
    // Three-valued result of evaluating a condition against a concrete request.
    //   True/False  = we can decide it from the input
    //   Unknown     = needs runtime info we don't have (live DNS, or time predicates
    //                 with no clock supplied) — reported, never guessed
    public enum Tri { False, True, Unknown }

    // What we know about the request being simulated.
    public class SimInput
    {
        public string Url;
        public string Host;
        public string HostIp;     // optional pre-resolved IPv4 for isInNet; null = derive/unknown
        public string MyIp;       // optional client IP for isInNet(myIpAddress(), ...); null = unknown
        public DateTime? Now;      // optional clock for weekdayRange; null = time predicates Unknown
        public bool AssumeResolvable;  // treat isResolvable(name) as true; default: needs live DNS => Unknown

        public SimInput() { }
        public SimInput(string url, string host) { Url = url; Host = host; }
    }

    public class SimStep
    {
        public int Order;       // -1 = code of the file that is not a rule
        public string RuleId;
        public Tri Result;
        public bool Failed;     // the code throws here, so Result says nothing
        public string Reason;
        public string Term;     // the part of the rule's condition that matched, when it has several

        // What the trace shows: the step, padded so that the results line up, and its result.
        public string Label()
        {
            return (Order >= 0 ? "rule " + Order : "code").PadRight(8) + "[" + (Failed ? "Error" : Result.ToString()) + "]";
        }
    }

    public class SimResult
    {
        public Rule Matched;                 // the first rule that fired
        public int CodeLine;                 // > 0: the action was returned by preserved code on this line
        public List<ProxyEntry> Action;      // the action that would be returned
        public bool UsedDefault;
        public string Error;                 // the file fails in the browser: there is no action
        public bool HasIndeterminateBeforeMatch; // an earlier rule or code could decide at runtime
        public List<SimStep> Trace = new List<SimStep>();

        public string ActionString()
        {
            return Model.ActionText.Format(Action);
        }
    }

    // Deterministic, dependency-free PAC evaluation. Walks the rules and the preserved code
    // between them in the order they are written to the file, evaluates each for this request
    // (see CodeRunner) and returns the first definite result, plus a trace that explains why
    // the others were skipped. No JavaScript engine is involved.
    public static class Simulator
    {
        private const int StackSize = 32 * 1024 * 1024;   // nested code is evaluated recursively

        public static SimResult Run(RuleSet rs, SimInput input)
        {
            if (rs == null)
            {
                SimResult none = new SimResult();
                none.Action = new List<ProxyEntry>();
                none.UsedDefault = true;
                return none;
            }
            Walk walk = new Walk(rs, input);
            Exception failure = null;
            Thread thread = new Thread(delegate()
            {
                try { walk.Go(); }
                catch (Exception e) { failure = e; }
            }, StackSize);
            thread.Start();
            thread.Join();
            return failure == null ? walk.Result : walk.GiveUp(failure.Message);
        }

        private sealed class Walk
        {
            public readonly SimResult Result = new SimResult();
            private readonly RuleSet _rs;
            private readonly CodeRunner _code;
            private readonly Dictionary<UnparsedBlock, Program> _parsed = new Dictionary<UnparsedBlock, Program>();
            // What the functions of the file assign: a call that cannot be followed may do it.
            private readonly HashSet<string> _byFunctions = new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> _byInnerFunctions = new HashSet<string>(StringComparer.Ordinal);

            public Walk(RuleSet rs, SimInput input) { _rs = rs; _code = new CodeRunner(input); }

            public void Go()
            {
                if (_rs.Rules.Count == 0 && _rs.Unparsed.Count == 1 && _rs.Unparsed[0].Reason == "No FindProxyForURL function")
                {
                    Note(null, Tri.Unknown, "the file has no FindProxyForURL function; not evaluated");
                    UseDefault();
                    return;
                }
                Prepare(true);
                Prepare(false);
                foreach (UnparsedBlock ub in _rs.Unparsed)
                    if (IsTopLevel(ub) && RunBlock(ub, true)) return;
                foreach (KeyValuePair<UnparsedBlock, Program> code in _parsed)
                {
                    bool topLevel = IsTopLevel(code.Key);
                    if (code.Value != null) _code.StartRequest(code.Value, topLevel);
                    if (code.Value == null || code.Value.Unsupported.Count > 0)
                        foreach (string name in Assignments.NamesIn(code.Key)) _code.MarkChanged(name);
                }

                HashSet<string> ruleIds = new HashSet<string>();
                foreach (Rule r in _rs.Rules) if (r.Id != null) ruleIds.Add(r.Id);
                foreach (Rule r in _rs.Rules)
                {
                    foreach (UnparsedBlock ub in _rs.Unparsed)
                        if (r.Id != null && ub.BeforeRuleId == r.Id && Assignments.RunsBetweenRules(ub) && RunBlock(ub, false)) return;
                    if (RunRule(r)) return;
                }
                foreach (UnparsedBlock ub in _rs.Unparsed)
                    if ((ub.BeforeRuleId == null || !ruleIds.Contains(ub.BeforeRuleId)) &&
                        Assignments.RunsBetweenRules(ub) && RunBlock(ub, false)) return;
                UseDefault();
            }

            // A mistake in this program, not in the file: say so instead of giving an answer.
            public SimResult GiveUp(string why)
            {
                Note(null, Tri.Unknown, "the simulation failed: " + why);
                UseDefault();
                return Result;
            }

            private void UseDefault()
            {
                Result.UsedDefault = true;
                Result.Action = _rs.DefaultAction;
            }

            private static bool IsTopLevel(UnparsedBlock ub)
            {
                return ub.Reason != null && ub.Reason.StartsWith("Top-level", StringComparison.Ordinal);
            }

            // Functions and variables exist before anything runs, wherever they are declared.
            private void Prepare(bool topLevel)
            {
                foreach (UnparsedBlock ub in _rs.Unparsed)
                {
                    if (ub.RawText == null || IsTopLevel(ub) != topLevel) continue;
                    Program p = Parse(ub.RawText);
                    _parsed[ub] = p;
                    if (p == null) continue;
                    _code.Prepare(p, topLevel);
                    foreach (Node n in p.Body)
                        if (n is FunctionDecl) (topLevel ? _byFunctions : _byInnerFunctions).UnionWith(Assignments.NamesIn(ub));
                }
            }

            private static Program Parse(string code)
            {
                try { return JsParser.ParseSource(code); }
                catch (ParseError) { return null; }
                catch (LexError) { return null; }
            }

            // true = this decides the request
            private bool RunBlock(UnparsedBlock ub, bool topLevel)
            {
                if (ub.RawText == null) return false;
                CodeRunner.Outcome o;
                Program p = _parsed[ub];
                if (p != null) o = _code.Run(p, topLevel);
                else { o = new CodeRunner.Outcome(); o.GoesOn = true; o.NotEvaluated = "it cannot be read"; }

                string who = "code on line " + ub.SourceLineStart;
                if (o.NotEvaluated != null || (topLevel && o.Returned != null))
                {
                    _code.Forget(Assignments.NamesIn(ub), topLevel);
                    ForgetFunctions();
                    Note(null, Tri.Unknown, who + " is not evaluated: " + (o.NotEvaluated ?? "return outside a function"));
                    return false;
                }
                if (o.Error != null) return Fail(null, who, o.Error);
                if (o.Returned == null)
                {
                    if (o.MayFail) Note(null, Tri.Unknown, who + " may fail (depends on live DNS or the client IP)");
                    else if (ub.RawText.IndexOf("return", StringComparison.Ordinal) >= 0 && !(p.Body.Count == 1 && p.Body[0] is FunctionDecl))
                        Note(null, Tri.False, who + " did not return");
                    return false;
                }
                string action = o.Returned as string;
                if (o.GoesOn || o.Returned is JsUnknown)
                {
                    Note(null, Tri.Unknown, who + (o.GoesOn ? " may return" + (action != null ? " \"" + action + "\"" : "")
                        : " returns a value that is not known") + " (depends on live DNS, time or the client IP)");
                    return false;
                }
                if (action == null) return Fail(null, who, "FindProxyForURL does not return text");
                if (o.MayFail) Result.HasIndeterminateBeforeMatch = true;
                Note(null, Tri.True, who + " returned" + (o.MayFail ? ", but may fail (depends on live DNS or the client IP)" : ""));
                Result.CodeLine = ub.SourceLineStart;
                Result.Action = Model.ActionText.Parse(action);
                return true;
            }

            private bool RunRule(Rule r)
            {
                if (!r.Enabled) { Note(r, Tri.False, "disabled; skipped"); return false; }
                Program p = Parse(PacGenerator.GenCondition(r.Condition));
                ExpressionStatement test = p != null && p.Body.Count == 1 ? p.Body[0] as ExpressionStatement : null;
                if (test == null)
                {
                    Note(r, Tri.Unknown, "the condition cannot be read");
                    return false;
                }
                CodeRunner.Outcome o;
                Tri t = _code.Test(test.Expr, out o);
                if (o.Error != null) return Fail(r, "the condition", o.Error);
                if (o.NotEvaluated != null) ForgetFunctions();
                if (o.MayFail) Result.HasIndeterminateBeforeMatch = true;
                if (t == Tri.True)
                {
                    Note(r, t, "matched");
                    Result.Trace[Result.Trace.Count - 1].Term = MatchingTerm(r.Condition);
                    Result.Matched = r;
                    Result.Action = r.Action;
                    return true;
                }
                Note(r, t, o.NotEvaluated != null ? "indeterminate: " + o.NotEvaluated
                    : t == Tri.Unknown ? "indeterminate (depends on live DNS, time or the client IP); could match at runtime"
                    : o.MayFail ? "condition false, but may fail (depends on live DNS or the client IP)" : "condition false");
                return false;
            }

            // The first part of "a || b || c" that is true. The rule has decided the request by
            // now, so evaluating the parts again cannot change the answer.
            private string MatchingTerm(Condition c)
            {
                if (c.Kind != ConditionKind.Composite || c.Op != CompositeOp.Or || c.Negate || c.Children == null) return null;
                foreach (Condition child in c.Children)
                {
                    string text = PacGenerator.GenCondition(child);
                    Program p = Parse(text);
                    ExpressionStatement test = p != null && p.Body.Count == 1 ? p.Body[0] as ExpressionStatement : null;
                    CodeRunner.Outcome o;
                    if (test != null && _code.Test(test.Expr, out o) == Tri.True) return text;
                }
                return null;
            }

            private void ForgetFunctions()
            {
                _code.Forget(_byFunctions, true);
                _code.Forget(_byInnerFunctions, false);
            }

            // The code throws: the browser gets no answer from the file.
            private bool Fail(Rule r, string who, string why)
            {
                Result.Error = who + " fails: " + why;
                Note(r, Tri.False, Result.Error);
                Result.Trace[Result.Trace.Count - 1].Failed = true;
                Result.Action = new List<ProxyEntry>();
                return true;
            }

            private void Note(Rule r, Tri result, string reason)
            {
                SimStep step = new SimStep();
                step.Order = r != null ? r.Order : -1;
                step.RuleId = r != null ? r.Id : null;
                step.Result = result;
                step.Reason = reason;
                Result.Trace.Add(step);
                if (result == Tri.Unknown) Result.HasIndeterminateBeforeMatch = true;
            }
        }
    }
}
