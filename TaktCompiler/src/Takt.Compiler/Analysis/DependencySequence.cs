using System.Globalization;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler.Analysis;

public sealed record DependencySequenceBody(string OwnerId, IReadOnlyList<DependencySequenceStep> Steps);

public sealed record DependencySequenceStep(string Kind, string Label, SourceSpan Source,
    string? SiteId = null, IReadOnlyList<string>? EdgeIds = null, IReadOnlyList<DependencySequenceStep>? Steps = null,
    string? Condition = null);

/// <summary>
/// Projects bound control flow onto the already resolved dependency sites. Callable bodies are shared by their
/// instances. Event dispatch and generated routines use instance-specific graph edges with compiler-defined order.
/// </summary>
public sealed class DependencySequence
{
    private readonly IReadOnlyDictionary<string, string> _sources;
    private readonly HashSet<string> _inputReads;

    private DependencySequence(Compilation compilation)
    {
        _sources = compilation.SourceTexts;
        _inputReads = compilation.DependencySites.Where(site => site.Callee is PortSymbol { CanBeComputed: true })
            .Select(site => DependencySite.IdFor(site.Source)).ToHashSet(StringComparer.Ordinal);
    }

    public static IReadOnlyList<DependencySequenceBody> Build(Compilation compilation, DependencyGraph graph)
    {
        var projection = new DependencySequence(compilation);
        var bodies = new List<DependencySequenceBody>();
        foreach (var (callable, id) in compilation.Dependencies!.CallableDeclarations)
            if (callable.Body is { } body)
                bodies.Add(new(id, projection.Statement(body)));

        var outgoing = graph.Edges.Where(edge => edge.Synchronous).ToLookup(edge => edge.From);
        foreach (var node in graph.Nodes)
        {
            if (node.Kind == "event")
            {
                var handlers = outgoing[node.Id].Where(edge => edge.Kind == "handler").OrderBy(edge => edge.Order).ToArray();
                var ordered = handlers.All(edge => edge.Order is not null);
                var steps = ordered
                    ? handlers.Select(edge => new DependencySequenceStep("interaction",
                        edge.Conditional ? "If no previous handler consumed the event" : "", edge.Source, EdgeIds: [edge.Id])).ToArray()
                    : [new DependencySequenceStep("unordered", "Handler order is unspecified", node.Source,
                        EdgeIds: handlers.Select(edge => edge.Id).ToArray())];
                bodies.Add(new(node.Id, steps));
            }
            if (node.Kind == "generated")
                bodies.Add(new(node.Id, outgoing[node.Id].Select(edge =>
                    new DependencySequenceStep("interaction", "", edge.Source, EdgeIds: [edge.Id])).ToArray()));
        }
        return bodies;
    }

    private IReadOnlyList<DependencySequenceStep> Statement(BoundStatement? statement) => statement switch
    {
        BoundBlock block => Block(block),
        BoundLocalDeclaration local => Expression(local.Initializer),
        BoundExpressionStatement expression => Expression(expression.Expression),
        BoundMultiAssignment multi => [.. multi.Assignments.SelectMany(a => Expression(a.Target)),
            .. multi.Assignments.SelectMany(a => Expression(a.Value))],
        BoundChainedAssignment chain => [.. Expressions(chain.Targets), .. Expression(chain.Value),
            .. chain.Targets.Reverse().OfType<BoundPropertyAccess>().Select(Interaction)],
        BoundIf branch => If(branch),
        BoundOnce once => [Group("choice", "Once per instance", once.Syntax.Span, Group("branch", "First activation", once.Syntax.Span, Statement(once.Body)))],
        BoundSwitch selection => [.. Expression(selection.Selector), Group("choice", "Switch", selection.Syntax.Span,
            selection.Sections.Select(section => Group("case", CaseLabel(section), section.Body.Syntax.Span,
                [.. Statement(section.Body), .. (section.FallsToNext && SemanticAnalyzer.EndReachable(section.Body)
                    ? new[] { new DependencySequenceStep("fallthrough", "Continue in next case", section.Body.Syntax.Span) } : [])])).ToArray())
                with { Condition = TextOf(selection.Selector) }],
        BoundWhile { Condition.ConstantValue: false } => [],
        BoundWhile loop => [Group("loop", "While", loop.Syntax.Span,
            Group("phase", "Test before each iteration", loop.Condition.Syntax.Span, Expression(loop.Condition)),
            Group("phase", "Body if the test passes", loop.Body.Syntax.Span, Statement(loop.Body))) with { Condition = TextOf(loop.Condition) }],
        BoundDoWhile loop => DoWhile(loop),
        BoundFor loop => For(loop),
        BoundForeach loop => [.. Expression(loop.Collection), Group("loop", ForeachHeader(loop), loop.Syntax.Span, Statement(loop.Body))],
        BoundReturn exit => [.. Expression(exit.Value), new("return", SourceText(exit.Syntax.Span) ?? "return", exit.Syntax.Span)],
        BoundBreak exit => [new("break", "Break", exit.Syntax.Span)],
        BoundContinue exit => [new("continue", "Continue", exit.Syntax.Span)],
        null => [],
        _ => throw new InvalidOperationException($"Unexpected bound statement: {statement.GetType().Name}"),
    };

