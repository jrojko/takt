using System.Text.Json;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Tests.Semantics;
using Takt.Interop.Mosaic;

namespace Takt.Tests.CodeGen;

/// <summary>D-075: layout rule of Mosaic, constant member offsets over a reference, the layout manifest and the project option.</summary>
public class ConstantOffsetTests : SemanticTestBase
{
    [Fact]
    public void Packed_arrays_in_sibling_records_use_separate_origins()
    {
        var map = MosaicMap.Parse("""
            R 4 : 42 =T_BOX Z
            R4 > USINT Z~PREFIX
            R5.0 >> BOOL Z~ROWS[0]{0}~A
            R6.0 >> BOOL Z~ROWS[0]{0}~I
            R2.0 >> BOOL Z~ROWS[0]{0}~BITS[0]{0}
            R18.0 >> BOOL Z~ROWS[1]{1}~A
            R19.0 >> BOOL Z~ROWS[1]{1}~I
            R2.0 >> BOOL Z~ROWS[1]{1}~BITS[0]{0}
            R3.0 >> BOOL Z~ROWS[1]{1}~BITS[8]{8}
            R22.0 >> BOOL Z~ROWS[1]{1}~LAST
            """.Split('\n'));
        Assert.Equal(7, map.Find("Z~ROWS[0]~BITS[0]")?.Byte);
        Assert.Equal(20, map.Find("Z~ROWS[1]~BITS[0]")?.Byte);
        Assert.Equal(21, map.Find("Z~ROWS[1]~BITS[8]")?.Byte);
        Assert.Equal(22, map.Find("Z~ROWS[1]~LAST")?.Byte);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("byte value;", false)]
    public void Empty_padding_has_storage_but_cannot_be_omitted_from_a_public_mirror(string member, bool empty)
    {
        var types = $"struct Pad {{ {member} }} struct S {{ Pad[3] head; int b; int c; }} ";
        const string use = "void Use(ref S x) { x.c = x.b; } ";
        var result = Build(types + use + "program House { S s; void Takt() { Use(ref s); } }", true);
        Assert.Contains(" ADD  3 ", result.Text!);
        Assert.Contains(" ADD  7 ", result.Text!);
        Assert.Equal(empty, result.Layout!.Contains("__empty", StringComparison.OrdinalIgnoreCase));
        var pub = Compile(types + use + "[Public] global S data; [Public] global int guard; " +
            "program House { void Takt() { S a; guard = 257; data = a; Use(ref data); } }");
        Assert.Equal(empty, pub.Diagnostics.Any(d => d.Code == "TK5009"));
        Assert.Equal(empty, pub.HasErrors);
    }

