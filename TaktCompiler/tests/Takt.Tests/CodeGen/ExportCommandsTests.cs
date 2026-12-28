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

/// <summary>D-090: command channel – command table, mailboxes of Home Assistant and the web, shared dispatcher, layout manifest.</summary>
public class ExportCommandsTests : SemanticTestBase
{
    private static readonly ExportOptions SplitOptions = ExportOptions.Default with { Strategy = ExportStrategy.Split };

    private const string Light = """
        [Device("light")]
        type Lamp
        {
            bool isOn;
            byte level;

            [Control("on")]
            bool On { get => isOn; set => isOn = value; }

            [Control("brightness", Min = 10, Max = 90)]
            byte Brightness { get => level; set => level = value; }
        }
        """;

    private const string Cover = """
        [Device("cover")]
        type Blind
        {
            short pos;
            float tiltValue;

            [Status("position", Min = 0, Max = 100)]
            short Position { get => pos; }

            [Status("tilt")]
            float Tilt { get => tiltValue; }

            [Command("stop")]
            void Stop() { }

            [Command("set_position")]
            void SetPosition(short position, float tilt) { pos = position; tiltValue = tilt; }
        }
        """;

    [Theory]
    [InlineData(0, 255, true)]
    [InlineData(0, 256, false)]
    [InlineData(-1, 100, false)]
    public void Cover_command_limits_must_fit_the_wire_parameter(int min, int max, bool valid)
    {
        var source = Cover.Replace("SetPosition(short", "SetPosition(byte")
            .Replace("Min = 0, Max = 100", $"Min = {min}, Max = {max}")
            + Prog("", "[Web, HaCover(Name = \"Blind\", Id = \"blind\")] Blind b;");
        var compilation = Compile(source, options: new CompilationOptions { Export = SplitOptions });
        if (!valid)
        {
            Assert.Contains(compilation.Diagnostics, d => d.Code == "TK5015");
            return;
        }
        var entry = Build(compilation).Export!.Commands!.Commands.Single(c => c.Name == "set_position");
        Assert.Equal(ExportTargets.Web | ExportTargets.HomeAssistant, entry.Targets);
        Assert.Equal(255d, entry.Parameters[0].Max);
    }

    [Fact]
    public void Only_ha_needs_a_tilt_source_for_a_two_argument_method()
    {
        var without = Cover.Replace("[Status(\"tilt\")]", "");
        var ha = Prog("", "[HaCover(Name = \"Blind\", Id = \"blind\")] Blind b;");
        Assert.Contains(Compile(without + ha).Diagnostics, d => d.Code == "TK5014");
        With(Cover + ha);
        With(without + Prog("", "[Web] Blind b;"));
    }

    private static Compilation With(string source)
    {
        var c = Compile(source, options: new CompilationOptions { Export = SplitOptions });
        Assert.True(!c.HasErrors, "unexpected diagnostics:\n" + string.Join("\n", c.Diagnostics));
        return c;
    }

