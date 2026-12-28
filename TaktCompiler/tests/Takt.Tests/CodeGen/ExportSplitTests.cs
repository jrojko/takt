using System.Text.Json;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Syntax.Text;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

/// <summary>D-089: export root of the strategy split – project section, segments with headers, change markers, layout manifest.</summary>
public class ExportSplitTests : SemanticTestBase
{
    private static readonly ExportOptions SplitOptions = ExportOptions.Default with { Strategy = ExportStrategy.Split };

    private const string Light = """
        [Device("light")]
        type DimmableLight
        {
            bool isOn;
            byte level = 100;

            [Control("on")]
            bool On { get => isOn; set => isOn = value; }

            [Control("brightness", Max = 100, Segment = "slow")]
            byte Brightness { get => level; set { level = value <= 100 ? value : (byte)100; } }
        }
        """;

    private static Compilation With(string source, ExportOptions? export = null)
    {
        var c = Compile(source, options: new CompilationOptions { Export = export ?? SplitOptions });
        Assert.True(!c.HasErrors, "unexpected diagnostics:\n" + string.Join("\n", c.Diagnostics));
        return c;
    }

    private static XProBackend.Result Build(Compilation c, uint? revision = 0x12345678u)
    {
        var result = XProBackend.Build(c, "T", new XProOptions(Generator: "takt-test", Revision: revision));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    [Fact]
    public void Export_reads_the_targets_of_a_known_instance_directly()
    {
        const string source = """
            struct Zone { bool auto; uint last; bool on; }
            [Device("light")]
            type Lamp
            {
                ref bool lamp; ref Zone settings; readonly byte group = 1; int[3] lit;
                [Control("on")] bool On { get => !lamp & settings.on; set => lamp = !value; }
                [Control("brightness")] byte Level { get => groups[(int)group]; set => settings.last = value; }
            }
            global byte[3] groups;
            global Zone[2] zones;
            program Test
            {
                bool[2] outputs;
                [Web] Lamp first = { lamp = outputs[1], settings = zones[1], group = 2 };
                [Web] Lamp second = { lamp = outputs[0], settings = zones[0] };
                void Takt() { }
            }
            """;
        string Export(OptimizationPasses passes)
        {
            var c = Compile(source, options: new CompilationOptions { Export = SplitOptions, Optimizations = passes });
            Assert.True(!c.HasErrors, string.Join("\n", c.Diagnostics));
            var text = Build(c).Text!;
            var start = text.IndexOf("\r\nM_Test_export:", StringComparison.Ordinal);
            return text[start..text.IndexOf("\r\nRET", start, StringComparison.Ordinal)];
        }

        var direct = Export(OptimizationPasses.StaticReferences | OptimizationPasses.InlineScalarReturns);
        foreach (var place in new[] { "LDX  outputs[1]", "LDX  outputs[0]", "LD   G_zones[1]~on", "LD   G_zones[0]~on", "LD   G_groups[2]", "LD   G_groups[1]" })
            Assert.Contains(place, direct);
        Assert.DoesNotContain("LDI", direct);
        Assert.DoesNotContain("RCHK", direct);
        var indirect = Export(OptimizationPasses.InlineScalarReturns);
        Assert.Contains("LDIB", indirect);
        Assert.Contains("RCHK", indirect);
    }

    private static string AlarmProgram(string body, string more = "") => $$"""
        struct Alarm { bool ok = true; bool window; bool remote; byte zone; }
        {{more}}
        global Alarm alarm;
        [Device] type Panel
        {
            [Sensor(DeviceClass = "connectivity")] bool Ok => alarm.ok;
            [Sensor(DeviceClass = "window")] bool Window => alarm.window;
            [Sensor] byte Zone => alarm.zone;
            [Button] void Reset() { alarm.window = false; }
        }
        program Test
        {
            bool seen;
            [Expose("panel")] Panel panel;
            void Takt() { {{body}} }
        }
        """;

    private static XProBackend.Result BuildContracts(string source, OptimizationPasses passes)
    {
        var (c, diagnostics) = Compilation.FromSources([new SourceText("alarm.takt", source)],
            options: new CompilationOptions { Export = SplitOptions, Optimizations = passes });
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        return Build(c!);
    }

    private const OptimizationPasses Moving = OptimizationPasses.StaticReferences | OptimizationPasses.InlineScalarReturns;

    private static string Function(string text, string name)
    {
        var start = text.IndexOf($"\r\n{name}:", StringComparison.Ordinal);
        return text[start..text.IndexOf("\r\nRET", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void Exported_member_of_a_global_struct_is_stored_in_its_cell()
    {
        var source = AlarmProgram("alarm.window = !seen; alarm.zone = 3; alarm.remote = alarm.window; seen = alarm.ok;");
        var result = BuildContracts(source, Moving);
        var text = result.Text!;
        Assert.DoesNotMatch("G_alarm~(ok|window|zone)", text);
        Assert.Contains("WR   G_alarm~remote", text);   // not exported
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(Function(text, "M_Test_Takt"), @"\r\n WR   TaktExport~").Count);
        Assert.Contains("LD   TaktExport~", Function(text, "M_Test_Takt"));
        Assert.Contains("WR   TaktExport~", Function(text, "I_Test"));   // the default of the member
        Assert.DoesNotContain("~v0", Function(text, "M_Test_export"));      // nothing is copied at the end of the cycle
        // D-106: the command writes where the member lies now
        var direct = result.Module!.Commands!.Commands.Single().Direct.Single().Place;
        Assert.Equal(ExportLayout.Root, Assert.IsType<IrPublicPlace>(direct).Path[0].Name);

        Assert.Contains("G_alarm~window", BuildContracts(source, OptimizationPasses.InlineScalarReturns).Text!);
    }

    [Theory]
    [InlineData("Alarm copy = alarm; seen = copy.window; alarm.window = seen;", "")]             // copied as a whole
    [InlineData("backup = alarm; alarm.window = seen;", "global Alarm backup;")]                   // the type has another variable
    [InlineData("Check(ref alarm); alarm.window = seen;", "void Check(ref Alarm a) { a.zone = 1; }")]   // referenced as a whole
    [InlineData("alarm.window = seen; seen = store.inner.ok;", "struct Store { Alarm inner; } global Store store;")]
    public void Global_struct_used_as_a_whole_stays_together(string body, string more)
    {
        var text = BuildContracts(AlarmProgram(body, more), Moving).Text!;
        Assert.Contains("WR   G_alarm~window", text);
        Assert.Contains("LD   G_alarm~window", Function(text, "M_Test_export"));
    }

    [Theory]
    [InlineData("byte", true)]
    [InlineData("int", false)]   // only cells of one byte and bits are known to follow each other without gaps
    public void Shared_init_routine_computes_the_export_bindings_from_one_address(string type, bool derived)
    {
        var source = $$"""
            [Device] type Blind
            {
                byte mode; bool up; bool down; {{type}} position;
                [Sensor] byte Mode => mode;
                [Sensor] bool Up => up;
                [Sensor] {{type}} Position => position;
                [Sensor] bool Down => down;
            }
            program Test { [Expose("b")] Blind[12] blinds; void Takt() { } }
            """;
        var result = BuildContracts(source, OptimizationPasses.SharedInitializers);
        var program = Function(result.Text!, "I_Test");
        Assert.Equal(derived ? 12 : 48, System.Text.RegularExpressions.Regex.Matches(program, @"\r\n LEA  TaktExport~").Count);
        if (derived) Assert.Contains("LD   udint 8\r\n MUL", result.Text!);   // a bool has a bit address
        Assert.Equal(derived ? 36 : 0, result.Optimization!.Rules.Single(r => r is { Pass: "O15", Rule: "derived-bindings" }).Count);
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
        var project = TaktProject.Load(RepoPath("tests", "verify", "ExportSplit.taktproj"));
        var (sources, _, _) = ProjectLoader.Load(project);
        var (compilation, diagnostics) = Compilation.FromSources(sources, Catalog,
            new CompilationOptions(project.Target) { Export = project.Export });
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        return compilation!;
    }

    // --- the "export" section of .taktproj ----------------------------------------------------------------

    private static string WriteProject(string export)
    {
        var path = Path.Combine(Path.GetTempPath(), $"takt-export-{Guid.NewGuid():N}.taktproj");
        System.IO.File.WriteAllText(path, $$"""{ "name": "P", "sources": ["a.takt"]{{export}} }""");
        return path;
    }

    private static TaktProject LoadProject(string export)
    {
        var path = WriteProject(export);
        try
        {
            return TaktProject.Load(path);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void Project_without_export_section_has_strategy_full_and_segments_fast_and_slow()
    {
        var export = LoadProject("").Export;
        Assert.Equal(ExportStrategy.Full, export.Strategy);
        Assert.Equal([new ExportSegmentOptions("fast", 100), new ExportSegmentOptions("slow", 1000)], export.Segments.ToArray());
    }

    [Fact]
    public void Project_export_section_sets_strategy_and_segments()
    {
        var export = LoadProject("""
            , "export": { "strategy": "split", "segments": [ { "name": "now", "period": 0 }, { "name": "rare" } ] }
            """).Export;
        Assert.Equal(ExportStrategy.Split, export.Strategy);
        Assert.Equal([new ExportSegmentOptions("now", 0), new ExportSegmentOptions("rare", ExportOptions.DefaultPeriod)], export.Segments.ToArray());
        Assert.Equal(ExportOptions.Default.Segments, LoadProject(""", "export": { "strategy": "split" }""").Export.Segments);
    }

    [Theory]
    [InlineData("""{ "strategy": "both" }""", "unknown export strategy")]
    [InlineData("""{ "segments": [] }""", "must not be empty")]
    [InlineData("""{ "segments": [ { "name": "Fast" } ] }""", "lowercase")]
    [InlineData("""{ "segments": [ { "name": "a" }, { "name": "a" } ] }""", "defined twice")]
    [InlineData("""{ "segments": [ { "name": "a", "period": -1 } ] }""", "0 .. 3600000")]
    public void Invalid_export_section_is_a_project_error(string section, string message)
    {
        var path = WriteProject($""", "export": {section}""");
        try
        {
            var ex = Assert.Throws<InvalidDataException>(() => TaktProject.Load(path));
            Assert.Contains(message, ex.Message);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    // --- segment names and strategy ---------------------------------------------------------------------------

    [Theory]
    [InlineData("[Web(Segment = \"medium\")] DimmableLight a;", "medium")]
    [InlineData("[HaLight(Name = \"A\", Id = \"a\", Segment = \"medium\")] DimmableLight a;", "medium")]
    public void Segment_names_are_checked_against_the_project(string member, string name)
    {
        var c = Compile(Light + Prog("", member), options: new CompilationOptions { Export = SplitOptions });
        var d = Assert.Single(c.Diagnostics, d => d.Code == "TK5017");
        Assert.Contains($"'{name}'", d.Message);
        Assert.Contains("fast, slow", d.Message);
    }

    [Fact]
    public void Property_segment_unknown_in_a_project_with_other_segments()
    {
        var options = new ExportOptions(ExportStrategy.Split, [new ExportSegmentOptions("main", 100)]);
        var c = Compile(Light + Prog("", "[Web] DimmableLight a;"), options: new CompilationOptions { Export = options });
        var d = Assert.Single(c.Diagnostics, d => d.Code == "TK5017");
        Assert.Contains("'slow'", d.Message);   // the Segment of [Control("brightness")]
        Assert.Contains("main", d.Message);
    }

    [Fact]
    public void Property_segment_with_strategy_full_is_an_error()
    {
        // D-091: a full instance is one block in one segment; Segment of a property is reported, never split silently
        var c = Compile(Light + Prog("", "[Web] DimmableLight a;"), options: new CompilationOptions { Export = ExportOptions.Default });
        var d = Assert.Single(c.Diagnostics, d => d.Code == "TK5014");
        Assert.Contains("'Segment' of a property has no meaning with export strategy 'full'", d.Message);
        Assert.Contains("brightness", d.Message);
    }

    [Fact]
    public void Strategy_of_the_type_overrides_the_project()
    {
        var source = Light.Replace("[Device(\"light\")]", "[Device(\"light\", Strategy = \"split\")]") + Prog("", "[Web] DimmableLight a;");
        var result = Build(With(source, ExportOptions.Default));
        Assert.NotNull(result.Export);
    }

    [Fact]
    public void Device_types_without_selected_instances_change_nothing()
    {
        // D-089: no exported instance = byte-identical output (the attributes are replaced by empty lines: same line numbers)
        var marked = Light + Prog("a.On = true; b.Brightness = 7;", "DimmableLight a; DimmableLight b;");
        var plain = string.Join('\n', marked.Split('\n').Select(l => l.TrimStart().StartsWith('[') ? "" : l));
        var withAttributes = Build(With(marked), revision: null);
        var without = Build(With(plain), revision: null);
        Assert.Null(withAttributes.Export);
        Assert.Equal(without.Text, withAttributes.Text);
        Assert.Equal(without.PublicSt, withAttributes.PublicSt);
        Assert.Equal(without.Layout, withAttributes.Layout);
        Assert.Null(withAttributes.PublicSt);
        Assert.DoesNotContain("P     64", withAttributes.Text);
    }

    // --- layout --------------------------------------------------------------------------------------------------

    [Fact]
    public void Example_matches_golden_files()
    {
        var result = Build(Example());
        Golden(IrPrinter.Print(result.Module!), "ExportSplit.ir.txt");
        Golden(result.Text!, "ExportSplit.mos.txt");
        Golden(result.PublicSt!, "ExportSplit.public.st.txt");
        Golden(result.Layout!, "ExportSplit.layout.json.txt");
    }

    [Fact]
    public void Example_segments_follow_each_other_with_headers_before_their_data()
    {
        var export = Build(Example()).Export!;
        Assert.Equal(["fast", "slow", "every"], export.Segments.Select(s => s.Name));
        var position = 0;
        foreach (var s in export.Segments)
        {
            Assert.Equal(position, s.Offset);
            Assert.Equal(s.Offset + 8, s.DataOffset);
            Assert.Equal(s.DataLength + 4, s.LengthField);
            position = s.DataOffset + s.DataLength;
        }

        Assert.Equal(position, export.Size);
        Assert.All(export.Properties, r => Assert.InRange(r.Offset, 0, export.Segment(r.Segment)!.DataLength - 1));

        var properties = export.Properties.ToDictionary(r => (r.Instance, r.Property));
        Assert.Equal(ExportStorage.Field, properties[("House.chodba", "on")].Storage);
        Assert.Equal(ExportStorage.Field, properties[("House.chodba", "brightness")].Storage);
        Assert.Equal(ExportStorage.FieldCopy, properties[("House.pub", "on")].Storage);   // [Public] field keeps its .pub cell
        Assert.Equal(ExportStorage.Getter, properties[("House.zaluzie", "position")].Storage);
        Assert.Equal(ExportStorage.Port, properties[("House.zaluzie", "tilt")].Storage);
        Assert.Equal(ExportTargets.HomeAssistant, properties[("House.pracovna", "on")].Targets);
        Assert.Equal("TaktExport.slow.House.pokoje[1].brightness", properties[("House.pokoje[1]", "brightness")].Cell);
        Assert.Equal(("BOOL", 0), (properties[("House.chodba", "on")].Type, properties[("House.chodba", "on")].Bit!.Value));
        Assert.DoesNotContain(export.Properties, r => r.Instance == "House.servis");
    }

    [Fact]
    public void Example_mirror_header_and_bindings()
    {
        var result = Build(Example());
        var st = result.PublicSt!;
        Assert.Contains("    mark : UINT;\r\n    len : UINT := 9;\r\n    tag : UINT := 513;\r\n    ilen : UINT := 9;\r\n", st);
        Assert.Contains("  TaktExport : TaktPub_TaktExport;\r\n  TaktExportPrivate : TaktPub_TaktExportPrivate;", st);
        Assert.Contains("state {PUBLIC} : BOOL;", st);                            // .pub symbol of the [Public] field unchanged
        Assert.DoesNotContain("TaktExport {PUBLIC", st);                          // the export root carries no directive
        Assert.DoesNotContain("__", st);

        var mos = string.Join("\r\n", result.Text!.ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.Split(';', 2)[0].TrimEnd()));
        Assert.Contains(" LEA  TaktExport~fast~House~chodba~on\r\n WRX  chodba~isOn", mos);
        Assert.Contains(" LEA  TaktExportPrivate~House~servis~isOn\r\n WRX  servis~isOn", mos);   // unexported: outside the read range
        Assert.Contains(" LEA  House~pub~state\r\n WRX  pub~state", mos);
        // the marker starts from the real-time clock: periods since a fixed origin, so a restart never repeats recent markers
        Assert.Contains(" LD   %S12\r\n ILDF\r\n LDQ  lreal 372.0", mos);
        Assert.Contains(" LD   %SW78\r\n ILDF", mos);
        Assert.Contains(" LD   B_House_clock~unit\r\n ULDF\r\n DIDF\r\n FLOD", mos);
        Assert.Contains(" LD   udint 100\r\n WR   B_House_clock~unit\r\n LD   udint 65536\r\n WR   B_House_clock~modulus\r\n", mos);   // fast: whole 100 ms periods
        Assert.DoesNotContain("TaktRevision\r\n XOR", mos);
        // P 64: the marker moves by one, or up to its clock value when that lies ahead (locked to the clock, no slip)
        Assert.Contains(" WRY  House_export_clock\r\n LDY  House_export_clock\r\n LD   TaktExport~fast~mark\r\n SUB\r\n"
                        + " LD   udint $0000FFFF\r\n AND\r\n LD   udint 32768\r\n LT\r\n"
                        + " JMC  M_House_export_L0\r\n LDY  House_export_clock\r\n WR   TaktExport~fast~mark", mos);
        Assert.True(mos.IndexOf("WRX  servis~isOn", StringComparison.Ordinal) < mos.LastIndexOf("WR   TaktExport~fast~mark", StringComparison.Ordinal));
        Assert.Contains("P     64\r\n LEA  __root\r\n CAL  M_House_export", mos);
        var final = mos[mos.IndexOf("M_House_export:", StringComparison.Ordinal)..];
        Assert.True(final.IndexOf("WR   TaktExport~fast~House~pub~on", StringComparison.Ordinal)
                    < final.IndexOf("WR   TaktExport~fast~mark", StringComparison.Ordinal), "copies before the marker of their segment");
        Assert.True(final.IndexOf("CAL  M_Blind_Position", StringComparison.Ordinal)
                    < final.IndexOf("WR   TaktExport~every~mark", StringComparison.Ordinal));
        Assert.DoesNotContain("G_export_every_last", mos);                          // period 0: every cycle, no timer
    }

    [Fact]
    public void Layout_manifest_describes_the_export_root()
    {
        using var json = JsonDocument.Parse(Build(Example()).Layout!);
        var export = json.RootElement.GetProperty("export");
        Assert.Equal("TaktExport", export.GetProperty("root").GetString());
        var fast = export.GetProperty("segments")[0];
        Assert.Equal((0, 8, 5, 9), (fast.GetProperty("offset").GetInt32(), fast.GetProperty("dataOffset").GetInt32(),
            fast.GetProperty("dataLength").GetInt32(), fast.GetProperty("length").GetInt32()));
        var objects = json.RootElement.GetProperty("objects").EnumerateArray().Select(o => o.GetProperty("name").GetString()).ToList();
        Assert.Contains("TaktExport", objects);
        Assert.Contains("TaktExportPrivate", objects);
    }

    [Fact]
    public void Segments_without_data_do_not_exist()
    {
        var export = Build(With(Light.Replace(", Segment = \"slow\"", "") + Prog("", "[Web] DimmableLight a;"))).Export!;
        Assert.Equal(["fast"], export.Segments.Select(s => s.Name));
    }

    private const string Cover = """
        [Device("cover")]
        type Blind
        {
            int value;
            [Status("position")] int Position => value;
            [Status("tilt"{0})] int Tilt => value;
        }
        """;

    [Fact]
    public void Two_properties_of_one_field_share_its_cell_in_one_segment()
    {
        var export = Build(With(Cover.Replace("{0}", "") + Prog("", "[Web] Blind b;"))).Export!;
        var cells = export.Properties.Select(r => (r.Cell, r.Offset, r.Storage)).Distinct().ToList();
        Assert.Single(cells);
        Assert.Equal(ExportStorage.Field, cells[0].Storage);
        Assert.Equal(4, export.Segments.Single().DataLength);
    }

    [Fact]
    public void Two_properties_of_one_field_in_two_segments_copy_the_second()
    {
        var export = Build(With(Cover.Replace("{0}", ", Segment = \"slow\"") + Prog("", "[Web] Blind b;"))).Export!;
        Assert.Equal(ExportStorage.Field, export.Properties.Single(r => r.Property == "position").Storage);
        Assert.Equal(ExportStorage.FieldCopy, export.Properties.Single(r => r.Property == "tilt").Storage);
    }

    [Fact]
    public void Large_segment_is_a_warning_for_web_pages()
    {
        var result = Build(With(Cover.Replace("{0}", "") + Prog("", "[Web] Blind[2100] b;")));
        var d = Assert.Single(result.Diagnostics, d => d.Code == "TK5019");
        Assert.Contains("8408 bytes", d.Message);
    }

    [Fact]
    public void Export_root_name_is_reserved()
    {
        var c = With(Light + Prog("", "[Web] DimmableLight a;", "[Public] global int TaktExport;"));
        var (_, diagnostics) = IrLowering.Lower(c, "T");
        Assert.Contains(diagnostics, d => d.Code == "TK9001" && d.Message.Contains("export root"));
    }

    [Fact]
    public void Revision_is_published_with_an_export_even_without_an_option()
    {
        var result = Build(With(Light + Prog("", "[Web] DimmableLight a;")), revision: null);
        Assert.Contains("TaktRevision {PUBLIC_OUT} : UDINT;", result.PublicSt);
        Assert.Contains(" LD   udint 0", result.Text);
    }
}
