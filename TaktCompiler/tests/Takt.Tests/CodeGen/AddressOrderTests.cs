using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Addresses and operands computed in the order of the manual 7.8 (findings of TaktFuzz, checked on F2).</summary>
public sealed class AddressOrderTests : SemanticTestBase
{
    private const string Fields = """
        int[2, 3] m = [[1, 2, 3], [4, 5, 6]]; int i; int r; bool eq;
        string[8][4] a = ["a", "Q7", "lo", ""]; string[8] s = "aa"; string[8] t = "b"; int Next() { i++; return i; }
        """;

    [Theory]
    [InlineData("r = m[i, ++i];")]
    [InlineData("r = m[i, Next()];")]
    [InlineData("m[i, ++i] = 9;")]
    public void An_earlier_index_is_read_before_a_later_one_changes_it(string statement)
    {
        // TaktFuzz N-008: for i = 0, m[i, ++i] read the element [1, 1] instead of [0, 1]
        var body = Build(statement).Module!.Functions.Single(f => f.Name == "P.Takt").Body;

        // the statement starts with a copy of the checked i, before anything can change i
        Assert.IsType<IrSourceLine>(body[0]);
        var capture = Assert.IsType<IrAssign>(body[1]);
        Assert.IsType<IrLocalPlace>(capture.Target);
        Assert.IsType<IrIndexCheck>(capture.Value);
    }

    [Fact]
    public void An_index_without_effects_after_it_is_not_copied()
    {
        var body = Build("r = m[i, i + 1];").Module!.Functions.Single(f => f.Name == "P.Takt").Body;

        Assert.DoesNotContain(body.OfType<IrAssign>(), s => s.Target is IrLocalPlace);
    }

    [Theory]
    [InlineData("""eq = s in [t + "a"];""")]
    [InlineData("""eq = s.Left(1) in ["a", "b"];""")]
    [InlineData("""eq = s + t in ["aab"];""")]
    [InlineData("""eq = $"{i}" in ["1", t];""")]
    public void A_computed_string_can_be_tested_in_a_list(string statement)
    {
        // TaktFuzz N-009: takt check accepted it and the backend failed with TK9001 (a string operand IrConvert)
        Assert.Contains("SCMP", Build(statement).Text!);
    }

    [Theory]
    [InlineData("s = a[s.Length & 3];")]
    [InlineData("""s = a[s.IndexOf("a") + 1 & 3];""")]
    public void A_source_address_that_reads_the_target_is_computed_before_the_target_is_cleared(string statement)
    {
        // TaktFuzz N-010: s was cleared first, so its length was always 0 and a[0] was copied
        var code = Regex.Match(Build(statement).Text!, @"(?ms)^; s = a\[.*?PDST").Value;

        var read = Regex.Match(code, "SLEN|SFND");
        var clear = code.IndexOf("WRI", StringComparison.Ordinal);
        Assert.True(read.Success && clear > read.Index, code);
    }

    [Fact]
    public void A_source_address_that_does_not_read_the_target_is_not_copied()
    {
        var body = Build("s = a[i & 3];").Module!.Functions.Single(f => f.Name == "P.Takt").Body;

        Assert.DoesNotContain(body.OfType<IrAssign>(), x => x.Target is IrLocalPlace);
    }

    private static XProBackend.Result Build(string statement)
    {
        var result = XProBackend.Build(Ok(Prog(statement, Fields)), "Order", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }
}
