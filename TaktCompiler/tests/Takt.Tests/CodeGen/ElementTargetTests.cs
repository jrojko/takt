using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-068: the address of an array element with a run-time index is taken first (and held in a temporary) only when the value
/// could show the difference: it calls something, or needs statements of its own. A value which only reads is computed first
/// and the address after it, without the temporary.
/// </summary>
public sealed class ElementTargetTests : SemanticTestBase
{
    private const string Members = "int[4] values; int index; int other; int Next() { index = index + 1; return index; }";

    private static (IrModule Module, IrFunction Takt, string Text) Build(string statement)
    {
        var result = XProBackend.Build(Ok(Prog(statement, Members, "")), "Element", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return (result.Module!, result.Module!.Functions.Single(f => f.Name == "P.Takt"), result.Text!);
    }

    private static bool HoldsAddress(IrFunction f) =>
        f.Body.OfType<IrAssign>().Any(a => a.Target is IrLocalPlace { Type: IrPointerType });

    [Theory]
    [InlineData("values[index] = 1;")]
    [InlineData("values[index] = other + 2;")]
    [InlineData("values[index] = values[other];")]
    [InlineData("values[index % 4] = other * 3;")]
    public void A_value_which_only_reads_needs_no_temporary_for_the_address(string statement)
    {
        var (_, takt, text) = Build(statement);

        Assert.False(HoldsAddress(takt));
        Assert.DoesNotContain("___t", text[text.IndexOf("M_P_Takt", StringComparison.Ordinal)..].Split("E     61")[0]);
        var assignment = takt.Body.OfType<IrAssign>().Single();
        Assert.IsType<IrElementPlace>(assignment.Target);
    }

    [Theory]
    [InlineData("values[index] = Next();")]            // the call changes the index: the old index is the one written
    [InlineData("values[index] = Next() + other;")]
    public void A_value_with_a_call_keeps_the_address_taken_first(string statement)
    {
        var (_, takt, _) = Build(statement);

        var assignments = takt.Body.OfType<IrAssign>().ToList();
        var address = assignments.FindIndex(a => a.Target is IrLocalPlace { Type: IrPointerType });
        var call = assignments.FindIndex(a => ContainsCall(a.Value));
        Assert.True(address >= 0, "the address is held");
        Assert.True(address < call, "the address is taken before the call");
    }

    [Fact]
    public void A_call_in_the_index_is_evaluated_before_the_value()
    {
        var (_, takt, _) = Build("values[Next()] = other;");

        var assignments = takt.Body.OfType<IrAssign>().ToList();
        Assert.True(assignments.FindIndex(a => ContainsCall(a.Value)) < assignments.FindIndex(a => a.Target is IrDerefPlace or IrElementPlace));
    }

    private static bool ContainsCall(IrExpr e) => e switch
    {
        IrCall => true,
        IrBinary b => ContainsCall(b.Left) || ContainsCall(b.Right),
        IrConvert c => ContainsCall(c.Operand),
        _ => false,
    };

    [Fact]
    public void The_value_is_emitted_before_the_address_of_an_element()
    {
        var (_, _, text) = Build("values[index] = other + 2;");

        Assert.Matches(@"(?s)LDX\s+other.*?LD\s+dint 2.*?ADD.*?LEAX\s+values.*?RCHK 3.*?WRIL", text);
    }
}
