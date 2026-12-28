using System;
using System.Collections.Generic;

namespace WpadManager.Core.Parser
{
    public class ParseError : Exception
    {
        public int Offset;
        public int Line;
        public ParseError(string msg, int offset, int line) : base(msg) { Offset = offset; Line = line; }
    }

    // Recursive-descent parser for the PAC JavaScript subset, with standard
    // operator-precedence climbing for expressions. Produces an AST (see Ast.cs).
    public class JsParser
    {
        private readonly List<Token> _t;
        private int _p;

        // Syntactic nesting (blocks, parentheses, unary operators, call arguments) deeper
        // than this is a parse error. Real PAC files nest a handful of levels; without a cap
        // a crafted file would overflow the stack, which .NET cannot catch. Long flat lists
        // such as "a || b || c ..." are parsed iteratively and do not count.
        private const int MaxDepth = 200;
        private int _depth;
        private int _loops;   // loops around the current statement, within its function

        // Reserved words the subset parser has no grammar for. It would misread them as
        // plain identifiers (e.g. `while (x) {}` as a call to "while"), so seeing one
        // means our AST no longer matches what the browser executes. Safety reports them.
        internal static readonly HashSet<string> UnsupportedKeywords = new HashSet<string>(new string[] {
            "new", "delete", "typeof", "void", "in", "instanceof", "while", "for", "do",
            "switch", "case", "default", "break", "continue", "try", "catch", "finally",
            "throw", "with", "class", "const", "let", "yield", "await", "export",
            "debugger", "super", "extends", "function", "else", "arguments" }, StringComparer.Ordinal);

        private readonly List<int> _unsupported = new List<int>();   // where they were seen

        public JsParser(List<Token> tokens) { _t = tokens; _p = 0; }

        private void Enter()
        {
            if (++_depth > MaxDepth)
                throw new ParseError("Nesting is too deep (more than " + MaxDepth + " levels)", Cur.Start, Cur.Line);
        }

        private void Leave() { _depth--; }

        public static Program ParseSource(string source)
        {
            Lexer lex = new Lexer(source);
            List<Token> toks = lex.Tokenize();
            JsParser parser = new JsParser(toks);
            Program prog = parser.ParseProgram();
            prog.Comments = lex.Comments;
            return prog;
        }

        // True when `text` is exactly one operand — an identifier (host), a call
        // (myIpAddress(), dnsResolve(host)) or a member access — and nothing else: no second
        // statement, no operators, no comments. Used to vet a condition's Subject before it
        // is written back out as code, since a stored model can be hand-edited.
        public static bool IsSimpleOperand(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            Program p;
            try { p = ParseSource(text); }
            catch (ParseError) { return false; }
            catch (LexError) { return false; }
            if (p.Body.Count != 1 || p.Comments.Count != 0) return false;
            ExpressionStatement es = p.Body[0] as ExpressionStatement;
            if (es == null || es.End != es.Expr.End) return false;   // no trailing ';'
            return es.Expr is Identifier || es.Expr is CallExpr || es.Expr is MemberExpr;
        }

        private Token Cur { get { return _t[_p]; } }
        private bool AtEof { get { return Cur.Kind == TokKind.Eof; } }

        private bool IsPunc(string s) { return Cur.Kind == TokKind.Punc && Cur.Text == s; }
        private bool IsIdent(string s) { return Cur.Kind == TokKind.Ident && Cur.Text == s; }

        private Token Next() { Token t = _t[_p]; if (_p < _t.Count - 1) _p++; return t; }

        private Token Expect(string s)
        {
            if (Cur.Text != s || (Cur.Kind != TokKind.Punc && Cur.Kind != TokKind.Ident))
                throw new ParseError("Expected '" + s + "' but found '" + Cur.Text + "'", Cur.Start, Cur.Line);
            return Next();
        }

        private Token PrevToken() { return _t[_p > 0 ? _p - 1 : 0]; }

        // ---------- Statements ----------

