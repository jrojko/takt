using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-066: <c>rising(x)</c> is one LETX with one stored bit, which is true from the start and after a reset, so that the first
/// sample never reports an edge.
/// </summary>
public sealed class RisingEdgeTests : SemanticTestBase
{
    private static (IrModule Module, string Text) Build(string statement, string members = "bool a; bool b; bool y;")
    {
        var compilation = Ok(Prog(statement, members, ""));
        var result = XProBackend.Build(compilation, "Edge", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (result.Module!, result.Text!);
    }

    [Fact]
    public void A_rising_edge_is_one_LETX_and_one_stored_bit()
    {
        var (module, text) = Build("y = rising(a);");

        var program = module.Structs.Single(s => s.Name == "P");
        Assert.Single(program.Fields, f => f.Name.StartsWith("<state", StringComparison.Ordinal));
        Assert.Single(Regex.Matches(text, @"(?m)^\s+LETX\s"));
        Assert.DoesNotContain(module.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>(),
            s => s.Value is IrBinary { Op: IrBinaryOp.And, Left: IrLoad });
    }

    [Fact]
    public void The_stored_bit_is_true_at_the_start_so_the_first_sample_is_no_edge()
    {
        var (module, _) = Build("y = rising(a);");

        var init = module.Functions.Single(f => f.Name == "P.<init>");
        Assert.Contains(init.Body.OfType<IrAssign>(),
            s => s.Target is IrFieldPlace { Field: "<state0>" } && s.Value is IrConst { Value: true });
    }

    [Fact]
    public void Each_edge_has_a_bit_of_its_own()
    {
        var (_, text) = Build("y = rising(a) || rising(b);");

        Assert.Equal(2, Regex.Matches(text, @"(?m)^\s+LETX\s+\S+").Select(m => m.Value.Trim()).Distinct().Count());
    }

    [Fact]
    public void A_reset_sets_the_bit_again_and_not_to_false()
    {
        var (module, _) = Build("y = pulse(1s) triggered rising(a);");

        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;
        var bit = body.OfType<IrAssign>().Select(s => s.Value).OfType<IrEdge>().Single().State.Field;
        // the activation resets the detector inside its operand: the bit is set, never cleared
        Assert.DoesNotContain(body.OfType<IrAssign>(),
            s => s.Target is IrFieldPlace f && f.Field == bit && s.Value is IrConst { Value: false });
    }

    [Fact]
    public void Falling_and_changed_keep_their_two_state_slots()
    {
        var (module, text) = Build("y = falling(a);");

        Assert.DoesNotContain("LETX", text);
        Assert.Equal(2, module.Structs.Single(s => s.Name == "P").Fields.Count(f => f.Name.StartsWith("<state", StringComparison.Ordinal)));
    }
}
