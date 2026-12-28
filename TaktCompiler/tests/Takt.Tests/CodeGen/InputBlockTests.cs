using System.Text.Json.Nodes;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;

namespace Takt.Tests.CodeGen;

/// <summary>D-105: [Input] fields that Home Assistant writes with one request.</summary>
public class InputBlockTests
{
    private const string Solar = """
        enum Mode : byte { Off, Heating = 4 }
        [Device] type Solar
        {
            [Input(Name = "Panely", Unit = "W", Min = 0, Max = 30000)] float PvPower;
            byte seen;
            time age = 5min;
            [Input] Mode State;
            [Sensor(DeviceClass = "connectivity")] bool Fresh => age < 5min;
            [Input(Min = -5)] short Level;
            [InputMark] byte received;
            void Takt()
            {
                if (received != seen) { seen = received; age = 0ms; }
                else if (age < 5min) { age = age + Cycle.Delta; }
            }
        }
        [Light] type Lamp { bool on; bool IsOn { get => on; set => on = value; } }
        program House
        {
            [Expose("lamp"), Slow] Lamp lamp;
            [Expose("fve", Name = "Fotovoltaika"), Slow] Solar solar;
            Solar spare;
            [Expose("dva")] Solar[2] pair;
            void Takt() { solar.Takt(); spare.Takt(); }
        }
        """;

    [Fact]
    public void Inputs_and_the_mark_form_one_block_of_the_instance()
    {
        var catalog = Resolved(Solar);
        var ids = catalog.ContractCatalog!.Instances.Where(i => i.Input is not null).Select(i => i.Id);
        Assert.Equal(["fve", "dva[0]", "dva[1]"], ids);

        var blocks = JsonNode.Parse(HaExport.Write(catalog, null))!["input_blocks"]!.AsArray();
        Assert.Equal(3, blocks.Count);
        var block = blocks[0]!;
        Assert.Equal("Fotovoltaika", (string?)block["name"]);
        var start = (int)block["address"]!;
        Assert.Equal(8, (int)block["size"]!);
        Assert.Equal(start + 7, (int)block["mark_address"]!);
        var values = block["values"]!.AsArray();
        Assert.Equal([("PvPower", "REAL", 0), ("State", "USINT", 4), ("Level", "INT", 5)],
            values.Select(v => ((string)v!["name"]!, (string)v["type"]!, (int)v["address"]! - start)));
        Assert.Equal(30000, (double)values[0]!["max"]!);
        Assert.Equal(4, (int)values[1]!["options"]!["Heating"]!);
        Assert.Equal((-5d, 32767d), ((double)values[2]!["min"]!, (double)values[2]!["max"]!));
    }

    [Fact]
    public void Inputs_are_read_by_the_web_and_have_no_command()
    {
        var catalog = Resolved(Solar);
        var solar = catalog.ContractCatalog!.Instances.Single(i => i.Id == "fve");
        var power = solar.Entities.Single(e => e.Key == "PvPower");
        Assert.Equal(["web"], power.Clients);
        Assert.Equal("Panely", power.Name);
        var value = Assert.Single(power.Properties).Value;
        Assert.Null(value.WriteCommand);
        Assert.Equal(solar.Input!.Values[0].Placement, value.Placement);
        Assert.Equal("slow", value.Placement!.Segment);
        Assert.DoesNotContain(catalog.Commands!.Table, c => c.Device.Contains("fve", StringComparison.Ordinal));

        var ha = HaExport.Write(catalog, null);
        Assert.DoesNotContain("contract:fve:PvPower", ha);
        Assert.Contains("contract:fve:Fresh", ha);
        var web = System.Text.Encoding.UTF8.GetString(WebExport.Files(catalog, WebBindings.Full).Single(f => f.Name == WebExport.Bindings).Content);
        Assert.Contains("PvPower", web);
        Assert.DoesNotContain("markSource", web);
    }

    [Fact]
    public void A_program_with_inputs_only_has_a_home_assistant_file()
    {
        var catalog = Resolved("""
            type T { [Input] float A; [InputMark] byte m; }
            program P { [Expose("t")] T t; void Takt() { } }
            """);
        Assert.True(HaExport.Applies(catalog));
        var file = JsonNode.Parse(HaExport.Write(catalog, null))!;
        Assert.Empty(file["devices"]!.AsArray());
        Assert.NotEmpty(file["segments"]!.AsArray());
        Assert.Single(file["input_blocks"]!.AsArray());
    }

    [Theory]
    [InlineData("[Input] float A;", "requires one [InputMark]")]
    [InlineData("[InputMark] byte m;", "requires an [Input] field")]
    [InlineData("[Input] float A; [InputMark] int m;", "requires a byte field")]
    [InlineData("[Input] float A; [InputMark] byte m; [InputMark] byte n;", "single [InputMark]")]
    [InlineData("[Input] bool A; [InputMark] byte m;", "requires a number or an enum field")]
    [InlineData("[Input] string[8] A; [InputMark] byte m;", "requires a number or an enum field")]
    [InlineData("[Input, Fast] float A; [InputMark] byte m;", "cannot be combined with [Fast]")]
    [InlineData("[Input, Public] float A; [InputMark] byte m;", "cannot be combined with [Public]")]
    [InlineData("[Input(Min = 5, Max = 1)] float A; [InputMark] byte m;", "no representable value")]
    [InlineData("[Input] float A { get => 1.0; } [InputMark] byte m;", "Input")]
    public void Invalid_blocks_are_diagnosed(string members, string message) => Fails($"type T {{ {members} }}", "[Expose(\"t\")] T t;", message);

    [Fact]
    public void A_block_must_fit_one_write()
    {
        string Type(int count) => $"type T {{ {string.Concat(Enumerable.Range(0, count).Select(i => $"[Input] float V{i}; "))} [InputMark] byte m; }}";
        Fails(Type(62), "[Expose(\"t\")] T t;", "at most 246");
        Assert.Equal(245, (int)JsonNode.Parse(HaExport.Write(Resolved(Type(61) + " program P { [Expose(\"t\")] T t; void Takt() { } }"), null))!
            ["input_blocks"]![0]!["size"]!);
    }

    [Fact]
    public void Full_strategy_is_refused() =>
        Fails("type T { [Input] float A; [InputMark] byte m; }", "[Expose(\"t\"), Full] T t;", "cannot be used with [Input]");

    private static void Fails(string type, string member, string message)
    {
        var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("input-test.takt",
            $"{type} program P {{ {member} void Takt() {{ }} }}")]);
        Assert.Contains(diagnostics, d => d.IsError && d.ToString().Contains(message, StringComparison.Ordinal));
    }

    private static ExportCatalog Resolved(string source)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("input-test.takt", source)]);
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        var generated = XProBackend.Build(compilation!, compilation!.Program!.Name);
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        return ExportCatalog.Create(compilation.DeviceExports, generated.Export!, compilation.Options.Export, "P", "F2", 1,
            ExportCatalog.Hash(generated.Layout!), new CatalogController("p", "P"))
            .WithContracts(ContractCatalog.Create(compilation)).Resolve(100, generated.Export!.Commands is null ? null : 2000, 3000).WithDirectAddresses();
    }
}
