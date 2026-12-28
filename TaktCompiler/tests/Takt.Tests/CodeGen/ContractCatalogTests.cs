using System.Text;
using System.Text.Json.Nodes;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

public class ContractCatalogTests
{
    [Theory]
    [InlineData("float", true)]
    [InlineData("double", false)]
    public void Group_checks_narrowed_real_before_dispatch(string type, bool checkReal)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.contract.json");
        try
        {
            File.WriteAllText(path, """
                {"schemaVersion":1,"id":"house.board","attribute":"Board","name":"Board",
                 "properties":{"Count":{"type":"integer"}},
                 "commands":{"Push":{"parameters":[{"name":"level","type":"number","min":0,"max":16777219}]}}}
                """);
            var c = Compile($$$"""
                interface IBoard {void Reset();}
                [Board] type PanelA : IBoard {int Count => 1; int x; void Push(int level){x=level;} void Reset(){}}
                [Board] type PanelB : IBoard {int Count => 1; {{{type}}} x; void Push({{{type}}} level){x=level;} void Reset(){}}
                program Main { [Expose, Split] PanelA first; [Expose, Split] PanelB second;
                    [Expose("both")] ref IBoard[] panels=[&first,&second]; void Takt(){} }
                """, new CompilationOptions { Contracts = EntityContracts.Load([path]) });
            var result = XProBackend.Build(c, "Main");
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            var text = result.Text!;
            Assert.Contains("16777219", text);
            Assert.Equal(checkReal, text.Contains("DFF", StringComparison.Ordinal));
            if (checkReal)
            {
                var last = text.LastIndexOf("DFF", StringComparison.Ordinal);
                var upper = text.IndexOf("16777219", last, StringComparison.Ordinal);
                Assert.True(upper > last && text.IndexOf("M_PanelA_Push", upper, StringComparison.Ordinal) > upper);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Example_resolves_custom_members_nested_entities_and_ordered_group()
    {
        var project = TaktProject.Load(ExamplePath("contracts", "ContractDemo.taktproj"));
        var (compilation, diagnostics) = ProjectLoader.Check(project);
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        var catalog = Assert.IsType<ContractCatalog>(ContractCatalog.Create(compilation!));
        Assert.Equal("WaterTank", catalog.Contracts["house.water_tank"].Attribute);
        var tank = Assert.Single(catalog.Instances, i => i.Path == "ContractDemo.rainwater");
        var main = Assert.Single(tank.Entities, e => e.Key == "main");
        var volume = Assert.Single(tank.Entities, e => e.Key == "VolumeLitres");
        Assert.Null(main.HaDomain);
        Assert.Equal("sensor", volume.HaDomain);
        Assert.Equal(main.Properties["Volume"].Source, volume.Properties["Value"].Source);
        Assert.Equal("fast", main.Properties["Level"].Period);
        Assert.Equal("slow", main.Properties["Volume"].Period);
        Assert.Equal(tank.Id, tank.DeviceId);

        var room = Assert.Single(catalog.Instances, i => i.Id == "livingRoom");
        var ceiling = Assert.Single(room.Entities, e => e.Key == "ceiling");
        Assert.Equal("takt.light", ceiling.ContractId);
        Assert.Equal("ContractDemo.livingRoom.ceiling.relay", ceiling.Commands["TurnOn"].Source);
        Assert.Equal("field", ceiling.Commands["TurnOn"].Binding);
        var blind = Assert.Single(catalog.Instances, i => i.Id == "blind");
        Assert.Equal("full", blind.Strategy);
        var position = blind.Entities.Single(e => e.Key == "main").Commands["SetPosition"];
        Assert.Equal("method", position.Binding);
        Assert.Equal("position", Assert.Single(position.Parameters).Name);
        Assert.Equal(100, position.Parameters[0].Max);

        var group = Assert.Single(catalog.Groups, group => group.Id == "ContractDemo.allLights");
        Assert.Equal(["ContractDemo.kitchen", "ContractDemo.garden", "ContractDemo.kitchen"], group.Members);
        Assert.Equal(["TurnOn", "TurnOff"], group.Commands.Select(c => c.Name));
        var heating = Assert.Single(catalog.Groups, group => group.Id == "heating");
        Assert.Equal(["off", "heat"], Assert.Single(Assert.Single(heating.Commands).Parameters).Options.Select(o => o.Code));
    }

    [Fact]
    public void Logical_catalog_preserves_value_types_and_uses_effective_writable_ranges()
    {
        var catalog = Catalog("""
            enum Mode { Idle = 10, Running = 20 }
            [Expose, Select] global Mode mode;
            [Expose, Time] global tod start;
            [Expose, Duration(Min = -1000)] global time delay;
            [Expose, Date] global date day;
            [Expose, DateTime] global dt when;
            [Expose, Number(Max = 1000)] global byte level;
            [Expose, Number(Step = 0.5)] global float target;
            program P { void Takt() { } }
            """);

        CatalogContractValue Value(string id) => catalog.Instances.Single(i => i.Id == id).Entities.Single().Properties.Values.Single().Value;
        Assert.Equal(["Idle", "Running"], Value("mode").Options.Select(o => o.Code));
        Assert.Equal([10L, 20L], Value("mode").Options.Select(o => o.Value));
        Assert.Equal(ContractValueType.Time, Value("start").Type);
        Assert.Equal(ContractValueType.Duration, Value("delay").Type);
        Assert.Equal(-1000, Value("delay").Min);
        Assert.Equal(ContractValueType.Date, Value("day").Type);
        Assert.Equal(ContractValueType.DateTime, Value("when").Type);
        Assert.Equal(0, Value("level").Min);
        Assert.Equal(255, Value("level").Max);
        Assert.Equal(1, Value("level").Step);
        Assert.Equal(0.5, Value("target").Step);
    }

    [Fact]
    public void Number_cannot_offer_fractional_steps_for_integer_storage()
    {
        const string source = "[Expose, Number(Step = 0.5)] global byte level; program P { void Takt() { } }";
        var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("contract-test.takt", source)]);
        var error = Assert.Single(diagnostics, d => d.IsError);
        Assert.Equal("TK5015", error.Code);
        Assert.Contains("Step", error.Message);
    }

