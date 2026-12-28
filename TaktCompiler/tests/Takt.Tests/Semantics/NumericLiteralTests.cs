using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

public class NumericLiteralTests : SemanticTestBase
{
    [Fact]
    public void Based_literals_and_separators_work_without_changing_ranges()
    {
        var compilation = Ok(Prog("""
            static assert(0b1010_0011 == 163);
            static assert(0B11 == 3);
            static assert(0o7_55 == 493);
            static assert(0O11 == 9);
            static assert(0xFF_FF == 65_535);
            static assert(0o37_777_777_777 == uint.MaxValue);
            static assert(1_000ms == 1s);
            static assert(1h_2_000ms == 3602s);
            const double a = 1_000.0_25e-0_1;
            static assert(a == 100.0025);
            static assert(1e1_0 == 1e10);
            output = 0b1111_0000;
            """, "uint output;"));
        var result = XProBackend.Build(compilation, "Literals");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        foreach (var literal in new[] { "0b102", "0o8", "0b_10", "0xAA_", "1__000", "1e+1__2" })
        {
            var (_, diagnostics) = Takt.Compiler.Compilation.FromSources(
                [new Takt.Syntax.Text.SourceText(File, Prog($"uint x = {literal};"))], Catalog);
            Assert.Contains(diagnostics, d => d.Code == "TK0003");
        }
        foreach (var literal in new[] { "0b1_00000000_00000000_00000000_00000000", "0o40_000_000_000", "0x1_0000_0000", "9_223_372_036_854_775_808" })
        {
            var (_, diagnostics) = Takt.Compiler.Compilation.FromSources(
                [new Takt.Syntax.Text.SourceText(File, Prog($"uint x = {literal};"))], Catalog);
            Assert.Contains(diagnostics, d => d.Code == "TK0006");
        }
        Expect(Prog("uint x = 4_294_967_296;"), "TK2004", "4_294_967_296");
    }
}
