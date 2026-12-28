using Takt.Backend.XPro;
using Takt.Compiler;

namespace Takt.Tests.Semantics;

/// <summary>TK4009 and calls through reference members which nothing binds, in declarations without instances.</summary>
public sealed class UnboundReferenceRecursionTests : SemanticTestBase
{
    private const string Contract = "interface I { void M(); }\n";

    private static string Source(string declarations, string program = "program Main { void Takt() { } }") =>
        Contract + declarations + "\n" + program;

    [Theory]
    [InlineData("type T : I { ref I[] parts; void M() { parts.M(); } }")]
    [InlineData("type T : I { ref I[2] parts; void M() { parts.M(); } }")]
    [InlineData("type T : I { ref I next; void M() { next.M(); } }")]
    [InlineData("type T : I { ref T next; void M() { next.M(); } }")]
    [InlineData("type T : I { ref I[] parts; void M() { parts[0].M(); } }")]
    [InlineData("type T : I { ref I[] parts; void M() { foreach (ref I part in parts) { part.M(); } } }")]
    [InlineData("type T : I { ref I next; void M() { ref I other = &next; other.M(); } }")]
    [InlineData("type T : I { ref I[] parts; void M() { ref I all = &parts; all.M(); } }")]
    [InlineData("""
        interface J { void N(); }
        type A : I { ref J other; void M() { other.N(); } }
        type B : J { ref I other; void N() { other.M(); } }
        """)]
    public void A_call_through_a_reference_which_nothing_binds_is_not_recursion(string declarations)
    {
        var compilation = Compile(Source(declarations));
        Assert.True(compilation.Diagnostics.Count == 0, string.Join("\n", compilation.Diagnostics));
        Assert.Empty(compilation.Dependencies!.Cycles);
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K })
        {
            var built = XProBackend.Build(Compile(Source(declarations), options: new() { Target = target }), "T");
            Assert.True(built.Success, string.Join("\n", built.Diagnostics));
        }
    }

    [Theory]
    [InlineData("type T : I { ref I[] parts; void M() { parts.M(); } }",
        "program Main { T node = { parts = [&node] }; void Takt() { node.M(); } }")]
    [InlineData("type T : I { ref I next; void M() { next.M(); } }",
        "program Main { T first = { next = &second }; T second = { next = &first }; void Takt() { first.M(); } }")]
    [InlineData("type T : I { ref I[] parts; void M() { ref I all = &parts; all.M(); } }",
        "program Main { T node = { parts = [&node] }; void Takt() { node.M(); } }")]
    [InlineData("type T : I { void M() { M(); } }", "program Main { void Takt() { } }")]
    public void A_cycle_which_a_program_builds_or_which_needs_no_reference_is_still_reported(string declarations, string program)
    {
        var compilation = Compile(Source(declarations, program));
        Assert.Contains(compilation.Diagnostics, diagnostic => diagnostic.Code == "TK4009");
    }

    [Fact]
    public void Bound_instances_of_the_type_are_analyzed_by_their_own_targets()
    {
        var compilation = Compile(Source("""
            type T : I { ref I[] parts; void M() { parts.M(); } }
            type Leaf : I { void M() { } }
            """, "program Main { Leaf leaf; T node = { parts = [&leaf] }; void Takt() { node.M(); } }"));
        Assert.True(compilation.Diagnostics.Count == 0, string.Join("\n", compilation.Diagnostics));
        Assert.Empty(compilation.Dependencies!.Cycles);
    }
}
