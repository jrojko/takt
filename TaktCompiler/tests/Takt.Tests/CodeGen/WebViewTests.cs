using System.Text.Json;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

/// <summary>Web views (D-041): packed bit fields, command channel, <c>&lt;name&gt;.web.json</c>.</summary>
public class WebViewTests : SemanticTestBase
{
    private const string Types = """
        global bool alarm;
        type Light { bool state; void Takt() { } }
        type Blind { ushort cmd; int position; void Takt() { } }
        type InOnly { in bool x; in ushort cmd; void Takt() { } }
        """;

    private static string Program(string members = "") => Types + $$"""
        program P
        {
            Light a;
            Light b;
            Blind z;
            bool[40] w;
            int n;
            {{members}}
            void Takt() { }
        }
        """;

    [Theory]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public void Invalid_command_base_has_a_field_diagnostic(string invalid)
    {
        WebViewSpec Parse(string value) => Spec(View("{\"name\":\"lights\",\"kind\":\"lights\",\"commandBase\":" + value + "}"));
        Assert.Contains("commandBase", Assert.Throws<InvalidDataException>(() => Parse(invalid)).Message);
        Assert.Equal(4096, Assert.Single(Parse("4096").Groups).CommandBase);
    }

    [Fact]
    public void Overlapping_source_patterns_keep_distinct_files_once()
    {
        var dir = Directory.CreateTempSubdirectory("takt-sources-");
        try
        {
            System.IO.File.WriteAllText(Path.Combine(dir.FullName, "Main.takt"), "");
            System.IO.File.WriteAllText(Path.Combine(dir.FullName, "main.takt"), "");
            System.IO.File.WriteAllText(Path.Combine(dir.FullName, "Other.takt"), "");
            var project = new TaktProject { Name = "P", ProjectFile = Path.Combine(dir.FullName, "P.taktproj"),
                Sources = ["main.takt", "*.takt", "Main.takt"] };
            Assert.Equal(dir.GetFiles().Length, project.ResolveSources().Count);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static WebViewSpec Spec(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"takt-webview-{Guid.NewGuid():N}.webview.json");
        System.IO.File.WriteAllText(path, json);
        try
        {
            return WebViewSpec.Load(path);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    private static (IrModule? Module, IReadOnlyList<Takt.Syntax.Diagnostics.Diagnostic> Diagnostics) Lower(string source, string json) =>
        IrLowering.Lower(Ok(source), "T", [Spec(json)]);

    private static string View(string groups) => $$"""{ "name": "web", "command": "web_cmd", "groups": [ {{groups}} ] }""";

    private static (WebViewSpec Spec, Compilation Compilation) Example()
    {
        var project = TaktProject.Load(RepoPath("tests", "verify", "WebView.taktproj"));
        var (sources, _, _) = ProjectLoader.Load(project);
        var (compilation, diagnostics) = Compilation.FromSources(sources, Catalog, new CompilationOptions(project.Target));
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        return (WebViewSpec.Load(Path.Combine(project.Directory, project.WebViews.Single())), compilation!);
    }

    private static void Golden(string actual, string file)
    {
        var path = RepoPath("tests", "Takt.Tests", "Golden", file);
        actual = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("TAKT_UPDATE_GOLDEN") == "1") System.IO.File.WriteAllText(path, actual);
        Assert.True(System.IO.File.Exists(path), $"Golden file missing: {path} (run with TAKT_UPDATE_GOLDEN=1)");
        Assert.Equal(System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // --- golden files (verified in the Foxtrot 2 simulator: tests/Integration/test_webview.py) ------------------------

    [Fact]
    public void Example_matches_golden_files()
    {
        var (spec, c) = Example();
        var result = XProBackend.Build(c, "WebView", new XProOptions(Generator: "takt-test", Revision: 0x12345678u, WebViews: [spec]));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Golden(IrPrinter.Print(result.Module!), "WebView.ir.txt");
        Golden(result.Text!, "WebView.mos.txt");
        Golden(result.PublicSt!, "WebView.public.st.txt");
        Golden(result.Module!.WebViews.Single().Write("12345678"), "WebView.web.json.txt");
    }

    [Fact]
    public void Cycle_hooks_wrap_the_entry_between_web_commands_and_st_programs()
    {
        var source = Prog("if (firstCycle()) return;", """
            Light lamp;
            [CycleStart] void Begin() {}
            [CycleEnd] void Finish() {}
            """, "type Light { bool state; }");
        var view = Spec(View("""
            { "name": "lights", "kind": "lights", "commandBase": 4096, "items": [ { "symbol": "P.lamp" } ] }
            """));
        var result = XProBackend.Build(Ok(source), "Cycle", new XProOptions(WebViews: [view], IecPrograms: ["prgUser"]));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal("P.Begin", result.Module!.CycleStart);
        Assert.Equal("P.Finish", result.Module.CycleEnd);
        var mos = result.Text!;
        var p0 = mos[mos.IndexOf("P     0", StringComparison.Ordinal)..mos.IndexOf("E     0", StringComparison.Ordinal)];
        var calls = p0.Split('\n')
            .Where(line => line.StartsWith(" CAL ", StringComparison.Ordinal))
            .Select(line => line.Split(';')[0].Trim());
        Assert.Equal(["CAL  M_P_web_dispatch", "CAL  M_P_Begin", "CAL  M_P_Takt", "CAL  M_P_Finish",
            "CAL  prgUser_L0", "CAL  M_P_web_pack"], calls);
        Assert.True(p0.IndexOf("firstCycle() for this cycle", StringComparison.Ordinal) < p0.IndexOf("[CycleStart]", StringComparison.Ordinal));
        Assert.True(p0.IndexOf("clear firstCycle()", StringComparison.Ordinal) > p0.IndexOf("[CycleEnd]", StringComparison.Ordinal));
    }

    [Fact]
    public void Dispatcher_runs_before_the_program_and_packing_after_it()
    {
        var (spec, c) = Example();
        var mos = XProBackend.Build(c, "WebView", new XProOptions(Generator: "takt-test", WebViews: [spec])).Text!;
        var p0 = mos[mos.IndexOf("P     0", StringComparison.Ordinal)..mos.IndexOf("E     0", StringComparison.Ordinal)];
        var dispatch = p0.IndexOf("CAL  M_WebView_web_test_dispatch", StringComparison.Ordinal);
        var takt = p0.IndexOf("CAL  M_WebView_Takt", StringComparison.Ordinal);
        var pack = p0.IndexOf("CAL  M_WebView_web_test_pack", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < takt && takt < pack, p0);
    }

    // --- allocation ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Readonly_light_state_can_be_read_but_cannot_receive_commands()
    {
        const string source = "type Lamp { readonly bool state; } program P { Lamp lamp; void Takt() { } }";
        const string readOnly = """
            { "name": "states", "kind": "bits", "items": [ { "symbol": "P.lamp.state" } ] }
            """;
        var (module, diagnostics) = Lower(source, View(readOnly));
        Assert.True(module is not null, string.Join("\n", diagnostics));

        const string withCommands = """
            { "name": "states", "kind": "lights", "commandBase": 4096, "items": [ { "symbol": "P.lamp" } ] }
            """;
        var (failed, errors) = Lower(source, View(withCommands));
        Assert.Null(failed);
        Assert.Contains(errors, d => d.ToString().Contains("cannot be written (commands)", StringComparison.Ordinal));
    }

    [Fact]
    public void Bits_follow_the_order_of_the_list_and_continue_in_a_second_field_after_32()
    {
        var items = string.Join(", ", Enumerable.Range(0, 40).Select(i => $$"""{ "symbol": "P.w[{{i}}]" }"""));
        var (module, d) = Lower(Program(), View($$"""{ "name": "okna", "kind": "bits", "items": [ {{items}} ] }"""));
        Assert.True(module is not null, string.Join("\n", d));
        var layout = module!.WebViews.Single();
        Assert.Equal(["okna", "okna2"], layout.Fields.Select(f => f.Name));
        Assert.All(layout.Fields, f => Assert.Equal("UDINT", f.Type));
        Assert.Equal(("okna", 31), layout.Items[31] is var i31 ? (i31.Field!, i31.Bit!.Value) : default);
        Assert.Equal(("okna2", 7), layout.Items[39] is var i39 ? (i39.Field!, i39.Bit!.Value) : default);
        Assert.DoesNotContain(module.Publics, c => c.Path[0].Name == "web_cmd");   // no commands: no channel, no dispatcher
        Assert.Empty(module.CycleBefore);
        Assert.Equal(["P.web_pack"], module.CycleAfter.ToArray());
    }

    [Fact]
    public void Light_codes_are_base_plus_number_times_16_plus_command_numbered_from_1()
    {
        var (module, d) = Lower(Program(), View("""
            { "name": "svetla", "kind": "lights", "commandBase": 4096, "items": [ { "symbol": "P.a" }, { "symbol": "P.b" } ] },
            { "name": "zal", "kind": "commands", "commandBase": 0, "commandMember": "cmd",
              "items": [ { "symbol": "P.z", "state": "P.z.position" } ] },
            { "name": "alarm", "kind": "bits", "items": [ { "symbol": "alarm" } ] },
            { "name": "count", "kind": "field", "symbol": "P.n" }
            """));
        Assert.True(module is not null, string.Join("\n", d));
        var items = module!.WebViews.Single().Items;
        Assert.Equal((4113, 4114), (items[0].CommandOn!.Value, items[0].CommandOff!.Value));
        Assert.Equal((4129, 4130), (items[1].CommandOn!.Value, items[1].CommandOff!.Value));
        Assert.Equal(16, items[2].CommandFirst);
        Assert.Equal("zal1", items[2].Field);
        Assert.Equal(["svetla", "zal1", "alarm", "count"], module.WebViews.Single().Fields.Select(f => f.Name));
        Assert.Equal(["UDINT", "DINT", "UDINT", "DINT"], module.WebViews.Single().Fields.Select(f => f.Type));
        Assert.Contains(module.Publics, c => c.Path.Length == 1 && c.Path[0].Name == "web_cmd" && c.Type == new IrScalarType(IrScalar.UShort));
        Assert.Equal(["P.web_dispatch"], module.CycleBefore.ToArray());
    }

    [Fact]
    public void Web_json_carries_revision_fields_codes_and_ui_unchanged()
    {
        var (module, _) = Lower(Program(), """
            { "name": "web", "command": "web_cmd", "ui": { "title": "Přízemí" }, "groups": [
              { "name": "svetla", "kind": "lights", "commandBase": 4096, "ui": { "color": "#ff0" },
                "items": [ { "symbol": "P.a", "ui": { "x": 98, "y": [1, 2] } } ] } ] }
            """);
        using var doc = JsonDocument.Parse(module!.WebViews.Single().Write("0000abcd"));
        var root = doc.RootElement;
        Assert.Equal("0000abcd", root.GetProperty("revision").GetString());
        Assert.Equal("TaktRevision", root.GetProperty("revision_symbol").GetString());
        Assert.Equal("Přízemí", root.GetProperty("ui").GetProperty("title").GetString());
        Assert.Equal("web.svetla", root.GetProperty("fields")[0].GetProperty("symbol").GetString());
        var item = root.GetProperty("groups")[0].GetProperty("items")[0];
        Assert.Equal(("web.svetla", 0, 4113, 4114),
            (item.GetProperty("field").GetString(), item.GetProperty("bit").GetInt32(), item.GetProperty("command_on").GetInt32(),
                item.GetProperty("command_off").GetInt32()));
        Assert.Equal(2, item.GetProperty("ui").GetProperty("y")[1].GetInt32());
        Assert.Equal("#ff0", root.GetProperty("groups")[0].GetProperty("ui").GetProperty("color").GetString());
    }

    // --- errors of the description ----------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Errors => new()
    {
        { "unknown symbol", """{ "name": "x", "kind": "bits", "items": [ { "symbol": "P.nothing" } ] }""", "has no member 'nothing'" },
        { "unknown global", """{ "name": "x", "kind": "bits", "items": [ { "symbol": "nowhere" } ] }""", "unknown symbol 'nowhere'" },
        { "not a bool", """{ "name": "x", "kind": "bits", "items": [ { "symbol": "P.n" } ] }""", "is not a bool" },
        { "index outside", """{ "name": "x", "kind": "bits", "items": [ { "symbol": "P.w[40]" } ] }""", "index 40 is not inside the array" },
        { "light without base", """{ "name": "x", "kind": "lights", "items": [ { "symbol": "P.a" } ] }""", "needs \"commandBase\"" },
        { "light: not a light", """{ "name": "x", "kind": "lights", "commandBase": 4096, "items": [ { "symbol": "P.z" } ] }""", "has no 'state'" },
        { "light: in port", """{ "name": "x", "kind": "lights", "commandBase": 4096, "items": [ { "symbol": "P.i.x" } ] }""", "cannot be written" },
        { "command into an in port", """{ "name": "x", "kind": "commands", "commandBase": 0, "commandMember": "cmd", "items": [ { "symbol": "P.i" } ] }""",
            "must be a writable integer member" },
        { "command member missing", """{ "name": "x", "kind": "commands", "commandBase": 0, "items": [ { "symbol": "P.z" } ] }""",
            "needs \"commandBase\" and \"commandMember\"" },
        { "codes beyond UINT", """{ "name": "x", "kind": "lights", "commandBase": 65530, "items": [ { "symbol": "P.a" } ] }""", "do not fit into UINT" },
        { "overlapping codes", """
            { "name": "x", "kind": "lights", "commandBase": 0, "items": [ { "symbol": "P.a" } ] },
            { "name": "y", "kind": "commands", "commandBase": 0, "commandMember": "cmd", "items": [ { "symbol": "P.z" } ] }
            """, "overlap" },
        { "field twice", $$"""
            { "name": "x", "kind": "bits", "items": [ {{string.Join(", ", Enumerable.Range(0, 33).Select(i => $$"""{ "symbol": "P.w[{{i}}]" }"""))}} ] },
            { "name": "x2", "kind": "field", "symbol": "P.n" }
            """, "the field 'x2' is defined twice" },
        { "field of an instance", """{ "name": "x", "kind": "field", "symbol": "P.z" }""", "is not a scalar" },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Errors_of_the_description_are_reported(string name, string groups, string message)
    {
        var (module, d) = Lower(Program("bool f; ushort c; InOnly i = { x = f, cmd = c };"), View(groups));
        Assert.True(module is null, name);
        Assert.Contains(d, x => x.Code == "TK5012" && x.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void View_name_must_not_collide_with_a_published_name()
    {
        var (module, d) = Lower("[Public] global int web;" + Program(), View("""{ "name": "n", "kind": "field", "symbol": "P.n" }"""));
        Assert.Null(module);
        Assert.Contains(d, x => x.Code == "TK5012" && x.Message.Contains("already published", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "name": "w", "command": "c", "groups": [ { "name": "x", "kind": "pixels" } ] }""", "unknown kind 'pixels'")]
    [InlineData("""{ "command": "c", "groups": [] }""", "needs \"name\"")]
    [InlineData("""{ "name": "w", "command": "c" }""", "\"groups\" (array) is missing")]
    [InlineData("""{ "name": "w", """, "web")]
    public void Malformed_descriptions_are_rejected_with_the_file_name(string json, string message)
    {
        var ex = Assert.Throws<InvalidDataException>(() => Spec(json));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
        Assert.Contains(".webview.json", ex.Message, StringComparison.Ordinal);
    }
}
