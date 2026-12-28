using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;

namespace Takt.Tests.CodeGen;

/// <summary>D-099 ([Expose] on an instance initializer) and D-100 (Clients of an entity).</summary>
public class NestedExposureTests
{
    private const string Lamps = """
        [Light] type Lamp { out bool relay; bool IsOn { get => relay; set => relay = value; } }
        global bool[3] outputs;
        type Floor
        {
            Lamp[3] lamps = [
                [Expose("s101", Name = "Vstup", Area = "Chodba")] { relay = outputs[0] },
                { relay = outputs[1] },
                [Expose("s103", Name = "Koupelna", Area = "Koupelna"), Slow] { relay = outputs[2] }
            ];
            Lamp porch = [Expose("s101ext", Name = "Venku")] { relay = outputs[1] };
            void Takt() { }
        }
        program House { Floor ground; void Takt() { ground.Takt(); } }
        """;

    [Fact]
    public void Elements_and_nested_fields_are_exposed_with_their_own_identity()
    {
        var compilation = Compile(Lamps);
        var catalog = Assert.IsType<ContractCatalog>(ContractCatalog.Create(compilation));
        Assert.Equal(["s101", "s103", "s101ext"], catalog.Instances.Select(i => i.Id));
        var first = catalog.Instances[0];
        Assert.Equal("House.ground.lamps[0]", first.Path);
        Assert.Equal("Vstup", first.Name);
        Assert.Equal("Chodba", first.Area);
        Assert.Equal("Vstup", Assert.Single(first.Entities).Name);
        Assert.Equal("split", first.Strategy);
        Assert.Equal("House.ground.lamps[0].IsOn", first.Entities[0].Properties["IsOn"].Source);
        Assert.Equal("slow", catalog.Instances[1].Entities[0].Properties["IsOn"].Period);
        Assert.Equal("House.ground.porch", catalog.Instances[2].Path);
        Assert.Null(catalog.Instances[2].Area);

        var generated = XProBackend.Build(compilation, "House");
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        var layout = generated.Export!;
        Assert.Equal(3, layout.Properties.Length);
        Assert.Equal(6, layout.Commands!.Commands.Length);   // TurnOn and TurnOff of each lamp
    }

    [Fact]
    public void Identity_follows_the_id_not_the_position_of_the_element()
    {
        const string first = "[Expose(\"s101\", Name = \"Vstup\", Area = \"Chodba\")] { relay = outputs[0] },";
        const string second = "{ relay = outputs[1] },";
        var reordered = Lamps.Replace(first, "#").Replace(second, first).Replace("#", second);
        Assert.NotEqual(Lamps, reordered);
        var catalog = Assert.IsType<ContractCatalog>(ContractCatalog.Create(Compile(reordered)));
        var entrance = Assert.Single(catalog.Instances, i => i.Id == "s101");
        Assert.Equal("House.ground.lamps[1]", entrance.Path);
    }