        public Program ParseProgram()
        {
            Program prog = new Program();
            prog.Start = Cur.Start;
            prog.Line = Cur.Line;
            while (!AtEof)
            {
                Node n = ParseStatement();
                if (n != null) prog.Body.Add(n);
            }
            prog.Unsupported = _unsupported;
            prog.End = Cur.End;
            prog.EndLine = Cur.Line;
            return prog;
        }

        private Node ParseStatement()
        {
            Enter();
            Node n = ParseStatementInner();
            Leave();
            return n;
        }

        private Node ParseStatementInner()
        {
            if (IsPunc(";")) { Next(); return null; }
            if (IsPunc("{")) return ParseBlock();
            if (IsIdent("function")) return ParseFunctionDecl();
            if (IsIdent("if")) return ParseIf();
            if (IsIdent("return")) return ParseReturn();
            if (IsIdent("var")) return ParseVar();
            if (IsIdent("for")) return ParseFor();
            if (IsIdent("break") || IsIdent("continue")) return ParseJump();
            return ParseExpressionStatement();
        }

        // Take the ";" that ends a statement. It may be left out only before "}", at the end of
        // the file or at a line break; a browser rejects the whole file otherwise.
        private void EndStatement(Node s)
        {
            if (IsPunc(";")) { Token sc = Next(); s.End = sc.End; s.EndLine = sc.Line; }
            else if (!IsPunc("}") && !AtEof && Cur.Line == PrevToken().Line && _unsupported.Count == 0)
                throw new ParseError("Expected ';' but found '" + Cur.Text + "'", Cur.Start, Cur.Line);
        }

        private FunctionDecl ParseFunctionDecl()
        {
            Token kw = Next(); // function
            FunctionDecl fn = new FunctionDecl();
            fn.Start = kw.Start; fn.Line = kw.Line;
            if (Cur.Kind == TokKind.Ident) fn.Name = Next().Text;
            Expect("(");
            while (!IsPunc(")") && !AtEof)
            {
                if (Cur.Kind == TokKind.Ident) fn.Params.Add(Next().Text);
                if (IsPunc(",")) Next();
                else break;
            }
            Expect(")");
            int outer = _loops;
            _loops = 0;
            fn.Body = ParseBlock();
            _loops = outer;
            fn.End = fn.Body.End; fn.EndLine = fn.Body.EndLine;
            return fn;
        }

        private Block ParseBlock()
        {
            Token open = Expect("{");
            Block b = new Block();
            b.Start = open.Start; b.Line = open.Line;
            while (!IsPunc("}") && !AtEof)
            {
                Node n = ParseStatement();
                if (n != null) b.Body.Add(n);
            }
            Token close = Expect("}");
            b.End = close.End; b.EndLine = close.Line;
            return b;
        }

        private IfStatement ParseIf()
        {
            Token kw = Next(); // if
            IfStatement s = new IfStatement();
            s.Start = kw.Start; s.Line = kw.Line;
            Expect("(");
            s.Test = ParseExpression();
            Expect(")");
            s.Then = ParseStatement();
            Node endNode = s.Then;
            if (IsIdent("else"))
            {
                Next();
                s.Else = ParseStatement();
                endNode = s.Else;
            }
            if (endNode != null) { s.End = endNode.End; s.EndLine = endNode.EndLine; }
            else { s.End = PrevToken().End; s.EndLine = PrevToken().Line; }
            return s;
        }

        private ReturnStatement ParseReturn()
        {
            Token kw = Next(); // return
            ReturnStatement s = new ReturnStatement();
            s.Start = kw.Start; s.Line = kw.Line;
            // A line break right after "return" ends the statement in JavaScript: the value on
            // the next line is never returned.
            if (!IsPunc(";") && !IsPunc("}") && !AtEof && Cur.Line == kw.Line)
                s.Argument = ParseExpression();
            s.End = PrevToken().End; s.EndLine = PrevToken().Line;
            EndStatement(s);
            return s;
        }

