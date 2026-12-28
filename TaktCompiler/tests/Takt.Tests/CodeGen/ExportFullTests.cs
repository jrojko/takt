using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-091: export strategy full – the exported declaration moves as one block into its segment of TaktExport, its owner keeps a
/// pointer; properties stored in the instance are read inside the block, the others are materialized after it.
/// </summary>
public class ExportFullTests : SemanticTestBase
{
    private const string Light = """
        [Device("light")]
        type DimmableLight
        {
            bool isOn;
            byte level = 100;
            int pulses;

            [Control("on")]
            bool On { get => isOn; set => isOn = value; }

            [Control("brightness", Max = 100)]
            byte Brightness { get => level; set { level = value <= 100 ? value : (byte)100; } }
        }
        """;

    private static Compilation With(string source, ExportOptions? export = null)
    {
        var c = Compile(source, options: new CompilationOptions { Export = export ?? ExportOptions.Default });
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
        var project = TaktProject.Load(RepoPath("tests", "verify", "ExportFull.taktproj"));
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
        Golden(IrPrinter.Print(result.Module!), "ExportFull.ir.txt");
        Golden(result.Text!, "ExportFull.mos.txt");
        Golden(result.PublicSt!, "ExportFull.public.st.txt");
        Golden(result.Layout!, "ExportFull.layout.json.txt");
    }

    [Fact]
    public void Exported_instance_is_a_block_in_its_segment_and_the_owner_holds_a_pointer()
    {
        var result = Build(With(Light + Prog("a.On = true;", "[Web] DimmableLight a; DimmableLight b;")));
        Assert.Contains("self : ARRAY[0..5] OF BYTE;", result.PublicSt);   // bool 1 B + byte 1 B + int 4 B
        Assert.Contains("pointer a", result.Text);
        Assert.Contains("T_DimmableLight b", result.Text);                 // not exported: stays in the program instance
        Assert.Contains("LEA  TaktExport~fast~P~a~self", result.Text);
        var block = Assert.Single(result.Export!.Instances);
        Assert.Equal(("P.a", "fast", 0, 6, 1), (block.Instance, block.Segment, block.Offset, block.ElementSize, block.Count));
        Assert.DoesNotContain(result.Export.Instances, i => i.Instance == "P.b");
        var on = result.Export.Properties.Single(r => r.Property == "on");
        Assert.Equal((ExportStorage.Field, ExportStrategy.Full, 0, (int?)0), (on.Storage, on.Strategy, on.Offset, on.Bit));
        var brightness = result.Export.Properties.Single(r => r.Property == "brightness");
        Assert.Equal((1, (int?)null, 1), (brightness.Offset, brightness.Bit, brightness.MemberOffset));
    }

    [Theory]
    [InlineData(65531, true)]
    [InlineData(65532, false)]
    public void Segment_length_includes_four_bytes_in_the_uint_length_field(int dataBytes, bool fits)
    {
        // Six bytes for DimmableLight; pad a single full instance, not thousands of entities.
        var source = Light.Replace("int pulses;", $"int pulses; byte[{dataBytes - 6}] padding;")
            + Prog("", "[Web] DimmableLight lamp;");
        var result = XProBackend.Build(With(source), "T", new XProOptions(Generator: "takt-test", Revision: 1));
        if (fits)
        {
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Equal(65535, Assert.Single(result.Export!.Segments).LengthField);
            Assert.Contains(result.Diagnostics, d => d.Code == "TK5019" && !d.IsError);
        }
        else
        {
            Assert.False(result.Success);
            Assert.Contains(result.Diagnostics, d => d.Code == "TK5018" && d.IsError);
        }
    }

    [Fact]
    public void Component_array_is_one_block_with_its_elements_one_after_another()
    {
        var result = Build(With(Light + Prog("lights[1].Brightness = 3;", "[Web] DimmableLight[3] lights;")));
        var block = Assert.Single(result.Export!.Instances);
        Assert.Equal((3, 18, "P.lights"), (block.Count, block.Size, block.Instance));
        Assert.Equal(["P.lights[0]", "P.lights[1]", "P.lights[2]"], block.Elements.ToArray());
        Assert.Equal([1, 7, 13], result.Export.Properties.Where(r => r.Property == "brightness").Select(r => r.Offset));
        Assert.Contains("ARRAY[0..17] OF BYTE", result.PublicSt);
    }

