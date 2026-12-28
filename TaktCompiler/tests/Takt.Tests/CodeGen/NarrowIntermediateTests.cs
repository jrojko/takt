using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// R3-01: arithmetic on byte and ushort keeps a signed 32-bit intermediate like C# (D-030), so <c>1 - 2</c> is -1 and
/// not 4294967295. Storing into a narrow variable still narrows it; storing into uint reinterprets the 32 bits.
/// </summary>
public sealed class NarrowIntermediateTests : SemanticTestBase
{
    private const string Fields = "byte a = 1; byte b = 2; ushort u = 1; ushort v = 2; byte c; int r; uint x; float f; double d; bool lt;";

    [Theory]
    [InlineData("r = (a - b) / 2;", "DIVS")]
    [InlineData("r = (u - v) / 2;", "DIVS")]
    [InlineData("r = (a - b) % 7;", "MODS")]
    [InlineData("lt = (a - b) < 0;", "LTS")]
    [InlineData("lt = (u - v) > 200;", "GTS")]
    [InlineData("lt = a < b;", "LTS")]
    [InlineData("f = a - b;", "ILF")]
    [InlineData("d = u - v;", "ILDF")]
    [InlineData("f = (float)(a - b);", "ILF")]
    public void Byte_and_ushort_compute_signed(string statement, string instruction)
    {
        var code = Takt(Build(Prog(statement, Fields)));

        Assert.Matches($@"(?m)^\s+{instruction}\b", code);
        Assert.DoesNotMatch(@"(?m)^\s+(DIVL|MOD|LT|GT|ULF|ULDF)\b", code);
    }

    [Fact]
    public void Storing_into_uint_or_a_narrow_variable_is_still_allowed()
    {
        Ok(Prog("x = a - b; c = a - b; u = u - v; x = (uint)(a - b);", Fields));
    }

    [Fact]
    public void Prev_and_changed_of_a_narrow_expression_keep_the_intermediate()
    {
        var text = Build(Prog("r = prev(a + b); lt = changed(a - b); c = prev(a);", Fields));

        // three value slots, each a dint, none of the declared width
        Assert.Equal(3, Regex.Matches(text, @"(?m)^\s+dint state\d+").Count);
        Assert.DoesNotMatch(@"(?m)^\s+usint state\d+", text);
    }

    [Theory]
    [InlineData("r = lt ? (a - b) : a;")]
    [InlineData("r = r switch { 0 => a - b, _ => a };")]
    public void A_selected_narrow_value_keeps_its_intermediate(string statement)
    {
        var text = Build(Prog(statement, Fields));

        // the result is kept in a 32-bit temporary, not in one of the declared width that would cut -1 to 255
        Assert.Matches(@"(?m)^\s+dint P_Takt___t\d+", text);
        Assert.DoesNotMatch(@"(?m)^\s+usint P_Takt___t\d+", text);
    }

    [Theory]
    [InlineData("r = (sbyte)(s);")]
    [InlineData("r = (sbyte)((short)(r));")]
    [InlineData("r = (sbyte)((short)(s));")]               // TaktFuzz N-001: EXTW after the load and for (short)
    [InlineData("r = (ushort)((sbyte)((short)(s)));")]
    [InlineData("s = (sbyte)((short)((short)(s)));")]
    public void Sbyte_of_a_short_is_not_extended_twice(string statement)
    {
        // R3-03: on F2 an EXTB right after EXTW has no effect; the EXTW is dropped
        var code = Takt(Build(Prog(statement, Fields + " short s = -998;")));

        Assert.Contains("EXTB", code);
        Assert.DoesNotMatch(@"EXTW[^\n]*\n\s+EXTB", code);
    }

    [Theory]
    [InlineData("c = (a - b) >> 1;", @"SUB\s*\n\s+LD\s+udint \$000000FF\s*\n\s+AND")]
    [InlineData("r = (a - b) | r;", @"SUB\s*\n\s+LD\s+udint \$000000FF\s*\n\s+AND")]
    [InlineData("x = (u - v) & x;", @"SUB\s*\n\s+LD\s+udint \$0000FFFF\s*\n\s+AND")]
    [InlineData("c = ~(a * b);", @"MULS\s*\n\s+LD\s+udint \$000000FF\s*\n\s+AND")]
    [InlineData("s = ~(s + s);", @"ADD\s*\n\s+EXTB")]
    public void A_bitwise_operator_sees_a_narrow_intermediate_in_the_width_of_its_type(string statement, string narrowing)
    {
        // D-098: (a - b) >> 1 for byte a = 0, b = 1 is 127, not 2147483647 (checked on F2)
        var code = Takt(Build(Prog(statement, Fields + " sbyte s;")));

        Assert.Matches(narrowing, code);
    }