    [Theory]
    [InlineData("Lamp[1] lamps = [[Expose] { relay = x }];", "requires an explicit instance id")]
    [InlineData("Lamp[1] lamps = [[Expose(Name = \"x\")] { relay = x }];", "requires an explicit instance id")]
    [InlineData("Lamp[2] lamps = [[Expose(\"a\")] { relay = x }, [Expose(\"a\")] { relay = x }];", "instance id 'a' is already used")]
    [InlineData("Lamp[1] lamps = [[Slow] { relay = x }];", "requires [Expose] on the same instance initializer")]
    [InlineData("Lamp[1] lamps = [[Full] { relay = x }];", "is not valid on an instance initializer")]
    [InlineData("Lamp[1] lamps = [[Public] { relay = x }];", "is not valid on an instance initializer")]
    [InlineData("[Expose] Lamp[1] lamps = [[Expose(\"a\")] { relay = x }];", "already exposed on its declaration")]
    [InlineData("Dumb[1] dumb = [[Expose(\"a\")] { }];", "has no contract entities")]
    public void Invalid_initializer_exposures_are_diagnosed(string member, string message)
    {
        var source = $$"""
            [Light] type Lamp { out bool relay; bool IsOn { get => relay; set => relay = value; } }
            type Dumb { bool x; }
            global bool x;
            program P { {{member}} void Takt() { } }
            """;
        var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("nested-test.takt", source)]);
        Assert.Contains(diagnostics, d => d.IsError && d.ToString().Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Attributes_on_struct_initializers_are_rejected()
    {
        const string source = """
            struct S { int a; }
            global S s = [Expose("s")] { a = 1 };
            program P { void Takt() { } }
            """;
        var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("nested-test.takt", source)]);
        Assert.Contains(diagnostics, d => d.Code == "TK5002" && d.ToString().Contains("struct initializer", StringComparison.Ordinal));
    }

    [Fact]
    public void Web_only_entities_stay_out_of_the_home_assistant_slice_and_mailbox()
    {
        var compilation = Compile("""
            [Device, Switch(Clients = "web")]
            type Sauna
            {
                bool on;
                bool IsOn => on;
                void TurnOn() { on = true; }
                void TurnOff() { on = false; }
                [Sensor(Name = "Zapnuto")] bool Running => on;
                [Button(Name = "Vypnout")] void Stop() { on = false; }
            }
            program P { [Expose("sauna", Name = "Sauna")] Sauna sauna; void Takt() { } }
            """);
        var catalog = Assert.IsType<ContractCatalog>(ContractCatalog.Create(compilation));
        var entities = Assert.Single(catalog.Instances).Entities.ToDictionary(e => e.Key);
        Assert.Equal(["web"], entities["main"].Clients);
        Assert.Equal(["web", "ha"], entities["Running"].Clients);
        Assert.Equal(["web", "ha"], entities["Stop"].Clients);

        var generated = XProBackend.Build(compilation, "P");
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        var commands = generated.Export!.Commands!.Commands;
        Assert.All(commands.Where(c => c.Name.StartsWith("main.", StringComparison.Ordinal)), c => Assert.Equal(ExportTargets.Web, c.Targets));
        Assert.Equal(ExportTargets.Web | ExportTargets.HomeAssistant, Assert.Single(commands, c => c.Name == "Stop.Press").Targets);

        var resolved = ExportCatalog.Create(compilation.DeviceExports, generated.Export, compilation.Options.Export,
            "P", "F2", 1, ExportCatalog.Hash(generated.Layout!), new CatalogController("p", "P"))
            .WithContracts(catalog).Resolve(100, 200, 300);
        var ha = HaExport.Write(resolved, null);
        Assert.DoesNotContain("contract:sauna:main", ha);
        Assert.Contains("contract:sauna:Running", ha);
        Assert.Contains("contract:sauna:Stop", ha);
        Assert.Contains("\"clients\"", resolved.Write());
    }

    [Theory]
    [InlineData("[Expose(\"m\"), Number(Clients = \"ha, web\")] global byte m;", null)]
    [InlineData("[Expose(\"m\"), Number(Clients = \"panel\")] global byte m;", "unknown client 'panel'")]
    [InlineData("[WaterTank(Clients = \"ha\")] type Tank { float Level => 1.0; } program P { [Expose] Tank t; void Takt() { } }",
        "has no Home Assistant domain")]
    public void Clients_are_checked(string source, string? message)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.contract.json");
        try
        {
            File.WriteAllText(path, """
                {"schemaVersion":1,"id":"house.water_tank","attribute":"WaterTank","properties":{"Level":{"type":"number"},"Volume":{"type":"number","required":false}}}
                """);
            var options = new CompilationOptions { Contracts = EntityContracts.Load([path]) };
            var text = source.Contains("program", StringComparison.Ordinal) ? source : source + " program P { void Takt() { } }";
            var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("clients-test.takt", text)], options: options);
            if (message is null) Assert.DoesNotContain(diagnostics, d => d.IsError);
            else Assert.Contains(diagnostics, d => d.IsError && d.ToString().Contains(message, StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    private static Compilation Compile(string source)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("nested-test.takt", source)]);
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        return Assert.IsType<Compilation>(compilation);
    }
}