    [Fact]
    public void Properties_without_storage_in_the_block_are_materialized_after_it()
    {
        var source = """
            global int src;
            [Device("light")]
            type PubLight { [Public] bool state; [Control("on")] bool On { get => state; set => state = value; } }
            [Device("cover")]
            type Blind {
                in int tiltSource;
                short pos;
                [Status("position")] short Position { get => (short)(pos / 10); }
                [Status("tilt")] int Tilt { get => tiltSource; }
                [Command("open")] void Open() { pos = 1000; }
                [Command("close")] void Close() { pos = 0; }
                [Command("stop")] void Stop() { }
                [Command("set_position")] void SetPosition(short position) { pos = position; }
            }
            """ + Prog("", "[Web] PubLight pub; [Web] Blind blind = { tiltSource = src };");
        var export = Build(With(source)).Export!;
        Assert.Equal(ExportStorage.FieldCopy, export.Properties.Single(r => r.Instance == "P.pub").Storage);
        Assert.Equal(ExportStorage.Getter, export.Properties.Single(r => r.Property == "position").Storage);
        Assert.Equal(ExportStorage.Port, export.Properties.Single(r => r.Property == "tilt").Storage);
        Assert.All(export.Properties, r => Assert.Equal(ExportStrategy.Full, r.Strategy));
        // the block holds the references (ports, the pointer of the [Public] field): reported, they are no values
        Assert.Equal([0], export.Instances.Single(i => i.Instance == "P.pub").Addresses.ToArray());
        Assert.Equal([0], export.Instances.Single(i => i.Instance == "P.blind").Addresses.ToArray());
        // a materialized cell lies after its block
        var blind = export.Instances.Single(i => i.Instance == "P.blind");
        Assert.All(export.Properties.Where(r => r.Instance == "P.blind"), r => Assert.True(r.Offset >= blind.Offset + blind.Size));
    }

    [Fact]
    public void Full_and_split_share_a_segment()
    {
        var source = Light + """
            [Device("light", Strategy = "split")]
            type SplitLight { bool isOn; [Control("on")] bool On { get => isOn; set => isOn = value; } }
            """ + Prog("", "[Web] DimmableLight a; [Web] SplitLight s;");
        var export = Build(With(source)).Export!;
        Assert.Equal(ExportStrategy.Split, export.Properties.Single(r => r.Instance == "P.s").Strategy);
        Assert.Equal(ExportStrategy.Full, export.Properties.First(r => r.Instance == "P.a").Strategy);
        Assert.Single(export.Segments);
        Assert.Equal(7, export.Segments[0].DataLength);   // block 6 B + split cell 1 B
    }

    [Fact]
    public void Nested_exported_instance_moves_out_of_every_owner()
    {
        var source = Light + "type Room { int visits; [Web] DimmableLight light; }" + Prog("rooms[1].light.On = true;", "Room[2] rooms;");
        var result = Build(With(source));
        Assert.Equal(["P.rooms[0].light", "P.rooms[1].light"], result.Export!.Instances.Select(i => i.Instance));
        Assert.Contains("WRX  rooms[1]~light", result.Text);
    }

    [Fact]
    public void Owner_reads_a_member_of_a_moved_instance_through_the_layout_instance()
    {
        var result = Build(With(Light + Prog("g = a.pulses;", "[Web] DimmableLight a;", "global int g;")));
        Assert.Contains("#reg T_DimmableLight L_T_DimmableLight", result.Text);
        Assert.Contains("LD   O_T_DimmableLight", result.Text);
        Assert.Contains("\"kind\": \"instance\"", result.Layout);
    }

    [Fact]
    public void Owner_reaches_a_member_of_an_element_of_a_moved_array()
    {
        var result = Build(With(Light + Prog("lights[1].pulses = lights[1].pulses + 1; g = lights[1].pulses;", "[Web] DimmableLight[2] lights;", "global int g;")));
        Assert.Contains("MUL  __sizeof(T_DimmableLight)", result.Text);
        Assert.Contains("LD   O_T_DimmableLight", result.Text);
    }

    [Fact]
    public void Full_instances_have_commands()
    {
        var commands = Build(With(Light + Prog("", "[Web] DimmableLight a;"))).Export!.Commands!;
        Assert.Equal(["on", "brightness"], commands.Commands.Select(c => c.Name));
    }

    [Fact]
    public void Instance_type_without_a_verified_layout_is_an_error()
    {
        var source = """
            interface ILamp { void Off(); }
            type Lamp : ILamp { bool isOn; void Off() { isOn = false; } }
            [Device("light")]
            type Relay { ref ILamp lamp; bool isOn; [Control("on")] bool On { get => isOn; set => isOn = value; } }
            """ + Prog("", "Lamp l; [Web] Relay r = { lamp = &l };");
        var result = XProBackend.Build(With(source), "T", new XProOptions(Generator: "takt-test"));
        var d = Assert.Single(result.Diagnostics, d => d.Code == "TK5020");
        Assert.Contains("'P.r'", d.Message);
        Assert.Contains("lamp", d.Message);
        Assert.Contains("split", d.Message);
    }

    [Fact]
    public void Device_types_without_selected_instances_change_nothing()
    {
        // D-091: strategy full adds nothing to a program without an exported instance (byte-identical output)
        var marked = Light + Prog("a.On = true; b.Brightness = 7;", "DimmableLight a; DimmableLight b;");
        var plain = string.Join('\n', marked.Split('\n').Select(l => l.TrimStart().StartsWith('[') ? "" : l));
        var withAttributes = Build(With(marked), revision: null);
        var without = Build(With(plain), revision: null);
        Assert.Null(withAttributes.Export);
        Assert.Equal(without.Text, withAttributes.Text);
        Assert.Equal(without.PublicSt, withAttributes.PublicSt);
        Assert.Equal(without.Layout, withAttributes.Layout);
    }
}
