using System.Collections.Immutable;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// D-067: a temporary which is written by one statement and read by the very next one, and nowhere else, is not needed: the
/// value is used where the temporary was read. This removes <c>WRY t</c> / <c>LDY t</c> pairs, which the lowering leaves
/// where it has to hold a value (a call, an edge, a captured input) and the next statement only passes it on.
/// <para>Only a statement which does nothing but use the whole value qualifies: <c>place = t</c> to a place without run-time
/// parts, <c>if (t)</c> and <c>return t</c>. Then nothing is evaluated between the old and the new place of the value, so
/// the order of evaluation (D-027) is kept, and the value, which fitted the stack as a statement of its own, still fits. The
/// types must be the same, so that no conversion is skipped.</para>
/// </summary>
public sealed partial class XProEmitter
{
    internal static IrModule ForwardTemporaries(IrModule module)
    {
        var changed = false;
        var functions = module.Functions.Select(f =>
        {
            var forwarded = Forward(f);
            changed |= !ReferenceEquals(forwarded, f);
            return forwarded;
        }).ToImmutableArray();
        return changed ? module with { Functions = functions } : module;
    }

    private static IrFunction Forward(IrFunction function)
    {
        var body = function.Body;
        var temporaries = function.Locals.Where(l => l.Type is IrScalarType or IrPointerType && IsCompilerTemporary(l.Name))
            .Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        if (temporaries.Count == 0) return function;

        // How often each temporary occurs anywhere, as a place; an address of one counts as many, so that it never qualifies
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var statement in body)
        {
            Walk(statement, expression =>
            {
                if (expression is IrAddressOf { Place: IrLocalPlace address }) occurrences[address.Name] = int.MaxValue / 2;
            }, place =>
            {
                if (place is IrLocalPlace local && temporaries.Contains(local.Name))
                    occurrences[local.Name] = occurrences.GetValueOrDefault(local.Name) + 1;
            });
        }

        var result = new List<IrStmt>(body.Length);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] is IrAssign { Target: IrLocalPlace target, Value: var value }
                && occurrences.GetValueOrDefault(target.Name) == 2
                && !value.Type.Equals(IrTypes.Void) && value.Type == target.Type)
            {
                var next = i + 1;
                while (next < body.Length && body[next] is IrSourceLine) next++;
                if (next < body.Length && Consume(body[next], target, value) is { } replacement)
                {
                    // the source lines between the two stay in front of the statement which now has the value
                    for (var k = i + 1; k < next; k++) result.Add(body[k]);
                    result.Add(replacement);
                    removed.Add(target.Name);
                    i = next;
                    continue;
                }
            }

            result.Add(body[i]);
        }

        if (removed.Count == 0) return function;
        return function with
        {
            Body = [.. result],
            Locals = [.. function.Locals.Where(l => !removed.Contains(l.Name))],
        };
    }

    /// <summary>The statement with <paramref name="value"/> in place of the load of <paramref name="temporary"/>, or null.</summary>
    private static IrStmt? Consume(IrStmt statement, IrLocalPlace temporary, IrExpr value)
    {
        static bool Is(IrExpr e, IrLocalPlace t) => e is IrLoad { Place: IrLocalPlace l } && l.Name == t.Name;
        return statement switch
        {
            IrAssign { Value: var v } a when Is(v, temporary) && a.Target.Type == value.Type && Plain(a.Target)
                && !(a.Target is IrLocalPlace l && l.Name == temporary.Name) => a with { Value = value },
            IrJumpIfFalse j when Is(j.Condition, temporary) => j with { Condition = value },
            IrReturn { Value: { } v } r when Is(v, temporary) => r with { Value = value },
            _ => null,
        };
    }

    /// <summary>A place whose address needs no run-time computation: a name, or a member of one.</summary>
    private static bool Plain(IrPlace place) => place switch
    {
        IrLocalPlace or IrGlobalPlace or IrExternPlace or IrParamPlace or IrThisPlace or IrRootPlace => true,
        IrFieldPlace f => Plain(f.Base),
        _ => false,
    };
}