    private string ForeachHeader(BoundForeach loop) => loop.Syntax is ForeachStatement syntax
        ? SourceText(syntax.Span with { EndOffset = syntax.Body.Span.StartOffset })?.TrimEnd() ?? "For each element"
        : "For each element";

    private IReadOnlyList<DependencySequenceStep> If(BoundIf first)
    {
        if (first.Condition.ConstantValue is bool chosen)
            return Statement(chosen ? first.Then : first.Else);

        var branches = new List<DependencySequenceStep>
        {
            Group("branch", "Then", first.Then.Syntax.Span, Statement(first.Then)),
        };
        var otherwise = first.Else;
        while (otherwise is BoundIf { Syntax: IfStatement } next)
        {
            if (next.Condition.ConstantValue is bool constant)
            {
                otherwise = constant ? next.Then : next.Else;
                if (constant) break;
                continue;
            }
            // An else-if test belongs to the clause reached after the previous tests fail.
            branches.Add(Group("elseIf", "Else if", next.Syntax.Span,
                [.. Expression(next.Condition), Group("branch", "Then", next.Then.Syntax.Span, Statement(next.Then))])
                with { Condition = TextOf(next.Condition) });
            otherwise = next.Else;
        }
        branches.Add(Group("branch", "Else", otherwise?.Syntax.Span ?? first.Syntax.Span, Statement(otherwise)));
        var label = first.Syntax is OnTimingStatement or OnSampleStatement or OnRepeatStatement ? "Trigger" : "If";
        return [.. Expression(first.Condition), Group("choice", label, first.Syntax.Span, branches)
            with { Condition = TextOf(first.Condition) }];
    }

    private IReadOnlyList<DependencySequenceStep> Block(BoundBlock block)
    {
        var steps = new List<DependencySequenceStep>();
        foreach (var statement in block.Statements)
        {
            steps.AddRange(Statement(statement));
            if (!SemanticAnalyzer.EndReachable(statement)) break;
        }
        return steps;
    }

    private IReadOnlyList<DependencySequenceStep> For(BoundFor loop)
    {
        var initializers = loop.Initializers.SelectMany(Statement).ToArray();
        if (loop.Condition?.ConstantValue is false) return initializers;
        return [.. initializers, Group("loop", "For", loop.Syntax.Span, [
            Group("phase", "Test before each iteration", loop.Condition?.Syntax.Span ?? loop.Syntax.Span, Expression(loop.Condition)),
            Group("phase", "Body if the test passes", loop.Body.Syntax.Span, Statement(loop.Body)),
            .. (SemanticAnalyzer.CanContinueLoop(loop.Body)
                ? new[] { Group("phase", "Iteration update", loop.Syntax.Span, Expressions(loop.Iterators)) } : []),
            ]) with { Condition = TextOf(loop.Condition) }];
    }

