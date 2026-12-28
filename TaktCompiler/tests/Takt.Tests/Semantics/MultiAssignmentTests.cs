using Takt.Backend.XPro;
using Takt.Compiler.IR;

namespace Takt.Tests.Semantics;

/// <summary>L53: multiple assignment.</summary>
public class MultiAssignmentTests : SemanticTestBase
{
    private const string Members = """
        int a; int b; short s; int[4] items; int i; string[10] first; string[20] second;
        Pos p; Pos q; word w; int Next() { i = i + 1; return i; }
        int Level { get => a; set => a = value; }
        """;

    private const string Types = "struct Pos { short x; bool on; }";

    [Fact]
    public void Swaps_and_groups_build_for_the_target()
    {
        var compilation = Ok(Prog("""
            (a, b) = (b, a);
            (items[i], items[Next()], s) = (items[Next()], 7, 3);
            (first, second) = (second, first);
            (p, q) = (q, p);
            """, Members, Types));
        var result = XProBackend.Build(compilation, "MultiAssign", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void All_values_are_read_before_the_first_store()
    {
        var compilation = Ok(Prog("(a, b) = (b, a);", Members, Types));
        var result = XProBackend.Build(compilation, "Swap", new XProOptions(Generator: "takt-test"));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>().ToArray();
        Assert.Equal(4, body.Length);
        Assert.All(body[..2], read => Assert.IsType<IrLocalPlace>(read.Target));
        Assert.Equal(new[] { "a", "b" }, body[2..].Select(store => ((IrFieldPlace)store.Target).Field));
    }

    [Theory]
    [InlineData("(a, b) = (1, 2, 3);", "TK2085")]
    [InlineData("(a, a) = (1, 2);", "TK2087")]
    [InlineData("(items[1], items[1]) = (1, 2);", "TK2087")]
    [InlineData("(items[i], items[i]) = (1, 2);", "TK2087")]
    [InlineData("(Level, b) = (1, 2);", "TK2086")]
    [InlineData("(w[0], b) = (true, 2);", "TK2086")]
    [InlineData("(a, s) = (1, a);", "TK2001")]
    public void Invalid_forms_are_rejected(string statement, string code)
    {
        var compilation = Compile(Prog(statement, Members, Types));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }
}