        private Node ParseFor()
        {
            Token kw = Next(); // for
            Expect("(");
            List<Node> init = new List<Node>();
            if (IsIdent("var")) init.Add(ParseVarNames());
            else if (!IsPunc(";")) init = ParseExpressionList();

            Node result;
            if (IsIdent("in"))
            {
                VarStatement vs = init.Count == 1 ? init[0] as VarStatement : null;
                if (init.Count != 1 || !(init[0] is Identifier || (vs != null && vs.Names.Count == 1 && vs.Inits[0] == null)))
                    throw new ParseError("Unsupported form of for...in", kw.Start, kw.Line);
                Next();
                ForInStatement fi = new ForInStatement();
                fi.Target = init[0];
                fi.Obj = ParseExpression();
                Expect(")");
                fi.Body = ParseLoopBody();
                result = fi;
            }
            else
            {
                ForStatement f = new ForStatement();
                f.Init = init;
                Expect(";");
                if (!IsPunc(";")) f.Test = ParseExpression();
                Expect(";");
                if (!IsPunc(")")) f.Update = ParseExpressionList();
                Expect(")");
                f.Body = ParseLoopBody();
                result = f;
            }
            result.Start = kw.Start; result.Line = kw.Line;
            result.End = PrevToken().End; result.EndLine = PrevToken().Line;
            return result;
        }

        private Node ParseLoopBody()
        {
            if (AtEof) throw new ParseError("The loop has no body", Cur.Start, Cur.Line);
            _loops++;
            Node body = ParseStatement();
            _loops--;
            return body;
        }

        private List<Node> ParseExpressionList()
        {
            List<Node> list = new List<Node>();
            list.Add(ParseExpression());
            while (IsPunc(",")) { Next(); list.Add(ParseExpression()); }
            return list;
        }

        private JumpStatement ParseJump()
        {
            Token kw = Next(); // break, continue
            if (_loops == 0) throw new ParseError("'" + kw.Text + "' outside a loop", kw.Start, kw.Line);
            if (Cur.Kind == TokKind.Ident && Cur.Line == kw.Line)
                throw new ParseError("Labels are not supported", Cur.Start, Cur.Line);
            JumpStatement s = new JumpStatement();
            s.IsBreak = kw.Text == "break";
            s.Start = kw.Start; s.Line = kw.Line; s.End = kw.End; s.EndLine = kw.Line;
            EndStatement(s);
            return s;
        }

        private VarStatement ParseVar()
        {
            VarStatement s = ParseVarNames();
            EndStatement(s);
            return s;
        }

        // "var a = 1, b" without the closing ";".
        private VarStatement ParseVarNames()
        {
            Token kw = Next(); // var
            VarStatement s = new VarStatement();
            s.Start = kw.Start; s.Line = kw.Line;
            while (true)
            {
                if (Cur.Kind != TokKind.Ident) break;
                s.Names.Add(Next().Text);
                if (IsPunc("="))
                {
                    Next();
                    s.Inits.Add(ParseExpression());
                }
                else s.Inits.Add(null);
                if (IsPunc(",")) { Next(); continue; }
                break;
            }
            s.End = PrevToken().End; s.EndLine = PrevToken().Line;
            return s;
        }

        private ExpressionStatement ParseExpressionStatement()
        {
            ExpressionStatement s = new ExpressionStatement();
            s.Start = Cur.Start; s.Line = Cur.Line;
            s.Expr = ParseExpression();
            s.End = PrevToken().End; s.EndLine = PrevToken().Line;
            EndStatement(s);
            return s;
        }

        // ---------- Expressions (precedence climbing) ----------

        private Node ParseExpression() { return ParseAssignment(); }

        private Node ParseAssignment()
        {
            Enter();
            Node left = ParseConditional();
            if (IsPunc("=") || IsPunc("+=") || IsPunc("-=") || IsPunc("*=") || IsPunc("/="))
            {
                // Also keeps out "[a, b] = ...", which assigns to variables we would not see.
                RequireAssignable(left);
                string op = Next().Text;
                Node right = ParseAssignment();
                left = MakeBinary(op, left, right);
            }
            Leave();
            return left;
        }

