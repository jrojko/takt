using System.Text;
using System.Text.Json.Nodes;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Interop.Mosaic;

namespace Takt.Tests.CodeGen;

/// <summary>D-106, D-107: commands the clients write straight into the variables they assign.</summary>
public class DirectWriteTests
{
    private const string Lamp = """
        [Light] type Lamp
        {
            out bool light;
            bool IsOn { get => light; set => light = value; }
            void TurnOn() { light = true; }
            void TurnOff() { light = false; }
        }
        """;

    private const string Blind = """
        enum Cmd : byte { None, Up, Down = 4, SetPos }
        [Cover] type Blind
        {
            float level;
            bool moving;
            Cmd command;
            byte setPoint;
            [Bind("Position", Min = 0, Max = 100)] byte Position => setPoint;
            bool IsClosed => level > 50.0;
            void Open() { command = Cmd.Up; }
            void Close() { command = moving ? Cmd.Up : Cmd.Down; }
            void Stop() { if (moving) { command = Cmd.None; } }
            void SetPosition(byte position) { setPoint = position; command = Cmd.SetPos; }
            void Takt() { level = level + 1.0; moving = !moving; }
        }
        """;

    [Theory]
    [InlineData(ExportStrategy.Split)]
    [InlineData(ExportStrategy.Full)]
    public void Assignments_through_references_name_the_bound_variable(ExportStrategy strategy)
    {
        var catalog = Build(Lamp + """
            type Room { ref bool relay; Lamp inner = { light = relay }; }
            global bool first; global bool[3] outputs;
            program House
            {
                bool own;
                [Expose("a")] Lamp a = { light = first };
                [Expose("b")] Lamp[2] b = [ { light = outputs[2] }, { light = own } ];
                Room room = { relay = outputs[1] };
                [Expose("c")] Lamp c = { light = room.relay };
                void Takt() { }
            }
            """, strategy);
        Assert.Equal("G_first BOOL := 1", Path(catalog, "a", "TurnOn"));
        Assert.Equal("G_first BOOL := 0", Path(catalog, "a", "TurnOff"));
        Assert.Equal("G_outputs[2] BOOL := 1", Path(catalog, "b[0]", "TurnOn"));
        Assert.Equal("__root~own BOOL := 1", Path(catalog, "b[1]", "TurnOn"));
        Assert.Equal("G_outputs[1] BOOL := 0", Path(catalog, "c", "TurnOff"));
    }

    [Fact]
    public void Several_values_are_written_in_memory_order_only_when_they_are_neighbours()
    {
        const string program = " program House { [Expose(\"z\")] Blind z; void Takt() { z.Takt(); } }";
        var catalog = Build(Blind + program);
        Assert.Equal("__root~z~command USINT := 1", Path(catalog, "z", "Open"));
        Assert.Equal("__root~z~command USINT := 5, __root~z~setPoint USINT := position", Path(Build((Blind + program)
            .Replace("[Bind(\"Position\", Min = 0, Max = 100)] byte Position => setPoint;", "[Bind(\"Position\", Min = 0, Max = 100)] byte Position => 1;")), "z", "SetPosition"));
        Assert.Equal("the written value is computed", Path(catalog, "z", "Close"));
        Assert.Equal("condition", Path(catalog, "z", "Stop"));
        // The getter moves setPoint into the export segment, away from command.
        Assert.Equal("the assigned variables do not lie next to each other", Path(catalog, "z", "SetPosition"));
    }

    [Fact]
    public void A_full_block_is_addressed_by_the_block_and_the_offset()
    {
        var catalog = Build(Blind + " program House { [Expose(\"z\"), Full] Blind[2] z; void Takt() { z[0].Takt(); } }");
        // level 4 B, moving 1 B, command, setPoint; the second element follows after 7 B
        Assert.Equal("TaktExport~fast~House~z~self+12 USINT := 5, TaktExport~fast~House~z~self+13 USINT := position", Path(catalog, "z[1]", "SetPosition"));
    }

    [Theory]
    [InlineData("value + 1.0", "the written value is computed")]
    [InlineData("other", "the written value is computed")]
    public void Computed_values_need_the_dispatcher(string value, string reason) =>
        Assert.Equal(reason, Path(Build($$"""
            type T { float stored; float other; [Number(Min = 0, Max = 10)] float Level { get => stored; set => stored = {{value}}; } }
            program House { [Expose("t")] T t; void Takt() { } }
            """), "t", "Level"));