    [Fact]
    public void Contract_attributes_generate_verified_transport_and_keep_direct_methods()
    {
        const string plain = """
            type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            program P { Lamp lamp; void Takt() { lamp.IsOn = true; } }
            """;
        const string annotated = """
            [Light] type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            program P { [Expose, Split] Lamp lamp; void Takt() { lamp.IsOn = true; } }
            """;
        var before = XProBackend.Build(Compile(plain), "P");
        var after = XProBackend.Build(Compile(annotated), "P");
        Assert.True(before.Success, string.Join("\n", before.Diagnostics));
        Assert.True(after.Success, string.Join("\n", after.Diagnostics));
        Assert.Null(before.Export);
        var layout = Assert.IsType<ExportLayout>(after.Export);
        Assert.Single(layout.Properties);
        Assert.Equal(2, layout.Commands?.Commands.Length);
        Assert.Contains(after.Module!.Functions, function => function.Name == "P.Takt");
        var compilation = Compile(annotated);
        var unresolved = ExportCatalog.Create(compilation.DeviceExports, layout, compilation.Options.Export,
            "P", "F2", 1, ExportCatalog.Hash(after.Layout!), new CatalogController("p", "P"))
            .WithContracts(ContractCatalog.Create(compilation));
        var resolved = unresolved.Resolve(100, 200, 300).WithDirectAddresses();
        var entity = Assert.Single(Assert.Single(resolved.ContractCatalog!.Instances).Entities);
        Assert.NotNull(entity.Properties["IsOn"].Placement!.Address);
        Assert.NotNull(entity.Commands["TurnOn"].CommandId);
        Assert.Null(resolved.Unresolve().ContractCatalog!.Instances.Single().Entities.Single().Properties["IsOn"].Placement!.Address);
        Assert.True(HaExport.Applies(resolved));
        Assert.Contains("contract:P.lamp:main", HaExport.Write(resolved, null));
        Assert.DoesNotContain("\"slots\"", HaExport.Write(resolved, null));
        Assert.DoesNotContain("\"slots\"", resolved.Write());
        Assert.Contains(WebExport.Bindings, WebExport.Files(resolved).Select(file => file.Name));
    }

