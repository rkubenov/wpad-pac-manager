using System;
using System.Collections.Generic;

namespace WpadManager.Core.Parser
{
    // Minimal AST for the PAC JavaScript subset. Each node carries source span
    // (char offsets + 1-based lines) so the recognizer can emit precise
    // "unparsed block" ranges and validators can point at lines.
    public abstract class Node
    {
        public int Start;
        public int End;
        public int Line;
        public int EndLine;
    }

    public class Program : Node
    {
        public List<Node> Body = new List<Node>();
        public List<Comment> Comments = new List<Comment>();
        public List<int> Unsupported = new List<int>();   // where a keyword the parser does not know was read as a name
    }

    public class FunctionDecl : Node
    {
        public string Name;
        public List<string> Params = new List<string>();
        public Block Body;
    }

    public class Block : Node
    {
        public List<Node> Body = new List<Node>();
    }

    public class IfStatement : Node
    {
        public Node Test;     // expression
        public Node Then;     // statement (often a Block or a ReturnStatement)
        public Node Else;     // statement or null
    }

    public class ReturnStatement : Node
    {
        public Node Argument; // expression or null
    }

    public class VarStatement : Node
    {
        public List<string> Names = new List<string>();
        public List<Node> Inits = new List<Node>();
    }

    // for (init; test; update) body
    public class ForStatement : Node
    {
        public List<Node> Init = new List<Node>();     // one VarStatement, or expressions; may be empty
        public Node Test;                              // null = no condition
        public List<Node> Update = new List<Node>();
        public Node Body;                              // null for an empty statement
    }

    // for (x in obj) body
    public class ForInStatement : Node
    {
        public Node Target;   // Identifier, or a VarStatement with one name
        public Node Obj;
        public Node Body;     // null for an empty statement

        public string Name
        {
            get { Identifier id = Target as Identifier; return id != null ? id.Name : ((VarStatement)Target).Names[0]; }
        }
    }

    public class JumpStatement : Node   // break, continue
    {
        public bool IsBreak;
    }

    public class ExpressionStatement : Node
    {
        public Node Expr;
    }

    // ----- Expressions -----

    public class Identifier : Node
    {
        public string Name;
    }

    public class StringLit : Node
    {
        public string Value;
    }

    public class NumberLit : Node
    {
        public string Raw;
    }

    public class RegexLit : Node
    {
        public string Pattern;
        public string Flags;
    }

    public class ArrayLit : Node
    {
        public List<Node> Items = new List<Node>();
    }

    public class CallExpr : Node
    {
        public Node Callee;
        public List<Node> Args = new List<Node>();
    }

    public class MemberExpr : Node
    {
        public Node Obj;
        public string Prop;   // property name for a.b; "[]" for a computed a[expr]
        public Node Index;    // the expr of a computed a[expr]; null for a.b
    }

    public class LogicalExpr : Node
    {
        public string Op;   // "&&" or "||"
        public Node Left;
        public Node Right;
    }

    public class BinaryExpr : Node
    {
        public string Op;   // ==, !=, ===, !==, <, >, <=, >=, +, -, *, /, %
        public Node Left;
        public Node Right;
    }

    public class UnaryExpr : Node
    {
        public string Op;   // "!", "-", "+"
        public Node Arg;
    }

    public class UpdateExpr : Node
    {
        public string Op;   // "++" or "--"
        public Node Arg;    // Identifier or MemberExpr
    }

    public class ConditionalExpr : Node
    {
        public Node Test;
        public Node Consequent;
        public Node Alternate;
    }
}
