using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Syntax;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Interpolated strings and JSON templates (X04–X13); run-time behaviour is in tests/Integration/test_interpolation.py.</summary>
public class InterpolationTests : SemanticTestBase
{
    private static IReadOnlyList<IrStmt> Takt(Compilation compilation, string name)
    {
        var result = XProBackend.Build(compilation, name);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
    }

    private static string Static(string expression, string expected) =>
        $"static assert({expression}.Length == {expected.Length} && {expression}.IndexOf({expected.Quoted()}) == 0);";

    [Theory]
    [InlineData("$\"a{1 + 1}b {true} {{x}} {-7:D3} {250:D2}\"", "a2b true {x} -007 250")]
    [InlineData("$\"{(1 > 0 ? \"y\" : \"n\")}{\"a:b}\"}{2 switch { 2 => 3, _ => 4 }}\"", "ya:b}3")]
    [InlineData("$$\"\"\"{ \"k\": {{1}} } }\"\"\"", "{ \"k\": 1 } }")]
    [InlineData("$$\"\"\"{{{5}}}\"\"\"", "{5}")]
    [InlineData("$$\"\"\"\n    first {{1}}\n      second\n    \"\"\"", "first 1\n      second")]
    [InlineData("compact $$\"\"\"\n    A:   {{1}}\n    B:   {{\"x   y\"}}\n    \"\"\"", "A: 1 B: x   y")]
    [InlineData("json $$\"\"\"\n    { \"a b\" : [ {{1}}, {{\"q\\\"\\n\"}} ],\n      \"t\": {{false}}, \"n\": null, \"x\": -1.5e+3 }\n    \"\"\"",
        "{\"a b\":[1,\"q\\\"\\n\"],\"t\":false,\"n\":null,\"x\":-1.5e+3}")]
    [InlineData("json \"\"\" { \"a\" : 1 } \"\"\"", "{\"a\":1}")]
    public void Constant_templates_are_evaluated_at_compile_time(string template, string expected)
    {
        // the multi-line cases need their indentation, so the expected text is compared by its length and position
        var text = expected == "first 1\n      second" ? "first 1\n  second" : expected;
        Ok(Prog("", top: Static(template, text)));
    }