    [Fact]
    public void Struct_offsets_are_relative_to_the_map_header()
    {
        const string layout = """{"objects":[{"kind":"struct","name":"Z_T_S","cells":[["~B",1,null],["~C",5,null]]}]}""";
        string[] fields = [" RL5 > DINT Z_T_S~B", " RL9 > DINT Z_T_S~C"];
        bool Verify(string header) => LayoutVerifier.Verify(layout, MosaicMap.Parse([header, .. fields])).Ok;
        Assert.True(Verify("R 4 : 12 =T_S Z_T_S"));
        Assert.False(Verify("R 3 : 12 =T_S Z_T_S"));
        Assert.False(Verify("R 4 : 8 =T_S Z_T_S"));
        Assert.False(Verify(""));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4, true)]
    [InlineData(8, true)]
    public void Packed_arrays_keep_one_origin_across_the_block_base(int start, bool prefix)
    {
        var lines = new List<string> { "R 4 : 12 =T_S DATA" };
        if (prefix) lines.Add(" RL4 > DINT DATA~A");
        for (var i = 0; i <= 32; i++)
            lines.Add($" R{start + i / 8}.{i % 8} > BOOL DATA~BITS[{i}]{{{i}}}");
        var map = MosaicMap.Parse(lines);
        var first = prefix ? 8 : 4;
        for (var i = 0; i <= 32; i++)
            Assert.Equal(new MosaicMap.Cell("BOOL", first + i / 8, i % 8), map.Find($"DATA~BITS[{i}]"));
    }

    private const string Types = "struct In { bool x; int y; }\n"
        + "struct S { bool a; byte b; bool c; bool d; short e; bool f; int g; string[8] t; bool[3] fl; In inner; byte last; }\n";

    private static XProBackend.Result Build(string source, bool constantOffsets)
        => XProBackend.Build(Ok(source), "T", new XProOptions(Generator: "takt-test") { ConstantOffsets = constantOffsets });

    private static StructLayout.Layout LayoutOf(string source, string name)
    {
        var compilation = Ok(source);
        var (module, _) = IrLowering.Lower(compilation, "T");
        var structs = module!.Structs.ToDictionary(s => s.Name);
        return new StructLayout(structs).Of(name)!;
    }

    [Fact]
    public void Members_are_packed_in_declaration_order_and_consecutive_bools_share_a_byte()
    {
        var layout = LayoutOf(Types + Prog("g.a = true;", "", "global S g;"), "S");
        Assert.Equal(new StructLayout.Member(0, 0), layout.Members["a"]);
        Assert.Equal(new StructLayout.Member(1, null), layout.Members["b"]);
        Assert.Equal(new StructLayout.Member(2, 0), layout.Members["c"]);
        Assert.Equal(new StructLayout.Member(2, 1), layout.Members["d"]);
        Assert.Equal(new StructLayout.Member(3, null), layout.Members["e"]);
        Assert.Equal(new StructLayout.Member(5, 0), layout.Members["f"]);
        Assert.Equal(new StructLayout.Member(6, null), layout.Members["g"]);
        Assert.Equal(new StructLayout.Member(10, null), layout.Members["t"]);   // string[8] = 9 bytes
        Assert.Equal(new StructLayout.Member(19, null), layout.Members["fl"]);  // bool[3] = 1 byte
        Assert.Equal(new StructLayout.Member(20, null), layout.Members["inner"]);
        Assert.Equal(new StructLayout.Member(25, null), layout.Members["last"]);   // inner = 1 + 4 bytes
        Assert.Equal(26, layout.Size);
    }

    [Fact]
    public void A_member_over_a_reference_gets_a_constant_offset_only_when_the_option_is_on()
    {
        const string source = "struct S { bool a; int b; int c; }\nvoid Use(ref S x) { x.c = x.b; }\n"
            + "program Main { S s; void Takt() { Use(ref s); } }";
        var off = Build(source, false);
        var on = Build(source, true);
        Assert.True(off.Success && on.Success, string.Join("; ", off.Diagnostics.Concat(on.Diagnostics)));
        Assert.DoesNotContain("D-075", off.Text!);
        Assert.Contains("layout rule D-075", on.Text!);
        Assert.Contains(" ADD  5", on.Text!);   // c: bool a = 1 byte, b = 4 bytes
        Assert.Contains(" ADD  1", on.Text!);   // b
        Assert.True(on.Text!.Length < off.Text!.Length);
    }

    [Fact]
    public void The_manifest_lists_the_sample_instance_and_the_cells_of_the_struct()
    {
        const string source = "struct S { bool a; bool b; int c; }\nvoid Use(ref S x) { x.c = 1; x.b = true; }\n"
            + "program Main { S s; void Takt() { Use(ref s); } }";
        var result = Build(source, true);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        using var json = JsonDocument.Parse(result.Layout!);
        Assert.Equal(1, json.RootElement.GetProperty("rule").GetInt32());
        var obj = json.RootElement.GetProperty("objects").EnumerateArray().Single(o => o.GetProperty("kind").GetString() == "struct");
        var cells = obj.GetProperty("cells").EnumerateArray().ToDictionary(c => c[0].GetString()!, c => (c[1].GetInt32(), c[2].ValueKind == JsonValueKind.Null ? (int?)null : c[2].GetInt32()));
        Assert.Equal(3, cells.Count);
        Assert.Contains(cells, c => c.Key.EndsWith("a") && c.Value == (0, 0));
        Assert.Contains(cells, c => c.Key.EndsWith("b") && c.Value == (0, 1));
        Assert.Contains(cells, c => c.Key.EndsWith("c") && c.Value == (1, null));
    }

    [Fact]
    public void A_published_mirror_has_a_manifest_even_without_the_option_and_scalars_are_left_out()
    {
        var result = Build("struct S { bool a; byte b; }\n[Public] global S pub; [Public] global int n;" + Prog("pub.b = 1;"), false);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        using var json = JsonDocument.Parse(result.Layout!);
        var objects = json.RootElement.GetProperty("objects").EnumerateArray().ToList();
        var mirror = Assert.Single(objects);
        Assert.Equal("mirror", mirror.GetProperty("kind").GetString());
        Assert.Equal(2, mirror.GetProperty("cells").GetArrayLength());
    }

    [Fact]
    public void A_struct_with_a_member_of_unverified_layout_keeps_the_runtime_offsets()
    {
        const string source = "struct S { word w; int c; }\nvoid Use(ref S x) { x.c = 1; }\nprogram Main { S s; void Takt() { Use(ref s); } }";
        var result = Build(source, true);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain("layout rule D-075", result.Text!);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(", \"constantOffsets\": true", true)]
    [InlineData(", \"constantOffsets\": false", false)]
    public void The_project_file_switches_the_option(string property, bool expected)
    {
        var path = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, $$"""{ "name": "P"{{property}} }""");
            var project = TaktProject.Load(path);
            Assert.Equal(expected, project.ConstantOffsets);
            Assert.Equal(expected, project.WithCommandLine(null, [], []).ConstantOffsets);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