        private void RequireAssignable(Node target)
        {
            if (!(target is Identifier) && !(target is MemberExpr))
                throw new ParseError("Cannot assign to this expression", Cur.Start, Cur.Line);
        }

        private Node ParseConditional()
        {
            Node test = ParseLogicalOr();
            if (IsPunc("?"))
            {
                Next();
                Node cons = ParseAssignment();
                Expect(":");
                Node alt = ParseAssignment();
                ConditionalExpr c = new ConditionalExpr();
                c.Test = test; c.Consequent = cons; c.Alternate = alt;
                c.Start = test.Start; c.Line = test.Line; c.End = alt.End; c.EndLine = alt.EndLine;
                return c;
            }
            return test;
        }

        private Node ParseLogicalOr()
        {
            Node left = ParseLogicalAnd();
            while (IsPunc("||"))
            {
                Next();
                Node right = ParseLogicalAnd();
                left = MakeLogical("||", left, right);
            }
            return left;
        }

        private Node ParseLogicalAnd()
        {
            Node left = ParseEquality();
            while (IsPunc("&&"))
            {
                Next();
                Node right = ParseEquality();
                left = MakeLogical("&&", left, right);
            }
            return left;
        }

        private Node ParseEquality()
        {
            Node left = ParseRelational();
            while (IsPunc("==") || IsPunc("!=") || IsPunc("===") || IsPunc("!=="))
            {
                string op = Next().Text;
                Node right = ParseRelational();
                left = MakeBinary(op, left, right);
            }
            return left;
        }

        private Node ParseRelational()
        {
            Node left = ParseAdditive();
            while (IsPunc("<") || IsPunc(">") || IsPunc("<=") || IsPunc(">="))
            {
                string op = Next().Text;
                Node right = ParseAdditive();
                left = MakeBinary(op, left, right);
            }
            return left;
        }

        private Node ParseAdditive()
        {
            Node left = ParseMultiplicative();
            while (IsPunc("+") || IsPunc("-"))
            {
                string op = Next().Text;
                Node right = ParseMultiplicative();
                left = MakeBinary(op, left, right);
            }
            return left;
        }

        private Node ParseMultiplicative()
        {
            Node left = ParseUnary();
            while (IsPunc("*") || IsPunc("/") || IsPunc("%"))
            {
                string op = Next().Text;
                Node right = ParseUnary();
                left = MakeBinary(op, left, right);
            }
            return left;
        }

        private Node ParseUnary()
        {
            if (IsPunc("++") || IsPunc("--"))
            {
                Token op = Next();
                return MakeUpdate(op, ParsePostfix(), op, PrevToken());
            }
            if (IsPunc("!") || IsPunc("-") || IsPunc("+"))
            {
                Token op = Next();
                Enter();
                Node arg = ParseUnary();
                Leave();
                UnaryExpr u = new UnaryExpr();
                u.Op = op.Text; u.Arg = arg;
                u.Start = op.Start; u.Line = op.Line; u.End = arg.End; u.EndLine = arg.EndLine;
                return u;
            }
            Node value = ParsePostfix();
            // On the next line "++" belongs to what follows it.
            if ((IsPunc("++") || IsPunc("--")) && Cur.Line == PrevToken().Line)
            {
                Token first = new Token();
                first.Start = value.Start; first.Line = value.Line;
                Token op = Next();
                return MakeUpdate(op, value, first, op);
            }
            return value;
        }

        private Node MakeUpdate(Token op, Node arg, Token first, Token last)
        {
            RequireAssignable(arg);
            UpdateExpr u = new UpdateExpr();
            u.Op = op.Text; u.Arg = arg;
            u.Start = first.Start; u.Line = first.Line; u.End = last.End; u.EndLine = last.Line;
            return u;
        }