    private IReadOnlyList<DependencySequenceStep> DoWhile(BoundDoWhile loop) =>
        [Group("loop", "Do while", loop.Syntax.Span, [
            Group("phase", "Body (at least once)", loop.Body.Syntax.Span, Statement(loop.Body)),
            .. (SemanticAnalyzer.CanContinueLoop(loop.Body)
                ? new[] { Group("phase", "Test after the body", loop.Condition.Syntax.Span, Expression(loop.Condition)) } : []),
            ]) with { Condition = TextOf(loop.Condition) }];

    private IReadOnlyList<DependencySequenceStep> Conditional(SourceSpan source, BoundExpression condition,
        IReadOnlyList<DependencySequenceStep> whenTrue, IReadOnlyList<DependencySequenceStep> whenFalse, string label,
        IReadOnlySet<BoundCall>? captured = null)
    {
        if (condition.ConstantValue is bool chosen) return chosen ? whenTrue : whenFalse;
        return [.. Expression(condition, captured), Group("choice", label, source,
            Group("branch", "Then", source, whenTrue),
            Group("branch", "Else", source, whenFalse)) with { Condition = TextOf(condition) }];
    }

    private string CaseLabel(BoundSwitchSection section) => string.Join(", ",
        section.Cases.Select(value => $"Case {SourceText(value.Syntax.Span) ?? Convert.ToString(value.ConstantValue, CultureInfo.InvariantCulture)}")
            .Concat(section.HasDefault ? ["Default"] : []));

