using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// R3-06: a string receiver captured before an argument that runs statements (here the D3 padding of an interpolation)
/// takes a temporary that the argument does not use. The padding used to write its digits into the same temporary.
/// </summary>
public sealed class StringCaptureTests : SemanticTestBase
{
    [Theory]
    [InlineData("""r = t.Replace(i, 0, $"<{i:D3}>");""")]
    [InlineData("""r = t.Insert(i, $"<{i:D3}>");""")]
    public void A_captured_receiver_is_not_overwritten_by_a_later_argument(string statement)
    {
        var result = XProBackend.Build(Ok(Prog(statement, "string[8] t = \"xyza\"; int i = 1; string[20] r;")), "Capture",
            new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var capture = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrFieldPlace { Field: "t" } });
        var name = Assert.IsType<IrLocalPlace>(capture.Target).Name;

        var later = body.Skip(body.IndexOf(capture) + 1).OfType<IrAssign>();
        Assert.DoesNotContain(later, s => s.Target is IrLocalPlace place && place.Name == name);
    }

    [Theory]
    [InlineData("t = a[k & 1] + a[(k++) & 1];")]
    [InlineData("t = a[k & 1] + a[Next() & 1];")]
    [InlineData("eq = a[k & 1] == a[(k++) & 1];")]
    public void An_earlier_string_operand_is_read_before_a_later_operand_runs(string statement)
    {
        // TaktFuzz N-007: for k = 1, a[k & 1] + a[(k++) & 1] gave "aalo" instead of "lolo" (checked on F2)
        var source = Prog(statement, """string[8][2] a = ["aa", "lo"]; int k = 1; string[8] t; bool eq; int Next() { k++; return k; }""");
        var result = XProBackend.Build(Ok(source), "Capture", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var first = body.OfType<IrAssign>().Select(s => s.Value switch
        {
            IrStringConcat concat => concat.Parts[0],
            IrBinary { Left.Type: IrStringType } compare => compare.Left,
            _ => null,
        }).Single(e => e is not null);

        // the first operand is read into a temporary before anything else of the statement runs
        var name = Assert.IsType<IrLocalPlace>(Assert.IsType<IrLoad>(first).Place).Name;
        var capture = body.IndexOf(body.First(s => s is IrAssign { Target: IrLocalPlace place } && place.Name == name));
        Assert.Equal(1, capture);
        Assert.IsType<IrSourceLine>(body[0]);
    }
}
