namespace Takt.Compiler;

/// <summary>One counter of the optimization report: how many times the rule was applied in one build.</summary>
public sealed record OptimizationRuleCount(string Pass, string Rule, string Description, int Count);

/// <summary>
/// O13: what the optional passes did in one lowering and emission of a program. The counts are applications of a rule
/// while the code is generated (mostly static sites, not executions per cycle). Every rule of an enabled pass is listed,
/// also with zero, so a test can tell that a pass ran but found nothing to do.
/// </summary>
public sealed class OptimizationReport
{
    private static readonly (OptimizationPasses Flag, string Pass, string Rule, string Description)[] Catalog =
    [
        (OptimizationPasses.ConstantPropagation, "O02", "propagated-reads", "Reads of locals replaced by constants"),
        (OptimizationPasses.ConstantPropagation, "O02", "resolved-branches", "Conditional jumps resolved"),
        (OptimizationPasses.ConstantPropagation, "O02", "removed-stores", "Dead constant stores removed"),
        (OptimizationPasses.InlineScalarReturns, "O05", "inlined-returns", "Single-return calls inlined"),
        (OptimizationPasses.InlineScalarReturns, "O05", "inlined-methods", "Same-instance method calls inlined"),
        (OptimizationPasses.LoopUnrolling, "O06", "unrolled-loops", "Loops and array calls unrolled"),
        (OptimizationPasses.LoopUnrolling, "O06", "unrolled-iterations", "Iterations emitted by unrolling"),
        (OptimizationPasses.LoopUnrolling, "O06", "incremental-loops", "Loops addressing elements through an advanced pointer"),
        (OptimizationPasses.Devirtualization, "O07", "direct-calls", "Interface and getter calls made direct"),
        (OptimizationPasses.Devirtualization, "O07", "computed-inputs", "Input reads without representation test"),
        (OptimizationPasses.Devirtualization, "O07", "shared-getter-bindings", "Bindings to a shared identical getter"),
        (OptimizationPasses.StaticReferences, "O08", "direct-references", "Port accesses resolved to their target"),
        (OptimizationPasses.StaticReferences, "O08", "cached-bit-bases", "Bit bases of struct ports cached"),
        (OptimizationPasses.StaticReferences, "O08", "bit-base-accesses", "Accesses through a cached bit base"),
        (OptimizationPasses.StaticReferences, "O08", "stored-exports", "Members of global structs stored in their export cell"),
        (OptimizationPasses.InstanceSpecialization, "O09", "specialized-variants", "Specialized method variants"),
        (OptimizationPasses.InstanceSpecialization, "O09", "specialized-calls", "Calls of specialized variants"),
        (OptimizationPasses.InstanceSpecialization, "O09", "constant-inputs", "Computed inputs read as constants"),
        (OptimizationPasses.InstanceSpecialization, "O09", "lazy-conditions", "Eager conditions evaluated lazily"),
        (OptimizationPasses.InstanceSpecialization, "O09", "shared-constant-getter-bindings", "Bindings to a shared constant getter"),
        (OptimizationPasses.CommonSubexpressions, "O11", "shared-subexpressions", "Subexpressions computed once"),
        (OptimizationPasses.CommonSubexpressions, "O11", "reused-subexpressions", "Reuses of a computed subexpression"),
        (OptimizationPasses.CommonSubexpressions, "O11", "elided-copies", "Copies within one frame member elided"),
        (OptimizationPasses.Peephole, "O12", "immediate-operands", "Constants folded into immediate operands"),
        (OptimizationPasses.Peephole, "O12", "removed-jumps", "Jumps to the next instruction removed"),
        (OptimizationPasses.Peephole, "O12", "inverted-branches", "Conditional jumps inverted"),
        (OptimizationPasses.Peephole, "O12", "threaded-jumps", "Jumps redirected past a jump"),
        (OptimizationPasses.Peephole, "O12", "kept-values", "Loads of the value still on the operand stack removed"),
        (OptimizationPasses.Peephole, "O12", "removed-stores", "Stores to a local never read removed"),
        (OptimizationPasses.Peephole, "O12", "removed-labels", "Unused and repeated labels removed"),
        (OptimizationPasses.SharedInitializers, "O15", "shared-initializers", "Init routines shared by like instances"),
        (OptimizationPasses.SharedInitializers, "O15", "shared-instances", "Instances initialized by a shared routine"),
        (OptimizationPasses.SharedInitializers, "O15", "derived-bindings", "Export bindings computed from another one"),
        (OptimizationPasses.SharedTimers, "O16", "timer-routines", "Routines of hold and duration generated"),
        (OptimizationPasses.SharedTimers, "O16", "timer-calls", "Uses of hold and duration which call a routine"),
    ];

