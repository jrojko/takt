using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-065: the value of an input of an IEC function block is written straight into the input. It is held in a temporary
/// only when the order of evaluation would otherwise show: a later input adds a call, or reads the same instance.
/// </summary>
public sealed class IecInputTests : SemanticTestBase
{
    private const string Members = """
        TON timer;
        bool run; bool flag; bool armed; time span;
        time Arm() { armed = true; return 1s; }
        """;

    private static (System.Collections.Immutable.ImmutableArray<IrStmt> Body, IrIecFbCall Call) Lower(string statement)
    {
        var compilation = Ok(Prog(statement, Members, ""));
        var result = XProBackend.Build(compilation, "Iec", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var call = body.OfType<IrEval>().Select(e => e.Expression).OfType<IrIecFbCall>().Single();
        return (body, call);
    }

    private static bool IsTemporary(IrExpr value) => value is IrLoad { Place: IrLocalPlace };

    [Theory]
    [InlineData("timer(IN: run, PT: 300ms);")]
    [InlineData("timer(IN: run && flag, PT: span);")]
    [InlineData("timer(IN: !run, PT: span + 1s);")]
    public void An_input_without_a_hazard_is_written_directly(string statement)
    {
        var (body, call) = Lower(statement);

        Assert.Empty(body.OfType<IrAssign>());
        Assert.All(call.Inputs, input => Assert.False(IsTemporary(input.Value)));
    }

    [Fact]
    public void An_earlier_input_is_read_before_a_later_call_which_changes_it()
    {
        var (body, call) = Lower("timer(IN: armed, PT: Arm());");

        // 'armed' is read first, then Arm() runs; reading it when the input is written would see true
        var assignments = body.OfType<IrAssign>().ToList();
        Assert.Equal(2, assignments.Count);
        Assert.IsType<IrLoad>(assignments[0].Value);
        Assert.IsType<IrCall>(assignments[1].Value);
        Assert.Equal(new IrLoad(assignments[0].Target), call.Inputs[0].Value);
    }

    [Fact]
    public void A_later_input_which_reads_the_instance_is_read_before_the_inputs_are_written()
    {
        var (body, call) = Lower("timer(IN: run, PT: timer.ET);");

        // PT is read from the instance before IN is written; IN reads nothing the write changes, so it stays an expression (D-067)
        Assert.False(IsTemporary(call.Inputs[0].Value));
        Assert.True(IsTemporary(call.Inputs[1].Value));
        Assert.Single(body.OfType<IrAssign>());
    }

    [Fact]
    public void The_first_input_may_read_the_instance_because_nothing_is_written_before_it()
    {
        var (body, call) = Lower("timer(IN: timer.Q, PT: 1s);");

        Assert.False(IsTemporary(call.Inputs[0].Value));
        Assert.Empty(body.OfType<IrAssign>());
    }

    [Fact]
    public void A_constant_and_a_temporary_are_never_held_again()
    {
        var (body, call) = Lower("timer(IN: true, PT: Arm());");

        Assert.Single(body.OfType<IrAssign>());              // only the call is stored
        Assert.IsType<IrConst>(call.Inputs[0].Value);
    }
}
