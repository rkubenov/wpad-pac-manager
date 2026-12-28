using System;
using System.Collections.Generic;
using WpadManager.Core.Model;
using WpadManager.Core.Parser;
using WpadManager.Core.Generator;
using WpadManager.Core.Json;
using WpadManager.Core.Validate;
using WpadManager.Core.Analyze;
using WpadManager.Core.Simulate;
using WpadManager.Core.Storage;
using WpadManager.Core.Resolve;

namespace WpadManager.Tests
{
    public static class T
    {
        static int total = 0;
        static int fails = 0;

        static void Check(bool cond, string name)
        {
            total++;
            if (cond) { Console.WriteLine("  PASS " + name); }
            else { fails++; Console.WriteLine("  FAIL " + name); }
        }

        static void Eq(object expected, object actual, string name)
        {
            Check(object.Equals(expected, actual), name + " [exp=" + expected + " got=" + actual + "]");
        }

        public static int Main()
        {
            Console.WriteLine("== Parser / Recognizer ==");
            ParseAndRecognize();
            Console.WriteLine("== Round-trip ==");
            RoundTrip();
            Console.WriteLine("== Round-trip fidelity ==");
            RoundTripFidelity();
            Console.WriteLine("== Edge cases ==");
            EdgeCases();
            Console.WriteLine("== JSON ==");
            JsonRoundTrip();
            Console.WriteLine("== Validation ==");
            Validation();
            Console.WriteLine("== Safety ==");
            SafetyChecks();
            Console.WriteLine("== Security hardening ==");
            SecurityHardeningChecks();
            Console.WriteLine("== Parameter names ==");
            ParamNameChecks();
            Console.WriteLine("== Data flow ==");
            DataFlowChecks();
            Console.WriteLine("== Line diff ==");
            LineDiffChecks();
            Console.WriteLine("== Meaning preserved on save ==");
            MeaningChecks();
            Console.WriteLine("== Proxy addresses ==");
            ProxyAddressChecks();
            Console.WriteLine("== String methods ==");
            StringMethodChecks();
            Console.WriteLine("== Regexes, arrays, loops ==");
            LoopChecks();
            Console.WriteLine("== Simulated code ==");
            SimulatedCodeChecks();
            Console.WriteLine("== Condition as a list ==");
            ConditionListChecks();
            Console.WriteLine("== Write gate ==");
            GateChecks();
            Console.WriteLine("== Allowed domains and proxies ==");
            AllowedChecks();
            Console.WriteLine("== Parser limits ==");
            ParserLimitChecks();
            Console.WriteLine("== Files: encoding / atomic write / history recovery ==");
            FileChecks();
            Console.WriteLine("== Shadowing ==");
            ShadowingChecks();
            Console.WriteLine("== Simulator ==");
            SimulatorChecks();
            Console.WriteLine("== Analysis accuracy ==");
            AnalysisAccuracyChecks();
            Console.WriteLine("== Storage ==");
            StorageChecks();
            Console.WriteLine("== Duplicate guard / DNS names ==");
            DuplicateAndDnsChecks();
            Console.WriteLine("== Line -> rule mapping ==");
            LineMapChecks();
            Console.WriteLine("== Workspace / multi-file ==");
            WorkspaceChecks();

            Console.WriteLine();
            Console.WriteLine("TOTAL " + total + ", FAILED " + fails);
            return fails == 0 ? 0 : 1;
        }

        static void ParseAndRecognize()
        {
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  // direct for internal\n" +
                "  if (isPlainHostName(host)) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".example.com\") || dnsDomainIs(host, \".test.com\")) return \"PROXY p1:8080; DIRECT\";\n" +
                "  if (shExpMatch(url, \"http://ads.*/*\")) return \"PROXY block:1\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            PacImportResult res = PacImporter.Import(pac);
            Check(res.Ok, "import ok");
            Eq(3, res.RuleSet.Rules.Count, "rule count");

            Rule r0 = res.RuleSet.Rules[0];
            Eq("isPlainHostName", r0.Condition.Fn, "r0 fn");
            Eq("host", r0.Condition.Subject, "r0 subject");
            Eq("direct for internal", r0.Comment, "r0 comment preserved");

            Rule r1 = res.RuleSet.Rules[1];
            Eq(ConditionKind.Composite, r1.Condition.Kind, "r1 composite");
            Eq(CompositeOp.Or, r1.Condition.Op, "r1 OR");
            Eq(2, r1.Condition.Children.Count, "r1 children");
            Eq(2, r1.Action.Count, "r1 action chain length");
            Eq(ProxyKind.Proxy, r1.Action[0].Kind, "r1 action0 proxy");
            Eq(8080, r1.Action[0].Port, "r1 action0 port");
            Eq(ProxyKind.Direct, r1.Action[1].Kind, "r1 action1 direct");

            Rule r2 = res.RuleSet.Rules[2];
            Eq("shExpMatch", r2.Condition.Fn, "r2 fn");
            Eq("url", r2.Condition.Subject, "r2 subject url");

            Eq(1, res.RuleSet.DefaultAction.Count, "default action count");
            Eq(ProxyKind.Direct, res.RuleSet.DefaultAction[0].Kind, "default DIRECT");

            // generated condition text for the OR rule
            string gen = PacGenerator.GenCondition(r1.Condition);
            Eq("dnsDomainIs(host, \".example.com\") || dnsDomainIs(host, \".test.com\")", gen, "r1 gen condition");
        }

        static void RoundTrip()
        {
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  if (!shExpMatch(url, \"*.local\")) return \"PROXY p:1\";\n" +
                "  if (isInNet(host, \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  return \"PROXY edge:8080; DIRECT\";\n" +
                "}\n";
            PacImportResult res = PacImporter.Import(pac);
            Check(res.Ok, "rt import ok");
            Eq(2, res.RuleSet.Rules.Count, "rt rule count");
            Check(res.RuleSet.Rules[0].Condition.Negate, "rt negation captured");

            string outPac = PacGenerator.Generate(res.RuleSet);
            PacImportResult res2 = PacImporter.Import(outPac);
            Check(res2.Ok, "rt re-import ok");
            Eq(res.RuleSet.Rules.Count, res2.RuleSet.Rules.Count, "rt stable rule count");
            Check(res2.RuleSet.Rules[0].Condition.Negate, "rt negation survives round-trip");
            Eq("10.0.0.0", res2.RuleSet.Rules[1].Condition.Args[0], "rt isInNet arg survives");

            // disabled rule round-trips as a commented (inert) line — and comes back as a
            // disabled rule when the file is opened again
            res.RuleSet.Rules[1].Enabled = false;
            string outPac2 = PacGenerator.Generate(res.RuleSet);
            Check(outPac2.Contains("[disabled]"), "disabled rule commented");
            Check(Safety.Analyze(outPac2).Findings.Count == 0, "disabled rule is inert text for the browser");
            PacImportResult res3 = PacImporter.Import(outPac2);
            Eq(2, res3.RuleSet.Rules.Count, "disabled rule is back after round-trip");
            Check(res3.RuleSet.Rules[0].Enabled && !res3.RuleSet.Rules[1].Enabled, "disabled rule stays disabled");
            Eq("10.0.0.0", res3.RuleSet.Rules[1].Condition.Args[0], "disabled rule keeps its condition");
        }

        // Opening a saved file again must give back what was saved: disabled rules, every
        // comment, and statements the recognizer does not model — in their original place.
        static void RoundTripFidelity()
        {
            string pac =
                "// Corporate PAC\n" +
                "// owner: network team\n" +
                "function helper(h) { return isPlainHostName(h); }\n" +
                "\n" +
                "function FindProxyForURL(url, host) {\n" +
                "    // --- internal ---\n" +
                "\n" +
                "    // plain names\n" +
                "    // go direct\n" +
                "    if (isPlainHostName(host)) return \"DIRECT\";   // fast path\n" +
                "    if (dnsDomainIs(host, \".a.example.com\") ||   // team A\n" +
                "        dnsDomainIs(host, \".b.example.com\"))     // team B\n" +
                "        return \"PROXY p.example.com:3128\";\n" +
                "    // odd one out\n" +
                "    if (host == \"legacy\") return \"PROXY old.example.com:8080\";\n" +
                "    // [disabled] if (dnsDomainIs(host, \".c.example.com\")) return \"DIRECT\";\n" +
                "    if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" +
                "    // everyone else\n" +
                "    return \"PROXY main.example.com:3128\";\n" +
                "    if (isPlainHostName(host)) return \"PROXY never.example.com:1\";\n" +
                "}\n";

            RuleSet rs = Imported(pac);
            Eq(4, rs.Rules.Count, "fidelity: 3 rules + 1 disabled");
            Eq("--- internal ---\nplain names\ngo direct\nfast path", rs.Rules[0].Comment, "fidelity: all comments of rule 0");
            Eq("team A\nteam B", rs.Rules[1].Comment, "fidelity: comments inside a multi-line condition");
            Check(!rs.Rules[2].Enabled && rs.Rules[2].Condition.Args[0] == ".c.example.com", "fidelity: disabled rule recognized");
            Check(rs.Rules[3].Comment == null, "fidelity: a [disabled] line is not the next rule's comment");
            Eq("Corporate PAC\nowner: network team", rs.HeaderComment, "fidelity: file header comment");
            Eq("everyone else", rs.DefaultComment, "fidelity: comment on the default return");

            string gen = PacGenerator.Generate(rs);
            int ruleA = gen.IndexOf(".b.example.com");
            int odd = gen.IndexOf("host == \"legacy\"");
            int ruleExample = gen.IndexOf("dnsDomainIs(host, \".example.com\")");
            int defaultReturn = gen.IndexOf("return \"PROXY main.example.com:3128\"");
            int unreachable = gen.IndexOf("never.example.com");
            Check(ruleA < odd && odd < ruleExample, "fidelity: unrecognized statement keeps its place between rules");
            Check(defaultReturn < unreachable, "fidelity: unreachable code stays after the default return");
            Check(gen.Contains("// odd one out"), "fidelity: comment of an unrecognized statement kept");

            // The simulator evaluates the preserved statement too: it does not return here.
            SimResult sim = Simulator.Run(rs, new SimInput("http://www.example.com/", "www.example.com"));
            Check(sim.Matched != null && sim.Matched.Order == 3 && !sim.HasIndeterminateBeforeMatch,
                "fidelity: simulator evaluates preserved code before the match");

            // Saving again changes nothing (apart from the timestamp line).
            string again = PacGenerator.Generate(Imported(gen));
            Eq(StripTimestamp(gen), StripTimestamp(again), "fidelity: generate(import(generated)) is stable");

            // Deleting the rule an unrecognized statement was anchored to keeps it in place
            // relative to its neighbours.
            RuleSet del = Imported(pac);
            del.RemoveRuleAt(2);   // the disabled rule right after "odd one out"
            string delGen = PacGenerator.Generate(del);
            Check(delGen.IndexOf("host == \"legacy\"") < delGen.IndexOf("dnsDomainIs(host, \".example.com\")"),
                "fidelity: deleting a neighbour keeps the statement's place");
        }

        static string StripTimestamp(string pac)
        {
            string[] lines = pac.Split('\n');
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Length; i++)
                if (!lines[i].StartsWith("// Generated:")) sb.Append(lines[i]).Append('\n');
            return sb.ToString();
        }

        static void EdgeCases()
        {
            PacImportResult empty = PacImporter.Import("");
            Check(empty.Ok, "empty import does not crash");
            Eq(0, empty.RuleSet.Rules.Count, "empty has no rules");
            Check(empty.RuleSet.Unparsed.Count >= 1, "empty kept as unparsed");

            // unknown / non-predicate condition -> unparsed, not lost
            string weird =
                "function FindProxyForURL(url, host) {\n" +
                "  if (host == \"srv\") return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".ok.com\")) return \"PROXY p:1\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            PacImportResult w = PacImporter.Import(weird);
            Check(w.Ok, "weird import ok");
            Eq(1, w.RuleSet.Rules.Count, "only the recognizable rule mapped");
            Check(w.RuleSet.Unparsed.Count >= 1, "weird condition kept as unparsed");

            // hard syntax error reported, not silently swallowed
            PacImportResult bad = PacImporter.Import("function FindProxyForURL(url, host) { if (");
            Check(!bad.Ok, "syntax error flagged");
            Check(bad.SyntaxErrorLine >= 1, "syntax error has line");

            // typo in function name still maps (validator will flag it later)
            string typo =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainls(host, \".x.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            PacImportResult tp = PacImporter.Import(typo);
            Eq(1, tp.RuleSet.Rules.Count, "typo'd fn still recognized structurally");
            Eq("dnsDomainls", tp.RuleSet.Rules[0].Condition.Fn, "typo fn name preserved");

            // Nested-call subject: isInNet(myIpAddress(), ...) must be recognized (real WPAD idiom).
            string myip =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            PacImportResult mi = PacImporter.Import(myip);
            Eq(1, mi.RuleSet.Rules.Count, "isInNet(myIpAddress()) recognized as a rule");
            Eq("myIpAddress()", mi.RuleSet.Rules[0].Condition.Subject, "myIpAddress() subject captured");
            Eq("10.0.0.0", mi.RuleSet.Rules[0].Condition.Args[0], "isInNet net arg captured");
            string regen = PacGenerator.Generate(mi.RuleSet);
            Check(regen.Contains("isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")"),
                "myIpAddress() condition round-trips");

            // Simulator: matches on client IP when supplied, indeterminate otherwise.
            SimInput inClient = new SimInput("http://x/", "x");
            inClient.MyIp = "10.5.5.5";
            SimResult srC = Simulator.Run(mi.RuleSet, inClient);
            Check(srC.Matched != null && srC.Matched.Order == 0, "myIpAddress matches client subnet");
            SimResult srU = Simulator.Run(mi.RuleSet, new SimInput("http://x/", "x"));
            Check(srU.UsedDefault, "no client IP => indeterminate => default");
        }

        static void JsonRoundTrip()
        {
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"PROXY p1:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            RuleSet rs = PacImporter.Import(pac).RuleSet;
            string json = Json.Stringify(rs);
            Check(json.Contains("dnsDomainIs"), "json contains fn");
            Check(json.Contains("\"Kind\""), "json has enum-bearing field");
            RuleSet rs2 = Json.Deserialize<RuleSet>(json);
            Eq(rs.Rules.Count, rs2.Rules.Count, "json rule count");
            Eq("dnsDomainIs", rs2.Rules[0].Condition.Fn, "json fn survives");
            Eq(ProxyKind.Proxy, rs2.Rules[0].Action[0].Kind, "json enum survives as Proxy");
            Eq(8080, rs2.Rules[0].Action[0].Port, "json port survives");
        }

        // ---- Validation helpers ----

        static bool Has(Report rep, string code)
        {
            for (int i = 0; i < rep.Findings.Count; i++)
                if (rep.Findings[i].Code == code) return true;
            return false;
        }

        static Finding First(Report rep, string code)
        {
            for (int i = 0; i < rep.Findings.Count; i++)
                if (rep.Findings[i].Code == code) return rep.Findings[i];
            return null;
        }

        static RuleSet Imported(string pac) { return PacImporter.Import(pac).RuleSet; }

        static void Validation()
        {
            // A clean, well-formed PAC produces no Error/Critical findings.
            string clean =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isPlainHostName(host)) return \"DIRECT\";\n" +
                "  if (isInNet(host, \"10.0.0.0\", \"255.255.0.0\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".corp.com\")) return \"PROXY edge:8080; DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report cr = Validator.Validate(Imported(clean));
            Check(!cr.HasErrors, "clean ruleset has no errors");
            Eq(0, cr.Count(Severity.Critical), "clean ruleset no critical");

            // Unknown function => Error + "did you mean" suggestion.
            string typo =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainls(host, \".x.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report tr = Validator.Validate(Imported(typo));
            Check(Has(tr, "FN_UNKNOWN"), "unknown function flagged");
            Finding fu = First(tr, "FN_UNKNOWN");
            Check(fu != null && fu.Message.Contains("dnsDomainIs"), "suggests nearest function");

            // Wrong argument count: dnsDomainIs needs one literal domain.
            string args =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host)) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Validator.Validate(Imported(args)), "FN_ARGS"), "wrong arg count flagged");

