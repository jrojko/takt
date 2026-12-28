using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public sealed class UpdateOperatorTests : SemanticTestBase
{
    [Fact]
    public void Compound_update_captures_index_and_old_value_before_the_rhs_call()
    {
        var ir = BuildIr(Prog("cells[i++] += Next();", """
            int i;
            int[3] cells;
            int Next() { cells[0] = 100; return 3; }
            """));

        Assert.Matches(@"(?m)^  (%__t\d+) = this\.i\n  this\.i = \(add\.int \1 1:int\)\n"
            + @"  (%__t\d+) = &this\.cells\[\1\]\n  (%__t\d+) = \*\2\n"
            + @"  (%__t\d+) = call P\.Next\(this\)\n  \*\2 = \(add\.int \3 \4\)$", ir);
    }

    [Fact]
    public void Prefix_returns_the_stored_byte_postfix_returns_the_old_value_and_short_circuit_skips_updates()
    {
        var ir = BuildIr(Prog("""
            old = i--;
            fresh = ++n;
            hit = enabled && --i > 0;
            """, "int i; int old; byte n; int fresh; bool enabled; bool hit;"));

        Assert.Matches(@"(?m)^  (%__t\d+) = this\.i\n  this\.i = \(sub\.int \1 1:int\)\n  this\.old = \1$", ir);
        Assert.Matches(@"(?m)^  (%__t\d+) = byte\(\(add\.byte [^\n]+\n  this\.n = \1\n  this\.fresh = \(int\)\(\1\)$", ir);
        Assert.Matches(@"(?m)^  (%__t\d+) = this\.enabled\n  ifnot \1 goto (L\d+)\n"
            + @"[^\n]*\n[^\n]*this\.i =[^\n]*\n[^\n]*\n \2:\n  this\.hit = \1$", ir);
    }

    [Fact]
    public void All_standard_compound_tokens_lower_using_Takt_binary_rules()
    {
        var ir = BuildIr(Prog("""
            for (i = 0; i < 3; i++) {
                n += i; n -= i; n *= 2; n /= 2; n %= 3;
                mask <<= 1; mask >>= 1; mask &= 2; mask |= 4; mask ^= 8;
                enabled &= hit;
            }
            """, "int i; int n; uint mask; bool enabled; bool hit;"));

        foreach (var op in new[] { "add.int", "sub.int", "mul.int", "div.int", "rem.int",
                     "shl.uint", "shr.uint", "and.uint", "or.uint", "xor.uint", "and.bool" })
            Assert.Contains("(" + op + " ", ir);
    }

    [Fact]
    public void Updating_an_indexed_property_uses_the_same_receiver_for_get_and_set()
    {
        var ir = BuildIr(Prog("old = counters[i++].Value++;", "int i; int old; Counter[2] counters;", """
            type Counter {
                int n;
                int Value { get => n; set => n = value; }
            }
            """));

        Assert.Matches(@"(?m)^  (%__t\d+) = this\.i\n  this\.i = \(add\.int \1 1:int\)\n"
            + @"  (%__t\d+) = &this\.counters\[\1\]\n  (%__t\d+) = call Counter\.<get>\.Value\(\*\2\)\n"
            + @"  call Counter\.<set>\.Value\(\*\2; \(add\.int \3 1:int\)\)\n  this\.old = \3$", ir);
    }

    [Theory]
    [InlineData("n = (n += 2);", "TK4005", "n +=")]
    [InlineData("flag++;", "TK2003", "flag++")]
    [InlineData("fixedValue--;", "TK3014", "fixedValue--")]
    public void Assignments_still_have_no_expression_value_and_updates_require_writable_numbers(string body, string code, string at)
    {
        Expect(Prog(body, "int n; bool flag; readonly int fixedValue;"), code, at);
    }

    private static string BuildIr(string source)
    {
        var result = XProBackend.Build(Ok(source), "UpdateOperators");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return IrPrinter.Print(result.Module!);
    }
}
