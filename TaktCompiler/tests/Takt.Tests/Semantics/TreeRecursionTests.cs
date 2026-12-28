using Takt.Backend.XPro;
using Takt.Compiler;

namespace Takt.Tests.Semantics;

/// <summary>D-120: a method may call itself in other instances when the bound references form no cycle.</summary>
public sealed class TreeRecursionTests : SemanticTestBase
{
    private const string Node = """
        type N
        {
            ref N[] ch; bool lit;
            bool Lit => lit | any(ch.Lit);
            bool Own() { return lit || any(ch.Own()); }
            void C() { foreach (ref N c in ch) { c.C(); lit = lit | c.lit; } }
            void All() { ch.All(); }
            void At(int k) { if (k < ch.Length) { ch[k].At(k); } }
            void First() { ch[0].First(); }
        }

        """;

    private const string Tree = "N a = { ch = [&b, &c] }; N b = { ch = [&d] }; N c = { ch = [] }; N d = { ch = [] };";

    private static string Program(string members, string body) => $"program P {{ {members} int k; bool r; void Takt() {{ {body} }} }}";

    [Theory]
    [InlineData("a.C();")]
    [InlineData("a.All();")]
    [InlineData("a.At(k);")]
    [InlineData("r = a.Lit;")]
    [InlineData("r = a.Own();")]
    [InlineData("a.C(); a.All(); a.At(k); r = a.Lit | a.Own();")]
    public void A_tree_of_bound_instances_is_not_recursion(string body)
    {
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K, TargetPlatform.L })
        {
            var compilation = Compile(Node + Program(Tree, body), options: new() { Target = target });
            Assert.True(compilation.Diagnostics.Count == 0, string.Join("\n", compilation.Diagnostics));
            Assert.Empty(compilation.Dependencies!.Cycles);
            Assert.True(compilation.Dependencies.IsComplete);
            var built = XProBackend.Build(compilation, "Tree");
            Assert.True(built.Success, string.Join("\n", built.Diagnostics));
        }
    }

    [Fact]
    public void A_shared_node_and_two_types_calling_each_other_are_not_recursion()
    {
        var shared = Compile(Node + Program("N a = { ch = [&b, &c] }; N b = { ch = [&d] }; N c = { ch = [&d] }; N d = { ch = [] };", "a.C();"));
        Assert.Empty(shared.Diagnostics);
        var mutual = Compile("""
            type A { ref B[] items; void M() { items.M(); } }
            type B { ref A[] items; void M() { items.M(); } }
            program P { A a = { items = [&b] }; B b = { items = [&c] }; A c = { items = [] }; void Takt() { a.M(); } }
            """);
        Assert.Empty(mutual.Diagnostics);
    }

    [Theory]
    [InlineData("N a = { ch = [&a] };", "N.C -> N.C, through instances P.a.C -> P.a.C")]
    [InlineData("N a = { ch = [&b] }; N b = { ch = [&a] };", "N.C -> N.C -> N.C, through instances P.a.C -> P.b.C -> P.a.C")]
    public void A_cycle_of_instances_is_reported_with_its_path(string members, string expected)
    {
        var compilation = Compile("type N { ref N[] ch; void C() { ch.C(); } }\n" + Program(members, "a.C();"));
        var error = Assert.Single(compilation.Diagnostics);
        Assert.Equal("TK4009", error.Code);
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    [InlineData("bool X() { return any(ch.X()); }")]
    [InlineData("bool X => any(ch.X);")]
    [InlineData("bool X() { foreach (ref N c in ch) { return c.X(); } return false; }")]
    [InlineData("bool X() { return ch[0].X(); }")]
    public void Every_form_of_a_call_reports_a_cycle_below_a_tree(string member)
    {
        // The leaf c must not hide the cycle through b.
        var read = member.Contains("X()") ? "a.X()" : "a.X";
        var compilation = Compile($"type N {{ ref N[] ch; {member} }}\n"
            + Program("N a = { ch = [&b, &c] }; N b = { ch = [&a] }; N c = { ch = [] };", $"r = {read};"));
        var error = Assert.Single(compilation.Diagnostics);
        Assert.Equal("TK4009", error.Code);
        Assert.Contains("P.b.X", error.Message);
    }

    [Fact]
    public void A_condition_does_not_excuse_a_cycle_and_the_own_instance_needs_no_path()
    {
        var limited = Compile("type N { ref N next; void C(int d) { if (d < 3) { next.C(d + 1); } } }\n"
            + Program("N a = { next = &b }; N b = { next = &a };", "a.C(0);"));
        Assert.Equal("TK4009", Assert.Single(limited.Diagnostics).Code);

        var own = Compile("type N { void C(int d) { if (d > 0) { C(d - 1); } } }\n" + Program("N a; N b;", "a.C(3); b.C(3);"));
        var error = Assert.Single(own.Diagnostics);
        Assert.Equal("TK4009", error.Code);
        Assert.DoesNotContain("instances", error.Message);
    }

    [Fact]
    public void The_same_cycle_in_several_instances_is_one_error()
    {
        var compilation = Compile("type N { ref N[] ch; void C() { ch.C(); } }\n"
            + Program("N a = { ch = [&a] }; N b = { ch = [&b] };", "a.C(); b.C();"));
        Assert.Equal("TK4009", Assert.Single(compilation.Diagnostics).Code);
        Assert.Equal(2, compilation.Dependencies!.Cycles.Count);
    }

    [Theory]
    [InlineData(TargetPlatform.F2, 17)]
    [InlineData(TargetPlatform.K, 16)]
    [InlineData(TargetPlatform.L, 24)]
    public void The_depth_of_a_tree_counts_towards_the_limit(TargetPlatform target, int limit)
    {
        string Chain(int nodes) => "type N { ref N[] ch; void C() { foreach (ref N c in ch) { c.C(); } } }\n" + Program(
            string.Join(" ", Enumerable.Range(0, nodes).Select(i => $"N n{i} = {{ ch = [{(i + 1 < nodes ? $"&n{i + 1}" : "")}] }};")), "n0.C();");
        Assert.Empty(Compile(Chain(limit - 1), options: new() { Target = target }).Diagnostics);
        var error = Assert.Single(Compile(Chain(limit), options: new() { Target = target }).Diagnostics);
        Assert.Equal("TK4010", error.Code);
        Assert.Contains($"call depth {limit + 1} exceeds the limit {limit}", error.Message);
    }

    [Fact]
    public void Reentrant_methods_save_their_parameters()
    {
        var built = XProBackend.Build(Compile("type N { ref N[] ch; int S(int d) { int s = d; foreach (ref N c in ch) { s += c.S(d + 1) + d; } return s; } }\n"
            + "program P { N a = { ch = [&b] }; N b = { ch = [] }; int r; void Takt() { r = a.S(1); } }"), "Tree");
        Assert.True(built.Success, string.Join("\n", built.Diagnostics));
        Assert.Matches(@"LD\s+B_N_S~d\s+WRY\s", built.Text);
    }
}