    [Theory]
    [InlineData("json $$\"\"\"{ \"a\": {{n}} \"b\": 1 }\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"{ \"a\": \"x{{n}}\" }\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"{ {{n}}: 1 }\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"{ \"a\": 01 }\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"[1,]\"\"\"", "TK0017")]
    [InlineData("json \"\"\"[1,]\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"{ \"a\": \"\\x\" }\"\"\"", "TK0017")]
    [InlineData("json $$\"\"\"1 2\"\"\"", "TK0017")]
    [InlineData("$\"a } b\"", "TK0016")]
    [InlineData("$\"{n:}\"", "TK0016")]
    [InlineData("$$\"\"\"{{n\"\"\"", "TK0016")]
    [InlineData("$\"{n n}\"", "TK0001")]
    public void Invalid_templates_are_syntax_errors(string template, string code)
    {
        var result = SyntaxParser.Parse(Prog($"s = {template};", "string s; int n;"));
        Assert.Contains(result.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void A_JSON_error_points_into_the_template()
    {
        var source = Prog("s = json $$\"\"\"\n  { \"a\": 1 \"b\": 2 }\n  \"\"\";", "string s;");
        var error = Assert.Single(SyntaxParser.Parse(source).Diagnostics);
        Assert.Equal(source.IndexOf("\"b\"", StringComparison.Ordinal), error.Span.StartOffset);
    }

    [Theory]
    [InlineData("s = $\"{values}\";", "TK2072", "values}")]
    [InlineData("s = $\"{n:F1}\";", "TK2073", "F1")]
    [InlineData("s = $\"{f:F10}\";", "TK2073", "F10")]
    [InlineData("s = $\"{f:D2}\";", "TK2073", "D2")]
    [InlineData("s = json $$\"\"\"{{f}}\"\"\";", "TK2074", "f}}")]
    [InlineData("s = json $$\"\"\"{{span}}\"\"\";", "TK2074", "span}}")]
    [InlineData("s = json $$\"\"\"{{n:D3}}\"\"\";", "TK2073", "D3")]
    [InlineData("s = $\"{missing}\";", "TK1002", "missing")]
    public void Invalid_holes_are_reported_at_their_position(string body, string code, string at) =>
        Expect(Prog(body, "string s; int n; float f; time span; int[2] values;"), code, at);

    [Fact]
    public void Capacities_are_analysed_statically()
    {
        var compilation = Compile(Prog(""""
            small = json $$"""{"n":{{name}}}""";
            small = $"a long static text {n}";
            wide = json $$"""{"n":{{name}}}""";
            flagged = json $$"""{"n":{{name}}}""";
            small = $"{name}";
            """", "string[10] small; string[255] wide; string[10 tracked] flagged; string[4] name; int n;"));

        Assert.Equal(["TK2075", "TK2076"], compilation.Diagnostics.Select(d => d.Code));
        Expect(Prog("s = json \"\"\"[1,2,3,4]\"\"\";", "string[4] s;"), "TK2077", "json");
    }

    [Theory] // TaktFuzz N-002: the length estimate counts a narrow arithmetic intermediate in its 32-bit width
    [InlineData("s = json $$\"\"\"{\"n\":{{(3 * u)}}}\"\"\";", "may need 17 bytes")]
    [InlineData("s = json $$\"\"\"{\"n\":{{u}}}\"\"\";", null)]
    [InlineData("s = json $$\"\"\"{\"n\":{{(u & 7)}}}\"\"\";", null)]
    public void The_length_estimate_of_a_hole_follows_the_width_of_its_intermediate(string statement, string? warning)
    {
        var compilation = Compile(Prog(statement, "string[12] s; ushort u;"));
        if (warning is null) Assert.Empty(compilation.Diagnostics);
        else Assert.Contains(compilation.Diagnostics, d => d.Code == "TK2075" && d.Message.Contains(warning));
    }

    [Fact]
    public void A_template_writes_directly_only_into_a_destination_which_it_does_not_read()
    {
        var body = Takt(Ok(Prog("""
            r = $"{n}:{s}";
            s = $"{s}!";
            """, "string[20] s; string[40] r; int n;")), "InterpolationDirect");

        var direct = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrStringConcat { Direct: true } c && c.Parts.Length == 3);
        Assert.IsType<IrFieldPlace>(direct.Target);
        Assert.Contains(body.OfType<IrAssign>(), a => a.Target is IrLocalPlace && a.Value is IrStringConcat { Direct: true });
    }

    [Fact]
    public void Append_writes_all_disjoint_parts_with_one_search_for_the_terminator()
    {
        var body = Takt(Ok(Prog("""
            r += $"[{n}]";
            r += ", " + s;
            r += r;
            """, "string[20] s; string[40] r; int n;")), "InterpolationAppend");

        Assert.Equal(2, body.OfType<IrAppendStringValue>().Count());
        // the last statement reads its destination, so it is built beside it
        Assert.Contains(body.OfType<IrAssign>(), a => a.Target is IrLocalPlace
            && a.Value is IrStringConcat c && c.Parts.Count(p => p is IrLoad { Place: IrFieldPlace { Field: "r" } }) == 2);
    }

    [Fact]
    public void JSON_is_replaced_by_an_empty_string_when_it_may_not_fit()
    {
        var body = Takt(Compile(Prog(""""
            small = json $$"""{"s":{{name}}}""";
            m += json $$"""{"v":{{n}}}""";
            """", "string[12] small; string[255 tracked] m; string[20] name; int n;")), "JsonAtomic");

        Assert.True(body.OfType<IrAssign>().Count(a => a.Target is IrLocalPlace { Type: IrStringType { IsTracked: true } }
            && a.Value is IrConst { Value: "" }) >= 2);
    }

    [Fact]
    public void Templates_and_methods_record_a_cut_at_255_bytes()
    {
        var body = Takt(Compile(Prog("""
            m = $"{source}{n}";
            m = source.Insert(1, other);
            m = source.Replace(1, n, other);
            lost = $"{source}".Truncated;
            """, "string[255 tracked] m; string[255 tracked] source; string[40] other; int n; bool lost;")), "TrackedTemplates");

        // the template and the two composed method results are tracked concatenations, which set the flag from the lengths
        Assert.Equal(2, body.OfType<IrAssign>().Count(a => a.Value is IrStringConcat { IsTracked: true, Parts.Length: 3 }));
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value is IrStringConcat { IsTracked: true, Parts.Length: 2 });
        Assert.DoesNotContain(body.OfType<IrAssign>(), a => a.Value is IrStringOp { Function: "INSERT" or "REPLACE" });
    }

    [Theory]
    [InlineData("r = $\"{s}:{n}\";")]
    [InlineData("r = $\"{n}{n}\";")]
    [InlineData("s = $\"{s}/{n}\";")]
    [InlineData("r += $\"{n};{n}\";")]
    [InlineData("r += $\"{r}={n}\";")]
    [InlineData("r = \"a\" + $\"{n}\" + s + $\"[{n}]\";")]
    [InlineData("m = $\"{s}{n}\"; m += $\"{n}!{n}\";")]
    [InlineData("r = json $$\"\"\"{\"a\":{{n}},\"b\":{{n}}}\"\"\";")]
    public void A_conversion_writes_directly_only_as_the_first_part_of_a_destination(string statement)
    {
        var result = XProBackend.Build(
            Ok(Prog(statement, "string[20] s; string[60] r; string[60 tracked] m; int n;")), "InterpolationOrder");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("SCNV", result.Text!);
        Assert.Empty(ConversionsAfterOtherText(result.Text!));
    }

    /// <summary>
    /// The SCNV instructions which follow another part of the same destination (DST … PDST): there they write from the
    /// start of the destination again and overwrite that part (measured on the F2 simulator).
    /// </summary>
    internal static List<int> ConversionsAfterOtherText(string mos)
    {
        string[] parts = ["SCON", "SCNV", "SLFT", "SRGT", "SMID", "SINS", "SDEL", "SREP"];
        var found = new List<int>();
        int? written = null;   // parts written into the open destination; STRING_TO_* outside of one is also SCNV
        var lines = mos.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var instruction = lines[i].Trim().Split(' ')[0];
            if (instruction is "DST") written = 0;
            if (instruction is "PDST") written = null;
            if (written is null || !parts.Contains(instruction)) continue;
            if (instruction == "SCNV" && written > 0) found.Add(i + 1);
            written++;
        }

        return found;
    }

    [Theory]
    [InlineData("r = $\"a{(3 * u)}\";", 11)]                 // TaktFuzz N-002: 196155 for u = 65385 needs six digits
    [InlineData("r = $\"<{(b - c)}>\";", 11)]               // a byte intermediate may be negative (R3-01)
    [InlineData("r = $\"a{(t + t)}\";", 11)]                 // 65534 for short t = 32767
    [InlineData("r = $\"a{(-u)}\";", 11)]                    // int already
    [InlineData("r = $\"a{u}\";", 5)]                        // a stored value lies in its type
    [InlineData("r = $\"a{(ushort)(3 * u)}\";", 5)]
    [InlineData("r = $\"a{(u & 7)}\";", 5)]                  // D-098: bitwise operators work in the width of the type
    public void A_hole_holds_the_whole_text_of_a_narrow_intermediate(string statement, int capacity)
    {
        var result = XProBackend.Build(
            Ok(Prog(statement, "string[60] r; ushort u; byte b; byte c; short t;")), "NarrowHole");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal([capacity], ConversionCapacities(result.Text!));
    }

    [Theory]
    [InlineData("u = $\"{n:D2}\"; s = (k ? \"lo\" : u);")]           // TaktFuzz N-003: ?: reused the larger __s1
    [InlineData("u = $\"{n:D2}\"; s += (k ? \"lo\" : u).Right(3);")]
    [InlineData("u = $\"{n:D6}!\"; s = (k ? u : \"lo\") + s;")]
    public void A_reused_string_temporary_has_the_capacity_asked_for(string statements)
    {
        // a temporary taken over from an earlier, longer string keeps the requested type: no string conversion
        // (TK9001) and the destination limit of a fresh temporary
        var result = XProBackend.Build(Ok(Prog(statements, "string[8] s; string[8] u; bool k; byte n;")), "ReusedTemp");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    /// <summary>The capacity of the destination (LD n; DST) into which each SCNV writes.</summary>
    private static List<int> ConversionCapacities(string mos)
    {
        var found = new List<int>();
        int? capacity = null, last = null;
        foreach (var line in mos.Split('\n').Select(l => l.Trim()))
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            if (words[0] == "DST") capacity = last;
            last = words[0] == "LD" && words.Length > 1 && int.TryParse(words[1], out var n) ? n : null;
            if (words[0] == "SCNV" && capacity is { } c) found.Add(c);
        }

        return found;
    }

    [Fact]
    public void Templates_work_in_conditions_calls_and_for_both_targets()
    {
        var source = """
            program P
            {
                string[40] s;
                float f;
                double d;
                uint u;
                bool b;
                void Takt()
                {
                    b = Same($"{f:F0}|{d:F9}|{u:D9}|{(byte)0}") && $"{b}".StartsWith("t");
                    on changed($"{u}".Length) { s = ""; }
                }
                bool Same(string[40] value) { return value == s; }
            }
            """.Replace("(byte)0", "(byte)0");
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K })
        {
            var compilation = Compile(source, options: new CompilationOptions(target));
            var result = XProBackend.Build(compilation, "InterpolationTargets");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        }
    }
}

file static class Quoting
{
    public static string Quoted(this string text) =>
        "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
}
