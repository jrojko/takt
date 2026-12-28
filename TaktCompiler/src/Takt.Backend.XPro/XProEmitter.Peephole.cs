using System.Globalization;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

public sealed partial class XProEmitter
{
    // Capture only emitted function bodies. Declarations, ST adapters outside the xPRO
    // body, and process boundaries keep their existing output path.
    private List<CodeLine>? _peepholeLines;

    private sealed record CodeLine(string Text, string? Op = null, string Operand = "", string? Comment = null, string? Label = null)
    {
        /// <summary>A store after which A0 holds exactly what a load of the operand returns.</summary>
        public bool Kept { get; init; }

        /// <summary>A label only the jumps of its function use.</summary>
        public bool Inner { get; init; }

        public bool Trivia => Op is null && Label is null && (Text.Length == 0 || Text.StartsWith(';'));
    }

    private static CodeLine Instruction(string op, string operand, string? comment)
    {
        var text = operand.Length == 0 ? $" {op}" : $" {op,-4} {operand}";
        return new(comment is null ? text : $"{text,-31} ; {comment}", op, operand, comment);
    }

    private void FlushPeephole()
    {
        if (_peepholeLines is not { } lines) return;
        _peepholeLines = null;
        var before = lines.Count(line => line.Op is not null);
        var report = _m.Optimization;
        report?.Add("O12", "immediate-operands", FoldImmediateOperands(lines));
        var (removed, inverted, threaded) = SimplifyBranches(lines);
        report?.Add("O12", "removed-jumps", removed);
        report?.Add("O12", "inverted-branches", inverted);
        report?.Add("O12", "threaded-jumps", threaded);
        report?.Add("O12", "removed-labels", RemoveLabels(lines));
        var (kept, stores) = KeepValues(lines);
        report?.Add("O12", "kept-values", kept);
        report?.Add("O12", "removed-stores", stores);
        report?.AddPeepholeInstructions(before, lines.Count(line => line.Op is not null));
        foreach (var line in lines) Line(line.Text);
    }

    // xPRO documents arithmetic and comparisons in both stack and immediate forms.
    // A representable literal in the right operand is identical as an immediate, including
    // the stack effect and the operation itself. Do not cross an entry label or fold real ops.
    private static int FoldImmediateOperands(List<CodeLine> lines)
    {
        var folded = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var load = lines[i];
            if (load.Op != "LD" || Immediate(load.Operand) is not { } operand) continue;
            var next = AfterTrivia(lines, i + 1);
            if (next >= lines.Count || lines[next] is not { Op: "ADD" or "SUB" or "MUL" or "EQ" or "GT" or "GTS" or "LT" or "LTS", Operand.Length: 0 } operation)
                continue;
            lines[next] = Instruction(operation.Op!, operand, operation.Comment);
            Discard(lines, i);
            folded++;
        }
        return folded;

        static string? Immediate(string operand)
        {
            var separator = operand.IndexOf(' ');
            if (separator < 0) return null;
            var type = operand[..separator];
            if (type is not ("dint" or "udint")) return null;
            var literal = operand[(separator + 1)..];
            return int.TryParse(literal, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
                && value is >= 0 and <= short.MaxValue ? literal : null;
        }
    }

