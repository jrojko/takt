using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

/// <summary>D-082: the time base of the PLC cycle: <c>Cycle.Now/Delta/Count/First</c> and <c>elapsed(start)</c>.</summary>
internal sealed partial class SemanticAnalyzer
{
    private const string CycleNamespace = "Cycle";

    /// <summary><c>Cycle</c> is a name of the language only when the program declares nothing of that name.</summary>
    private bool IsCycleNamespace(Expression e) => e is NameExpression { Name.Text: CycleNamespace }
        && !IsLocalOrMember(CycleNamespace) && LookupName(CycleNamespace, _ctx.Lookup).Count == 0;

    private BoundExpression BindCycleMember(MemberAccessExpression syntax)
    {
        var name = syntax.Member.Text;
        if (name == Compilation.EditorProbeName)
        {
            _c.EditorProbeCycle = true;
            return new BoundError(syntax);
        }

        if (BuiltinMembers.Cycle.FirstOrDefault(m => m.Name == name) is { } member)
        {
            _c.BuiltinMemberUses.Add(new BuiltinMemberUse(syntax.Member.Span, member, BuiltinMembers.CycleReceiver));
        }

        if (name is not ("Now" or "Delta" or "Count" or "First"))
        {
            Error(MemberNotFound, syntax.Member.Span, CycleNamespace, name);
            return new BoundError(syntax);
        }

        // Cycle.Now only reads a register; the other values need the cyclic process of a 'program'.
        var needsProgram = name != "Now";
        if (!IsRunTimeValue() || needsProgram && _c.Program is null)
        {
            Error(CycleContext, syntax.Span, $"{CycleNamespace}.{name}", needsProgram ? " in a project with a root program" : "");
            return new BoundError(syntax);
        }

        return name switch
        {
            "Now" => new BoundCycleValue(syntax, CycleValue.Now, B.Time),
            "Delta" => new BoundCycleValue(syntax, CycleValue.Delta, B.Time),
            "Count" => new BoundCycleValue(syntax, CycleValue.Count, B.UInt),
            _ => new BoundFirstCycle(syntax),
        };
    }

    private BoundExpression BindElapsed(CallExpression call)
    {
        if (call.Arguments.Length != 1)
        {
            Error(ArgumentCount, call.Span, "elapsed", 1, call.Arguments.Length);
            foreach (var a in call.Arguments) BindValue(a.Value);
            return new BoundError(call);
        }

        var argument = call.Arguments[0];
        if (argument.Kind != ArgumentKind.Positional)
        {
            Error(ArgumentMode, argument.Span, "value", "as a positional value");
            BindValue(argument.Value);
            return new BoundError(call);
        }

        var start = BindValue(argument.Value);
        if (start.Type.IsError) return new BoundError(call);
        start = Convert(start, B.Time, argument.Value);
        if (start.Type.IsError) return new BoundError(call);
        if (!IsRunTimeValue())
        {
            Error(CycleContext, call.Span, "elapsed", "");
            return new BoundError(call);
        }

        return new BoundElapsed(call, start);
    }

    private bool IsRunTimeValue() => _ctx.Callable is not null && !_ctx.InCompileTimeCondition;
}