    [Theory]
    [InlineData("stored = value; Touch();", "call")]
    [InlineData("if (value > 1.0) { stored = value; }", "condition")]
    [InlineData("stored += value;", "statement other than a plain assignment")]
    [InlineData("stored = value; stored = value;", "the assigned variables do not lie next to each other")]
    [InlineData("stored = value; flag = true;", "several assignments with a bool")]
    public void Other_statements_need_the_dispatcher(string body, string reason) =>
        Assert.Equal(reason, Path(Build($$"""
            type T { float stored; bool flag; void Touch() { flag = false; }
                [Number(Min = 0, Max = 10)] float Level { get => stored; set { {{body}} } } }
            program House { [Expose("t")] T t; void Takt() { } }
            """), "t", "Level"));

    [Fact]
    public void A_run_time_index_needs_the_dispatcher() =>
        Assert.Equal("index known only at run time", Path(Build("""
            global float[4] table;
            type T { int at; [Number(Min = 0, Max = 10)] float Level { get => table[0]; set => table[at] = value; } }
            program House { [Expose("t")] T t; void Takt() { } }
            """), "t", "Level"));

    [Fact]
    public void Checked_on_a_member_a_type_or_an_instance_keeps_the_dispatcher()
    {
        var catalog = Build(Lamp.Replace("void TurnOn()", "[Checked] void TurnOn()") + """
            [Checked] type T { float stored; [Number(Min = 0, Max = 10)] float Level { get => stored; set => stored = value; } }
            type U { float stored; [Number(Min = 0, Max = 10)] float Level { get => stored; set => stored = value; } }
            [Switch, Expose("g")] global bool g;
            [Switch, Expose("h"), Checked] global bool h;
            global bool first;
            program House
            {
                [Expose("a")] Lamp a = { light = first };
                [Expose("t")] T t;
                [Expose("u")] U u;
                [Expose("v"), Checked] U v;
                void Takt() { }
            }
            """);
        Assert.Equal("[Checked] on TurnOn", Path(catalog, "a", "TurnOn"));
        Assert.Equal("G_first BOOL := 0", Path(catalog, "a", "TurnOff"));
        Assert.Equal("[Checked] on T", Path(catalog, "t", "Level"));
        Assert.Equal("TaktExport~fast~TaktContractValues~v2 REAL := value", Path(catalog, "u", "Level"));
        Assert.Equal("[Checked] on v", Path(catalog, "v", "Level"));
        Assert.Contains(" BOOL := value", Path(catalog, "g", "Value"));
        Assert.Equal("[Checked] on h", Path(catalog, "h", "Value"));
    }

    [Fact]
    public void Checked_takes_no_arguments_and_is_not_for_a_program()
    {
        foreach (var source in new[] { "[Checked(1)] type T { } program P { void Takt() { } }", "[Checked] enum E { A } program P { void Takt() { } }" })
            Assert.Contains(Compilation.FromSources([new Takt.Syntax.Text.SourceText("direct.takt", source)]).Diagnostics,
                d => d.IsError && d.ToString().Contains("Checked", StringComparison.Ordinal));
    }

    [Fact]
    public void Home_assistant_and_the_web_get_the_target_instead_of_a_command_id()
    {
        var catalog = Build(Blind.Replace("Position => setPoint", "Position => 1") + " program House { [Expose(\"z\")] Blind z; void Takt() { z.Takt(); } }");
        var map = Map("R12436 >>> USINT __ROOT~Z~COMMAND", "R12437 >>> USINT __ROOT~Z~SETPOINT");
        var (resolved, problems) = Resolve(catalog, map);
        Assert.Empty(problems);
        var commands = JsonNode.Parse(HaExport.Write(resolved, null))!["devices"]![0]!["commands"]!;
        Assert.Equal("""{"register":"R","address":12436,"values":[{"type":"USINT","constant":5},{"type":"USINT","parameter":"position"}]}""",
            commands["SetPosition"]!["direct"]!.ToJsonString());
        Assert.Null(commands["SetPosition"]!["command"]);
        Assert.True((int)commands["Stop"]!["command"]! > 0);
        Assert.Null(commands["Stop"]!["direct"]);
        Assert.Equal(3, (int)JsonNode.Parse(HaExport.Write(resolved, null))!["schema_version"]!);
        var web = Encoding.UTF8.GetString(WebExport.Files(resolved, WebBindings.Full).Single(f => f.Name == WebExport.Bindings).Content);
        var set = JsonNode.Parse(web[web.IndexOf('{')..(web.LastIndexOf('}') + 1)])!["contractCatalog"]!["instances"]![0]!["entities"]![0]!["commands"]!["SetPosition"]!;
        Assert.Equal(["__R12436_USINT_u 5 ", "__R12437_USINT_u  position"],
            set["direct"]!.AsArray().Select(w => $"{w!["field"]} {w["value"]} {w["parameter"]}"));
        Assert.Null(set["commandId"]);
        Assert.DoesNotContain("dispatchReason", web);
        Assert.Contains("at R12436", ExportReport.Write(resolved));

        // The unresolved catalog is again what takt build wrote.
        Assert.Equal(catalog.Write(), resolved.Unresolve().Write());
    }

