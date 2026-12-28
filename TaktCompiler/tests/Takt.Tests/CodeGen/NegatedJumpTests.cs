using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Project;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-069: a jump on a negated condition is one JMD instead of NEG and JMC; the float NaN test compares the bits without
/// the sign with those of the infinity.
/// </summary>
public sealed class NegatedJumpTests : SemanticTestBase
{
    private static string Code(string statement, string members, TargetPlatform platform = TargetPlatform.K)
    {
        var result = XProBackend.Build(Compile(Prog(statement, members), options: new CompilationOptions(platform)), "Neg", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Text!;
    }

    [Fact]
    public void A_negated_condition_jumps_with_jmd()
    {
        var code = Code("if (!a) { y = true; }", "bool a; bool y;");

        Assert.Contains(" JMD ", code);
        Assert.DoesNotMatch(@"NEG[^\r\n]*\r\n\s*JM[CD]", code);
    }

    [Fact]
    public void A_plain_condition_still_jumps_with_jmc()
    {
        var code = Code("if (a) { y = true; }", "bool a; bool y;");

        Assert.Contains(" JMC ", code);
        Assert.DoesNotContain(" JMD ", code);
    }

    [Fact]
    public void A_negation_which_is_stored_keeps_its_neg()
    {
        var code = Code("y = !a;", "bool a; bool y;");

        Assert.Contains(" NEG", code);
    }

    [Fact]
    public void The_float_nan_test_masks_the_sign_and_compares_with_the_infinity()
    {
        var code = Code("y = a.IsNaN;", "float a; bool y;");

        Assert.Contains("$7FFFFFFF", code);
        Assert.Contains("NaN: above the bits of infinity", code);
    }
}