    [Fact]
    public void Compact_web_bindings_keep_what_a_page_reads_and_full_ones_everything()
    {
        const string source = """
            [Light] type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            [Light(Clients = "ha")] type HaLamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            program P { [Expose, Split] Lamp lamp; [Expose, Split] HaLamp hidden; void Takt() { lamp.IsOn = true; hidden.IsOn = true; } }
            """;
        var compilation = Compile(source);
        var build = XProBackend.Build(compilation, "P");
        Assert.True(build.Success, string.Join("\n", build.Diagnostics));
        var resolved = ExportCatalog.Create(compilation.DeviceExports, Assert.IsType<ExportLayout>(build.Export), compilation.Options.Export,
            "P", "F2", 1, ExportCatalog.Hash(build.Layout!), new CatalogController("p", "P"))
            .WithContracts(ContractCatalog.Create(compilation)).Resolve(100, 200, 300).WithDirectAddresses();
        string Bindings(WebBindings form) => Encoding.UTF8.GetString(WebExport.Files(resolved, form).Single(f => f.Name == WebExport.Bindings).Content);
        var full = Bindings(WebBindings.Full);
        var compact = Bindings(WebBindings.Compact);
        Assert.Contains("\"haDomain\": \"light\"", full);
        Assert.Contains("hidden\"", full);
        Assert.True(compact.Length < full.Length / 2, $"{compact.Length} of {full.Length}");
        Assert.Equal(3, compact.Split('\n').Length);   // comment, assignment, final newline
        foreach (var gone in new[] { "haDomain", "stateClass", "clients", "\"source\"", "\"storage\"", "\"strategy\"", "null", "hidden\"" })
            Assert.DoesNotContain(gone, compact);
        var bindings = JsonNode.Parse(compact[(compact.IndexOf('{'))..compact.LastIndexOf(';')])!;
        var entity = bindings["contractCatalog"]!["instances"]![0]!["entities"]![0]!;
        var placement = entity["properties"]!["IsOn"]!["placement"]!;
        Assert.Equal("BOOL", placement["type"]!.GetValue<string>());
        Assert.NotNull(placement["address"]);
        Assert.NotNull(placement["offset"]);
        var turnOn = entity["commands"]!["TurnOn"]!;   // D-107: written by the page, the PLC has no id for it
        Assert.Null(turnOn["commandId"]);
        Assert.Matches(@"^__R\d+\.0_BOOL_i$", turnOn["direct"]![0]!["field"]!.GetValue<string>());
        Assert.Equal(1, turnOn["direct"]![0]!["value"]!.GetValue<int>());
        Assert.Equal(resolved.Revision, bindings["revision"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(ExportStrategy.Split)]
    [InlineData(ExportStrategy.Full)]
    public void Commands_of_array_elements_share_one_handler(ExportStrategy strategy)
    {
        // D-103: the ids stay in element order, the dispatcher computes the element from the id.
        var build = XProBackend.Build(Compile("""
            [Light, Checked] type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            program P {
                [Expose] Lamp first;
                Lamp[5] lamps = [ {}, [Expose("a")] {}, [Expose("b")] {}, [Expose("c")] {}, {} ];
                [Expose] Lamp last;
                void Takt() { } }
            """, new CompilationOptions { Export = ExportOptions.Default with { Strategy = strategy } }), "P");
        Assert.True(build.Success, string.Join("\n", build.Diagnostics));
        Assert.Equal(["first", "first", "last", "last", "a", "a", "b", "b", "c", "c"],
            build.Export!.Commands!.Commands.Select(c => c.Instance.Split(':', '.')[^1]));

        var body = Dispatcher(build.Text!);
        Assert.Equal(6, body.Split("CAL  M_Lamp_IsOn").Length - 1);   // on and off of first, the block and last
        body = body.ReplaceLineEndings("\n");
        Assert.Contains("LD   udint 5\n SUB\n", body);   // the block starts at id 5
        Assert.Contains("LD   udint 6\n LT\n", body);    // and has three elements with two commands
        Assert.Contains("LD   udint 1\n ADD\n", body);   // its first element is lamps[1]
        Assert.Contains("MUL  __sizeof(T_Lamp)", body);
    }

    [Fact]
    public void Commands_are_not_shared_across_a_gap()
    {
        var gap = XProBackend.Build(Compile("""
            [Light, Checked] type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } }
            program P { Lamp[4] lamps = [ [Expose("a"), Split] {}, [Expose("b"), Split] {}, {}, [Expose("c"), Split] {} ]; void Takt() { } }
            """), "P");
        Assert.True(gap.Success, string.Join("\n", gap.Diagnostics));
        Assert.DoesNotContain("__sizeof(T_Lamp)", Dispatcher(gap.Text!));
        Assert.Equal(6, Dispatcher(gap.Text!).Split("CAL  M_Lamp_IsOn").Length - 1);
    }

    [Theory]
    [InlineData("0.5", 1)]   // REAL represents 0.5 exactly: one check of the received value is enough
    [InlineData("0.1", 2)]   // it does not represent 0.1: the narrowed value is checked again
    public void Limits_are_checked_twice_only_when_real_cannot_represent_them(string limit, int checks)
    {
        var build = XProBackend.Build(Compile($$"""
            [Checked] type Controller { float level; [Number(Min = {{limit}}, Max = 8, Step = 0.1)] float Level { get => level; set => level = value; } }
            program P { [Expose, Split] Controller ctrl; void Takt() { } }
            """), "P");
        Assert.True(build.Success, string.Join("\n", build.Diagnostics));
        Assert.Equal(checks, Dispatcher(build.Text!).Split("lreal 8.0").Length - 1);
    }

    private static string Dispatcher(string text)
    {
        var start = text.IndexOf("M_P_command:", StringComparison.Ordinal);
        return text[start..text.IndexOf("M_P_command_end:", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void Full_before_split_does_not_expose_an_indirect_field_as_stored_data()
    {
        var compilation = Compile("""
            [Light] type Lamp { [Bind("IsOn")] bool relay; }
            program P { [Expose, Full] Lamp first; [Expose, Split] Lamp second; void Takt() { } }
            """);
        var generated = XProBackend.Build(compilation, "P");
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        var layout = generated.Export!;
        Assert.Equal(ExportStorage.FieldCopy, layout.Properties.Single(p => p.Instance == "<contract>:P.first").Storage);
        Assert.Equal(ExportStorage.Field, layout.Properties.Single(p => p.Instance == "<contract>:P.second").Storage);
    }

    [Fact]
    public void Button_without_state_has_a_revision_and_mailbox()
    {
        var compilation = Compile("""
            type Controller { [Button] void Reset() { } }
            program P { [Expose, Split] Controller ctrl; void Takt() { } }
            """);
        var generated = XProBackend.Build(compilation, "P");
        Assert.True(generated.Success, string.Join("\n", generated.Diagnostics));
        var layout = generated.Export!;
        Assert.Empty(layout.Properties);
        Assert.Single(layout.Segments);
        Assert.Single(layout.Commands!.Commands);
        Assert.Contains("TaktRevision", generated.PublicSt);
    }

    [Theory]
    [InlineData("string", 1, false)]
    [InlineData("integer", 7, false)]
    [InlineData("integer", 6, true)]
    public void Commands_are_bounded_numeric_slots(string type, int count, bool valid)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.contract.json");
        try
        {
            var parameters = Enumerable.Range(0, count).Select(i => new { name = $"v{i}", type });
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                schemaVersion = 1, id = "test.board", attribute = "Board", name = "Board",
                commands = new { Push = new { parameters } }
            }));
            if (valid) EntityContracts.Load([path]);
            else Assert.Contains(type == "string" ? "string command" : "6 argument",
                Assert.Throws<InvalidDataException>(() => EntityContracts.Load([path])).Message);
            var text = File.ReadAllText(ExamplePath("contracts", "Message.contract.json"));
            File.WriteAllText(path, text.Replace("\"string\"", "\"string\", \"access\": \"readWrite\""));
            Assert.Contains("read-only", Assert.Throws<InvalidDataException>(() => EntityContracts.Load([path])).Message);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("[Sensor(DeviceClass = \"temperature\")] global bool bad;", "incompatible")]
    [InlineData("[Cover] global bool bad;", "no compatible one-member contract")]
    [InlineData("[Light] type Lamp { bool relay; bool IsOn { get => relay; set => relay = value; } byte Red => 0; }", "feature 'rgb'")]
    [InlineData("[Cover] type Blind { bool IsClosed => true; int Open() { return 1; } }", "incompatible contract command signature")]
    [InlineData("[Expose(\"same\"), Number] global byte a; [Expose(\"same\"), Number] global byte b;", "instance id 'same' is already used")]
    [InlineData("[Device] type T { [Temperature] float value; } program P { [Expose, Full, Split] T unit; void Takt() {} }", "cannot be combined")]
    public void Invalid_contract_use_is_diagnosed(string source, string message)
    {
        var (_, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("contract-test.takt", source)]);
        Assert.Contains(diagnostics, d => d.IsError && d.ToString().Contains(message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"schemaVersion\":1,\"schemaVersion\":1,\"id\":\"custom.value\",\"attribute\":\"Value\",\"properties\":{\"Value\":{\"type\":\"number\"}}")]
    [InlineData("\"schemaVersion\":1,\"id\":\"custom.value\",\"attribute\":\"Value\",\"properties\":{\"Value\":{\"type\":\"number\"},\"Value\":{\"type\":\"bool\"}}")]
    [InlineData("\"schemaVersion\":1,\"id\":\"custom.value\",\"attribute\":\"Value\",\"properties\":{\"Value\":{\"type\":\"number\",\"unknown\":0}}")]
    [InlineData("\"schemaVersion\":1,\"id\":\"custom.value\",\"attribute\":\"Expose\",\"properties\":{\"Value\":{\"type\":\"number\"}}")]
    [InlineData("\"schemaVersion\":1,\"id\":\"custom.value\",\"attribute\":\"Sensor\",\"properties\":{\"Value\":{\"type\":\"integer\"}}")]
    public void Contract_library_rejects_malformed_or_conflicting_definitions(string fields)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{" + fields + "}");
            var error = Assert.Throws<InvalidDataException>(() => EntityContracts.Load([path]));
            Assert.Contains(path, error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Ha_read_plan_keeps_a_marker_straddling_the_frame_boundary_in_one_read()
    {
        var compilation = Compile("""
            [Expose, Fast, Sensor] global string[236] message;
            [Expose, Slow, Sensor] global bool ready;
            program P { void Takt() { } }
            """);
        var result = XProBackend.Build(compilation, "P");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var catalog = ExportCatalog.Create(compilation.DeviceExports, result.Export!, compilation.Options.Export,
            "P", "F2", 1, ExportCatalog.Hash(result.Layout!), new CatalogController("p", "P"))
            .WithContracts(ContractCatalog.Create(compilation)).Resolve(100, 200, 300);
        var reads = HaExport.Reads(catalog, catalog.Segments);
        Assert.Equal(ExportReport.EpsnetFrame - 1, catalog.Segments[0].Size);
        Assert.Equal(2, catalog.Segments.Count);
        Assert.All(catalog.Segments, s => Assert.Contains(reads, r =>
            r.Address <= s.Address && s.Address + sizeof(ushort) <= r.Address + r.Length));
        Assert.All(reads, r => Assert.InRange(r.Length, 1, ExportReport.EpsnetFrame));
        Assert.Equal(catalog.Segments.Sum(s => s.Size), reads.Sum(r => r.Length));
    }

    private static ContractCatalog Catalog(string source) => Assert.IsType<ContractCatalog>(ContractCatalog.Create(Compile(source)));

    private static Compilation Compile(string source, CompilationOptions? options = null)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new Takt.Syntax.Text.SourceText("contract-test.takt", source)], options: options);
        Assert.False(diagnostics.Any(d => d.IsError), string.Join("\n", diagnostics));
        return Assert.IsType<Compilation>(compilation);
    }
}