    private static XProBackend.Result Build(Compilation c, uint? revision = 0x12345678u)
    {
        var result = XProBackend.Build(c, "T", new XProOptions(Generator: "takt-test", Revision: revision));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private static void Golden(string actual, string file)
    {
        var path = RepoPath("tests", "Takt.Tests", "Golden", file);
        actual = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("TAKT_UPDATE_GOLDEN") == "1") System.IO.File.WriteAllText(path, actual);
        Assert.True(System.IO.File.Exists(path), $"Golden file missing: {path} (run with TAKT_UPDATE_GOLDEN=1)");
        Assert.Equal(System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    private static Compilation Example()
    {
        var project = TaktProject.Load(RepoPath("tests", "verify", "ExportCommands.taktproj"));
        var (sources, _, _) = ProjectLoader.Load(project);
        var (compilation, diagnostics) = Compilation.FromSources(sources, Catalog,
            new CompilationOptions(project.Target) { Export = project.Export });
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        return compilation!;
    }

    [Fact]
    public void Example_matches_golden_files()
    {
        var result = Build(Example());
        Golden(IrPrinter.Print(result.Module!), "ExportCommands.ir.txt");
        Golden(result.Text!, "ExportCommands.mos.txt");
        Golden(result.PublicSt!, "ExportCommands.public.st.txt");
        Golden(result.Layout!, "ExportCommands.layout.json.txt");
    }

    [Fact]
    public void Command_table_has_every_control_and_command_of_exported_instances()
    {
        var commands = Build(Example()).Export!.Commands!;
        Assert.Equal(Enumerable.Range(1, 11), commands.Commands.Select(c => c.Id));
        Assert.DoesNotContain(commands.Commands, c => c.Instance == "House.servis");            // not exported: no command
        Assert.DoesNotContain(commands.Commands, c => c.Name == "position");                    // [Status]: read only
        var byName = commands.Commands.ToDictionary(c => (c.Instance, c.Name));
        Assert.Equal(ExportTargets.Web, byName[("House.chodba", "on")].Targets);
        Assert.Equal(ExportTargets.HomeAssistant, byName[("House.pracovna", "on")].Targets);
        Assert.Equal(ExportTargets.Web | ExportTargets.HomeAssistant, byName[("House.obyvak", "brightness")].Targets);

        var on = Assert.Single(byName[("House.chodba", "on")].Parameters);
        Assert.Equal(("value", "BOOL", CommandValueKind.Bool, 0d, 1d), (on.Name, on.Type, on.Kind, on.Min, on.Max));
        var brightness = Assert.Single(byName[("House.chodba", "brightness")].Parameters);
        Assert.Equal(("USINT", CommandValueKind.Integer, 10d, 90d), (brightness.Type, brightness.Kind, brightness.Min, brightness.Max));
        Assert.Equal(("control", "Brightness"), (byName[("House.chodba", "brightness")].Kind, byName[("House.chodba", "brightness")].Member));

        var set = byName[("House.zaluzie", "set_position")];
        Assert.Equal(("command", "SetPosition"), (set.Kind, set.Member));
        Assert.Equal(["position", "tilt"], set.Parameters.Select(p => p.Name));
        // the range of a parameter is the one of the property with the same name
        Assert.Equal(("INT", CommandValueKind.Integer, 0d, 100d), (set.Parameters[0].Type, set.Parameters[0].Kind, set.Parameters[0].Min, set.Parameters[0].Max));
        Assert.Equal(("REAL", CommandValueKind.Real, -90d, 90d), (set.Parameters[1].Type, set.Parameters[1].Kind, set.Parameters[1].Min, set.Parameters[1].Max));
        Assert.Empty(byName[("House.zaluzie", "open")].Parameters);
        Assert.Equal(2, commands.Arguments);
    }

    [Fact]
    public void Parameter_without_a_property_range_has_the_range_of_its_type()
    {
        var commands = Build(With(Cover + Prog("", "[Web] Blind b;"))).Export!.Commands!;
        var set = commands.Commands.Single(c => c.Name == "set_position");
        Assert.Equal((0d, 100d), (set.Parameters[0].Min, set.Parameters[0].Max));                  // property 'position' has Min/Max
        Assert.Equal((-(double)float.MaxValue, (double)float.MaxValue), (set.Parameters[1].Min, set.Parameters[1].Max));   // 'tilt' has none
        Assert.Empty(commands.Commands.Single(c => c.Name == "stop").Parameters);
    }

    [Fact]
    public void Mailboxes_exist_only_for_clients_with_commands_in_service_order()
    {
        Assert.Equal(["web", "web2"], Build(With(Light + Prog("", "[Web] Lamp a;"))).Export!.Commands!.Mailboxes.Select(m => m.Client));
        Assert.Equal(["ha"], Build(With(Light + Prog("", "[HaLight(Name = \"A\", Id = \"a\")] Lamp a;"))).Export!.Commands!.Mailboxes.Select(m => m.Client));
        var both = Build(Example()).Export!.Commands!;
        Assert.Equal(["ha", "web", "web2"], both.Mailboxes.Select(m => m.Client));
        Assert.Equal((0, 68), (both.Mailboxes[0].Offset, both.Mailboxes[1].Offset));
        Assert.Equal((204, 68), (both.Size, both.MailboxSize));
        var members = both.Mailboxes[0].Members.OrderBy(m => m.Value).Select(m => (m.Key, m.Value));
        Assert.Equal([("ack", 0), ("result", 2), ("boot", 4), ("ticket", 8), ("owner", 12), ("since", 16),
            ("ackTicket", 20), ("ackToken", 24), ("claim", 28), ("epoch", 32), ("grant", 36), ("token", 40),
            ("rev", 44), ("cmd", 48), ("arg1", 50), ("arg2", 58), ("seq", 66)], members);
    }

    [Fact]
    public void Lights_only_have_one_argument()
    {
        var commands = Build(With(Light + Prog("", "[Web] Lamp a;"))).Export!.Commands!;
        Assert.Equal(1, commands.Arguments);
        Assert.Equal(60, commands.MailboxSize);
        Assert.Equal(66 - 8, commands.Mailboxes[0].Members["seq"]);
    }

    [Fact]
    public void Status_only_instances_have_no_command_channel()
    {
        var statusOnly = """
            [Device("cover")]
            type Blind { short pos; [Status("position")] short Position { get => pos; } }
            """;
        var result = Build(With(statusOnly + Prog("", "[Web] Blind b;")));
        Assert.NotNull(result.Export);
        Assert.Null(result.Export!.Commands);
        Assert.Null(result.Module!.Commands);
        Assert.DoesNotContain("TaktCommand", result.PublicSt);
        Assert.DoesNotContain("<command", IrPrinter.Print(result.Module));
        using var json = JsonDocument.Parse(result.Layout!);
        Assert.False(json.RootElement.TryGetProperty("commands", out _));
    }

    [Fact]
    public void Without_exported_instances_nothing_of_the_channel_exists()
    {
        var result = Build(With(Light + Prog("a.On = true;", "Lamp a;")), revision: null);
        Assert.Null(result.Module!.Commands);
        Assert.Null(result.PublicSt);
        Assert.DoesNotContain("command", result.Text);
    }

    [Fact]
    public void Mailboxes_are_served_before_the_program_ha_first_and_emptied()
    {
        var mos = Build(Example()).Text!;
        var cycle = mos[mos.IndexOf("P     0 ", StringComparison.Ordinal)..];
        Assert.True(cycle.IndexOf("CAL  M_House_commands", StringComparison.Ordinal) < cycle.IndexOf("CAL  M_House_Takt", StringComparison.Ordinal),
            "the mailboxes are served before program.Takt() (and before the export of P 64)");
        var serve = mos[mos.IndexOf("M_House_commands:", StringComparison.Ordinal)..];
        Assert.True(serve.IndexOf("TaktCommand~ha~seq", StringComparison.Ordinal) < serve.IndexOf("TaktCommand~web~seq", StringComparison.Ordinal));
        Assert.Contains(" LD   TaktCommand~ha~rev\r\n LD   TaktRevision\r\n EQ", serve);
        Assert.Contains(" LD   TaktCommand~ha~seq\r\n WR   TaktCommand~ha~ack", serve);
        Assert.Contains(" LDIQ                           ; load raw IEEE LREAL\r\n WR   TaktCommand~web~arg2", serve);   // NaN
        var st = Build(Example()).PublicSt!;
        Assert.Contains("  TaktCommand : TaktPub_TaktCommand;", st);
        Assert.DoesNotContain("TaktCommand {PUBLIC", st);
    }

    [Fact]
    public void Dispatcher_validates_before_it_calls()
    {
        var ir = IrPrinter.Print(Build(With(Light + Prog("", "[Web] Lamp a;"))).Module!);
        var dispatcher = ir[ir.IndexOf("P.<command>", StringComparison.Ordinal)..];
        var call = dispatcher.IndexOf("Lamp.<set>.Brightness", StringComparison.Ordinal);
        Assert.True(call > 0, dispatcher);
        var before = dispatcher[..call];
        Assert.Contains("isfinite", before, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("floor", before, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("10", before);
        Assert.Contains("90", before);
    }

    [Fact]
    public void Layout_manifest_has_mailboxes_results_and_table()
    {
        using var json = JsonDocument.Parse(Build(Example()).Layout!);
        var commands = json.RootElement.GetProperty("commands");
        Assert.Equal("TaktCommand", commands.GetProperty("root").GetString());
        Assert.Equal(1, commands.GetProperty("results").GetProperty("ok").GetInt32());
        Assert.Equal(2, commands.GetProperty("results").GetProperty("revision").GetInt32());
        var web = commands.GetProperty("mailboxes")[1];
        Assert.Equal(("web", 68), (web.GetProperty("client").GetString(), web.GetProperty("offset").GetInt32()));
        Assert.Equal("seq", web.GetProperty("members").EnumerateObject().Last().Name);
        var set = commands.GetProperty("table").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "set_position");
        Assert.Equal(["web", "ha"], set.GetProperty("targets").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal(2, set.GetProperty("parameters").GetArrayLength());
        var objects = json.RootElement.GetProperty("objects").EnumerateArray().Select(o => o.GetProperty("name").GetString());
        Assert.Contains("TaktCommand", objects);   // its cells are checked against the map like every mirror root
    }

    [Fact]
    public void Command_mailbox_name_is_reserved()
    {
        var c = With(Light + Prog("", "[Web] Lamp a;", "[Public] global int TaktCommand;"));
        var (_, diagnostics) = IrLowering.Lower(c, "T");
        Assert.Contains(diagnostics, d => d.Code == "TK9001" && d.Message.Contains("command mailbox"));
    }

    [Fact]
    public void Strategy_full_instances_have_commands_too()
    {
        // D-091: the dispatcher reaches the setter through the pointer of the owner; the layout of the instance does not matter
        var c = Compile(Light.Replace("[Device(\"light\")]", "[Device(\"light\", Strategy = \"full\")]") + Prog("", "[Web] Lamp a;"),
            options: new CompilationOptions { Export = SplitOptions });
        var (module, diagnostics) = IrLowering.Lower(c, "T");
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.IsError);
        Assert.NotNull(module!.Commands);
        Assert.Contains(module.Commands!.Commands, e => e.Instance == "P.a");
    }
}
