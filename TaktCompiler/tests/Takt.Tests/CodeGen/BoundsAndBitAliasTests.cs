using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-114: bounds which ask for members declared anywhere, aliases of a range of bits and the rules only written down.</summary>
public class BoundsAndBitAliasTests : SemanticTestBase
{
    private const string Program = " program P { void Takt() { } }";

    [Theory]
    [InlineData("type T { int[countof(h)] x; int[2] h; static assert(countof(x) == 2); }")]
    [InlineData("type T { string[sizeof(h)] x; int[2] h; static assert(sizeof(x) == 9); }")]
    [InlineData("type T { int[countof(u.h)] x; U u; static assert(countof(x) == 2); } type U { int[2] h; }")]
    [InlineData("type T { int[countof(r)] x; ref int[2] r; static assert(countof(x) == 2); }")]
    [InlineData("type T { int[countof(Z)] x; alias Z = h; int[2] h; static assert(countof(x) == 2); }")]
    [InlineData("type T { const int K = countof(h); int[K] x; int[2] h; static assert(countof(x) == 2); }")]
    [InlineData("type T { void M(string[countof(h)] p) { static assert(sizeof(p) == 3); } int[2] h; }")]
    [InlineData("struct S { int[countof(h)] x; int[2] h; } static assert(sizeof(S) == 16);")]
    [InlineData("struct S { int[2] h; int[countof(h)] x; } static assert(sizeof(S) == 16);")]
    [InlineData("struct A { int[countof(g.b.c)] x; } global B g; struct B { C b; } struct C { int[3] c; } static assert(sizeof(A) == 12);")]
    // a plain name still means the constant outside; only nameof, sizeof and countof see the fields
    [InlineData("const int h = 3; struct S { int[h] x; int h; } static assert(sizeof(S) == 16);")]
    [InlineData("const int h = 3; type T { int[h] x; int h; static assert(countof(x) == 3); }")]
    [InlineData("enum Mode { A, B = 4 } type T { int[(int)Mode.B] x; Mode Mode; static assert(countof(x) == 4); }")]
    [InlineData("global int[4] h; type T { int[countof(h)] x; int[2] h; static assert(countof(x) == 2); }")]
    [InlineData("global int[4] h; struct S { int[countof(h)] x; int[2] h; } static assert(sizeof(S) == 16);")]
    public void Bound_asks_for_a_member_declared_anywhere(string declarations) => Ok(declarations + Program);

    [Theory]
    [InlineData("type T { int[countof(x)] x; }", "TK2113", "x)")]
    [InlineData("type T { int[countof(b)] a; int[sizeof(a)] b; }", "TK2113", "a)")]
    [InlineData("type T { const int K = countof(x); int[K] x; }", "TK2113", "x)")]
    [InlineData("struct S { int[countof(b)] a; int[sizeof(a)] b; }", "TK2113", "a)")]
    [InlineData("struct S { int[countof(g.x)] x; } global S g;", "TK2113", "x)")]
    [InlineData("type T { int[countof(h)] x; bad[2] h; }", "TK1003", "bad")]
    [InlineData("type T { int[countof(h)] x; int[2] h; int[3] h; }", "TK1001", "h; }")]
    [InlineData("type T { int h; int[h] x; }", "TK2084", "h]")]
    public void Error_of_a_member_is_reported_once(string declarations, string code, string at)
    {
        Expect(declarations + Program, code, at);
        Assert.Single(Compile(declarations + Program).Diagnostics);
    }

    [Fact] // the fields keep the order of their declaration, whichever was needed first
    public void Members_keep_their_order()
    {
        var c = Ok("struct S { int[countof(h)] x; byte y; int[2] h; } type T { int[countof(h)] x; byte y; int[2] h; }" + Program);
        Assert.Equal(["x", "y", "h"], c.Structs.Single(s => s.Name == "S").Fields.Select(f => f.Name));
        Assert.Equal(["x", "y", "h"], c.Types.Single(t => t.Name == "T").Members.Select(m => m.Name));
    }

    [Theory] // the alias of a range is the range: the same code
    [InlineData("", "alias Z = w[4..7];", "")]
    [InlineData("", "alias Y = w[4..7]; alias Z = Y;", "")]
    [InlineData("const int L = 4;", "alias Z = w[L..L + 3];", "")]
    [InlineData("", "", "alias Z = w[4..7];")]
    public void Alias_of_a_range_of_bits_reads_and_writes_it(string top, string member, string local)
    {
        Assert.Equal(Code("w[4..7]", "", "", ""), Code("Z", top, member, local));

        static string[] Code(string range, string top, string member, string local)
        {
            var result = XProBackend.Build(Compile($"{top} program P {{ word w; uint u; {member} void Takt() {{ {local} u = {range}; {range} = 3; {range} = u & 7; }} }}"), "BitAlias");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            return [.. result.Text!.Split('\n').Select(l => l.Split(';')[0].Trim()).Where(l => l.Length > 0)];
        }
    }

    [Theory]
    [InlineData("word w; alias Z = w[4..7]; void Takt() { Z = 16; }", "TK2057", "16")]
    [InlineData("word w; alias Z = w[12..16]; void Takt() { }", "TK2056", "12..16")]
    [InlineData("int n; alias Z = n[0..3]; void Takt() { }", "TK2054", "n[")]
    [InlineData("word w; int i; alias Z = w[i..3]; void Takt() { }", "TK2055", "i..3")]
    public void Wrong_alias_of_a_range_has_the_error_of_the_range(string body, string code, string at) =>
        Expect($"program P {{ {body} }}", code, at);

    [Fact]
    public void Array_type_with_bounds_stays_a_type() =>
        Ok("typedef int Id; alias Q = Id[-2..2]; alias R = Id[0..2]; static assert(sizeof(Q) == 20 && sizeof(R) == 12);" + Program);

    [Theory] // rules which D-114 only writes down
    [InlineData("const uint b = 8454531 << 17; static assert(b == 50724864);")]
    [InlineData("namespace A.B { const int x = 1; } namespace B { const int x = 2; } namespace A { static assert(B.x == 1); }")]
    [InlineData("#if NONE\n#nonsense\n#endif\n")]
    public void Written_down(string declarations) => Ok(declarations + Program);
}
