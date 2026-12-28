using Takt.Cli;
using Takt.Compiler.Exports;

namespace Takt.Tests.Cli;

/// <summary>Editor data of the shared web / Home Assistant export for the VS Code extension (block 8): catalog and diagnostics while typing.</summary>
public class EditorExportsTests
{
    // every argument of every export attribute, in a program that compiles without diagnostics
    private const string AllArguments = """
        [Device("cover", Strategy = "split", Segment = "slow")]
        type Blind
        {
            short pos;
            [Status("position", Min = 0, Max = 100, Unit = "%", Segment = "fast")]
            short Position { get => pos; }
            [Command("open")]
            void Open() { pos = 100; }
        }

        [Device("light", Strategy = "split")]
        type Lamp
        {
            bool on;
            [Control("on", Segment = "slow")]
            bool On { get => on; set => on = value; }
        }

        program P
        {
            [Web(Name = "Žaluzie", Id = "zaluzie", Segment = "slow"),
             HaCover(Name = "Žaluzie", Id = "zaluzie", DeviceClass = "blind", Segment = "slow")] Blind zaluzie;
            [HaLight(Name = "Lampa", Id = "lampa", Segment = "fast")] Lamp lampa;
            void Takt() { }
        }
        """;

    private static readonly Dictionary<string, string[]> UsedArguments = new()
    {
        ["Device"] = ["Strategy", "Segment"],
        ["Status"] = ["Min", "Max", "Unit", "Segment"],
        ["Control"] = ["Min", "Max", "Unit", "Segment"],
        ["Command"] = [],
        ["Web"] = ["Name", "Id", "Segment"],
        ["HaLight"] = ["Name", "Id", "Segment"],
        ["HaCover"] = ["Name", "Id", "DeviceClass", "Segment"],
    };

    [Fact]
    public void Every_catalog_argument_is_accepted_by_the_compiler()
    {
        var result = EditorMembers.Analyze(null, AllArguments, null, null);

        Assert.True(result.Analyzed);
        Assert.Empty(result.Diagnostics);
        var catalog = Assert.IsType<EditorExports.Catalog>(result.Export);
        var legacy = catalog.Attributes.Where(a => UsedArguments.ContainsKey(a.Name)).ToArray();
        Assert.Equal(UsedArguments.Keys.Order(), legacy.Select(a => a.Name).Order());
        foreach (var attribute in legacy)
            Assert.Equal(UsedArguments[attribute.Name].Order(), attribute.Arguments.Select(a => a.Name).Order());
        // [Control] shares the argument check with [Status] (DeviceExports), so Min/Max/Unit on Status cover both
    }

    [Fact]
    public void Profiles_come_from_the_compiler_table_and_segments_from_the_project()
    {
        var options = new ExportOptions(ExportStrategy.Split, [new ExportSegmentOptions("rychly", 50)]);
        var catalog = EditorExports.For(options);

        Assert.Equal(DeviceProfiles.All.Keys.Order(StringComparer.Ordinal), catalog.Profiles.Select(p => p.Name));
        var cover = Assert.Single(catalog.Profiles, p => p.Name == "cover");
        Assert.Equal("HaCover", cover.HaAttribute);
        Assert.Equal("cover", cover.HaPlatform);
        Assert.Contains(cover.Properties, r => r is { Name: "position", Required: true, Status: true, Control: true, Value: "number" });
        var setPosition = Assert.Single(cover.Commands, c => c.Name == "set_position");
        Assert.Equal(["position", "tilt"], setPosition.Parameters.Select(p => p.Name));
        var light = Assert.Single(catalog.Profiles, p => p.Name == "light");
        Assert.Contains(light.Properties, r => r is { Name: "on", Status: false, Control: true, Value: "bool" });
        Assert.Equal([new EditorExports.Segment("rychly", 50)], catalog.Segments);
        Assert.Equal(["full", "split"], catalog.Attributes.Single(a => a.Name == "Device").Arguments.Single(a => a.Name == "Strategy").Values);
    }

    [Fact]
    public void Unparsable_text_still_carries_the_catalog()
    {
        var result = EditorMembers.Analyze(null, "[Device(\"light\")] type", null, null);

        Assert.NotNull(result.Export);
        Assert.Equal(["fast", "slow"], result.Export!.Segments.Select(s => s.Name));
        Assert.Contains(result.Export.Attributes, a => a.Name == "Expose");
        Assert.Equal(4, result.Export.Contracts.Count(c => c.Attribute == "Sensor"));
    }

    [Theory]
    [InlineData("[Device(\"lamp\")] type T { bool on; [Control(\"on\")] bool On { get => on; set => on = value; } }", "TK5013")]
    [InlineData("[Device(\"light\")] type T { bool on; [Status(\"on\")] bool On { get => on; } }", "TK5014")]
    [InlineData("[Device(\"light\")] type T { bool on; byte b; [Control(\"on\")] bool On { get => on; set => on = value; } [Control(\"brightness\", Max = 300)] byte B { get => b; set => b = value; } }", "TK5015")]
    [InlineData("type T { bool on; } program P { [Web] T t; void Takt() { } }", "TK5016")]
    [InlineData("[Device(\"light\", Segment = \"medium\")] type T { bool on; [Control(\"on\")] bool On { get => on; set => on = value; } }", "TK5017")]
    public void Export_diagnostics_are_reported_while_typing(string text, string code)
    {
        var result = EditorMembers.Analyze(null, text, null, null);

        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == code);
        Assert.Equal("error", diagnostic.Severity);
        Assert.InRange(diagnostic.Start, 0, text.Length);
        Assert.True(diagnostic.End > diagnostic.Start);
    }
}