    private IReadOnlyList<DependencySequenceStep> Expression(BoundExpression? expression,
        IReadOnlySet<BoundCall>? captured = null) => expression switch
    {
        BoundCall call => [.. Expression(call.Receiver, captured),
            .. (captured?.Contains(call) is true ? [] : Arguments(call.Arguments)), Interaction(call)],
        BoundEmit emit => [.. Arguments(emit.Arguments), Interaction(emit)],
        BoundIecFunctionCall call => [.. Arguments(call.Arguments), Interaction(call)],
        BoundIecFbCall call => [.. Expression(call.Instance), .. Expressions(call.Inputs
            .OrderBy(input => input.Input.Type is not StringTypeSymbol).Select(input => input.Value)), Interaction(call)],
        BoundArrayCall call => [.. Expression(call.Collection), .. Arguments(call.Arguments),
            Group("loop", "Call for each element", call.Syntax.Span, Interaction(call))],
        BoundArrayAggregate aggregate => Aggregate(aggregate),
        BoundArrayMembership membership => [.. Expression(membership.Comparison.Left), .. Expression(membership.Collection),
            Group("loop", "Test elements until a match", membership.Syntax.Span,
                [.. InputRead(membership), .. Expression(membership.Comparison.Right)])],
        BoundConditional test => Conditional(test.Syntax.Span, test.Condition,
            Expression(test.WhenTrue, captured), Expression(test.WhenFalse, captured), "Conditional expression", captured),
        BoundSwitchExpression { SelectedArm: int chosen } selection => Expression(selection.Arms[chosen].Value, captured),
        BoundSwitchExpression selection => [.. Expression(selection.Selector, captured),
            Group("choice", "Switch expression", selection.Syntax.Span,
            selection.Arms.Select((arm, index) => Group("case", arm.Test is null ? "Default" :
                SourceText(arm.Test.Syntax.Span) ?? $"Matching arm {index + 1}",
                arm.Value.Syntax.Span, Expression(arm.Value, captured))).ToArray()) with { Condition = TextOf(selection.Selector) }],
        BoundBinary { Operator: BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr } binary => ShortCircuit(binary, captured),
        BoundComparisonSequence comparison => Comparisons(comparison, captured),
        BoundBinary binary => Pair(binary.Left, binary.Right, captured),
        BoundCalendarShift shift => Pair(shift.Left, shift.Right, captured),
        BoundCalendarDifference difference => Pair(difference.Left, difference.Right, captured),
        BoundDayOfWeek day => Expression(day.Receiver, captured),
        BoundCalendarPart part => Expression(part.Receiver, captured),
        BoundRealPredicate test => Expression(test.Receiver, captured),
        BoundSaturatingArithmetic arithmetic => Pair(arithmetic.Left, arithmetic.Right, captured),
        BoundAssignment assignment => Pair(assignment.Target, assignment.Value, captured),
        BoundBitAssignment assignment => Pair(assignment.Target, assignment.Value, captured),
        BoundFlagUpdate update => Pair(update.Target, update.Mask, captured),
        BoundUpdate { Target: BoundPropertyAccess property } update => [.. Expression(property.Receiver, captured),
            Interaction(property), .. Expression(update.Value, captured), Interaction(update)],
        BoundUpdate update => Pair(update.Target, update.Value, captured),
        BoundStringAppend append => Pair(append.Target, append.Value, captured),
        BoundElementAccess element => [.. Pair(element.Array, element.Index, captured), .. InputRead(element)],
        BoundBitSelection bits => Pair(bits.Receiver, bits.DynamicIndex, captured),
        BoundArrayIndex index => Expressions(index.Indices, captured),
        BoundStringCall call => Expressions(call.Arguments, captured),
        BoundInterpolation template => Expressions([.. template.Parts.Where(p => p.Value is not null).Select(p => p.Value!)], captured),
        BoundJsonRead json => Expressions(json.Operands, captured),
        BoundStringMethod method => Expressions(method.Arguments.Insert(0, method.Receiver), captured),
        BoundVariableAccess variable => [.. Expression(variable.Receiver, captured), .. InputRead(variable)],
        BoundPropertyAccess property => Expression(property.Receiver, captured),
        BoundArrayPropertyAccess property => property.ConstantValue is null ? Expression(property.Receiver, captured) : [],
        BoundUnary unary => Expression(unary.Operand, captured),
        BoundConversion conversion => Expression(conversion.Operand, captured),
        BoundPower power => Expressions([power.Base, power.Exponent], captured),
        BoundMathFunction math => Expression(math.Operand, captured),
        BoundElapsed elapsed => Expression(elapsed.Start, captured),
        BoundClamp clamp => Expressions([clamp.Value, clamp.Lower, clamp.Upper], captured),
        BoundTiming timing => Expression(timing.Condition, captured),
        BoundSample sample => Expression(sample.Operand, captured),
        BoundRepeat repeated => repeated.Count == 0 ? [] : Optional("While the repetition is not finished",
            repeated.Source, Expression(repeated.Source, captured)),
        BoundReactive reactive => Reactive(reactive, captured),
        BoundPulse or BoundDelay or BoundBlink => [],
        BoundHold hold => Expression(hold.Input, captured),
        BoundThen sequence => Phases(sequence, captured),
        BoundNativeTask { Enable: bool enable } task => [new("note",
            FormattableString.Invariant($"Tasks.{task.Entry.Method.Name}.{(enable ? "Enable" : "Disable")}() · P{task.Entry.Process} scheduling"),
            task.Syntax.Span)],
        BoundError or BoundLiteral or BoundConstantArray or BoundUpdateInput or BoundDefaultArgument or BoundDiscard or BoundOmittedCall or BoundFirstCycle or BoundCycleValue or BoundNativeTask or null => [],
        _ => throw new InvalidOperationException($"Unexpected bound expression: {expression.GetType().Name}"),
    };

    // The control conditions run at every evaluation; the operand only while the expression is active.
    private IReadOnlyList<DependencySequenceStep> Reactive(BoundReactive reactive, IReadOnlySet<BoundCall>? captured) =>
        [.. Expression(reactive.Trigger, captured), .. Expression(reactive.Until, captured),
            .. Expression(reactive.While, captured),
            .. Optional("While active", reactive.Operand, Expression(reactive.Operand, captured))];

    private IReadOnlyList<DependencySequenceStep> Phases(BoundThen sequence, IReadOnlySet<BoundCall>? captured) =>
        [.. sequence.Phases.SelectMany((phase, i) => Optional($"While phase {i + 1} is current", phase,
            Expression(phase, captured)))];

    private IReadOnlyList<DependencySequenceStep> Optional(string label, BoundExpression source,
        IReadOnlyList<DependencySequenceStep> steps) =>
        steps.Count == 0 ? [] : [Group("optional", label, source.Syntax.Span, steps)];