    [Fact]
    public void Outputs_come_from_the_pub_and_an_unknown_symbol_fails_the_build()
    {
        var catalog = Build(Lamp + """
            global bool first; global bool second;
            program House
            {
                [Expose("a")] Lamp a = { light = first };
                [Expose("b")] Lamp b = { light = second };
                void Takt() { }
            }
            """);
        var pub = System.IO.Path.GetTempFileName();
        System.IO.File.WriteAllText(pub, "; header\r\ng_FIRST Y B 45 .3 BOOL PUB_INOUT ;note\r\nother R F 10 REAL PUB_OUT\r\n");
        var (resolved, problems) = Resolve(catalog, Map(), DirectWrites.ReadPub(pub));
        System.IO.File.Delete(pub);
        var on = resolved.Commands!.Table.First(c => c.Device == "<contract>:a").Direct!;
        Assert.Equal(("Y", 45, 3), (on.Register, on.Address, on.Bit));
        // The dispatcher has no code for the command, so it must not disappear silently.
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.Contains("G_second is neither in the map nor in the .pub", p));
        Assert.All(problems, p => Assert.Contains("{PUBLIC}", p));
    }

    [Fact]
    public void Only_bits_of_an_output_register_are_written_directly()
    {
        var catalog = Build("""
            global float valve;
            type T { ref float output; [Number(Min = 0, Max = 10)] float Level { get => output; set => output = value; } }
            program House { [Expose("t")] T t = { output = valve }; void Takt() { } }
            """);
        var pub = new Dictionary<string, MosaicMap.Cell>(StringComparer.OrdinalIgnoreCase) { ["G_valve"] = new("REAL", 20, null, "Y") };
        var (_, problems) = Resolve(catalog, Map(), pub);
        Assert.Contains("only bits of register Y", Assert.Single(problems));
    }

    [Theory]
    [InlineData("R12439 >>> USINT __ROOT~Z~SETPOINT", "not contiguous")]
    [InlineData("RW12437 >>> UINT __ROOT~Z~SETPOINT", "the compiler expects USINT")]
    public void Verification_refuses_another_place_or_type(string cell, string problem)
    {
        var catalog = Build(Blind.Replace("Position => setPoint", "Position => 1") + " program House { [Expose(\"z\")] Blind z; void Takt() { z.Takt(); } }");
        var (_, problems) = Resolve(catalog, Map("R12436 >>> USINT __ROOT~Z~COMMAND", cell));
        Assert.Contains(problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void The_dispatcher_has_only_the_commands_that_need_it()
    {
        var generated = Generate(Blind + " program House { [Expose(\"z\")] Blind z; void Takt() { z.Takt(); } }");
        var commands = generated.Export!.Commands!;
        // Close is computed, Stop has a condition; SetPosition is found out by the backend (its variables are apart). Open is written directly.
        Assert.Equal(["Close", "Stop", "SetPosition"], commands.Commands.Where(c => c.DispatchReason is not null).Select(c => c.Name.Split('.')[^1]));
        Assert.Equal([4, 1, 2, 3], commands.Commands.Select(c => c.Id));   // without gaps for the dispatcher, then the direct ones
        var text = generated.Text!;
        var start = text.IndexOf("M_House_command:", StringComparison.Ordinal);
        var dispatcher = text[start..text.IndexOf("M_House_command_end:", start, StringComparison.Ordinal)];
        foreach (var name in new[] { "Close", "Stop", "SetPosition" }) Assert.Contains($"CAL  M_Blind_{name}", dispatcher);
        Assert.DoesNotContain("CAL  M_Blind_Open", dispatcher);
    }

    [Fact]
    public void Without_a_command_for_the_dispatcher_there_is_no_mailbox()
    {
        const string source = Lamp + " global bool first; program House { [Expose(\"a\")] Lamp a = { light = first }; void Takt() { } }";
        var generated = Generate(source);
        Assert.DoesNotContain("M_House_command:", generated.Text!);
        Assert.DoesNotContain("TaktCommand", generated.Text! + generated.PublicSt);
        var (resolved, problems) = Resolve(Build(source), Map("R100.2 >>> BOOL G_FIRST"));
        Assert.Empty(problems);
        var files = WebExport.Files(resolved).ToDictionary(f => f.Name, f => Encoding.UTF8.GetString(f.Content));
        Assert.DoesNotContain(WebExport.CommandTemplate, files.Keys);
        Assert.Contains("__R100.2_BOOL_i", files[WebExport.Bindings]);
        var ha = JsonNode.Parse(HaExport.Write(resolved, null))!;
        Assert.Null(ha["mailbox"]);
        Assert.Equal(3, (int)ha["schema_version"]!);
    }

    [Theory]
    [InlineData("BOOL", "__R7.3_BOOL_i")]
    [InlineData("SINT", "__R7_SINT_d")]
    [InlineData("INT", "__R7_INT_d")]
    [InlineData("BYTE", "__R7_USINT_u")]
    [InlineData("UDINT", "__R7_UDINT_u")]
    [InlineData("REAL", "__R7_REAL_f")]
    [InlineData("TIME", "__R7_DINT_d")]
    [InlineData("TIME_OF_DAY", "__R7_UDINT_u")]
    [InlineData("DATE_AND_TIME", "__R7_LREAL_f")]
    public void Fields_of_the_web_server_use_the_plain_type_of_the_memory(string type, string field) =>
        Assert.Equal(field, WebExport.Field(7, type, "R", type == "BOOL" ? 3 : null));

    private static MosaicMap Map(params string[] cells) => MosaicMap.Parse(cells.Select(c => "\t" + c));

    private static (ExportCatalog Catalog, List<string> Problems) Resolve(ExportCatalog catalog, MosaicMap map,
        IReadOnlyDictionary<string, MosaicMap.Cell>? pub = null)
    {
        var problems = new List<string>();
        var checks = 0;
        var table = DirectWrites.Resolve(catalog.Commands!, map, pub ?? new Dictionary<string, MosaicMap.Cell>(), ref checks, problems);
        var resolved = catalog.Resolve(100, 2000, 3000);
        return (resolved with { Commands = resolved.Commands! with { Table = table } }, problems);
    }

    /// <summary>The targets of a command, or the reason of the dispatcher.</summary>
    private static string Path(ExportCatalog catalog, string instance, string name)
    {
        var command = catalog.Commands!.Table.Single(c => c.Device == $"<contract>:{instance}" && c.Name.Split('.')[^1] == name
            || c.Device == $"<contract>:{instance}" && name == "Level" && c.Name.StartsWith("Level.", StringComparison.Ordinal));
        return command.DispatchReason ?? string.Join(", ", command.Direct!.Values.Select(v =>
            $"{v.Symbol}{(v.Offset is { } offset ? $"+{offset}" : "")} {v.Type} := {v.Parameter ?? v.Constant!.Value.ToString()}"));
    }

    private static XProBackend.Result Generate(string source)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("direct.takt", source)],
            options: new CompilationOptions { Export = ExportOptions.Default with { Strategy = ExportStrategy.Split } });
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        var generated = XProBackend.Build(compilation!, compilation!.Program!.Name);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        return generated;
    }

    private static ExportCatalog Build(string source, ExportStrategy strategy = ExportStrategy.Split)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("direct.takt", source)],
            options: new CompilationOptions { Export = ExportOptions.Default with { Strategy = strategy } });
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        var generated = XProBackend.Build(compilation!, compilation!.Program!.Name);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        return ExportCatalog.Create(compilation.DeviceExports, generated.Export!, compilation.Options.Export, "P", "F2", 1,
            ExportCatalog.Hash(generated.Layout!), new CatalogController("p", "P")).WithContracts(ContractCatalog.Create(compilation));
    }
}
