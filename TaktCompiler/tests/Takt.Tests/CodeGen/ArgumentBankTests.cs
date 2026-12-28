using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-064: the arguments of a call get a stack bank of their own (NXT, PRV) only when the caller has something waiting on
/// the current one. The first thing evaluated in a statement, and the first operand of an expression, has nothing.
/// </summary>
public sealed class ArgumentBankTests : SemanticTestBase
{
    private const string Members = """
        int Add(int a, int b) { return a + b; }
        void Put(int a, int b) { }
        float Half(float v) { return v * 0.5; }
        string[20] Echo(string[20] t) { return t; }
        """;

    private string Entry(string statements, string programMembers = "int x; int y; int z;")
    {
        var result = XProBackend.Build(Ok(Prog(statements, programMembers, Members)), "Banks", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var match = Regex.Match(result.Text!, @"(?ms)^\w*_Takt:\s*\n(.*?)^E\s+61");
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }

    private static int Banks(string code) => Regex.Matches(code, @"(?m)^\s+NXT\b").Count;

    [Theory]
    [InlineData("Put(x, y);")]                       // a call statement
    [InlineData("z = Add(x, y);")]                   // the value of an assignment
    [InlineData("z = -Add(x, y);")]                  // the first (only) operand of a unary operator
    [InlineData("z = Add(x, y) + 1;")]               // the left operand of a binary operator
    [InlineData("z = (int)(Add(x, y));")]              // a conversion
    [InlineData("if (Add(x, y) > 3) { z = 1; }")]    // a condition
    public void A_call_with_nothing_waiting_needs_no_bank_of_its_own(string statement)
    {
        Assert.Equal(0, Banks(Entry(statement)));
    }

    [Theory]
    [InlineData("z = 1 + Add(x, y);")]               // a call after a pending operand is held in a temporary first
    [InlineData("z = x * 2 + Add(x, y);")]
    [InlineData("z = Add(x, 1) + Add(y, 2);")]
    [InlineData("f = -Half(g);", "float f; float g;")]
    public void A_call_is_never_evaluated_with_an_operand_waiting_on_its_bank(string statement, string members = "int x; int y; int z;")
    {
        var code = Entry(statement, members);

        // the lowering stores the result in a temporary (WRY) before the waiting operand is loaded, so no bank is needed
        Assert.Equal(0, Banks(code));
        var call = code.IndexOf("CAL  F_", StringComparison.Ordinal);
        Assert.True(call > 0);
        Assert.Contains("WRY", code[call..]);
    }

    [Fact]
    public void A_call_in_the_construction_of_a_string_keeps_its_bank()
    {
        // the address of the destination waits on the stack while the arguments are written
        var code = Entry("text = Echo(other);", "string[20] text; string[20] other;");

        Assert.Equal(1, Banks(code));
        Assert.Single(Regex.Matches(code, @"(?m)^\s+PRV"));
    }

    [Fact]
    public void Written_arguments_stay_correct_when_a_bank_is_missing()
    {
        // every argument is still written, in order, to its own parameter of the block
        var code = Entry("Put(x + 1, y * 2);");

        Assert.Matches(@"(?s)LDX?\s+x.*?WR\s+B_Put~a.*?LDX?\s+y.*?WR\s+B_Put~b", code);
    }
}