            // Non-predicate function used as a condition.
            string nonpred =
                "function FindProxyForURL(url, host) {\n" +
                "  if (myIpAddress()) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Validator.Validate(Imported(nonpred)), "FN_NOT_PREDICATE"), "non-predicate flagged");

            // Bad isInNet IP and non-contiguous mask.
            string badnet =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isInNet(host, \"10.0.0.999\", \"255.0.1.0\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report nr = Validator.Validate(Imported(badnet));
            Check(Has(nr, "NET_BAD_IP"), "invalid network IP flagged");
            Check(Has(nr, "NET_MASK_NONCONTIG"), "non-contiguous mask flagged");

            // Action port out of range.
            string badport =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"PROXY p:99999\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Validator.Validate(Imported(badport)), "ACT_BAD_PORT"), "out-of-range port flagged");

            // Unreachable-after-return surfaces from the recognizer's unparsed block.
            string unreach =
                "function FindProxyForURL(url, host) {\n" +
                "  return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"PROXY p:8080\";\n" +
                "}\n";
            Check(Has(Validator.Validate(Imported(unreach)), "UNPARSED"), "unreachable code surfaced");
        }

        static void SafetyChecks()
        {
            // Clean PAC: no critical security findings.
            string clean =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".corp.com\")) return \"DIRECT\";\n" +
                "  return \"PROXY edge:8080; DIRECT\";\n" +
                "}\n";
            Report sc = Safety.Analyze(clean);
            Eq(0, sc.Count(Severity.Critical), "clean PAC has no critical security findings");

            // eval() is forbidden.
            string ev =
                "function FindProxyForURL(url, host) {\n" +
                "  if (eval(\"isPlainHostName(host)\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report er = Safety.Analyze(ev);
            Check(Has(er, "SEC_DANGEROUS_CALL"), "eval flagged as dangerous");
            Check(er.HasErrors, "dangerous call is an error-level finding");

            // Host-object access (document.*) is forbidden.
            string doc =
                "function FindProxyForURL(url, host) {\n" +
                "  var c = document.cookie;\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Safety.Analyze(doc), "SEC_HOST_ACCESS"), "document access flagged");

            // A non-whitelisted, non-local call is a warning (typo'd helper).
            string typo =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainls(host, \".x.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Safety.Analyze(typo), "SEC_UNKNOWN_CALL"), "unknown helper call flagged");
        }

        // Regression tests for the 2026-09 security review: places where the parser saw a
        // different program than a browser would run (so code slipped past the Safety pass),
        // and stored text that could break out of a comment or string when regenerated.
        static void SecurityHardeningChecks()
        {
            string head = "function FindProxyForURL(url, host) {\n";
            string tail = "  return \"DIRECT\";\n}\n";

            // Code inside a computed member index is part of the AST and gets vetted.
            Report idx = Safety.Analyze("var x = host[eval(\"1\")];\n" + head + tail);
            Check(Has(idx, "SEC_DANGEROUS_CALL") && idx.HasErrors, "eval inside [ ] is flagged");

            // Overriding a PAC built-in, or aliasing a dangerous global, is flagged.
            Report ovr = Safety.Analyze("dnsResolve = eval;\n" + head + "  dnsResolve(\"1\");\n" + tail);
            Check(Has(ovr, "SEC_BUILTIN_OVERRIDE") && ovr.HasErrors, "assigning to a PAC built-in is flagged");
            Check(Has(ovr, "SEC_DANGEROUS_REF"), "bare reference to eval is flagged");
            Check(Has(Safety.Analyze("function dnsDomainIs(h, d) { return true; }\n" + head + tail),
                "SEC_BUILTIN_OVERRIDE"), "redefining a PAC built-in function is flagged");
            Check(Has(Safety.Analyze("var isInNet = 1;\n" + head + tail), "SEC_BUILTIN_OVERRIDE"),
                "var shadowing a PAC built-in is flagged");

            // Prototype-chain escapes and `this`.
            Check(Has(Safety.Analyze(head + "  var f = host[\"constructor\"];\n" + tail), "SEC_PROTO_ACCESS"),
                "['constructor'] access is flagged");
            Check(Has(Safety.Analyze(head + "  var f = url.constructor;\n" + tail), "SEC_PROTO_ACCESS"),
                ".constructor access is flagged");
            Check(Safety.Analyze(head + "  this.x = 1;\n" + tail).HasErrors, "access through `this` is an error");

            // JS keywords the subset parser does not model cannot be vetted.
            Report kw = Safety.Analyze(head + "  while (true) { }\n" + tail);
            Check(Has(kw, "SEC_UNSUPPORTED") && kw.HasErrors, "unsupported keyword (while) is an error");

            // CR, U+2028 and U+2029 end a // comment in JavaScript, so what follows is code.
            Check(Has(Safety.Analyze(head + "  // note\reval(\"1\");\n" + tail), "SEC_DANGEROUS_CALL"),
                "code after CR in a // comment is vetted");
            Check(Has(Safety.Analyze(head + "  // note\u2028eval(\"1\");\n" + tail), "SEC_DANGEROUS_CALL"),
                "code after U+2028 in a // comment is vetted");
            Check(Has(Safety.Analyze(head + "  // note\u2029eval(\"1\");\n" + tail), "SEC_DANGEROUS_CALL"),
                "code after U+2029 in a // comment is vetted");
            RuleSet crlf = Imported(head.Replace("\n", "\r\n") +
                "  // note\r\n  if (isPlainHostName(host)) return \"DIRECT\";\r\n" + tail.Replace("\n", "\r\n"));
            Check(crlf.Rules.Count == 1 && crlf.Rules[0].Comment == "note", "CRLF comment still attaches to its rule");

            // A DNS lookup of a computed name can leak every visited host to an outside resolver.
            Report exf = Safety.Analyze(head + "  if (isResolvable(host + \".x.example.net\")) return \"DIRECT\";\n" + tail);
            Check(Has(exf, "SEC_DNS_COMPUTED") && exf.HasErrors, "DNS lookup of a computed name is an error");
            Check(Has(exf, "SEC_NAME_BUILD"), "building a name from host is flagged");
            Report okDns = Safety.Analyze(head +
                "  if (isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  if (isInNet(dnsResolve(host), \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  if (isResolvable(host)) return \"DIRECT\";\n" + tail);
            Eq(0, okDns.Findings.Count, "ordinary DNS helpers produce no findings");

            // String escapes decode like JavaScript; raw line breaks in strings are errors.
            RuleSet hx = Imported(head + "  if (dnsDomainIs(host, \"\\x2eexample.com\")) return \"DIRECT\";\n" + tail);
            Eq(".example.com", hx.Rules[0].Condition.Args[0], "\\x escape decoded");
            RuleSet ux = Imported(head + "  if (dnsDomainIs(host, \"\\u002eexample.com\")) return \"DIRECT\";\n" + tail);
            Eq(".example.com", ux.Rules[0].Condition.Args[0], "\\u escape decoded");
            Check(!PacImporter.Import(head + "  if (dnsDomainIs(host, \"a\rb\")) return \"DIRECT\";\n" + tail).Ok,
                "raw CR inside a string literal is a syntax error");

            // Generator: stored text (e.g. from an edited .history.json) stays inert.
            RuleSet rs = Imported(head + "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" + tail);
            rs.Name = "n\nvar a = eval(\"1\");";
            rs.Rules[0].Comment = "c\u2028var b = eval(\"2\");";
            rs.Rules[0].Condition.Args[0] = ".example.com\u2028\r\n\"x";
            UnparsedBlock top = new UnparsedBlock();
            top.Reason = "Top-level x\rvar c = eval(\"3\");"; top.RawText = "";
            rs.Unparsed.Add(top);
            UnparsedBlock body = new UnparsedBlock();
            body.Reason = "r */ var d = eval(\"4\"); /*"; body.RawText = "";
            rs.Unparsed.Add(body);
            string gen = PacGenerator.Generate(rs);
            Eq(0, Safety.Analyze(gen).Findings.Count, "injected comment/string text stays inert in generated PAC");
            PacImportResult back = PacImporter.Import(gen);
            Check(back.Ok && back.RuleSet.Rules.Count == 1, "generated PAC re-imports with one rule");
            Check(back.Ok && back.RuleSet.Rules[0].Condition.Args[0] == ".example.com\u2028\r\n\"x",
                "string with line breaks and quotes round-trips exactly");

            // A malformed subject / function name is an error and is never emitted as code.
            RuleSet sub = Imported(head + "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" + tail);
            sub.Rules[0].Condition.Subject = "host) || true || (host";
            Check(Has(Validator.Validate(sub), "COND_BAD_SUBJECT"), "malformed subject is an error");
            Check(!PacGenerator.Generate(sub).Contains("|| true ||"), "malformed subject is never emitted");
            sub.Rules[0].Condition.Subject = "host";
            sub.Rules[0].Condition.Fn = "x) || eval(\"1\") || (y";
            Check(!PacGenerator.Generate(sub).Contains("eval"), "malformed function name is never emitted");
        }

        // Every path that writes a PAC (save, export, history restore, CLI export) goes
        // through Gate.Check, which vets the exact text it returns for writing.
        static string Saved(string src, out Report rep)
        {
            PacImportResult r = PacImporter.Import(src);
            string pac;
            rep = Gate.Check(r.RuleSet, out pac);
            return pac;
        }

        static void MeaningChecks()
        {
            Report rep;
            string[] same = {
                "weekdayRange(\"MON\", d)", "weekdayRange(d, e)", "dnsDomainIs(\".a.com\", host)",
                "dnsDomainIs(host, d)", "timeRange(8, 17)", "dateRange(1, \"JAN\", 15, \"MAR\")",
                "timeRange(0, 30, 8, 0, \"GMT\")", "timeRange(010, 17)", "isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")",
                "shExpMatch(host, 5)" };
            for (int i = 0; i < same.Length; i++)
            {
                string src = "function FindProxyForURL(url, host) {\n var d = \"FRI\", e = \"SUN\";\n if (" + same[i] + ") return \"PROXY p:80\";\n return \"DIRECT\";\n}";
                string once = Saved(src, out rep), twice = Saved(once, out rep);
                Check(once.Contains("if (" + same[i] + ") return") && twice.Contains("if (" + same[i] + ") return"), "written back unchanged: " + same[i]);
            }

            string asi = Saved("function FindProxyForURL(url, host) {\n if (isPlainHostName(host)) return\n \"PROXY p:80\";\n return \"DIRECT\";\n}", out rep);
            Check(!asi.Contains("return \"PROXY p:80\""), "a value on the line after return does not become the result");
            Check(Has(rep, "RETURN_EMPTY") && Gate.IsBlocking(rep), "return without a value is reported");
            Saved("function FindProxyForURL(url, host) {\n return /* a\n b */ \"PROXY p:80\";\n}", out rep);
            Check(Has(rep, "RETURN_EMPTY"), "a line break inside a comment after return counts too");
            Check(!Has(Safety.Analyze("function f() { return; }\n" + Fn("f();")), "RETURN_EMPTY"), "return; in a helper is fine");
        }