        private Node ParsePostfix()
        {
            Node node = ParsePrimary();
            for (int links = 0; ; links++)
            {
                // a.b().c()... is as deep a tree as the chain is long.
                if (links > MaxDepth)
                    throw new ParseError("The chain of calls is too long (more than " + MaxDepth + ")", Cur.Start, Cur.Line);
                if (IsPunc("."))
                {
                    Next();
                    if (Cur.Kind != TokKind.Ident)
                        throw new ParseError("Expected property name", Cur.Start, Cur.Line);
                    Token prop = Next();
                    MemberExpr m = new MemberExpr();
                    m.Obj = node; m.Prop = prop.Text;
                    m.Start = node.Start; m.Line = node.Line; m.End = prop.End; m.EndLine = prop.Line;
                    node = m;
                }
                else if (IsPunc("("))
                {
                    Next();
                    CallExpr call = new CallExpr();
                    call.Callee = node;
                    call.Start = node.Start; call.Line = node.Line;
                    while (!IsPunc(")") && !AtEof)
                    {
                        call.Args.Add(ParseAssignment());
                        if (IsPunc(",")) Next();
                        else break;
                    }
                    Token close = Expect(")");
                    call.End = close.End; call.EndLine = close.Line;
                    node = call;
                }
                else if (IsPunc("["))
                {
                    // index access (rare in PAC). The index expression MUST stay in the AST:
                    // dropping it would hide e.g. host[eval("...")] from the Safety pass.
                    Next();
                    Node index = ParseExpression();
                    Token close = Expect("]");
                    MemberExpr m = new MemberExpr();
                    m.Obj = node; m.Prop = "[]"; m.Index = index;
                    m.Start = node.Start; m.Line = node.Line; m.End = close.End; m.EndLine = close.Line;
                    node = m;
                }
                else break;
            }
            return node;
        }

        private Node ParsePrimary()
        {
            Token t = Cur;
            if (IsPunc("("))
            {
                Next();
                Node e = ParseExpression();
                Expect(")");
                return e;
            }
            if (IsPunc("["))
            {
                Next();
                ArrayLit a = new ArrayLit();
                a.Start = t.Start; a.Line = t.Line;
                while (!IsPunc("]"))
                {
                    a.Items.Add(ParseAssignment());
                    if (!IsPunc(",")) break;
                    Next();
                }
                Token close = Expect("]");
                a.End = close.End; a.EndLine = close.Line;
                return a;
            }
            if (t.Kind == TokKind.Regex)
            {
                Next();
                RegexLit r = new RegexLit();
                r.Pattern = t.StringValue; r.Flags = t.Text.Substring(t.StringValue.Length + 2);
                r.Start = t.Start; r.End = t.End; r.Line = t.Line; r.EndLine = t.Line;
                return r;
            }
            if (t.Kind == TokKind.Str)
            {
                Next();
                StringLit s = new StringLit();
                s.Value = t.StringValue; s.Start = t.Start; s.End = t.End; s.Line = t.Line; s.EndLine = t.Line;
                return s;
            }
            if (t.Kind == TokKind.Num)
            {
                Next();
                NumberLit n = new NumberLit();
                n.Raw = t.Text; n.Start = t.Start; n.End = t.End; n.Line = t.Line; n.EndLine = t.Line;
                return n;
            }
            if (t.Kind == TokKind.Ident)
            {
                Next();
                Identifier id = new Identifier();
                if (UnsupportedKeywords.Contains(t.Text)) _unsupported.Add(t.Start);
                id.Name = t.Text; id.Start = t.Start; id.End = t.End; id.Line = t.Line; id.EndLine = t.Line;
                return id;
            }
            throw new ParseError("Unexpected token '" + t.Text + "'", t.Start, t.Line);
        }

        private Node MakeBinary(string op, Node l, Node r)
        {
            BinaryExpr b = new BinaryExpr();
            b.Op = op; b.Left = l; b.Right = r;
            b.Start = l.Start; b.Line = l.Line; b.End = r.End; b.EndLine = r.EndLine;
            return b;
        }

        private Node MakeLogical(string op, Node l, Node r)
        {
            LogicalExpr lg = new LogicalExpr();
            lg.Op = op; lg.Left = l; lg.Right = r;
            lg.Start = l.Start; lg.Line = l.Line; lg.End = r.End; lg.EndLine = r.EndLine;
            return lg;
        }
    }
}
