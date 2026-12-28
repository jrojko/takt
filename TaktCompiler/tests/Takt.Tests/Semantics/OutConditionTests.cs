using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

/// <summary>L20: <c>out</c> declarations in the <c>&amp;&amp;</c> operands of an <c>if</c> condition.</summary>
public class OutConditionTests : SemanticTestBase
{
    private const string Members = """
        bool ready; int used;
        bool Read(int input, out int value) { value = input; return input > 0; }
        bool Name(out string[8] text) { text = "a"; return true; }
        """;

    [Fact]
    public void Following_operands_branches_and_later_statements_see_the_local()
    {
        var compilation = Ok(Prog("""
            if (ready && Read(1, out var first) && first > 0 && Read(first, out int second) && Name(out var text))
                used = first + second;
            else if (Read(2, out var third) && third == 2) used = third;
            else used = first + third;
            used = used + second;
            """, Members));
        var result = XProBackend.Build(compilation, "OutCondition", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    [Theory]
    [InlineData("if (ready || Read(1, out var v)) {}", "TK4020")]
    [InlineData("if (!Read(1, out var v)) {}", "TK4020")]
    [InlineData("if (Read(1, out var v) == true) {}", "TK4020")]
    [InlineData("while (ready && Read(1, out var v)) {}", "TK4020")]
    [InlineData("bool ok = ready && Read(1, out var v);", "TK4020")]
    [InlineData("if (used > 0 && ready && Read(v, out var v)) {}", "TK1002")]
    [InlineData("if (v > 0 && Read(1, out var v)) {}", "TK1002")]
    [InlineData("if (Read(1, out var v) && Read(2, out var v)) {}", "TK1011")]
    public void Other_contexts_stay_rejected(string body, string code)
    {
        var compilation = Compile(Prog(body, Members));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }
}