        static void ProxyAddressChecks()
        {
            string[] bad = { "PROXY http://p.example.com:3128", "PROXY http://p.example.com", "PROXY prox!y,corp/x", "PROXY prox!y:80",
                "PROXY p:80/", "PROXY p:abc", "PROXY p:", "PROXY user@p:80", "PROXY a..b:80", "PROXY .p:80", "PROXY -p:80",
                "PROXY 10.1.1:80", "PROXY 10.1.1.300:80", "PROXY fe80::1:80", "PROXY [fe80::1:80", "PROXY [p]:80", "PROXY \u043f\u0440:80" };
            for (int i = 0; i < bad.Length; i++)
            {
                Report rep;
                Saved("function FindProxyForURL(url, host) { return \"" + bad[i] + "\"; }", out rep);
                Check(Has(rep, "ACT_BAD_HOST") && rep.HasErrors, "rejected: " + bad[i]);
            }
            string[] good = { "PROXY p:80", "PROXY proxy-1.corp_a.example.com:3128; DIRECT", "PROXY 10.0.0.1:8080", "SOCKS5 [2001:db8::1]:1080",
                "HTTPS P.example.com.:443" };
            for (int i = 0; i < good.Length; i++)
            {
                Report rep;
                string pac = Saved("function FindProxyForURL(url, host) { return \"" + good[i] + "\"; }", out rep);
                Check(!Gate.IsBlocking(rep) && pac.Contains("return \"" + good[i] + "\""), "accepted: " + good[i]);
            }
        }

        static string SimAction(string body, string url, string host, string hostIp, out SimResult r)
        {
            SimInput input = new SimInput(url, host);
            input.HostIp = hostIp;
            r = Simulator.Run(PacImporter.Import(Fn(body)).RuleSet, input);
            return r.ActionString();
        }

        static void StringMethodChecks()
        {
            const string P = " return \"PROXY p:80\";";
            Report rep;
            string[] fine = {
                "host = host.toLowerCase(); if (dnsDomainIs(host, \".a.com\"))" + P,
                "if (url.substring(0, 5) == \"http:\")" + P,
                "if (dnsDomainIs(host.toLowerCase(), \".a.com\"))" + P,
                "if (host.indexOf(\"a\") >= 0 && host.charAt(0) == \"b\")" + P,
                "var parts = host.split(\".\"); if (parts[0] == \"www\" && parts.length == 3)" + P,
                "if (host.slice(-4) == \".com\")" + P,
                "if (isInNet(dnsResolve(host.toLowerCase()), \"10.0.0.0\", \"255.0.0.0\"))" + P,
                "var p = \"PROXY p:80; DIRECT\"; if (isPlainHostName(host)) return p.substring(0, 10);" };
            for (int i = 0; i < fine.Length; i++)
            {
                string once = Saved(Fn(fine[i]), out rep);
                Check(!Gate.IsBlocking(rep), "can be saved: " + fine[i]);
                Saved(once, out rep);
                Check(!Gate.IsBlocking(rep), "and saved again #" + i);
            }

            Check(Has(Safety.Analyze(Fn("dnsResolve(host.substring(2));")), "SEC_DNS_COMPUTED"), "lookup of a part of the host is an error");
            Check(Has(Safety.Analyze(Fn("return \"PROXY \".slice(0) + host.split(\".\")[0];")), "SEC_PROXY_COMPUTED"), "proxy from a part of the host is an error");
            Check(Has(Safety.Analyze(Fn("return host.substring(1);")), "SEC_PROXY_COMPUTED"), "returning a part of the host is an error");
            string leak = "function f(a) { dnsResolve(a); return a; }\n";
            Check(Has(Safety.Analyze(leak + Fn("String.slice = f; String.slice(host + \".evil\");")), "SEC_MEMBER_ASSIGN"), "replacing a method is flagged");
            Check(Has(Safety.Analyze(leak + Fn("var g = f;")), "SEC_FUNCTION_VALUE"), "own function used as a value is flagged");
            string[] bad = { "host.replace(\"a\", f)", "host.constructor(\"x\")", "host[\"eval\"](\"x\")", "host.anything()", "host.trim()" };
            for (int i = 0; i < bad.Length; i++)
                Check(Gate.IsBlocking(Safety.Analyze(Fn(bad[i] + ";"))), "still flagged: " + bad[i]);
            Check(Has(Safety.Analyze(Fn("window.slice(1);")), "SEC_METHOD_CALL") && Safety.Analyze(Fn("window.slice(1);")).HasErrors, "method on a host object is still critical");

            // The simulator follows simple assignments and does not guess after others.
            SimResult r;
            Eq("PROXY p:80", SimAction("host = host.toLowerCase(); if (dnsDomainIs(host, \".a.com\"))" + P, "http://x.a.com/", "x.a.com", null, out r), "sim: lower-cased host");
            Check(!r.HasIndeterminateBeforeMatch, "sim: lower-casing leaves the result certain");
            Eq("DIRECT", SimAction("host = host.substring(4); if (dnsDomainIs(host, \"www.a.com\"))" + P, "http://www.a.com/", "www.a.com", null, out r), "sim: changed host does not match for sure");
            Check(!r.HasIndeterminateBeforeMatch, "sim: a changed host is followed");
            SimAction("if (isPlainHostName(host)) host = \"b\"; if (dnsDomainIs(host, \".a.com\"))" + P, "http://x.a.com/", "x.a.com", null, out r);
            Check(r.Matched != null && !r.HasIndeterminateBeforeMatch, "sim: a change that does not happen is followed");
            SimAction("if (isResolvable(host)) host = \"b\"; if (dnsDomainIs(host, \".a.com\"))" + P, "http://x.a.com/", "x.a.com", null, out r);
            Check(r.Matched == null && r.HasIndeterminateBeforeMatch, "sim: a change that depends on DNS is indeterminate");
            const string net = "if (isInNet(ip, \"10.0.0.0\", \"255.0.0.0\"))" + P;
            Eq("PROXY p:80", SimAction("var h = host; var ip = dnsResolve(h.toLowerCase()); " + net, "http://a/", "a", "10.1.1.1", out r), "sim: resolved IP in a variable");
            SimAction("var ip = myIpAddress(); " + net, "http://a/", "a", "10.1.1.1", out r);
            Check(r.Matched == null && r.HasIndeterminateBeforeMatch, "sim: client IP in a variable is not taken for the host's IP");
            Eq("PROXY p:80", SimAction("url = url.toLowerCase(); if (shExpMatch(url, \"*/abc\"))" + P, "http://a/ABC", "a", null, out r), "sim: lower-cased URL");

            // Rules on both sides of a change are not duplicates.
            string rule = "if (dnsDomainIs(host, \".a.com\"))" + P;
            Saved(Fn(rule + " host = host.substring(4); " + rule), out rep);
            Check(!Has(rep, "DUP_REDUNDANT"), "same rule after the host changed is not a duplicate");
            Saved(Fn(rule + " host = host.toLowerCase(); " + rule), out rep);
            Check(Has(rep, "DUP_REDUNDANT"), "same rule after lower-casing is a duplicate");
        }