    private IReadOnlyList<DependencySequenceStep> Aggregate(BoundArrayAggregate aggregate)
    {
        var captured = aggregate.ProjectedCalls.ToHashSet<BoundCall>(ReferenceEqualityComparer.Instance);
        DependencySequenceStep[] body = [.. InputRead(aggregate), .. Expression(aggregate.Projection, captured)];
        return [.. Expression(aggregate.Collection), .. aggregate.ProjectedCalls.SelectMany(call => Arguments(call.Arguments)),
            Group("loop", $"Array {aggregate.Operator}", aggregate.Syntax.Span, body),
            .. (aggregate.Collection.Type is not ArrayTypeSymbol { Length: > 0 } && aggregate.EmptyFallback is { } fallback
                ? new[] { Group("optional", "If the collection is empty", fallback.Syntax.Span, Expression(fallback)) } : [])];
    }

    private IReadOnlyList<DependencySequenceStep> ShortCircuit(BoundBinary binary, IReadOnlySet<BoundCall>? captured)
    {
        var proceed = binary.Operator == BinaryOperator.LogicalAnd;
        var left = Expression(binary.Left, captured);
        if (binary.Left.ConstantValue is bool value)
            return value == proceed ? [.. left, .. Expression(binary.Right, captured)] : left;
        var right = Expression(binary.Right, captured);
        return right.Count == 0 ? left : [.. left,
            Group("optional", proceed ? "If true" : "If false", binary.Right.Syntax.Span, right)
                with { Condition = TextOf(binary.Left) }];
    }

    private IReadOnlyList<DependencySequenceStep> Comparisons(BoundComparisonSequence expression, IReadOnlySet<BoundCall>? captured)
    {
        if (expression.Kind == ComparisonSequenceKind.Range) return Expressions(expression.Operands, captured);
        var operands = expression.Operands;
        var initial = Expressions(operands.Take(2), captured);
        var remaining = new List<DependencySequenceStep>();
        // Each later test can execute only if the previous comparison(s) did not short circuit.
        for (var i = 2; i < operands.Length; i++)
        {
            var steps = Expression(operands[i], captured);
            if (steps.Count != 0)
                remaining.Add(Group("optional", expression.Kind == ComparisonSequenceKind.List
                    ? $"If no item matched before item {i}" : $"If all comparisons before comparison {i} passed",
                    operands[i].Syntax.Span, steps));
        }
        return [.. initial, .. remaining];
    }

    private IReadOnlyList<DependencySequenceStep> Pair(BoundExpression? left, BoundExpression? right,
        IReadOnlySet<BoundCall>? captured) => [.. Expression(left, captured), .. Expression(right, captured)];

    private IReadOnlyList<DependencySequenceStep> Expressions(IEnumerable<BoundExpression> expressions,
        IReadOnlySet<BoundCall>? captured = null) => expressions.SelectMany(expression => Expression(expression, captured)).ToArray();

    private IReadOnlyList<DependencySequenceStep> Arguments(IEnumerable<BoundArgument> arguments) =>
        Expressions(BoundArgument.InSourceOrder(arguments).Select(item => item.Argument.Value));

    private DependencySequenceStep Interaction(BoundNode node) =>
        new("interaction", SourceText(node.Syntax.Span) ?? "", node.Syntax.Span, DependencySite.IdFor(node.Syntax.Span));

    private IReadOnlyList<DependencySequenceStep> InputRead(BoundNode node) =>
        _inputReads.Contains(DependencySite.IdFor(node.Syntax.Span)) ? [Interaction(node)] : [];

    private string? TextOf(BoundExpression? expression) => expression is null ? null : SourceText(expression.Syntax.Span);

    private string? SourceText(SourceSpan span) =>
        !string.IsNullOrEmpty(span.FilePath) && _sources.TryGetValue(span.FilePath, out var text) && span.StartOffset >= 0 &&
        span.EndOffset > span.StartOffset && span.EndOffset <= text.Length
            ? text[span.StartOffset..span.EndOffset] : null;

    private static DependencySequenceStep Group(string kind, string label, SourceSpan source,
        IReadOnlyList<DependencySequenceStep> steps) => new(kind, label, source, Steps: steps);

    private static DependencySequenceStep Group(string kind, string label, SourceSpan source,
        params DependencySequenceStep[] steps) => new(kind, label, source, Steps: steps);
}
