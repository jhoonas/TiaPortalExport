// A small expression tree for the SCL-like text of an FBD/LAD network: leaves (operands,
// constants, call results) and operators with SCL precedence. Rendering adds only the
// brackets SCL needs, plus brackets around AND inside OR/XOR for readability.

using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TiaPortalExport.Docs
{
    class Expr
    {
        public string Op;               // null for a leaf, "FN" for a function call
        public List<Expr> Args = new List<Expr>();
        public List<string> ArgNames;   // FN: parameter names (null = positional)
        public string Text;             // leaf text, or FN: function name
        public int Prec;                // binding strength, see PrecOf
        public bool IsOperand;          // leaf that reads a variable (not a constant or call result)

        public const int LineLimit = 100;

        public static Expr Leaf(string text, bool isOperand = false)
        {
            return new Expr { Text = text, Prec = 10, IsOperand = isOperand };
        }

        // NAME(a, b) or NAME(P1 := a, P2 := b)
        public static Expr Fn(string name, IList<string> argNames, IList<Expr> args)
        {
            var e = new Expr { Op = "FN", Text = name, Prec = 10, ArgNames = argNames == null ? null : argNames.ToList() };
            e.Args.AddRange(args);
            return e;
        }

        public static readonly Expr True = Leaf("TRUE");

        public bool IsTrue { get { return Op == null && Text == "TRUE"; } }

        public static Expr Not(Expr e)
        {
            if (e.Op == "NOT") return e.Args[0];
            var n = new Expr { Op = "NOT", Prec = 8 };
            n.Args.Add(e);
            return n;
        }

        public static Expr Bin(string op, IEnumerable<Expr> args)
        {
            var list = args.ToList();
            if (op == "AND")
            {
                // TRUE AND x is x (TIA networks often start a branch with a TRUE input).
                var rest = list.Where(a => !a.IsTrue).ToList();
                list = rest.Count == 0 ? new List<Expr> { True } : rest;
            }
            if (list.Count == 1) return list[0];
            var e = new Expr { Op = op, Prec = PrecOf(op) };
            foreach (Expr a in list)
            {
                // a AND (b AND c) is a AND b AND c
                if (a.Op == op && (op == "AND" || op == "OR" || op == "XOR" || op == "+" || op == "*")) e.Args.AddRange(a.Args);
                else e.Args.Add(a);
            }
            return e;
        }

        static int PrecOf(string op)
        {
            switch (op)
            {
                case "NOT": return 8;
                case "*": case "/": case "MOD": return 7;
                case "+": case "-": return 6;
                case "<": case ">": case "<=": case ">=": return 5;
                case "=": case "<>": return 4;
                case "AND": return 3;
                case "XOR": return 2;
                case "OR": return 1;
                default: return 0;
            }
        }

        static bool IsLogic(string op) { return op == "AND" || op == "OR" || op == "XOR"; }

        // Operands this expression reads.
        public IEnumerable<string> Reads()
        {
            if (Op == null) { if (IsOperand) yield return Text; yield break; }
            foreach (Expr a in Args)
                foreach (string r in a.Reads()) yield return r;
        }

        public string Flat()
        {
            if (Op == null) return Text;
            if (Op == "NOT") return "NOT " + Wrap(Args[0], Args[0].Op != null && Args[0].Op != "FN");
            if (Op == "FN")
                return Text + "(" + string.Join(", ", Args.Select((a, i) =>
                    (ArgNames != null && ArgNames[i] != null ? ArgNames[i] + " := " : "") + a.Flat())) + ")";
            var sb = new StringBuilder();
            for (int i = 0; i < Args.Count; i++)
            {
                if (i > 0) sb.Append(' ').Append(Op).Append(' ');
                sb.Append(Wrap(Args[i], NeedsBrackets(Args[i], i)));
            }
            return sb.ToString();
        }

        bool NeedsBrackets(Expr arg, int index)
        {
            if (arg.Op == null || arg.Op == "FN") return false;
            if (arg.Op == "NOT") return Prec > 8;
            if (IsLogic(Op) && IsLogic(arg.Op)) return arg.Op != Op;       // (a AND b) OR c
            if (arg.Prec < Prec) return true;
            // a - (b - c), a / (b * c), comparisons of comparisons
            return arg.Prec == Prec && index > 0 && (Op == "-" || Op == "/" || Op == "MOD" || Prec == 4 || Prec == 5);
        }

        static string Wrap(Expr e, bool brackets)
        {
            return brackets ? "(" + e.Flat() + ")" : e.Flat();
        }

        // The expression after a prefix such as "#x := " or "IF ". Short expressions stay on
        // one line; a long AND/OR/XOR puts each operand on its own line, aligned under the
        // first, and does the same inside brackets that are still too long.
        public List<string> Layout(string prefix, string suffix)
        {
            string flat = Flat();
            if (prefix.Length + flat.Length + suffix.Length <= LineLimit || Op == null)
                return new List<string> { prefix + flat + suffix };
            if (Op == "NOT" && Args[0].Op != null && IsLogic(Args[0].Op))
                return Args[0].Layout(prefix + "NOT (", ")" + suffix);
            if (!IsLogic(Op))
                return new List<string> { prefix + flat + suffix };

            string indent = new string(' ', prefix.Length);
            var lines = new List<string>();
            for (int i = 0; i < Args.Count; i++)
            {
                string p = i == 0 ? prefix : indent + Op + " ";
                string s = i == Args.Count - 1 ? suffix : "";
                lines.AddRange(NeedsBrackets(Args[i], i) ? Args[i].Layout(p + "(", ")" + s) : Args[i].Layout(p, s));
            }
            return lines;
        }
    }
}
