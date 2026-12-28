using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-063: omitted defaults are not written by the caller; the parameter block rests on them.</summary>
public sealed class RestingDefaultTests : SemanticTestBase
{
    private const string Interface = """
        interface IScale { int Apply(int value, int factor = 2, string[8] unit = "if"); }
        type Same : IScale { int Apply(int value, int factor = 2, string[8] unit = "if") { return value * factor; } }
        type Other : IScale { int Apply(int value, int factor = 5, string[8] unit = "type") { return value * factor; } }
        """;

    [Fact]
    public void An_omitted_default_is_restored_by_the_method_and_not_written_by_the_caller()
    {
        var text = Build(Prog("Use(1); Use(2); Use(3, 4);", "", "void Use(int first, int second = 77) { }")).Text!;

        var entry = Function(text, "Takt");
        // only the explicit argument of the last call reaches 'second'
        Assert.Single(Writes(entry, "~second"));
        Assert.Equal(3, Writes(entry, "~first").Count);
        var callee = Function(text, "Use");
        Assert.Contains("LD   dint 77", After(callee, "_end:"));
        Assert.Single(Writes(After(callee, "_end:"), "~second"));
        // no result, so nothing to keep in A0
        Assert.DoesNotContain("NXT", After(callee, "_end:"));
    }

    [Fact]
    public void A_parameter_which_every_call_writes_is_not_restored()
    {
        var text = Build(Prog("Use(1, 2);", "", "void Use(int first, int second = 77) { }")).Text!;

        Assert.DoesNotContain("TaktParameterDefaults", text);
        Assert.DoesNotContain("LD   dint 77", text);
    }

    [Fact]
    public void A_call_with_every_argument_at_rest_prepares_no_argument_stack()
    {
        var text = Build(Prog("Use(); Use();", "", "void Use(int first = 11, int second = 22) { }")).Text!;

        Assert.DoesNotContain("NXT", Function(text, "Takt"));
    }

    [Fact]
    public void An_early_return_reaches_the_restore_and_the_result_survives_it()
    {
        var text = Build(Prog("int r = Use(1); r = Use(2, 3);", "",
            "int Use(int first, int second = 77) { if (first > 1) { return second; } return first; }")).Text!;

        var callee = Function(text, "Use");
        var body = callee[..callee.IndexOf("_end:", StringComparison.Ordinal)];
        Assert.Empty(Writes(body, "~second"));
        Assert.Matches(@"JMP\s+\S+_end", body);
        Assert.DoesNotContain("RET", body);                  // the only way out is through the restore
        Assert.Matches(@"(?s)_end:\s+NXT[^\n]*\n\s+LD\s+dint 77\s+WR\s+\S+~second\s+PRV\s+ULNK", callee);
    }

    [Fact]
    public void Strings_are_set_before_the_first_cycle_and_restored_after_each_call()
    {
        var text = Build(Prog("Use(\"x\"); Use();", "", "void Use(string[8] label = \"rest\") { }")).Text!;

        var routine = Function(text, "TaktParameterDefaults");
        Assert.Contains("~label", routine);
        Assert.Contains("SCON", routine);
        Assert.Contains("SCON", After(Function(text, "Use"), "_end:"));
        Assert.Matches(@"(?m)^P\s+61\s*\r?\nTaktParameterDefaults_L0:", text);
        Assert.DoesNotContain("#pou TaktParameterDefaults", text);          // a POU of its own would count against a limit of MosaicL
        Assert.Contains("RET", routine);
        // called at the start of both P 58 (before the initialisation) and P 0 (online change)
        Assert.Matches(@"(?m)^P\s+58\b[^\n]*\r?\n(?:;[^\n]*\n|#[^\n]*\n)*(?:\S+:\s*\n)?\s+CAL\s+TaktParameterDefaults_L0", text);
        Assert.Matches(@"(?m)^P\s+0\b[^\n]*\r?\n\s+CAL\s+TaktParameterDefaults_L0", text);
        Assert.Equal(2, Regex.Matches(text, @"CAL\s+TaktParameterDefaults_L0").Count);
    }

    [Fact]
    public void The_block_of_an_interface_method_rests_on_the_default_of_the_interface()
    {
        var result = Build(Prog("""
            int a = other.Apply(1);
            int b = same.Apply(1);
            int c = contract.Apply(1);
            """, "Same same; Other other; ref IScale contract = &other;", Interface));
        var calls = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>().Select(s => s.Value).ToArray();

        // the direct call of 'Other' uses defaults which differ from the interface, so it has to write them
        Assert.Empty(Assert.Single(calls.OfType<IrCall>(), c => c.Function == "Other.Apply").AtRest);
        Assert.Equal([1, 2], Assert.Single(calls.OfType<IrCall>(), c => c.Function == "Same.Apply").AtRest.ToArray());
        Assert.Equal([1, 2], Assert.Single(calls.OfType<IrInterfaceCall>()).AtRest.ToArray());

        var routine = Function(result.Text!, "TaktParameterDefaults");
        Assert.Contains("LD   dint 2", routine);
        Assert.DoesNotContain("LD   dint 5", routine);
    }

