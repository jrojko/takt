using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public sealed class ChainedAssignmentTests : SemanticTestBase
{
    [Fact]
    public void One_converted_value_is_written_right_to_left()
    {
        var ir = BuildIr(Prog("a = b = c = Read();", """
            int a; int b; int c; int source;
            short Read() { source++; return (short)source; }
            """));

        Assert.Matches(@"(?m)^  (%__t\d+) = call P\.Read\(this\)\n"
            + @"  (%__t\d+) = \(int\)\(\1\)\n  this\.c = \2\n  this\.b = \2\n  this\.a = \2$", ir);
    }

    [Fact]
    public void Targets_are_captured_before_rhs_and_setters_do_not_feed_the_chain()
    {
        var ir = BuildIr(Prog("a = meters[Left()].Limit = meters[Right()].Limit = Read();", """
            int a; Meter[3] meters;
            int Left() { return 0; }
            int Right() { return 1; }
            int Read() { return 100; }
            """, """
            type Meter {
                int stored;
                int Limit { get => stored; set => stored = value > 80 ? 80 : value; }
            }
            """));

        Assert.Matches(@"(?m)^  (%__t\d+) = call P\.Left\(this\)\n"
            + @"  (%__t\d+) = &this\.meters\[\1\]\n"
            + @"  (%__t\d+) = call P\.Right\(this\)\n"
            + @"  (%__t\d+) = &this\.meters\[\3\]\n"
            + @"  (%__t\d+) = call P\.Read\(this\)\n"
            + @"  call Meter\.<set>\.Limit\(\*\4; \5\)\n"
            + @"  call Meter\.<set>\.Limit\(\*\2; \5\)\n  this\.a = \5$", ir);
        Assert.DoesNotContain("call Meter.<get>.Limit", ir);
    }

    [Fact]
    public void A_writable_property_and_an_array_element_are_valid_targets()
    {
        var ir = BuildIr(Prog("cells[0] = Limit = 100;", """
            int stored; int[2] cells;
            int Limit { get => stored; set => stored = value; }
            """));
        Assert.Contains("call P.<set>.Limit(this; 100:int)", ir);
        Assert.DoesNotContain("call P.<get>.Limit", ir);
    }

    [Theory]
    [InlineData("int n = (a = b = 0);", "TK4005")]
    [InlineData("a = (b = 0);", "TK4005")]
    [InlineData("a = b = (a = 0);", "TK4005")]
    [InlineData("for (a = b = 0; a < 1; a++) { }", "TK4005")]
    [InlineData("a += b = 0;", "TK2112")]
    [InlineData("a = b += 0;", "TK2112")]
    [InlineData("a = small = 0;", "TK2112")]
    [InlineData("left = right = \"text\";", "TK2112")]
    [InlineData("a = View = 0;", "TK2048")]
    [InlineData("a = fixedValue = 0;", "TK3014")]
    public void Invalid_forms_are_rejected(string statement, string code)
    {
        var compilation = Compile(Prog(statement, """
            int a; int b; short small;
            string[8] left; string[8] right;
            int View => a;
            readonly int fixedValue;
            """));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }

    private static string BuildIr(string source)
    {
        var result = XProBackend.Build(Ok(source), "ChainedAssignment");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return IrPrinter.Print(result.Module!);
    }
}