    private static (int Removed, int Inverted, int Threaded) SimplifyBranches(List<CodeLine> lines)
    {
        int removed = 0, inverted = 0, threaded = 0;
        // Rewrite until stable. Each pair inversion removes a jump, and threading
        // only bypasses an acyclic chain; labels themselves always remain emitted.
        bool changed;
        do
        {
            changed = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var jump = lines[i];
                if (jump.Op == "JMP" && LabelFollows(lines, i + 1, jump.Operand))
                {
                    Discard(lines, i);
                    removed++;
                    changed = true;
                    continue;
                }
                if (jump.Op is not ("JMC" or "JMD")) continue;
                var next = AfterTrivia(lines, i + 1);
                if (next >= lines.Count || lines[next] is not { Op: "JMP" } second
                    || !LabelFollows(lines, next + 1, jump.Operand)) continue;
                // JMC and JMD consume the same operand; they test complementary conditions.
                lines[i] = Instruction(jump.Op == "JMC" ? "JMD" : "JMC", second.Operand, null);
                Discard(lines, next);
                inverted++;
                changed = true;
            }

            var labels = lines.Select((line, index) => (line, index)).Where(e => e.line.Label is not null)
                .ToDictionary(e => e.line.Label!, e => e.index, StringComparer.Ordinal);
            for (var i = 0; i < lines.Count; i++)
            {
                var jump = lines[i];
                if (jump.Op is not ("JMP" or "JMC" or "JMD")) continue;
                var target = FollowJumps(jump.Operand, labels, lines);
                if (target == jump.Operand) continue;
                lines[i] = Instruction(jump.Op, target, jump.Comment);
                threaded++;
                changed = true;
            }
        } while (changed);
        return (removed, inverted, threaded);
    }

    /// <summary>
    /// A store leaves its value in A0, so a load of the same value right after it only repeats it: the variable just stored, or the
    /// constant stored by the instructions before. What stays below the value on the operand stack is never used.
    /// </summary>
    private static (int Kept, int Stores) KeepValues(List<CodeLine> lines)
    {
        int kept = 0, stores = 0;
        string? constant = null;
        var stored = false;   // whether the constant in A0 is only a rest: pushed for an operation it is needed there
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trivia) continue;
            if (line.Op == "LD" && ConstantBits(line.Operand) is { } value)
            {
                if (value == constant && stored)
                {
                    Discard(lines, i);
                    kept++;
                }

                constant = value;
                stored = false;
                continue;
            }

            stored = line.Op is "WR" or "WRX" or "WRY";
            if (!stored) constant = null;
            if (!line.Kept) continue;
            var next = AfterTrivia(lines, i + 1);
            if (next >= lines.Count || lines[next] is not { Op: "LDY" or "LDX" } load || load.Operand != line.Operand
                || load.Op[2] != line.Op![2]) continue;
            Discard(lines, next);
            kept++;
            stored = false;   // the kept value is an operand of what follows, not only a rest of the store
            if (line.Op != "WRY" || lines.Any(l => l.Op is not (null or "WRY") && Mentions(l.Operand, line.Operand))) continue;
            Discard(lines, i);
            stores++;
        }

        return (kept, stores);

        // the member itself, a part of it or its address
        static bool Mentions(string operand, string local)
        {
            for (var at = operand.IndexOf(local, StringComparison.Ordinal); at >= 0; at = operand.IndexOf(local, at + 1, StringComparison.Ordinal))
            {
                var end = at + local.Length;
                if ((at == 0 || !Part(operand[at - 1])) && (end == operand.Length || !Part(operand[end]))) return true;
            }

            return false;

            static bool Part(char c) => char.IsLetterOrDigit(c) || c == '_';
        }

        // The zero of every 32-bit type is the same operand.
        static string? ConstantBits(string operand)
        {
            var separator = operand.IndexOf(' ');
            if (separator < 0 || operand[..separator] is not ("bool" or "dint" or "udint" or "real" or "time")) return null;
            return operand[(separator + 1)..] is "0" or "0.0" ? "0" : operand.Contains("__", StringComparison.Ordinal) ? null : operand;
        }
    }

    /// <summary>Marks the store just emitted when its value has the exact form a load of the target returns.</summary>
    private void MarkKept(IrAssign assign)
    {
        if (assign.Value is not IrIecFnCall && assign.Value.Type == assign.Target.Type) MarkKept(assign.Target.Type);
    }

    private void MarkKept(IrType type)
    {
        if (_peepholeLines is { Count: > 0 } lines && lines[^1].Op is ("WRX" or "WRY")
            && type is (IrPointerType or IrScalarType { Kind: IrScalar.Bool or IrScalar.Int or IrScalar.UInt or IrScalar.Time or IrScalar.Float }))
            lines[^1] = lines[^1] with { Kept = true };
    }

    /// <summary>A label costs space in the program: only targets of jumps stay, one at each position.</summary>
    private static int RemoveLabels(List<CodeLine> lines)
    {
        var removed = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i] is not { Label: { } label, Inner: true }) continue;
            var next = i + 1;
            while (next < lines.Count && lines[next].Trivia) next++;
            if (next >= lines.Count || lines[next] is not { Label: { } same, Inner: true }) continue;
            for (var j = 0; j < lines.Count; j++)
                if (lines[j] is { Op: "JMP" or "JMC" or "JMD" } jump && jump.Operand == label)
                    lines[j] = Instruction(jump.Op, same, jump.Comment);
            Discard(lines, i);
            removed++;
        }

        var used = lines.Where(l => l.Op is "JMP" or "JMC" or "JMD").Select(l => l.Operand).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i] is not { Label: { } label, Inner: true } || used.Contains(label)) continue;
            Discard(lines, i);
            removed++;
        }

        return removed;
    }

    private static int AfterTrivia(List<CodeLine> lines, int index)
    {
        while (index < lines.Count && lines[index].Trivia) index++;
        return index;
    }

    private static bool LabelFollows(List<CodeLine> lines, int index, string label)
    {
        while (index < lines.Count && (lines[index].Trivia || lines[index].Label is not null))
        {
            if (lines[index].Label == label) return true;
            index++;
        }
        return false;
    }

    private static string FollowJumps(string target, Dictionary<string, int> labels, List<CodeLine> lines)
    {
        var original = target;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (labels.TryGetValue(target, out var index))
        {
            if (!visited.Add(target)) return original;
            for (index++; index < lines.Count && (lines[index].Trivia || lines[index].Label is not null); index++) { }
            if (index >= lines.Count || lines[index] is not { Op: "JMP" } jump || !labels.ContainsKey(jump.Operand)) break;
            target = jump.Operand;
        }
        return target;
    }

    private static void Discard(List<CodeLine> lines, int index)
    {
        // Retain comments as well as source-line comments around the removed instruction.
        lines[index] = new(lines[index].Comment is { } comment ? "; " + comment : "");
    }
}