    [Fact]
    public void An_implementation_restores_right_after_it_copied_the_parameters()
    {
        var text = Build(Prog("int c = first.Apply(1) + second.Apply(1);",
            "Same same; Other other; ref IScale first = &same; ref IScale second = &other;", Interface)).Text!;

        foreach (var name in new[] { "Same_Apply", "Other_Apply" })
        {
            var method = Function(text, name);
            var restore = method.IndexOf("B_IScale_Apply~factor", method.IndexOf("B_IScale_Apply~factor", StringComparison.Ordinal) + 1,
                StringComparison.Ordinal);
            var arithmetic = method.IndexOf("MUL", StringComparison.Ordinal);
            Assert.InRange(restore, 0, arithmetic);                 // before the body, and so before any nested call
            Assert.DoesNotContain("~factor", After(method, "_end:"));
        }
    }

    [Theory]
    [InlineData("double", "0.0", "-0.0")]
    [InlineData("float", "0.0", "-0.0")]
    public void Negative_zero_is_not_the_resting_value_of_zero(string type, string inInterface, string inType)
    {
        var result = Build(Prog("direct.Set();", "T direct;", $$"""
            interface I { void Set({{type}} value = {{inInterface}}); }
            type T : I { void Set({{type}} value = {{inType}}) { } }
            """));
        var call = Assert.IsType<IrCall>(Assert.Single(
            result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrEval>()).Expression);

        Assert.Empty(call.AtRest);
    }

    [Fact]
    public void An_interface_without_a_default_leaves_the_write_to_the_caller()
    {
        var result = Build(Prog("direct.Set();", "T direct;", """
            interface I { void Set(int value); }
            type T : I { void Set(int value = 3) { } }
            """));

        Assert.Single(Writes(Function(result.Text!, "Takt"), "~value"));
        Assert.DoesNotContain("TaktParameterDefaults", result.Text);
    }

    [Fact]
    public void A_library_restores_nothing_because_it_has_no_cycle()
    {
        var result = XProBackend.Build(Ok("""
            namespace Lib { int Add(int value, int step = 77) { return value + step; } }

            [IecExport]
            type Box
            {
                in bool pulse;
                out int count;
                void Takt() { if (pulse) count = Lib.Add(count); }
            }
            """), "Lib");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        // the bodies of the exported types live in the ST adapter, which writes every argument itself
        Assert.DoesNotContain("TaktParameterDefaults", result.Text);
        Assert.DoesNotContain("~step", After(Function(result.Text!, "Add"), "_end:"));
    }

    [Fact]
    public void A_method_entered_again_in_another_instance_copies_its_parameters_and_restores_the_block_at_once()
    {
        // R3-02: the recursion check works on instances, so a cascade of events may enter Src.Set while it is active
        var text = Build("""
            type Src
            {
                int val;
                int last;
                event Changed(int newV);
                void Set(int v, int w = 7) { val = v; emit Changed(val); last = v * 100 + w; }
                void Plain(int v, int w = 9) { last = v + w; }
            }
            program Audit
            {
                Src[2] s;
                on s[0].Changed(int b) { s[1].Set(b + 1); s[1].Plain(b); }
                void Takt() { s[0].Set(3, 5); s[0].Plain(1, 2); }
            }
            """).Text!;

        var set = Function(text, "Set");
        var body = set[..set.IndexOf("_end:", StringComparison.Ordinal)];
        // the parameters are read from the block once, before the nested activation can overwrite them
        Assert.Single(Regex.Matches(body, @"LD\s+B_\S+~v\b"));
        Assert.Single(Regex.Matches(body, @"LD\s+B_\S+~w\b"));
        Assert.True(body.IndexOf("~w", StringComparison.Ordinal) < body.IndexOf("dint 7", StringComparison.Ordinal));
        // the default is back in the block before the body runs, not before returning
        Assert.Single(Writes(body, "~w"));
        Assert.Empty(Writes(After(set, "_end:"), "~w"));

        // a method that cannot be active twice keeps reading the block and restores it before returning
        var plain = Function(text, "Plain");
        Assert.Empty(Writes(plain[..plain.IndexOf("_end:", StringComparison.Ordinal)], "~w"));
        Assert.Single(Writes(After(plain, "_end:"), "~w"));
    }

    private XProBackend.Result Build(string source)
    {
        var result = XProBackend.Build(Ok(source), "Resting", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    /// <summary>The routine of a method or function: from its label to the following <c>E 61</c>.</summary>
    private static string Function(string text, string name)
    {
        var match = Regex.Match(text, $@"(?ms)^(?:\w*_)?{Regex.Escape(name)}(?:_L0)?:\s*\n(.*?)^E\s+61");
        Assert.True(match.Success, $"no routine {name} in:\n{text}");
        return match.Groups[1].Value;
    }

    /// <summary>The code of the cyclic process (P 0) of the program.</summary>
    private static string Cycle(string text) => Regex.Match(text, @"(?ms)^P\s+0.*?^E\s+0").Value;

    private static string After(string code, string label) => code[code.IndexOf(label, StringComparison.Ordinal)..];

    private static List<string> Writes(string code, string parameter) =>
        Regex.Matches(code, $@"(?m)^\s+(WR|LEA)\s+B_\S+{Regex.Escape(parameter)}\b").Select(m => m.Value).ToList();
}
