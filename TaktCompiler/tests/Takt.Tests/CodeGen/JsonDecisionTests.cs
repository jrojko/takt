using System.Collections.Immutable;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Syntax;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-112: lost text in the message of a read, conversions of strings, nested templates and the root of a path.</summary>
public class JsonDecisionTests : SemanticTestBase
{
    private const string Fields = """
        bool ok; int n; string[200] part; string[200 tracked] flagged; string[255] whole; string[4] s; string message;
        """;

    private static ImmutableArray<IrStmt> Body(string statements)
    {
        var result = XProBackend.Build(Compile(Prog(statements, Fields)), "JsonDecisions");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
    }

    [Theory]
    [InlineData("json.parse(part + part, { \"a\": out n })", true)]
    [InlineData("json.tryGet($\"{part}{part}\", \"a\", out n)", true)]
    [InlineData("json.parse(ok ? part + part : part, { \"a\": out n })", true)]
    [InlineData("json.parse(part.Insert(0, part), { \"a\": out n })", true)]
    [InlineData("json.parse(flagged, { \"a\": out n })", true)]
    [InlineData("json.parse(part, { \"a\": out n })", false)]
    [InlineData("json.parse(\"{}\", { \"a\": out n })", false)]
    public void The_scanner_learns_that_the_composed_message_was_cut(string read, bool tracked)
    {
        var load = Assert.Single(Body($"ok = {read};").OfType<IrAssign>(), a => a.Value is IrCall { Function: var f } && f.EndsWith("taktJsonLoad"));
        Assert.Equal(!tracked, ((IrCall)load.Value).Arguments[0] is IrConst { Value: false });
    }

    [Fact] // string(text) returns the existing value: only the target cuts it, not the default capacity 80
    public void A_conversion_of_a_tracked_string_keeps_its_whole_text()
    {
        var copy = Assert.Single(Body("whole = (string)flagged;").OfType<IrAssign>(), a => a.Value is IrLoad { Place: IrFieldPlace { Field: "flagged" } });
        Assert.Equal(new IrStringType(200), copy.Target.Type);
    }

    [Theory] // the flag byte: a tracked target learns about the loss, a plain one has no flag
    [InlineData("flagged = (string)source;", true)]
    [InlineData("flagged = (string)source + \"x\";", true)]
    [InlineData("flagged = ok ? (string)source : \"x\";", true)]
    [InlineData("ok = json.parse((string)source, { \"a\": out n });", true)]
    [InlineData("whole = (string)source;", false)]
    public void A_conversion_passes_the_loss_to_a_tracked_target(string statement, bool passed)
    {
        var result = XProBackend.Build(Compile(Prog(statement, Fields + " string[5 tracked] source;")), "JsonDecisions");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var copies = result.Module!.Functions.Single(f => f.Name == "P.Takt").Locals.Where(v => v.Type is IrStringType { Capacity: 5 }).ToArray();
        Assert.NotEmpty(copies);
        Assert.All(copies, v => Assert.Equal(new IrStringType(5, passed), v.Type));
    }

    [Theory] // the tracked hole makes the template tracked; the conversion must not cut the JSON text
    [InlineData("message = (string)(json $$\"\"\"[{{flagged}}]\"\"\");")]
    [InlineData("message = (string)(ok ? json $$\"\"\"[{{flagged}}]\"\"\" : \"x\");")]
    public void A_converted_json_template_is_checked_against_its_target(string statement) =>
        Assert.Equal(["TK2075"], Compile(Prog(statement, Fields)).Diagnostics.Select(d => d.Code));

    [Theory]
    [InlineData("$", false)]
    [InlineData("$.a", false)]
    [InlineData("$[0]", false)]
    [InlineData("[\\\"$\\\"].a", true)]
    [InlineData("$a", true)]
    [InlineData("a.$", true)]
    [InlineData("a b", true)]
    public void A_path_has_no_root_symbol(string path, bool valid)
    {
        var codes = Compile(Prog($"ok = json.tryGet(message, \"{path}\", out n);", Fields)).Diagnostics.Select(d => d.Code);
        Assert.Equal(valid ? [] : ["TK2082"], codes);
    }

    [Theory]
    [InlineData("s = $\"{$\"x{s + \"q\\\"w\"}\"}\";")]
    [InlineData("s = $\"{$\"x{s + \"q{w\"}\"}\";")]
    [InlineData("s = $\"{$\"x{s + \"q}w\"}\"}\";")]
    [InlineData("n = 1; s = $\"{n}\" + $\"{$\"x{s + \"q{w\"}\"}\"; n = 2;")]
    public void A_quote_or_brace_in_a_nested_template_is_explained(string statement)
    {
        var error = Assert.Single(SyntaxParser.Parse(Prog(statement, Fields)).Diagnostics);
        Assert.Equal("TK0016", error.Code);
        Assert.Contains("nested template", error.Message);
    }

    [Theory]
    [InlineData("s = $\"{$\"x{s + \"qw\"}\"}\";", null)]
    [InlineData("s = $\"{$\"x{n}\"}\";", null)]
    [InlineData("s = $\"{s + \"q\\\"w\"}\";", null)]
    [InlineData("s = $\"{$\"x{n}\"}\" +;", "TK0001")]   // another error keeps its own message
    [InlineData("s = $\"x;", "TK0004")]
    public void Other_templates_are_not_affected(string statement, string? code)
    {
        var codes = SyntaxParser.Parse(Prog(statement, Fields)).Diagnostics.Select(d => d.Code).ToArray();
        if (code is null) Assert.Empty(codes);
        else Assert.Equal(code, codes[0]);
    }
}