    private readonly Dictionary<(string Pass, string Rule), int> _counts = [];
    private readonly object _gate = new();

    public OptimizationReport(OptimizationPasses enabled) => Enabled = enabled;

    public OptimizationPasses Enabled { get; }

    /// <summary>Instructions of the function bodies before O12 (null when O12 is off or nothing was emitted).</summary>
    public int? InstructionsBeforePeephole { get; private set; }

    /// <summary>Instructions of the function bodies after O12.</summary>
    public int? InstructionsAfterPeephole { get; private set; }

    public void Add(string pass, string rule, int count = 1)
    {
        if (count <= 0) return;
        if (!Catalog.Any(entry => entry.Pass == pass && entry.Rule == rule))
            throw new ArgumentException($"unknown optimization rule {pass}/{rule}");
        lock (_gate) _counts[(pass, rule)] = _counts.GetValueOrDefault((pass, rule)) + count;
    }

    public void AddPeepholeInstructions(int before, int after)
    {
        lock (_gate)
        {
            InstructionsBeforePeephole = (InstructionsBeforePeephole ?? 0) + before;
            InstructionsAfterPeephole = (InstructionsAfterPeephole ?? 0) + after;
        }
    }

    public int Count(string pass, string rule)
    {
        lock (_gate) return _counts.GetValueOrDefault((pass, rule));
    }

    /// <summary>Rules of the enabled passes in catalog order, and any other counted rule.</summary>
    public IReadOnlyList<OptimizationRuleCount> Rules
    {
        get
        {
            lock (_gate)
            {
                return [.. Catalog.Where(entry => Enabled.HasFlag(entry.Flag) || _counts.ContainsKey((entry.Pass, entry.Rule)))
                    .Select(entry => new OptimizationRuleCount(entry.Pass, entry.Rule, entry.Description,
                        _counts.GetValueOrDefault((entry.Pass, entry.Rule))))];
            }
        }
    }

    /// <summary>Project identifiers of the enabled passes, in ascending order.</summary>
    public IReadOnlyList<string> EnabledPasses =>
        [.. Catalog.Where(entry => Enabled.HasFlag(entry.Flag)).Select(entry => entry.Pass).Distinct()];

    public string ToText()
    {
        var lines = new List<string> { "Takt optimization report" };
        var rules = Rules;
        if (rules.Count == 0) lines.Add("  no optional passes enabled");
        var width = rules.Count == 0 ? 0 : rules.Max(rule => rule.Description.Length);
        foreach (var rule in rules)
            lines.Add($"  {rule.Pass}  {rule.Description.PadRight(width)}  {rule.Count,6}");
        if (InstructionsBeforePeephole is { } before && InstructionsAfterPeephole is { } after)
        {
            const string beforeText = "Function body instructions before O12";
            const string afterText = "Function body instructions after O12";
            var labelWidth = Math.Max(width, beforeText.Length);
            lines.Add($"       {beforeText.PadRight(labelWidth)}  {before,6}");
            lines.Add($"       {afterText.PadRight(labelWidth)}  {after,6}");
        }
        return string.Join(Environment.NewLine, lines);
    }
}