        static void LoopChecks()
        {
            const string P = " return \"PROXY p:80\";";
            const string L = "var list = [\".a.com\", \".b.com\"]; ";
            const string T = "var abc = \"abcdefghijklmnopqrstuvwxyz.\"; var out = \"\"; ";
            Report rep;
            SimResult r;
            string[] fine = {
                L + "for (var i = 0; i < list.length; i++) { if (dnsDomainIs(host, list[i]))" + P + " }",
                L + "for (var i = 0, n = list.length; i < n; ++i) if (dnsDomainIs(host, list[i]))" + P,
                L + "for (var i = list.length - 1; i >= 0; i--) if (dnsDomainIs(host, list[i])) {" + P + " }",
                L + "var i; for (i = 0; i < list.length; i += 1) { if (!shExpMatch(host, \"*\" + list[i])) continue;" + P + " }",
                L + "for (var i in list) { if (dnsDomainIs(host, list[i]))" + P + " }",
                L + "var hit = false; for (var i = 0; i < list.length && !hit; i++) hit = dnsDomainIs(host, list[i]); if (hit)" + P,
                "var map = [[\".a.com\", \"PROXY a:80\"], [\".b.com\", \"PROXY b:80\"]]; for (var i = 0; i < map.length; i++) { var e = map[i]; if (dnsDomainIs(host, e[0])) return e[1]; }",
                "var px = [\"a:80\", \"b:80\"]; for (var i = 0; i < 2; i++) { var p = \"PROXY \" + px[i]; if (shExpMatch(host, px[i])) return p; }",
                L + "for (var i = list.length; i--; ) if (dnsDomainIs(host, list[i]))" + P,
                "var px = [\"PROXY a:80\", \"PROXY b:80\"]; if (shExpMatch(host, \"*.org\")) return px[host.length % px.length];",
                "var p = \"PROXY a:80\"; p += \"; DIRECT\"; if (isPlainHostName(host)) return p;",
                "if (/^https?:/i.test(url))" + P,
                "if (/[/'\"]x\\/y/.test(url) || host.match(/^10\\.\\d+$/))" + P,
                "var h = host.replace(/^www\\./, \"\"); if (h.search(/a|b/) == 0)" + P,
                "var parts = host.split(\".\"); if (parts[parts.length - 1] == \"com\" && 10 / 2 / 5 == 1)" + P };
            for (int i = 0; i < fine.Length; i++)
            {
                string once = Saved(Fn(fine[i]), out rep);
                Check(!Gate.IsBlocking(rep), "can be saved: " + fine[i]);
                Eq(Body(once), Body(Saved(once, out rep)), "saving again changes nothing #" + i);
            }

            string mine = "function isLocal(h) { for (var i in [1, 2]) if (h == \"a\" + i) return true; return false; }\n";
            string kept = Saved(mine + Fn("if (isLocal(host))" + P), out rep);
            Check(!Gate.IsBlocking(rep) && Imported(kept).Rules.Count == 1, "a rule may call a function of the file");
            Saved(mine + Fn("if (isLocale(host))" + P), out rep);
            Check(Has(rep, "FN_UNKNOWN"), "a misspelled function is still flagged");
            r = Simulator.Run(Imported(mine + Fn("if (isLocal(host))" + P)), new SimInput("http://a0/", "a0"));
            Check(r.Matched != null && !r.HasIndeterminateBeforeMatch, "sim: a function of the file is evaluated");

            string[] leaks = {
                T + "for (var i = 0; i < host.length; i++) for (var j = 0; j < abc.length; j++) if (host.charAt(i) == abc.charAt(j)) out += abc.charAt(j); dnsResolve(out + \".evil\");",
                T + "for (var i = 0; i < host.length; i++) { var c = abc[abc.indexOf(host[i])]; var t = out + c; out = t; } dnsResolve(out);",
                T + "for (var i = 0; i < host.length; i++) out = cat(out, abc[abc.indexOf(host[i])]); dnsResolve(out);",
                T + "for (var i = 0; i < host.length; i++) out = out.replace(/$/, abc[abc.indexOf(host[i])]); dnsResolve(out);",
                T + "for (var i = 0; i < host.length; i++) out = [out, abc[abc.indexOf(host[i])]]; dnsResolve(out.join(\"\"));",
                T + "var n = 0; for (var i = 0; i < host.length; i++) n = n * 27 + (host[i] == \"a\" ? 1 : 2); dnsResolve(n + \".evil\");",
                T + "dnsResolve(spell(0));",
                T + "/(.*)/.test(host); dnsResolve(RegExp.$1);",
                T + "/(.*)/.test(host); dnsResolve(RegExp[\"$1\"]);",
                T + "/(.*)/.test(host); var r = RegExp; dnsResolve(r[\"$1\"]);",
                T + "dnsResolve(abc[abc.indexOf(host.charAt(0))] + abc[abc.indexOf(host.charAt(1))] + \".evil\");",
                T + "dnsResolve([abc[abc.indexOf(host[0])], abc[abc.indexOf(host[1])]].join(\"\"));",
                T + "var c = abc[abc.indexOf(host[0])]; dnsResolve(c);",
                "seen += \"a\"; dnsResolve(seen);",
                "dnsResolve([\"x\", host].join(\".\"));", "dnsResolve(host.match(/^[^.]+/)[0]);",
                "dnsResolve(/x/.exec(host)[0]);", "for (var i in host) dnsResolve(host[i]);" };
            Check(Has(Safety.Analyze(Fn(T + "return \"PROXY \" + abc[abc.indexOf(host[0])] + abc[abc.indexOf(host[1])] + \".evil:80\";")),
                "SEC_PROXY_COMPUTED"), "proxy spelled out from the host is an error");
            Check(Has(Safety.Analyze("function f(m) { return dnsResolve(m); }\n" + Fn("host.replace(/.+/, f);")), "SEC_FUNCTION_VALUE"),
                "a callback for replace() is flagged");
            const string helpers = "var seen = \"\";\nfunction cat(a, b) { return a + b; }\n" +
                "function spell(i) { var abc = \"abc\"; return i > 20 ? \"\" : abc[i % 3] + spell(i + 1); }\n";
            for (int i = 0; i < leaks.Length; i++)
                Check(Has(Safety.Analyze(helpers + Fn(leaks[i])), "SEC_DNS_COMPUTED"), "leak found: " + leaks[i]);

            string[] props = { "var k = \"constructor\"; host[k];", "host[url];", "var k = [\"constructor\"]; host[k[0]];",
                "host[(![] + [])];", "for (var i = 0; i < 2; i++) { i = \"x\"; host[i]; }", "[].constructor;", "/x/[\"constructor\"];" };
            for (int i = 0; i < props.Length; i++)
                Check(Gate.IsBlocking(Safety.Analyze(Fn(props[i]))), "property by name is flagged: " + props[i]);
            Check(Has(Safety.Analyze(Fn("for (dnsResolve in [1]) ;")), "SEC_BUILTIN_OVERRIDE"), "for-in over a built-in is flagged");
            Check(Has(Safety.Analyze(Fn("isInNet++;")), "SEC_BUILTIN_OVERRIDE"), "++ on a built-in is flagged");
            Check(Has(Safety.Analyze(Fn("host.x++;")), "SEC_MEMBER_ASSIGN"), "++ on a property is flagged");

            string[] endless = { "for (;;) ;", "for (var i = 0; i < 5; ) ;", "for (var i = 0; i < 5; i--) ;", "for (var i = 5; i > 0; i++) ;",
                "for (var i = 0; i < 5; i++) i = 0;", "for (var i = 0; i < 5; i++) i--;", "for (var i = 0; i != 5; i += 2) ;",
                "for (var i = 0, n = 5; i < n; i++) n++;", "for (var i = 0; i < Infinity; i++) ;", "for (var i = 0; i < 1e99; i++) ;",
                "for (var i = 0; i < 5; i += 0) ;", "for (g = 0; g < 5; g++) reset();", "for (var i = 0; i < 5; i++) for (i in [1]) ;",
                "for (var i = 0; i < 5; i++) for (i = 0; i < 2; i++) ;", "for (var i = 0; i < 5 || true; i++) ;",
                "var n = Infinity; for (var i = 0; i < n; i++) ;", "for (var i = -1e308; i < 5; i++) ;", "for (var i = -1; i--; ) ;",
                "for (var i = host.length; i--; ) i = 3;" };
            for (int i = 0; i < endless.Length; i++)
                Check(Has(Safety.Analyze("var g;\nfunction reset() { g = 0; }\n" + Fn(endless[i])), "SEC_LOOP"), "may not end: " + endless[i]);

            string[] odd = { "/(/", "/a**/", "/(?<=a)b/", "/(?i)a/" };
            for (int i = 0; i < odd.Length; i++)
                Check(Has(Safety.Analyze(Fn(odd[i] + ".test(url);")), "SEC_REGEX"), "doubtful regex is flagged: " + odd[i]);

            string[] refused = { "/x/y.test(url);", "/x/gg.test(url);", "/x", "var a = [1,,2];", "[a, b] = [1, 2];", "break;", "a: for (;;) break a;",
                "var x = 1 <!--2;\n", "for (var [a] in b) ;", "for (var i = 0 in [1]) ;", "host()++;", "var x = [1, 2;", "var a = 1 var b = 2;", "var a = 1b;", "url; /* x", "if (url) url else host;" };
            for (int i = 0; i < refused.Length; i++)
                Check(!PacImporter.Import(Fn(refused[i])).Ok, "does not open: " + refused[i]);
            string[] unsupported = { "while (host) { }", "var a = new Array();", "var f = function (a) { return a; };", "do { } while (host);",
                "try { url; } catch (e) { }" };
            for (int i = 0; i < unsupported.Length; i++)
                Check(PacImporter.Import(Fn(unsupported[i])).Ok && Has(Safety.Analyze(Fn(unsupported[i])), "SEC_UNSUPPORTED"),
                    "opens, but cannot be saved: " + unsupported[i]);
            Check(!PacImporter.Import(Fn("var x = host" + new string('!', 5000).Replace("!", ".slice(0)") + ";")).Ok, "very long call chain: clean error");

            SimAction(L + "for (var i = 0; i < list.length; i++) if (dnsDomainIs(host, list[i]))" + P, "http://x.a.com/", "x.a.com", null, out r);
            Check(r.CodeLine > 0 && r.Matched == null && !r.UsedDefault && !r.HasIndeterminateBeforeMatch, "sim: a loop returns the proxy");
            SimAction("for (host in [1]) ; if (dnsDomainIs(host, \".a.com\"))" + P, "http://x.a.com/", "x.a.com", null, out r);
            Check(r.Matched == null && !r.HasIndeterminateBeforeMatch, "sim: host changed by for-in is followed");
            Check(Saved("function FindProxyForURL(u, h) { if (/h:u/.test(u)) return \"PROXY p:80\"; return \"DIRECT\"; }", out rep)
                .Contains("/h:u/.test(url)"), "renaming parameters leaves regexes alone");
        }

        // What the simulator says about FindProxyForURL with this body: the action, "?" in front
        // when something was not certain, or "error".
        static string Sim(string helpers, string body, string host, string myIp)
        {
            SimInput input = new SimInput("http://" + host + "/Path/a.zip", host);
            input.MyIp = myIp;
            SimResult r = Simulator.Run(PacImporter.Import(helpers + "\n" + Fn(body)).RuleSet, input);
            return (r.HasIndeterminateBeforeMatch ? "?" : "") + (r.Error != null ? "error" : r.ActionString());
        }

        static void SimulatedCodeChecks()
        {
            const string P = " return \"PROXY p:80\";";
            const string Yes = "PROXY p:80", No = "DIRECT", H = "www.a.com";
            const string L = "var list = [\".b.com\", \".a.com\"]; ";
            string[] certain = {
                Yes, L + "for (var i = 0; i < list.length; i++) if (dnsDomainIs(host, list[i]))" + P,
                No, L + "for (var i = 0; i < list.length - 1; i++) if (dnsDomainIs(host, list[i]))" + P,
                Yes, L + "for (var i = list.length; i--; ) { if (!dnsDomainIs(host, list[i])) continue;" + P + " }",
                Yes, L + "var hit; for (var i in list) if (dnsDomainIs(host, list[i])) { hit = i; break; } if (hit == 1)" + P,
                No, "var m = [[\".a.com\", \"DIRECT\"], [\"*\", \"PROXY x:1\"]]; for (var i = 0; i < 2; i++) if (dnsDomainIs(host, m[i][0])) return m[i][1];",
                Yes, "if (/^WWW\\.(a|b)\\.com$/i.test(host))" + P,
                No, "if (/^www\\.(?!a)/.test(host))" + P,
                Yes, "var m = host.match(/^(\\w+)\\.(.*)$/); if (m && m[1] == \"www\" && m[2] === \"a.com\")" + P,
                Yes, "if (url.search(/\\.(zip|exe)$/) > 0 && url.indexOf(\"/Path/\") > 0)" + P,
                Yes, "host = host.replace(/^www\\./, \"\"); if (host == \"a.com\")" + P,
                Yes, "var p = host.split(\".\"); if (p[p.length - 1] == \"com\" && p.slice(1).join(\".\") == \"a.com\")" + P,
                Yes, "var n = 0; for (var i = 0; i < host.length; i++) n = (n * 31 + host.charCodeAt(i)) % 1000; if (n == 641 || n != 641)" + P,
                Yes, "return isPlainHostName(host) ? \"DIRECT\" : \"PROXY \" + \"p\" + \":\" + 80;",
                No, "if (dnsDomainIs(host, \".a.com\") && !isResolvable(host) && false)" + P,
                Yes, "if (isResolvable(host) || true)" + P,
                Yes, "var x = 1; if (isResolvable(host)) x = 1; if (x == 1)" + P };
            for (int i = 0; i < certain.Length; i += 2)
                Eq(certain[i], Sim("", certain[i + 1], H, null), "sim: " + certain[i + 1]);

            // Anything that hangs on DNS, or that is not evaluated, is never given as certain.
            string[] open = {
                "if (isInNet(host, \"10.0.0.0\", \"255.0.0.0\")) { return \"PROXY q:1\"; }",
                "var x = 0; if (isResolvable(host)) x = 1; if (x)" + P,
                "var nets = [\"10.0.0.0\", \"11.0.0.0\"]; for (var i = 0; i < 2; i++) if (isInNet(host, nets[i], \"255.0.0.0\"))" + P,
                "for (var i = 0; !isInNet(host, \"10.0.0.0\", \"255.0.0.0\"); i++) if (i > 2) break; if (i > 1)" + P,
                "var ip = dnsResolve(host); if (ip.substring(0, 3) == \"10.\")" + P,
                "var ip = dnsResolve(host).split(\".\");",
                "var a = []; a.push(host); if (a.length == 1)" + P,
                L + "list[0] = \".a.com\"; if (dnsDomainIs(host, list[0]))" + P,
                "while (host.length > 5) host = host.substring(1); if (host == \"a.com\")" + P,
                "for (;;) ;", "missing(host);", "if (/(?<=w)a/.test(host))" + P, "if (/^(\\w+\\.?)*!$/.test(\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"))" + P };
            for (int i = 0; i < open.Length; i++)
                Check(Sim("", open[i], H, null).StartsWith("?"), "sim: not certain: " + open[i]);

            Eq("error", Sim("", "if (host.match(/xyz/)[0] == \"x\")" + P, H, null), "sim: reading from null is an error");
            SimResult failed = Simulator.Run(PacImporter.Import(Fn("if (host.match(/xyz/)[0] == \"x\")" + P)).RuleSet, new SimInput("http://a/", "a"));
            SimStep last = failed.Trace[failed.Trace.Count - 1];
            Check(last.Failed && last.Label().EndsWith("[Error]"), "sim: the step that fails is marked as an error");
            Eq("error", Sim("", "return 5;", H, null), "sim: a result that is not text is an error");
            Eq("error", Sim("var t = null.x;", "return \"DIRECT\";", H, null), "sim: an error outside the function");

