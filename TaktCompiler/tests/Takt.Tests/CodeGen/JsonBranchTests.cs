using System.Collections.Immutable;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Syntax;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>TaktFuzz N-013 to N-018: JSON templates in branches, their limits, lost text and deep string operands.</summary>
public class JsonBranchTests : SemanticTestBase
{
    private const string Fields = """
        bool b; int n; double d; string[60] text; string[8] small; string[8 tracked] flagged;
        string[4] s; string[4 tracked] q; string[255] m; string[42] shorter; string[255 tracked] r; string[5 tracked] t;
        string[11 tracked] wide; string[10 tracked] narrow; string[8][2] a; string[8 tracked][2] c; int i;
        string[5 tracked] Result() { return (string)n; }
        """;

    private static ImmutableArray<IrStmt> Body(string statements, string function = "P.Takt")
    {
        var result = XProBackend.Build(Compile(Prog(statements, Fields)), "JsonBranches");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!.Functions.Single(f => f.Name == function).Body;
    }

    private static bool Empties(ImmutableArray<IrStmt> body) =>
        body.OfType<IrAssign>().Any(a => a.Target is IrLocalPlace && a.Value is IrConst { Value: "" });

    [Theory] // N-013: a branch is checked once, against the real destination
    [InlineData("flagged = b ? json $$\"\"\"[{{text}}]\"\"\" : \"x\";", 0)]
    [InlineData("flagged = b switch { true => json $$\"\"\"[{{text}}]\"\"\", _ => \"x\" };", 0)]
    [InlineData("flagged = b ? \"x\" : (b ? \"y\" : json $$\"\"\"[{{text}}]\"\"\");", 0)]
    [InlineData("small = b ? json $$\"\"\"[{{text}}]\"\"\" : \"x\";", 1)]
    [InlineData("small = b switch { true => json $$\"\"\"[{{text}}]\"\"\", _ => \"x\" };", 1)]
    [InlineData("small = b ? \"x\" : (b ? \"y\" : json $$\"\"\"[{{text}}]\"\"\");", 1)]
    [InlineData("small += b ? json $$\"\"\"[{{text}}]\"\"\" : \"x\";", 1)]
    public void A_template_in_a_branch_is_checked_against_the_destination_only(string statement, int warnings)
    {
        var diagnostics = Compile(Prog(statement, Fields)).Diagnostics;
        Assert.All(diagnostics, d => Assert.Contains("the destination holds 8", d.Message));
        Assert.Equal(Enumerable.Repeat("TK2075", warnings), diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void A_constant_json_text_in_a_branch_is_still_checked() =>
        Expect(Prog("flagged = b ? json \"\"\"[1,2,3,4,5]\"\"\" : \"x\";", Fields), "TK2077", "json");

    [Theory] // N-014: only a JSON branch is appended as a whole or not at all
    [InlineData("s += b ? json $$\"\"\"{{n}}\"\"\" : \"abcdef\";", 1, 1)]
    [InlineData("q += b ? \"abcdef\" : json $$\"\"\"{{n}}\"\"\";", 1, 1)]
    [InlineData("s += n switch { 1 => \"abcdef\", 2 => json $$\"\"\"{{n}}\"\"\", _ => text };", 1, 2)]
    [InlineData("s += b ? (n == 1 ? json $$\"\"\"{{n}}\"\"\" : \"abcdef\") : text;", 1, 2)]
    [InlineData("s += b ? json $$\"\"\"{{n}}\"\"\" : json $$\"\"\"[{{n}}]\"\"\";", 0, 0)]   // nothing to tell apart
    public void An_ordinary_branch_of_an_appended_json_value_is_cut_not_dropped(string statement, int json, int plain)
    {
        var body = Body(statement);
        var marks = body.OfType<IrAssign>().Where(a => a.Target.Type == IrTypes.Bool && a.Value is IrConst { Value: bool })
            .Select(a => (bool)((IrConst)a.Value).Value).ToArray();
        Assert.Equal((json, plain), (marks.Count(whole => whole), marks.Count(whole => !whole)));
        // the message is dropped only when it is too long and JSON
        Assert.Equal(json > 0, body.OfType<IrJumpIfFalse>().Any(j => j.Condition is IrBinary
            { Op: IrBinaryOp.And, Left: IrBinary { Op: IrBinaryOp.Gt }, Right: IrLoad { Place: IrLocalPlace } }));
    }

    [Theory] // N-015: SCNV cuts without a trace; the full text is built first and its length sets the flag
    [InlineData("t = (string)n;", "P.Takt", true)]
    [InlineData("string[5 tracked] local = (string)n; b = local.Truncated;", "P.Takt", true)]
    [InlineData("t = Result();", "P.Result", true)]
    [InlineData("t = (string)d;", "P.Takt", true)]
    [InlineData("(t, n) = ((string)n, 1);", "P.Takt", true)]
    [InlineData("narrow = (string)n;", "P.Takt", true)]      // -2147483648 has 11 characters
    [InlineData("wide = (string)n;", "P.Takt", false)]
    [InlineData("wide = (string)d;", "P.Takt", true)]
    public void A_number_converted_to_a_shorter_tracked_string_sets_its_flag(string statement, string function, bool beside)
    {
        var body = Body(statement, function);
        var conversion = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrConvert { Type: IrStringType });
        var type = Assert.IsType<IrStringType>(conversion.Target.Type);
        Assert.Equal(!beside, type.IsTracked);
        if (!beside) return;
        Assert.True(type.Capacity >= 11);
        Assert.Contains(body.OfType<IrAssign>(), a => a.Target.Type is IrStringType { IsTracked: true }
            && a.Value is IrLoad { Place: var source } && source == conversion.Target);
    }

    [Fact] // N-016: the left string occupies a level while the address of the right one is computed
    public void A_string_comparison_with_an_index_of_any_depth_fits_the_stack()
    {
        foreach (var form in new[] { "b = small == a[@];", "b = a[@] != a[@];", "b = small < c[@];", "b = small in [a[@], \"x\"];",
                     "b = a[@] in [small, c[@]];" })
        {
            for (var reads = 1; reads <= 12; reads++)
            {
                var index = string.Concat(Enumerable.Repeat("(i + ", reads)) + "i" + new string(')', reads) + " & 1";
                var result = XProBackend.Build(Ok(Prog(form.Replace("@", index), Fields)), "DeepComparison");
                Assert.True(result.Success, $"{form} {reads}: " + string.Join("\n", result.Diagnostics));
            }
        }
    }

    [Theory] // N-017: the capacity of a quoted text stops at 255, which hides that it may be longer
    [InlineData("r = json $$\"\"\"{{m}}\"\"\";", true)]
    [InlineData("r = json $$\"\"\"[{{m}}]\"\"\";", true)]
    [InlineData("r = json $$\"\"\"{{shorter}}\"\"\";", false)]     // 2 + 6 * 42 = 254 always fits
    [InlineData("r = json $$\"\"\"[{{shorter}}]\"\"\";", true)]    // 256
    public void A_json_text_of_a_single_hole_is_checked_at_255_bytes(string statement, bool check) =>
        Assert.Equal(check, Empties(Body(statement)));

    [Theory] // N-018: 32 levels are allowed, an empty container is a level too
    [InlineData("[", "]", "", 32, true)]
    [InlineData("[", "]", "", 33, false)]
    [InlineData("[", "]", "1", 32, true)]
    [InlineData("[", "]", "1", 33, false)]
    [InlineData("[", "]", "{}", 31, true)]
    [InlineData("[", "]", "{}", 32, false)]
    [InlineData("{\"k\":", "}", "{}", 31, true)]
    [InlineData("{\"k\":", "}", "{}", 32, false)]
    [InlineData("{\"k\":", "}", "0", 32, true)]
    [InlineData("{\"k\":", "}", "0", 33, false)]
    public void A_template_has_at_most_32_levels(string open, string close, string inner, int levels, bool valid)
    {
        var text = string.Concat(Enumerable.Repeat(open, levels)) + inner + string.Concat(Enumerable.Repeat(close, levels));
        var diagnostics = SyntaxParser.Parse(Prog($"m = json \"\"\"{text}\"\"\";", Fields)).Diagnostics;
        Assert.Equal(valid ? [] : ["TK0017"], diagnostics.Select(d => d.Code));
    }
}