    [Theory]
    [InlineData("r = (a - b) | ar[k--];", @"SUB\s*\n\s+LD\s+udint \$000000FF\s*\n\s+AND")]
    [InlineData("r = (a - b) >> ar[k++];", @"SUB\s*\n\s+LD\s+udint \$000000FF\s*\n\s+AND")]
    [InlineData("x = (u - v) ^ (uint)(ar[--k]);", @"SUB\s*\n\s+LD\s+udint \$0000FFFF\s*\n\s+AND")]
    public void A_narrow_left_operand_is_narrowed_before_the_right_operand_runs(string statement, string narrowing)
    {
        // TaktFuzz N-006: a right operand with statements (k--) captured the left one into a dint temporary first,
        // so (a - b) | ar[k--] for byte a = 1, b = 2 used -1 instead of 255 (checked on F2)
        var text = Build(Prog(statement, Fields + " int[4] ar; int k = 2;"));

        Assert.Matches(narrowing, Takt(text));
    }

    [Fact]
    public void A_bitwise_operator_does_not_narrow_a_value_already_in_its_type()
    {
        var code = Takt(Build(Prog("c = (a >> 1) & b; c = ~a ^ b; r = a | r;", Fields)));

        Assert.DoesNotMatch(@"low 8 bits", code);
    }

    [Theory]
    [InlineData("r = max(pa.b * 2);")]
    [InlineData("r = min(pa.c - 2);")]
    public void An_extremum_of_a_narrow_projection_keeps_its_intermediate(string statement)
    {
        // R3-07: a short or byte cell cut 40000 to -25536 and -1 to 255 before comparing
        var text = Build(Prog(statement, Fields + " Q[2] pa;", "struct Q { short b; byte c; }"));

        Assert.Matches(@"(?m)^\s+dint P_Takt___t\d+", text);
        Assert.DoesNotMatch(@"(?m)^\s+(int|usint) P_Takt___t\d+", text);
    }

    [Fact]
    public void A_negative_intermediate_is_printed_as_a_signed_number()
    {
        var code = Takt(Build(Prog("""string[12] s = $"{a - b}"; string[12] t = $"{c}";""", Fields)));

        // DINT_TO_STRING prints a stored byte (0..255) the same as USINT_TO_STRING
        Assert.Equal(2, Regex.Matches(code, "int_TO_STRING").Count);
        Assert.DoesNotContain("byte_TO_STRING", code);
    }

    [Fact]
    public void A_short_or_sbyte_intermediate_is_printed_with_all_its_bits()
    {
        // R3-05: SINT_TO_STRING and INT_TO_STRING printed 41440 as -24096; a stored value prints the same as DINT
        var code = Takt(Build(Prog("""string[12] p = $"{s + s}"; string[12] q = $"{e + e}"; string[12] w = $"{s}";""",
            Fields + " short s = 20720; sbyte e = 100;")));

        Assert.Equal(3, Regex.Matches(code, "int_TO_STRING").Count);
        Assert.DoesNotContain("short_TO_STRING", code);
        Assert.DoesNotContain("sbyte_TO_STRING", code);
    }

    [Fact]
    public void A_switch_over_a_byte_expression_must_cover_negative_values()
    {
        Expect(Prog("r = (a - b) switch { >= 0 => 1 };", Fields), "TK2065", "a - b) switch");
        Ok(Prog("r = (a - b) switch { < 0 => 0, >= 0 => 1 };", Fields));
    }

    private static string Build(string source)
    {
        var result = XProBackend.Build(Ok(source), "Narrow", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Text!;
    }

    private static string Takt(string text)
    {
        var match = Regex.Match(text, @"(?ms)^\w*_Takt:\s*\n(.*?)^E\s+61");
        Assert.True(match.Success, text);
        return match.Groups[1].Value;
    }
}
