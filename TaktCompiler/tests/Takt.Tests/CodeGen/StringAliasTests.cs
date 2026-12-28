using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// TaktFuzz N-004: the backend clears a string target before it copies the source into it, so <c>a[i] = a[j]</c> with
/// i == j left an empty string. A source that may be the target at run time is copied only when the addresses differ;
/// with different addresses (i != j) the copy runs as before.
/// </summary>
public sealed class StringAliasTests : SemanticTestBase
{
    private const string Members = """
        string[8][4] a; string[8] s; string[8] t; int i; int j;
        void M(ref string[8] x) { x = s; }
        """;

    private const string Guard = @"ifnot \(ne\.bool \S+ \S+\) goto (L\d+)\n  [^\n]+ = [^\n]+\n \1:";

    [Theory]
    [InlineData("a[i & 3] = a[j & 3];")]           // the same element when i == j
    [InlineData("a[i & 3] = a[1];")]
    [InlineData("M(ref s);")]                       // x = s inside M, with x bound to s
    public void A_source_that_may_be_the_target_is_copied_only_at_another_address(string statement)
    {
        var ir = BuildIr(Prog(statement, Members));
        Assert.Matches(Guard, ir);
    }

    [Theory]
    [InlineData("a[1] = a[2];")]                     // constant indexes: different elements
    [InlineData("s = t;")]
    [InlineData("s = a[i & 3];")]                    // an element of a is never the member s
    public void A_source_that_cannot_be_the_target_is_copied_directly(string statement)
    {
        var ir = BuildIr(Prog(statement, Members));
        var takt = ir[ir.IndexOf("method P.Takt", StringComparison.Ordinal)..];
        Assert.DoesNotContain("ne.bool", takt);
    }

    [Fact]
    public void A_reference_member_is_checked_both_ways()
    {
        var ir = BuildIr(Prog("c.N();", "string[8] s; C c = { r = s };", """
            type C
            {
                ref string[8] r;
                string[8] u;
                void N() { r = u; u = r; }
            }
            """));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(ir, Guard).Count);
    }

    private static string BuildIr(string source)
    {
        var result = XProBackend.Build(Ok(source), "StringAlias");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return IrPrinter.Print(result.Module!);
    }
}