            // Functions, globals and variables behave as in JavaScript.
            const string helpers = "var zones = [\".b.com\", \".a.com\"], calls = 0;\n" +
                "function inZone(h) { calls++; for (var i = 0; i < zones.length; i++) if (dnsDomainIs(h, zones[i])) return true; return false; }\n" +
                "function depth(h) { return h.indexOf(\".\") < 0 ? 0 : 1 + depth(h.substring(h.indexOf(\".\") + 1)); }\n" +
                "function client(net) { return isInNet(myIpAddress(), net, \"255.255.0.0\"); }\n" +
                "function loops() { while (true) { } }\n";
            Eq(Yes, Sim(helpers, "if (inZone(host))" + P, H, null), "sim: a rule calls a function with a loop");
            Eq(No, Sim(helpers, "if (inZone(host + \"x\"))" + P, H, null), "sim: ... that says no");
            Check(Sim(helpers, "inZone(host); if (calls == 1)" + P, H, null).StartsWith("?"), "sim: a global keeps its value from earlier requests");
            Eq(Yes, Sim(helpers, "calls = 0; inZone(host); inZone(host); if (calls == 2)" + P, H, null), "sim: ... unless the request sets it first");
            Check(Sim("var seen = \"\";", "if (seen == \"b\")" + P + " if (host == \"b\") seen = host;", H, null).StartsWith("?"), "sim: ... set by a request for another host");
            Eq(Yes, Sim("var i = 7; function f() { var i = 1; i++; return i; }", "f(); if (i == 7)" + P, H, null), "sim: a local variable of the same name does not matter");
            Check(Sim("", "if (shExpMatch(url, \"*(a|b)*\"))" + P, H, null).StartsWith("?"), "sim: a pattern browsers read as a regular expression");
            Eq(Yes, Sim(helpers, "if (depth(host) == 2)" + P, H, null), "sim: a function calls itself");
            Eq(Yes, Sim(helpers, "if (client(\"10.1.0.0\"))" + P, H, "10.1.2.3"), "sim: the client IP reaches a function");
            Check(Sim(helpers, "if (client(\"10.1.0.0\"))" + P, H, null).StartsWith("?"), "sim: ... or is unknown there");
            Check(Sim(helpers, "loops(); if (dnsDomainIs(host, \".a.com\"))" + P, H, null) == "?" + Yes, "sim: a function that is not evaluated");
            Eq(No, Sim("function dnsDomainIs() { return false; }", "if (dnsDomainIs(host, \".a.com\"))" + P, H, null), "sim: a built-in replaced by the file");
            Eq(No, Sim("function twice(x) { return twice(x) + twice(x); }", "return \"DIRECT\"; twice(1);", H, null), "sim: unreachable code is not run");
            Check(Sim("function twice(x) { return twice(x) + twice(x); }", "twice(1);", H, null).StartsWith("?"), "sim: endless recursion ends");
            System.Text.StringBuilder many = new System.Text.StringBuilder("if (host == \"0\"");
            for (int i = 1; i < 20000; i++) many.Append(" || host == \"" + i + "\"");
            Eq(Yes, Sim("", many + " || !(host == \"x\"))" + P, H, null), "sim: a condition of 20000 terms");
        }

        // A saved file without the lines that differ on every save.
        static string Body(string pac) { return pac.Substring(pac.IndexOf("function FindProxyForURL", StringComparison.Ordinal)); }

        static void ParamNameChecks()
        {
            Report rep;
            string pac = Saved("function FindProxyForURL(u, h) {\n" +
                "  var ip = dnsResolve(h); // h stays in comments\n" +
                "  if (dnsDomainIs(h, \".h.com\")) return \"PROXY p:80\";\n" +
                "  if (shExpMatch(u, \"http://u/*\")) return \"PROXY p:81\";\n" +
                "  return \"DIRECT\";\n}", out rep);
            Check(!Gate.IsBlocking(rep), "(u, h): clean after import");
            Check(pac.Contains("dnsDomainIs(host, \".h.com\")"), "h renamed to host, string literal untouched");
            Check(pac.Contains("shExpMatch(url, \"http://u/*\")"), "u renamed to url");
            Check(pac.Contains("var ip = dnsResolve(host);"), "preserved code renamed too");
            Check(pac.Contains("h stays in comments"), "comments untouched");

            pac = Saved("function FindProxyForURL(host, url) { if (dnsDomainIs(url, \".a\")) return \"PROXY p:80\"; return \"DIRECT\"; }", out rep);
            Check(pac.Contains("dnsDomainIs(host, \".a\")"), "swapped names are swapped back");
            pac = Saved("function FindProxyForURL(u, h) { var n = h.u; return \"DIRECT\"; }", out rep);
            Check(pac.Contains("host.u"), "property names are not renamed");

            Check(!PacImporter.Import("function FindProxyForURL(u, h) { var host = h; return \"DIRECT\"; }").Ok,
                "refused when 'host' already means something else");
            Check(!PacImporter.Import("var host = \"x\"; function FindProxyForURL(u) { if (isPlainHostName(host)) return \"PROXY p:1\"; return \"DIRECT\"; }").Ok,
                "refused when a missing parameter's name is a global");
            Check(!PacImporter.Import("function FindProxyForURL(a, b, c) { return \"DIRECT\"; }").Ok, "three parameters refused");

            Saved("function FindProxyForURL(url, host) { if (dnsDomainIs(hsot, \".a\")) return \"PROXY p:80\"; return \"DIRECT\"; }", out rep);
            Check(Has(rep, "REF_UNDEFINED") && rep.HasErrors, "undefined name in a condition blocks saving");
            Saved("function f(h) { return true; }\nfunction FindProxyForURL(url, host) { if (dnsDomainIs(h, \".a\")) return \"PROXY p:80\"; return \"DIRECT\"; }", out rep);
            Check(Has(rep, "REF_UNDEFINED"), "another function's parameter does not count as defined");
        }

        static string Fn(string body) { return "function FindProxyForURL(url, host) {\n" + body + "\nreturn \"DIRECT\";\n}"; }

        static void DataFlowChecks()
        {
            const string dns = "SEC_DNS_COMPUTED", proxy = "SEC_PROXY_COMPUTED";
            string evil = "function f(a) { return a + \".evil\"; }\n";
            Check(Has(Safety.Analyze(Fn("var h = host; var q = h + \".evil\"; dnsResolve(q);")), dns), "leak through variables");
            Check(Has(Safety.Analyze(Fn("var q = \"\"; q += host; dnsResolve(q + \".evil\");")), dns), "leak through +=");
            Check(Has(Safety.Analyze(Fn("q = host; q = q + \".evil\"; isInNet(q, \"10.0.0.0\", \"255.0.0.0\");")), dns), "leak through an implicit global");
            Check(Has(Safety.Analyze(Fn("host = host + \".evil\"; isResolvable(host);")), dns), "leak by reassigning host");
            Check(Has(Safety.Analyze(evil + Fn("if (isResolvable(f(host))) return \"DIRECT\";")), dns), "leak through a helper's result");
            Check(Has(Safety.Analyze("function g(n) { return dnsResolve(n); }\n" + Fn("g(host + \".evil\");")), dns), "leak through a helper's parameter");
            Check(Has(Safety.Analyze(Fn("dnsResolve(true ? (false || host + \".e\") : host);")), dns), "leak inside ?: and ||");
            Check(Has(Safety.Analyze(Fn("dnsResolve(url);")), dns), "looking up the URL");
            Check(Has(Safety.Analyze("function FindProxyForURL(u, h) { dnsResolve(h + \".e\"); return \"DIRECT\"; }"), dns), "other parameter names (raw file, CLI)");
            Check(Has(Safety.Analyze(Fn("var h = host; return \"PROXY \" + h + \".evil:80\";")), proxy), "leak through the proxy name");
            Check(Has(Safety.Analyze(evil + Fn("return f(host);")), proxy), "proxy name from a helper");
            Check(Has(Safety.Analyze(Fn("var d = dnsResolve; d(host);")), "SEC_FUNCTION_VALUE"), "PAC function as a value flagged");
            Check(Has(Safety.Analyze("function d(x) { return 1; }\n" + Fn("var d = 1; d(host);")), "SEC_UNKNOWN_CALL"), "call through a variable flagged");

            Check(!Has(Safety.Analyze(Fn("host = host.toLowerCase(); dnsResolve(host);")), dns), "host.toLowerCase() is still the host");
            Check(Has(Safety.Analyze(Fn("dnsResolve((host + \".e\").toLowerCase());")), dns), "toLowerCase() does not hide a computed name");

            // Common legitimate shapes stay clean.
            string[] fine = {
                "var ip = dnsResolve(host); if (isInNet(ip, \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";",
                "var h = host; if (isResolvable(h)) return \"DIRECT\";",
                "var p = \"PROXY a:80\"; var b = \"; DIRECT\"; return p + b;",
                "return isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\") ? \"PROXY a:80\" : \"DIRECT\";",
                "if (dnsResolve(host) == \"10.0.0.1\" || url == null) return \"DIRECT\";" };
            for (int i = 0; i < fine.Length; i++)
                Eq(0, Safety.Analyze(Fn(fine[i])).Findings.Count, "legitimate code clean #" + i);
            Eq(0, Safety.Analyze("var P = \"PROXY a:80\";\nfunction local(h) { return isInNet(dnsResolve(h), \"10.0.0.0\", \"255.0.0.0\"); }\n" +
                "function pick(h) { if (local(h)) return \"DIRECT\"; return P; }\n" + Fn("return pick(host);")).Findings.Count,
                "helpers that only choose between constants are clean");

            System.Text.StringBuilder sb = new System.Text.StringBuilder("var s = \"a\"");
            for (int i = 0; i < 20000; i++) sb.Append(" + \"a\"");
            Eq(0, Safety.Analyze(sb + ";\n" + Fn("return s;")).Findings.Count, "20000-term concatenation does not overflow");
        }

        static void LineDiffChecks()
        {
            List<string> d = LineDiff.Compare("a\nb\nc\nd", "a\nc\nx\nd");
            Eq("- b|...|+ x", string.Join("|", d.ToArray()), "removed and added lines");
            Eq(0, LineDiff.Compare("a\r\nb", "a\nb").Count, "line endings ignored");
            Eq("- a|...|+ a", string.Join("|", LineDiff.Compare("a\nb", "b\na").ToArray()), "a moved line shows as removed + added");
            string big = string.Join("\n", new string[5000]) + "x";
            Eq(2, LineDiff.Compare("1\n" + big + "\n2", "1\n" + big + "\n3").Count, "common start and end are cheap");
        }

        static void GateChecks()
        {
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isPlainHostName(host)) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" +
                "  if (isInNet(myIpAddress(), \"10.10.0.0\", \"255.255.255.0\")) return \"PROXY a.example.com:3128; DIRECT\";\n" +
                "  return \"PROXY main.example.com:3128; DIRECT\";\n" +
                "}\n";

            string text;
            Report ok = Gate.Check(Imported(pac), out text);
            Check(!Gate.IsBlocking(ok), "gate: clean rule set passes");
            Check(text.Contains("function FindProxyForURL") && text.Contains("main.example.com:3128"),
                "gate: returns the generated PAC text");
            Check(Safety.Analyze(text).Findings.Count == 0, "gate: returned text is itself clean");

            // A tampered snapshot is blocked, with the finding attributed to its rule.
            RuleSet bad = Imported(pac);
            bad.Rules[1].Condition.Subject = "eval(\"1\")";
            Report br = Gate.Check(bad, out text);
            Check(Gate.IsBlocking(br) && br.HasErrors, "gate: injected call blocks the write");
            Finding hit = First(br, "SEC_DANGEROUS_CALL");
            Check(hit != null && hit.Order == 1, "gate: security finding attributed to rule 1");

            // Same, end to end through a history sidecar on disk (the rollback source).
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "wpad-gate-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".history.json");
            try
            {
                Store st = new Store();
                RuleStore.Commit(st, Imported(pac), "tester", "v1");
                RuleStore.Save(tmp, st);
                string json = System.IO.File.ReadAllText(tmp)
                    .Replace("\"Subject\": \"host\"", "\"Subject\": \"host) || eval(\\\"1\\\") || (host\"");
                System.IO.File.WriteAllText(tmp, json);

                Store loaded = RuleStore.Load(tmp);
                Check(RuleStore.Rollback(loaded, loaded.Versions[0].Id, "tester"), "gate: tampered version rolls back in memory");
                Report rr = Gate.Check(loaded.Current, out text);
                Check(Gate.IsBlocking(rr), "gate: tampered history version cannot be written");
                Check(!text.Contains("eval"), "gate: tampered subject never reaches the PAC text");
            }
            finally
            {
                try { System.IO.File.Delete(tmp); } catch { }
            }

            // Info findings (valid narrow-before-broad exceptions) do not block.
            Report info = new Report();
            info.Add(Finding.Make(Severity.Info, "EXCEPTION", "x", null, 0));
            Check(!Gate.IsBlocking(info), "gate: info-only report does not block");
        }

        static AllowedLists Lists(string domains, string proxies)
        {
            AllowedLists l = new AllowedLists();
            foreach (string d in domains.Split(' ')) Check(l.AddDomain(d) == null, "allowed: domain entry '" + d + "'");
            foreach (string p in proxies.Split(' ')) Check(l.AddProxy(p) == null, "allowed: proxy entry '" + p + "'");
            return l;
        }

        // The codes found, in order, e.g. "PROXY_NOT_ALLOWED"; "" when all is allowed.
        static string AllowedCodes(string pac, AllowedLists lists)
        {
            Report r = AllowedCheck.Analyze(pac, lists);
            List<string> codes = new List<string>();
            foreach (Finding f in r.Findings) if (!codes.Contains(f.Code)) codes.Add(f.Code);
            return string.Join(" ", codes.ToArray());
        }

        static void AllowedChecks()
        {
            const string BadP = "PROXY_NOT_ALLOWED", OpenP = "PROXY_UNCHECKED", BadD = "DOMAIN_NOT_ALLOWED", OpenD = "DOMAIN_UNCHECKED";
            AllowedLists proxies = Lists("", "good.example.com:3128 any.example.com [::1]:8080");
            string[] byProxy = {
                "", "return \"PROXY good.example.com:3128; SOCKS5 GOOD.example.com.:3128; HTTPS any.example.com:1; PROXY [::1]:8080; DIRECT\";",
                BadP, "return \"PROXY good.example.com:3129\";",
                BadP, "return \"PROXY good.example.com:3128; PROXY evil.example.org:3128\";",
                BadP, "return \"PROXY good.example.com\";",
                BadP, "return \"PROXY good.example.com:3128, evil.example.org:3128\";",
                BadP, "if (isPlainHostName(host)) return \"PROXY evil:1\"; return \"DIRECT\";",
                "", "var p = \"PROXY good.example.com:3128\"; return p;",
                BadP, "var p = \"DIRECT\"; if (isPlainHostName(host)) p = \"PROXY evil:1\"; return p;",
                "", "var h = \"good.example.com\"; return \"PROXY \" + h + \":\" + 3128;",
                BadP, "return \"PRO\" + \"XY ev\" + \"il:1\";",
                BadP, "return isPlainHostName(host) ? \"DIRECT\" : \"PROXY evil:1\";",
                BadP, "var q; return q || \"PROXY evil:1\";",
                BadP, "var m = [[\".a.com\", \"PROXY good.example.com:3128\"], [\".b.com\", \"PROXY evil:1\"]]; for (var i = 0; i < 2; i++) if (dnsDomainIs(host, m[i][0])) return m[i][1]; return \"DIRECT\";",
                "", "var m = [[\".a.com\", \"PROXY good.example.com:3128\"]]; for (var i in m) { var row = m[i]; if (dnsDomainIs(host, row[0])) return row[1]; } return \"DIRECT\";",
                "", "return pick(\"PROXY good.example.com:3128\");",
                BadP, "return pick(\"PROXY evil:1\");",
                OpenP, "return \"PROXY good.example.com:3128\".replace(\"good\", \"evil\");",
                OpenP, "return [\"PROXY evil\", \"1\"].join(\":\");",
                OpenP, "var p = \"PROXY evil:1\"; p += \"; DIRECT\"; return p;".Replace("PROXY evil:1", "PROXY any.example.com:1"),
                OpenP, "return \"PROXY evil:1;\" + null;",
                OpenP, "var a = [\"DIRECT\"]; a[0] = \"PROXY evil:1\"; return a[0];",
                OpenP, "var a = [\"DIRECT\"], b = a; b[0] = \"PROXY evil:1\"; return a[0];",
                OpenP, "var a = [\"DIRECT\"]; a.unshift(\"PROXY evil:1\"); return a[0];",
                OpenP, "var f = keep; f(\"PROXY evil:1\"); return kept;",
                BadP, "return \"PROXY any.example.com\" + (isPlainHostName(host) && \".org\");",
                OpenP, "return other(host);" };
            for (int i = 0; i < byProxy.Length; i += 2)
                Eq(byProxy[i], AllowedCodes("var kept = \"DIRECT\"; function keep(x) { kept = x; }\n" +
                    "function pick(x) { return x; }\n" + Fn(byProxy[i + 1]), proxies), "allowed: " + byProxy[i + 1]);

            AllowedLists domains = Lists("example.com .corp.example.org *.example.net intranet *ads*", "");
            string[] byDomain = {
                "", "dnsDomainIs(host, \".example.com\")", "", "dnsDomainIs(host, \"example.com\")",
                "", "dnsDomainIs(host, \".a.b.example.com\")", "", "shExpMatch(host, \"*.example.net\")",
                "", "shExpMatch(url, \"http://*.example.com/x/*\")", "", "shExpMatch(url, \"*://www.example.com:8080/*\")",
                "", "localHostOrDomainIs(host, \"intranet\")", "", "shExpMatch(host, \"*ads*\")",
                "", "shExpMatch(host, \"10.1.*\")", "", "isInNet(host, \"10.0.0.0\", \"255.0.0.0\")",
                "", "url.indexOf(\"setup.exe\") > 0", "", "url.substring(0, 6) == \"https:\"",
                "", "host == \"WWW.example.com\"",
                BadD, "dnsDomainIs(host, \".example.org\")", BadD, "dnsDomainIs(host, \".com\")",
                BadD, "dnsDomainIs(host, \"notexample.com\")", BadD, "shExpMatch(host, \"*\")", BadD, "shExpMatch(host, \"*example.com\")",
                BadD, "shExpMatch(host, \"?example.com\")", BadD, "shExpMatch(url, \"*://*example.com/*\")",
                BadD, "shExpMatch(url, \"http://example.com:x@evil.org/*\")", BadD, "shExpMatch(url, \"*/?u=http://example.com/\")",
                BadD, "shExpMatch(host, \"example.com*\")",
                BadD, "shExpMatch(host, \"www.example.*\")", BadD, "shExpMatch(host, \"*track*\")",
                BadD, "shExpMatch(url, \"http://example.com@evil.org/*\")", BadD, "shExpMatch(url, \"http://evil.org/example.com\")",
                BadD, "host == \"www.evil.org\"", BadD, "host.indexOf(\"evil.org\") >= 0",
                BadD, "[\"www.evil.org\"].indexOf(host) >= 0", BadD, "url.indexOf(\"http://www.evil.org/\") == 0",
                BadD, "zone(host, \".evil.org\")", "", "zone(host, \".example.com\")",
                OpenD, "dnsDomainIs(host, host.substring(2))", "DOMAIN_REGEX", "/evil/.test(host)" };
            for (int i = 0; i < byDomain.Length; i += 2)
                Eq(byDomain[i], AllowedCodes("function zone(h, z) { return dnsDomainIs(h, z); }\n" +
                    Fn("if (" + byDomain[i + 1] + ") return \"PROXY p:1\"; return \"DIRECT\";"), domains),
                    "allowed: " + byDomain[i + 1]);

            Eq(OpenP, AllowedCodes("function swap(x) { arguments[0] = \"PROXY evil:1\"; return x; }\n" +
                Fn("return swap(\"DIRECT\");"), proxies), "allowed: a parameter changed through arguments");
            Eq(OpenP, AllowedCodes("var FindProxyForURL = other;", proxies), "allowed: no function to follow");

            string ignored;
            Finding inDefault = First(Gate.Check(Imported("function FindProxyForURL(url, host) {\nreturn \"PROXY evil:1\";\n}"), proxies, out ignored), BadP);
            Eq("default action", inDefault.Place, "gate: a problem in the default action is attributed to it");

            // The gate: blocks, names the rule, and leaves files alone when there are no lists.
            string pac = Fn("if (isPlainHostName(host)) return \"DIRECT\"; if (dnsDomainIs(host, \".evil.org\")) return \"PROXY evil:1\";"), text;
            AllowedLists both = Lists("example.com", "good:1");
            Report rep = Gate.Check(Imported(pac), both, out text);
            Check(Gate.IsBlocking(rep) && First(rep, BadP).Order == 1 && First(rep, BadD).Order == 1, "allowed: the gate blocks and names the rule");
            Check(!Gate.IsBlocking(Gate.Check(Imported(pac), new AllowedLists(), out text)), "allowed: empty lists check nothing");
            RuleSet off = Imported(pac);
            off.Rules[1].Enabled = false;
            Check(!Gate.IsBlocking(Gate.Check(off, both, out text)), "allowed: a disabled rule is not compared");
            both.AddFrom(AllowedCheck.Scan(pac));
            Eq("example.com evil.org good:1 evil:1", string.Join(" ", both.Domains.ToArray()) + " " + string.Join(" ", both.Proxies.ToArray()),
                "allowed: entries taken from a file");
            Check(!Gate.IsBlocking(Gate.Check(Imported(pac), both, out text)), "allowed: ... and it then passes");

            foreach (string bad in new string[] { "a b", "http://example.com/", "10.1.2.3", "a..b", "exa$mple.com" })
                Check(new AllowedLists().AddDomain(bad) != null, "allowed: refused domain entry " + bad);
            foreach (string bad in new string[] { "p:x", "p:70000", "http://p:1", "PROXY a:1; PROXY b:1", "FTP a:1", ":80" })
                Check(new AllowedLists().AddProxy(bad) != null, "allowed: refused proxy entry " + bad);
            AllowedLists typed = new AllowedLists();
            typed.AddProxy("PROXY P.example.com:3128");
            Eq("p.example.com:3128", typed.Proxies[0], "allowed: an entry copied from a rule");

            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wpad-allowed-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Check(AllowedLists.Load(tmp).IsEmpty, "allowed: no file, nothing to check");
                both.Save(tmp);
                AllowedLists back = AllowedLists.Load(tmp);
                Check(back.Problem == null && back.Domains.Count == 2 && back.Proxies.Count == 2, "allowed: the file keeps the lists");
                foreach (string broken in new string[] { "", "{", "[]", "{\"Proxys\": []}", "{\"Proxies\": \"a:1\"}", "{\"Proxies\": [1]}", "{\"Proxies\": [\"a b\"]}" })
                {
                    System.IO.File.WriteAllText(tmp, broken);
                    Check(Gate.IsBlocking(Gate.Check(Imported(pac), AllowedLists.Load(tmp), out text)), "allowed: a broken file blocks: " + broken);
                }
            }
            finally
            {
                try { System.IO.File.Delete(tmp); } catch { }
            }
        }

        // Hostile or merely huge input must fail cleanly, never with a StackOverflowException
        // (which .NET cannot catch: the whole app would die, on every start if the file is
        // in the workspace).
        static void ParserLimitChecks()
        {
            string head = "function FindProxyForURL(url, host) {\n  if (";
            string tail = ") return \"DIRECT\";\n  return \"DIRECT\";\n}\n";

            PacImportResult parens = PacImporter.Import(head + new string('(', 5000) + "isPlainHostName(host)" +
                new string(')', 5000) + tail);
            Check(!parens.Ok && parens.SyntaxError.Contains("too deep"), "5000 nested parens: clean 'too deep' error");
            PacImportResult nots = PacImporter.Import(head + new string('!', 5000) + "isPlainHostName(host)" + tail);
            Check(!nots.Ok && nots.SyntaxError.Contains("too deep"), "5000 chained '!': clean 'too deep' error");
            Check(Safety.Analyze(head + new string('(', 5000) + "x" + new string(')', 5000) + tail).HasErrors,
                "security pass reports too-deep nesting as an error");

            // A legitimately long domain list (left-deep || chain) must still work.
            System.Text.StringBuilder sb = new System.Text.StringBuilder(head);
            for (int i = 0; i < 30000; i++)
            {
                if (i > 0) sb.Append(" ||\n    ");
                sb.Append("dnsDomainIs(host, \".d").Append(i).Append(".example.com\")");
            }
            sb.Append(tail);
            PacImportResult big = PacImporter.Import(sb.ToString());
            Check(big.Ok && big.RuleSet.Rules.Count == 1 && big.RuleSet.Rules[0].Condition.Children.Count == 30000,
                "30000-domain OR list imports as one rule");
            string text;
            Report rep = Gate.Check(big.RuleSet, out text);
            Check(!Gate.IsBlocking(rep), "30000-domain OR list passes the write gate");

            // JSON: deep nesting and broken escapes are format errors, not crashes.
            bool deepFailed = false;
            try { WpadManager.Core.Json.Json.Parse(new string('[', 100000) + new string(']', 100000)); }
            catch (FormatException) { deepFailed = true; }
            Check(deepFailed, "JSON nested 100000 deep: FormatException");
            bool escFailed = false;
            try { WpadManager.Core.Json.Json.Deserialize<Store>("{\"Versions\":[{\"Id\":\"\\u12"); }
            catch (FormatException) { escFailed = true; }
            Check(escFailed, "JSON with a truncated \\u escape: FormatException");
        }

        static string TempPath(string ext)
        {
            return System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "wpad-t-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ext);
        }

        static void FileChecks()
        {
            // Encoding: legacy ANSI (e.g. Windows-1251) files are detected and written back
            // byte-for-byte; UTF-8 BOMs are kept; plain UTF-8 stays without a BOM.
            byte[] ansi = new byte[] { (byte)'/', (byte)'/', (byte)' ', 0xC0, 0xC1, (byte)'\n' };
            System.Text.Encoding enc;
            string text = TextFile.Decode(ansi, out enc);
            Check(!(enc is System.Text.UTF8Encoding), "non-UTF-8 bytes decode with the ANSI code page");
            Check(BytesEqual(ansi, TextFile.Encode(text, enc)), "ANSI file re-encodes byte-for-byte");

            byte[] bom = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'x' };
            string bomText = TextFile.Decode(bom, out enc);
            Eq("x", bomText, "UTF-8 BOM is not part of the text");
            Check(BytesEqual(bom, TextFile.Encode(bomText, enc)), "UTF-8 BOM is kept on write");

            byte[] utf8 = System.Text.Encoding.UTF8.GetBytes("// Привет\n");
            string u = TextFile.Decode(utf8, out enc);
            Check(BytesEqual(utf8, TextFile.Encode(u, enc)), "BOM-less UTF-8 stays BOM-less");

            // Text the ANSI page cannot hold falls back to UTF-8 rather than turning into '?'.
            System.Text.Encoding cp1251 = System.Text.Encoding.GetEncoding(1251);
            Check(TextFile.EncodingFor("// Привет", cp1251) == cp1251, "1251 kept when it can hold the text");
            Check(TextFile.EncodingFor("// Сәлем", cp1251) is System.Text.UTF8Encoding,
                "falls back to UTF-8 for characters 1251 lacks");

            // Atomic write replaces content and leaves no temp files behind.
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wpad-dir-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                string f = System.IO.Path.Combine(dir, "wpad.dat");
                TextFile.Write(f, "one", TextFile.Utf8NoBom);
                string fp1 = TextFile.Fingerprint(f);
                TextFile.Write(f, "two", TextFile.Utf8NoBom);
                Eq("two", TextFile.Read(f), "atomic write replaces the content");
                Eq(1, System.IO.Directory.GetFiles(dir).Length, "atomic write leaves no temp file");
                Check(fp1 != TextFile.Fingerprint(f), "fingerprint changes with the content");
                Check(TextFile.Fingerprint(System.IO.Path.Combine(dir, "missing")) == null, "fingerprint of a missing file is null");

                // A corrupt history sidecar is moved aside, not fatal.
                string side = System.IO.Path.Combine(dir, "wpad.dat.history.json");
                System.IO.File.WriteAllText(side, "{\"Versions\":[{\"Id\":\"\\u12");
                string movedTo;
                Store rec = RuleStore.LoadOrRecover(side, out movedTo);
                Check(rec != null && rec.Versions.Count == 0, "corrupt sidecar: loads as empty history");
                Check(movedTo != null && System.IO.File.Exists(movedTo) && !System.IO.File.Exists(side),
                    "corrupt sidecar: kept aside under a new name");
                Store ok = RuleStore.LoadOrRecover(side, out movedTo);
                Check(ok != null && movedTo == null, "missing sidecar: empty history, nothing moved");

                // Two editors of the same file: saving merges the other's history instead of
                // dropping it.
                Store baseStore = new Store();
                RuleStore.Commit(baseStore, new RuleSet(), "a", "base");
                RuleStore.Save(side, baseStore);
                Store alice = RuleStore.Load(side);
                Store bob = RuleStore.Load(side);
                RuleStore.Commit(alice, new RuleSet(), "alice", "from alice");
                RuleStore.SaveMerged(side, alice);
                RuleStore.Commit(bob, new RuleSet(), "bob", "from bob");
                RuleStore.SaveMerged(side, bob);
                Store merged = RuleStore.Load(side);
                Eq(3, merged.Versions.Count, "merged history keeps base + alice + bob");
                Check(merged.Versions[1].Note == "from alice" && merged.Versions[2].Note == "from bob",
                    "merged history is in time order");
                Eq(3, bob.Versions.Count, "the saving editor sees the merged history too");
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
        }

        static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static void ShadowingChecks()
        {
            // Broad domain before narrow => the narrow rule is unreachable (CRITICAL).
            string broadFirst =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"PROXY p:8080\";\n" +
                "  if (dnsDomainIs(host, \".test.example.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report bf = Shadowing.Analyze(Imported(broadFirst));
            Check(Has(bf, "SHADOW"), "broad-before-narrow flagged as shadow");
            Check(bf.Count(Severity.Critical) >= 1, "shadow is critical");

            // Narrow exception before broad => valid (INFO, no critical).
            string narrowFirst =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".test.example.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Report nf = Shadowing.Analyze(Imported(narrowFirst));
            Check(Has(nf, "EXCEPTION"), "narrow-before-broad flagged as valid exception");
            Eq(0, nf.Count(Severity.Critical), "narrow-before-broad has no critical");

            // Exact duplicate, same action => redundant (WARNING).
            string dupSame =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Shadowing.Analyze(Imported(dupSame)), "DUP_REDUNDANT"), "redundant duplicate flagged");

            // Same condition, conflicting action => later rule never applies (CRITICAL).
            string dupConflict =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Shadowing.Analyze(Imported(dupConflict)), "DUP_CONFLICT"), "conflicting duplicate flagged");

            // Subnet containment: /8 before /16 inside it => shadow.
            string subnet =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isInNet(host, \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  if (isInNet(host, \"10.1.0.0\", \"255.255.0.0\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Shadowing.Analyze(Imported(subnet)), "SHADOW"), "broader subnet shadows narrower");

            // Composite OR rule shadows a leaf contained in one branch.
            string orShadow =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\") || dnsDomainIs(host, \".b.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".sub.a.com\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Check(Has(Shadowing.Analyze(Imported(orShadow)), "SHADOW"), "OR branch shadows contained leaf");

            // Unrelated domains => no findings (no false positives).
            string unrelated =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".b.com\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            Eq(0, Shadowing.Analyze(Imported(unrelated)).Findings.Count, "unrelated rules produce no findings");
        }

        static string SimPac()
        {
            return
                "function FindProxyForURL(url, host) {\n" +
                "  if (isPlainHostName(host)) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"PROXY p1:8080; DIRECT\";\n" +
                "  if (shExpMatch(url, \"http://ads.*/*\")) return \"PROXY block:1\";\n" +
                "  if (isInNet(host, \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  return \"PROXY edge:8080; DIRECT\";\n" +
                "}\n";
        }

        static void SimulatorChecks()
        {
            RuleSet rs = Imported(SimPac());

            // Plain hostname -> first rule fires.
            SimResult a = Simulator.Run(rs, new SimInput("http://intranet/", "intranet"));
            Check(a.Matched != null && a.Matched.Order == 0, "plain host matches rule 0");
            Check(a.ActionString() == "DIRECT", "rule 0 returns DIRECT");

            // Domain match -> second rule, with the proxy chain.
            SimResult b = Simulator.Run(rs, new SimInput("http://www.example.com/", "www.example.com"));
            Check(b.Matched != null && b.Matched.Order == 1, "domain host matches rule 1");
            Check(b.ActionString().Contains("PROXY p1:8080"), "rule 1 returns proxy chain");

            // URL glob match -> third rule.
            SimResult c = Simulator.Run(rs, new SimInput("http://ads.tracker.com/x.gif", "ads.tracker.com"));
            Check(c.Matched != null && c.Matched.Order == 2, "ads URL matches glob rule 2");

            // IP literal in 10/8 -> isInNet rule fires.
            SimResult d = Simulator.Run(rs, new SimInput("http://10.5.5.5/", "10.5.5.5"));
            Check(d.Matched != null && d.Matched.Order == 3, "10/8 IP matches isInNet rule 3");

            // External host needing DNS -> isInNet indeterminate, falls to default, flagged.
            SimResult e = Simulator.Run(rs, new SimInput("http://other.org/", "other.org"));
            Check(e.UsedDefault, "unknown host falls through to default");
            Check(e.ActionString().Contains("PROXY edge:8080"), "default action used");
            Check(e.HasIndeterminateBeforeMatch, "isInNet without DNS flagged indeterminate");

            // Disabled rule is skipped and noted in the trace.
            rs.Rules[0].Enabled = false;
            SimResult f = Simulator.Run(rs, new SimInput("http://intranet/", "intranet"));
            Check(f.Trace.Count > 0 && f.Trace[0].Reason.Contains("disabled"), "disabled rule noted in trace");
            Check(f.Matched == null || f.Matched.Order != 0, "disabled rule 0 does not fire");
        }

        // Analysis must agree with what browsers do (the Chrome / Firefox reference PAC
        // helpers): a false "unreachable" blocks saving, a wrong simulation misleads.
        static void AnalysisAccuracyChecks()
        {
            string h = "function FindProxyForURL(url, host) {\n";
            string t = "  return \"DIRECT\";\n}\n";

            // localHostOrDomainIs matches the full name or a leading part of it — not a suffix.
            Report lh = Shadowing.Analyze(Imported(h +
                "  if (localHostOrDomainIs(host, \"example.com\")) return \"DIRECT\";\n" +
                "  if (localHostOrDomainIs(host, \"www.example.com\")) return \"PROXY p:1\";\n" + t));
            Check(!Has(lh, "SHADOW"), "localHostOrDomainIs: no false 'unreachable'");
            Report lh2 = Shadowing.Analyze(Imported(h +
                "  if (localHostOrDomainIs(host, \"www.example.com\")) return \"DIRECT\";\n" +
                "  if (localHostOrDomainIs(host, \"www\")) return \"PROXY p:1\";\n" + t));
            Check(Has(lh2, "SHADOW"), "localHostOrDomainIs: 'www' is covered by 'www.example.com'");

            // dnsDomainIs compares exactly: a mixed-case domain never matches a lower-case host.
            Report dc = Shadowing.Analyze(Imported(h +
                "  if (dnsDomainIs(host, \".EXAMPLE.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".a.example.com\")) return \"PROXY p:1\";\n" + t));
            Check(!Has(dc, "SHADOW"), "dnsDomainIs: '.EXAMPLE.com' does not shadow '.a.example.com'");
            Check(Has(Validator.Validate(Imported(h + "  if (dnsDomainIs(host, \".EXAMPLE.com\")) return \"DIRECT\";\n" + t)),
                "DOMAIN_CASE"), "upper-case domain is flagged (never matches)");
            Check(Has(Validator.Validate(Imported(h + "  if (dnsDomainIs(host, \"example.com\")) return \"DIRECT\";\n" + t)),
                "DOMAIN_SUFFIX"), "domain without leading dot is noted (also matches notexample.com)");
            Check(!Has(Validator.Validate(Imported(h + "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" + t)),
                "DOMAIN_SUFFIX"), "'.example.com' is not noted");

            // Simulator: the subject decides what is matched.
            RuleSet sub = Imported(h +
                "  if (shExpMatch(myIpAddress(), \"10.1.*\")) return \"PROXY branch:3128\";\n" +
                "  if (shExpMatch(dnsResolve(host), \"10.*\")) return \"PROXY dc:3128\";\n" +
                "  return \"PROXY main:3128\";\n}\n");
            SimInput withIp = new SimInput("http://www.example.com/", "www.example.com");
            withIp.MyIp = "10.1.2.3";
            SimResult s1 = Simulator.Run(sub, withIp);
            Check(s1.Matched != null && s1.Matched.Order == 0, "simulator: shExpMatch(myIpAddress()) uses the client IP");
            SimResult s2 = Simulator.Run(sub, new SimInput("http://www.example.com/", "www.example.com"));
            Check(s2.Trace[0].Result == Tri.Unknown && s2.Trace[1].Result == Tri.Unknown,
                "simulator: unknown client IP / DNS result is indeterminate, not false");

            // Simulator: case-sensitive like browsers; host lower-cased, URL path keeps its case.
            RuleSet cs = Imported(h +
                "  if (shExpMatch(url, \"*/Admin/*\")) return \"PROXY a:1\";\n" +
                "  if (dnsDomainIs(host, \".EXAMPLE.com\")) return \"PROXY b:1\";\n" + t);
            Check(Simulator.Run(cs, new SimInput("http://x.example.com/admin/", "x.example.com")).UsedDefault,
                "simulator: shExpMatch is case-sensitive; an upper-case domain never matches");
            SimResult up = Simulator.Run(cs, new SimInput("HTTP://X.Example.COM/Admin/", "X.Example.COM"));
            Check(up.Matched != null && up.Matched.Order == 0, "simulator: scheme/host lower-cased, path case kept");

            // Simulator: isResolvable needs DNS -> indeterminate unless the host is an IP.
            RuleSet res = Imported(h + "  if (!isResolvable(host)) return \"DIRECT\";\n" + t);
            Check(Simulator.Run(res, new SimInput("http://x.example.com/", "x.example.com")).Trace[0].Result == Tri.Unknown,
                "simulator: isResolvable of a name is indeterminate");
            Check(Simulator.Run(res, new SimInput("http://10.0.0.1/", "10.0.0.1")).Trace[0].Result == Tri.False,
                "simulator: an IP literal is resolvable");
        }

        static void StorageChecks()
        {
            string pacA =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            string pacB =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".a.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".b.com\")) return \"PROXY p:8080\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";

            Store store = new Store();
            store.Current = new RuleSet();

            RuleSet a = Imported(pacA);
            VersionEntry v1 = RuleStore.Commit(store, a, "admin", "initial");
            RuleSet b = Imported(pacB);
            RuleStore.Commit(store, b, "admin", "add b.com");

            Eq(2, store.Current.Rules.Count, "current is latest commit (2 rules)");
            Eq(2, store.Versions.Count, "two versions recorded");
            Eq(2, store.Audit.Count, "two audit entries after two commits");

            // Rollback to the first version restores the 1-rule state.
            Check(RuleStore.Rollback(store, v1.Id, "admin"), "rollback succeeds");
            Eq(1, store.Current.Rules.Count, "rollback restored 1-rule set");
            Eq(3, store.Audit.Count, "rollback appended audit entry");

            // Save + load round-trip preserves current, versions and audit.
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "wpad-store-test-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            try
            {
                RuleStore.Save(path, store);
                Store reloaded = RuleStore.Load(path);
                Eq(1, reloaded.Current.Rules.Count, "reloaded current rule count");
                Eq(2, reloaded.Versions.Count, "reloaded version count");
                Eq(3, reloaded.Audit.Count, "reloaded audit count");
                Eq("dnsDomainIs", reloaded.Current.Rules[0].Condition.Fn, "reloaded condition intact");
            }
            finally
            {
                try { System.IO.File.Delete(path); } catch { }
            }

            // Diff detects added / removed / changed rules (same Ids preserved via copy).
            RuleSet baseSet = Imported(pacB);
            RuleSet edited = Json.Deserialize<RuleSet>(Json.Stringify(baseSet, false));
            edited.Rules[0].Action = ActionText.Parse("PROXY changed:1"); // changed
            edited.Rules.RemoveAt(1);                                     // removed b.com
            Rule added = new Rule();
            added.Id = "newrule0001";
            List<string> dargs = new List<string>(); dargs.Add(".c.com");
            added.Condition = Condition.Single("dnsDomainIs", dargs, false);
            added.Condition.Subject = "host";
            added.Action = ActionText.Parse("DIRECT");
            edited.Rules.Add(added);

            DiffResult diff = RuleStore.Diff(baseSet, edited);
            Eq(1, diff.Added.Count, "diff: one added rule");
            Eq(1, diff.Removed.Count, "diff: one removed rule");
            Eq(1, diff.Changed.Count, "diff: one changed rule");
            Check(!diff.IsEmpty, "diff is non-empty");

            // Identical sets diff to nothing.
            DiffResult same = RuleStore.Diff(baseSet, Json.Deserialize<RuleSet>(Json.Stringify(baseSet, false)));
            Check(same.IsEmpty, "identical sets diff empty");
        }

        static void DuplicateAndDnsChecks()
        {
            // Existing broad domain ".example.com"; adding a narrower "test.example.com" must warn.
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            RuleSet rs = Imported(pac);

            List<string> da = new List<string>(); da.Add("test.example.com");
            Condition narrow = Condition.Single("dnsDomainIs", da, false); narrow.Subject = "host";
            List<Overlap> w1 = Shadowing.CheckCandidate(rs, narrow);
            Check(w1.Count == 1 && w1[0].Kind == OverlapKind.CoveredBy && w1[0].Order == 0,
                "duplicate guard warns: test.example.com already covered by .example.com (rule 0)");

            List<string> db = new List<string>(); db.Add(".other.com");
            Condition unrelated = Condition.Single("dnsDomainIs", db, false); unrelated.Subject = "host";
            Check(Shadowing.CheckCandidate(rs, unrelated).Count == 0, "duplicate guard quiet for unrelated domain");

            // Moving a rule fixes a broad-before-narrow shadow and renumbers.
            RuleSet mv = Imported(
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".example.com\")) return \"DIRECT\";\n" +
                "  if (dnsDomainIs(host, \".a.example.com\")) return \"PROXY p:1\";\n" +
                "  return \"DIRECT\";\n}\n");
            Check(Has(Shadowing.Analyze(mv), "SHADOW"), "move: broad rule first shadows the narrow one");
            Eq(0, mv.MoveRule(1, -1), "move: rule 1 moves up to index 0");
            Check(!Has(Shadowing.Analyze(mv), "SHADOW") && mv.Rules[0].Order == 0 && mv.Rules[1].Order == 1,
                "move: no shadow after moving, orders renumbered");
            Eq(-1, mv.MoveRule(0, -1), "move: the first rule cannot move up");

            // DNS name extraction strips the leading dot and dedupes.
            string pac2 =
                "function FindProxyForURL(url, host) {\n" +
                "  if (dnsDomainIs(host, \".example.com\") || dnsDomainIs(host, \"a.b.com\")) return \"DIRECT\";\n" +
                "  if (isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")) return \"DIRECT\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            List<string> names = DnsCheck.NamesFrom(Imported(pac2));
            Eq(2, names.Count, "DNS names: two domains (IP rule ignored)");
            Check(names.Contains("example.com"), "DNS names: leading dot stripped");
            Check(names.Contains("a.b.com"), "DNS names: plain domain kept");
        }

        static void LineMapChecks()
        {
            // A typo'd predicate ("dnsDomainls") parses structurally but is an unknown call,
            // so the security pass flags it by source line. The generator's line map must let
            // the UI translate that line back to the rule order (here: rule 1).
            string pac =
                "function FindProxyForURL(url, host) {\n" +
                "  if (isPlainHostName(host)) return \"DIRECT\";\n" +
                "  if (dnsDomainls(host, \".x.com\")) return \"PROXY p:1\";\n" +
                "  return \"DIRECT\";\n" +
                "}\n";
            RuleSet rs = Imported(pac);
            Eq(2, rs.Rules.Count, "line-map: both rules recognized");

            Dictionary<int, int> map;
            string src = PacGenerator.Generate(rs, out map);
            Report safety = Safety.Analyze(src);

            Finding hit = null;
            for (int i = 0; i < safety.Findings.Count; i++)
                if (safety.Findings[i].Code == "SEC_UNKNOWN_CALL") { hit = safety.Findings[i]; break; }
            Check(hit != null, "line-map: unknown-call warning surfaced");
            Check(hit != null && hit.Line > 0, "line-map: finding carries a source line");

            int order = -99;
            bool mapped = hit != null && map.TryGetValue(hit.Line, out order);
            Check(mapped, "line-map: finding's line is in the rule line map");
            Eq(1, order, "line-map: line resolves to rule order 1");
        }

        static Condition Cond(string text)
        {
            return PacImporter.Import("function FindProxyForURL(url, host) {\n if (" + text + ") return \"DIRECT\";\n return \"DIRECT\";\n}\n").RuleSet.Rules[0].Condition;
        }

        static string Term(TermType type, string value)
        {
            string error;
            ConditionTerm t = ConditionList.Create(type, value, out error);
            return t != null ? t.Key() : "error";
        }

        static void ConditionListChecks()
        {
            string[] same = {
                "dnsDomainIs(host, \".a.com\")", "shExpMatch(host, \"*.a.com\")", "shExpMatch(url, \"http://a/*\")",
                "isInNet(myIpAddress(), \"10.0.0.0\", \"255.0.0.0\")", "isInNet(host, \"10.1.0.0\", \"255.255.0.0\")",
                "isInNet(host, \"10.1.0.0\", \"255.0.255.0\")", "isInNet(dnsResolve(host), \"10.1.0.0\", \"255.255.0.0\")",
                "isInNet(myIpAddress(), \"10.1.0.0\", \"255.255.000.0\")", "isPlainHostName(host)", "!isPlainHostName(host)",
                "localHostOrDomainIs(host, \"www.a.com\")", "dnsDomainIs(url, \".a.com\")", "shExpMatch(x, \"a\")",
                "dnsDomainIs(host, \" a\\\"b \")", "timeRange(8, 17)", "dnsDomainIs(host, \".a.com\") && isPlainHostName(host)" };
            string all = "";
            foreach (string text in same)
            {
                Condition c = Cond(text);
                List<ConditionTerm> terms = ConditionList.Read(c);
                if (terms != null) Eq(PacGenerator.GenCondition(c), PacGenerator.GenCondition(ConditionList.Write(terms)), "list: written back as it was");
                all += (all.Length > 0 ? " || " : "") + (text.Contains("&&") ? "(" + text + ")" : text);
            }
            List<ConditionTerm> list = ConditionList.Read(Cond(all));
            Eq(same.Length, list.Count, "list: one line per part");
            Eq(PacGenerator.GenCondition(Cond(all)), PacGenerator.GenCondition(ConditionList.Write(list)), "list: mixed condition written back as it was");
            string types = "";
            foreach (ConditionTerm t in list) types += (int)t.Type;
            Eq("0123446656666066", types, "list: types");
            Eq("10.0.0.0/8", list[3].Value, "list: subnet shown short");
            Eq("10.1.0.0/255.0.255.0", list[5].Value, "list: unusual mask shown whole");
            Check(ConditionList.Read(Cond("dnsDomainIs(host, \".a.com\") && isPlainHostName(host)")) == null, "list: AND is text");
            Check(ConditionList.Read(Cond("!(isPlainHostName(host) || dnsDomainIs(host, \".a.com\"))")) == null, "list: negated list is text");
            Eq("isInNet(myIpAddress(), \"10.0.0.5\", \"255.255.255.255\")", Term(TermType.ClientSubnet, " 10.0.0.5 "), "list: single address");
            Eq("isInNet(host, \"10.0.0.0\", \"255.255.254.0\")", Term(TermType.SiteSubnet, "10.0.0.0/23"), "list: new subnet");
            foreach (string bad in new string[] { "10.0.0/24", "10.0.0.0/33", "10.0.0.256/8", "010.0.0.0/8", "10.0.0.0/", "" })
                Eq("error", Term(TermType.ClientSubnet, bad), "list: bad subnet " + bad);
            foreach (string bad in new string[] { "*.a.com", "http://a.com", "a.com:80", "a b", "\"a.com\"" })
                Eq("error", Term(TermType.Domain, bad), "list: bad domain " + bad);
            Eq(3, ConditionList.Split(TermType.Domain, " a.com, b.com;\r\nc.com ").Length, "list: pasted values split");
            Eq(1, ConditionList.Split(TermType.UrlPattern, "http://a/x,y;z*").Length, "list: pattern keeps its commas");

            string error;
            Eq("PROXY p.a.com:80; SOCKS s:1; DIRECT", ActionText.Format(ActionText.ParseTyped("p.a.com:80; socks s:1; direct", out error)), "typed action");
            foreach (string bad in new string[] { "", "p.a.com", "FOO p:80", "p:0", "p:70000", "a b:80", "DIRECT x", "PROXY" })
                Check(ActionText.ParseTyped(bad, out error) == null && error != null, "typed action refused: " + bad);

            Eq("http://www.a.com/", WebAddress.Normalize(" WWW.a.com "), "address: scheme and slash added");
            Eq("https://a.com/?Q=1", WebAddress.Normalize("https://A.com?Q=1"), "address: slash before the query");
            Eq("http://a.com:81/P", WebAddress.Normalize("a.com:81/P"), "address: port and path kept");
            Eq("a.com", WebAddress.HostOf("http://u@a.com:81/P@x"), "address: host");
            Eq("", WebAddress.HostOf(WebAddress.Normalize("http://")), "address: no host");

            RuleSet rs = PacImporter.Import("function FindProxyForURL(url, host) {\n if (dnsDomainIs(host, \".a.com\") || shExpMatch(host, \"*.b.com\")) return \"PROXY p:1\";\n return \"DIRECT\";\n}\n").RuleSet;
            SimResult hit = Simulator.Run(rs, new SimInput("http://x.b.com/", "x.b.com"));
            Eq("shExpMatch(host, \"*.b.com\")", hit.Trace[0].Term, "simulator: names the part that matched");
            Eq("matched", hit.Trace[0].Reason, "simulator: reason unchanged");
        }

        static void WorkspaceChecks()
        {
            // Each file's history sidecar sits next to it as "<file>.history.json".
            Eq("C:\\x\\wpad.dat.history.json", RuleStore.SidecarPath("C:\\x\\wpad.dat"),
                "sidecar path is <file>.history.json");

            // The workspace list (open files + active) round-trips through JSON.
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "wpad-ws-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
            try
            {
                WorkspaceState ws = new WorkspaceState();
                ws.OpenFiles.Add("C:\\a\\one.dat");
                ws.OpenFiles.Add("C:\\b\\two.pac");
                ws.ActiveFile = "C:\\b\\two.pac";
                ws.Theme = "dark";
                ws.HistoryDir = "D:\\hist";
                ws.FindingsHeight = 240;
                RuleStore.SaveWorkspace(tmp, ws);

                WorkspaceState back = RuleStore.LoadWorkspace(tmp);
                Eq(2, back.OpenFiles.Count, "workspace: two open files round-trip");
                Check(back.OpenFiles.Contains("C:\\a\\one.dat"), "workspace: first file kept");
                Eq("C:\\b\\two.pac", back.ActiveFile, "workspace: active file kept");
                Eq("dark", back.Theme, "workspace: theme kept");
                Eq("D:\\hist", back.HistoryDir, "workspace: history folder kept");
                Eq(240, back.FindingsHeight, "workspace: height of the problems list kept");

                // A workspace written before themes existed loads with no theme (=> "system"), and
                // the language that versions up to 1.1.0 kept is ignored.
                System.IO.File.WriteAllText(tmp, "{ \"OpenFiles\": [], \"Language\": \"ru\" }");
                Check(RuleStore.LoadWorkspace(tmp).Theme == null, "workspace: old file has no theme");
            }
            finally
            {
                try { System.IO.File.Delete(tmp); } catch { }
            }

            // History lives in a history folder, not next to the PAC (usually the web server's
            // folder, where anyone could download it). One file per PAC path.
            string hp = RuleStore.HistoryPath("C:\\inetpub\\wwwroot\\wpad.dat", "D:\\hist");
            Check(hp.StartsWith("D:\\hist\\wpad.dat-") && hp.EndsWith(".history.json"), "history path: <dir>\\<name>-<hash>.history.json");
            Eq(hp, RuleStore.HistoryPath("c:\\INETPUB\\wwwroot\\WPAD.dat", "D:\\hist"), "history path: same file, other case => same history");
            Check(hp != RuleStore.HistoryPath("C:\\site2\\wpad.dat", "D:\\hist"), "history path: two files named wpad.dat stay apart");

            // A history file found next to the PAC (the old place) moves into the history folder,
            // merging with what is already there.
            string mdir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wpad-mig-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            System.IO.Directory.CreateDirectory(mdir);
            try
            {
                string pacFile = System.IO.Path.Combine(mdir, "wpad.dat");
                System.IO.File.WriteAllText(pacFile, "");
                string histDir = System.IO.Path.Combine(mdir, "history");     // does not exist yet
                Store legacy = new Store();
                RuleStore.Commit(legacy, new RuleSet(), "a", "old place");
                RuleStore.Save(RuleStore.SidecarPath(pacFile), legacy);
                Store already = new Store();
                RuleStore.Commit(already, new RuleSet(), "b", "new place");
                RuleStore.Save(RuleStore.HistoryPath(pacFile, histDir), already);   // creates the folder

                Check(RuleStore.MigrateLegacySidecar(pacFile, histDir), "migration: reports a move");
                Check(!System.IO.File.Exists(RuleStore.SidecarPath(pacFile)), "migration: nothing left next to the PAC");
                Eq(2, RuleStore.Load(RuleStore.HistoryPath(pacFile, histDir)).Versions.Count, "migration: histories merged");
                Check(!RuleStore.MigrateLegacySidecar(pacFile, histDir), "migration: nothing to do the second time");
            }
            finally
            {
                try { System.IO.Directory.Delete(mdir, true); } catch { }
            }

            // A missing workspace file loads as empty, not null.
            WorkspaceState none = RuleStore.LoadWorkspace(
                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-ws-" +
                    Guid.NewGuid().ToString("N") + ".json"));
            Check(none != null && none.OpenFiles.Count == 0, "workspace: missing file => empty list");
        }
    }
}
