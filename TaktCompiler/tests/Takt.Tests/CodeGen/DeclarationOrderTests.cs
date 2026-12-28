using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>TaktFuzz N-019 to N-023: constants used by declarations, and a bool read from a text.</summary>
public class DeclarationOrderTests : SemanticTestBase
{
    private const string Program = " program P { void Takt() { } }";

    [Theory] // N-019: comparisons of constant strings are constant expressions, in the byte order of SCMP
    [InlineData("\"a\" == \"a\"")]
    [InlineData("\"a\" != \"b\"")]
    [InlineData("\"a\" < \"b\" && \"a\" <= \"a\" && \"b\" > \"a\" && \"b\" >= \"b\"")]
    [InlineData("!(\"ab\" < \"a\") && \"\" < \"a\" && \"Z\" < \"a\"")]
    [InlineData("\"ž\" > \"z\" && \"á\" == \"á\"")]
    [InlineData("X + \"c\" == \"abc\" && nameof(X) == \"X\" && $\"{X}{1}\" == \"ab1\"")]
    public void Constant_strings_compare_at_compile_time(string condition)
    {
        var x = "const string[2] X = \"ab\"; ";
        Ok($"{x}static assert({condition});{Program}");
        Ok($"{x}const bool B = {condition}; program P {{ int[{condition} ? 2 : 3] a; static assert(B && countof(a) == 2); void Takt() {{ }} }}");
        Ok($"{x}program P {{ int n; void Takt() {{ static if ({condition}) n = 1; else missing(); }} }}");
        Expect($"{x}static assert(!({condition}));{Program}", "TK2034", "static assert");
    }

    [Theory] // N-020: the type of a global is known wherever its length or size is asked for
    [InlineData("global int[countof(g)] h; global int[4] g; static assert(countof(h) == 4);")]
    [InlineData("global int[sizeof(g)] h; global Id[2] g; typedef int Id; static assert(countof(h) == 8);")]
    [InlineData("struct S { int[countof(g)] x; } global S[2] g; static assert(sizeof(S) == 8);")]
    [InlineData("alias A = int[countof(g)]; global int[4] g; static assert(sizeof(A) == 16);")]
    [InlineData("alias Z = g; global int[countof(Z)] h; global int[5] g; static assert(countof(h) == 5);")]
    [InlineData("const int K = countof(N.g); struct S { string[K] s; } namespace N { global byte[7] g; } static assert(sizeof(S) == 8);")]
    [InlineData("type T { int[countof(g)] x; void M(string[countof(g)] p) { } static assert(countof(x) == 4); } global int[4] g;")]
    [InlineData("interface I { void M(string[countof(g)] p); } type T : I { void M(string[4] p) { } } global int[4] g;")]
    [InlineData("int F(string[countof(g)] p) { return p.Length; } global int[4] g;")]
    public void Bound_of_a_declaration_reads_a_global(string declarations) => Ok(Order(declarations));

    /// <summary>A namespace block stands after the other declarations.</summary>
    private static string Order(string declarations)
    {
        var block = Regex.Match(declarations, @"namespace N \{.*?\} ");
        return declarations.Remove(block.Index, block.Length) + Program + " " + block.Value;
    }

    [Theory] // N-020: a type which depends on itself is one error with the reason
    [InlineData("global int[countof(g)] g;", "TK2113", "g)")]
    [InlineData("global int[countof(h)] g; global int[countof(g)] h;", "TK2113", "g)")]
    [InlineData("const int K = countof(g); global int[K] g;", "TK2113", "g)")]
    [InlineData("alias A = int[sizeof(g)]; global A g;", "TK1013", "A g")]
    [InlineData("struct S { int[sizeof(g)] x; } global S g;", "TK2035", "g)")]
    public void Cyclic_bound_is_reported_once(string declarations, string code, string at)
    {
        Expect(declarations + Program, code, at);
        Assert.Single(Compile(declarations + Program).Diagnostics);
    }

    [Theory] // N-021: the interfaces of a type are known before any constant is evaluated
    [InlineData("implements(T, I)")]
    [InlineData("T implements I")]
    [InlineData("T implements N.J")]
    public void Implements_is_true_in_every_early_constant(string test)
    {
        var types = "interface I { } type T : I, N.J { } ";
        var names = " namespace N { interface J { } }";
        Ok($"{types}const int K = {test} ? 8 : 59; program P {{ int[K] a; static assert(K == 8 && countof(a) == 8); void Takt() {{ }} }}{names}");
        Ok($"{types}enum E {{ A = {test} ? 5 : 6 }} program P {{ int[(int)E.A] a; static assert(countof(a) == 5); void Takt() {{ }} }}{names}");
        Ok($"{types}struct S {{ string[{test} ? 7 : 9] s; }} alias Q = int[{test} ? 2 : 3]; static assert(sizeof(S) == 8 && sizeof(Q) == 8);{Program}{names}");
    }

    [Fact]
    public void Implements_stays_false_for_an_interface_the_type_does_not_declare() =>
        Ok("interface I { } interface J { } type T : I { } const int K = T implements J ? 8 : 59; program P { int[K] a; static assert(K == 59); void Takt() { } }");

    [Theory] // N-022: the head of a handler sees the constants of the program
    [InlineData("A a; on a.E(string[K] p) { }")]
    [InlineData("A[K] a; on a[int i].E(string[K * 2 - 4] p) { }")]
    public void Handler_head_sees_a_member_constant(string members) =>
        Ok($"type A {{ event E(string[4] p); }} program P {{ const int K = 4; {members} void Takt() {{ }} }}");

    [Theory] // N-023: SCNV gives 1, the operators need all bits
    [InlineData("b = !(bool)s;")]
    [InlineData("b = (bool)s == b;")]
    [InlineData("b = (bool)s != b;")]
    [InlineData("b = (bool)s ^ b;")]
    [InlineData("b = !((bool)s & b);")]
    [InlineData("b = !(b | (bool)s);")]
    [InlineData("b = rising((bool)s);")]
    public void Bool_from_a_text_is_all_bits(string statement)
    {
        var result = XProBackend.Build(Compile($"program P {{ bool b; string[4] s; void Takt() {{ {statement} }} }}"), "TextToBool");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var code = result.Text!.Split('\n').Select(l => Regex.Replace(l.Split(';')[0].Trim(), @"\s+", " ")).Where(l => l.Length > 0).ToArray();
        var at = Array.FindIndex(code, l => l == "SCNV $3000");
        Assert.Equal(["SCNV $3000", "EQ 0", "NEG"], code[at..(at + 3)]);
    }
}
