using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.Iec;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Interop;

/// <summary>I/O symbols from the IOConfigurator configuration (config.xml + descriptors), D-037.</summary>
public class IoConfiguratorTests : SemanticTestBase
{
    private static string Fixture => RepoPath("tests", "Takt.Tests", "TestData", "ioconfig", "IOConfigurator");

    [Theory]
    [InlineData("globals", "name")]
    [InlineData("io", "path")]
    public void Missing_catalog_types_report_the_entry(string section, string field)
    {
        string CatalogText(string item) => "{\"" + section + "\":[" + item + "]}";
        var entry = "{\"" + field + "\":\"Level\"";
        foreach (var item in new[] { "null", entry + "}", entry + ",\"type\":null}" })
        {
            var error = Assert.Throws<InvalidDataException>(() => SymbolCatalogFile.Parse(CatalogText(item), "test.json"));
            Assert.Contains($"test.json: {section}[0]", error.Message);
        }
        SymbolCatalogFile.Parse(CatalogText(entry + ",\"type\":\"DINT\"}"));
    }

    [Theory]
    [InlineData("BOOL", IecAccess.ReadWrite)]
    [InlineData("DINT", IecAccess.ReadOnly)]
    public void Conflicting_global_declarations_are_ambiguous_in_either_order(string type, IecAccess access)
    {
        var a = new IecVariable("Level", "DINT", IecAccess.ReadWrite, "ValueA");
        var b = a with { Type = type, Access = access };
        const string code = "program P {void Takt(){Level=7;}}";
        foreach (var entries in new[] { new[] { a, b }, new[] { b, a } })
            Expect(code, "TK1004", "Level", catalog: new IecCatalog([], entries, [], []));
        Ok(code, new IecCatalog([], [a, a with { Type = "dint" }], [], []));
    }

    [Fact]
    public void Scalar_member_cannot_be_indexed()
    {
        var dir = Directory.CreateTempSubdirectory("takt-io-").FullName;
        try
        {
            foreach (var f in Directory.GetFiles(Fixture)) System.IO.File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
            var config = Path.Combine(dir, "config.xml");
            var text = System.IO.File.ReadAllText(config, MlbReader.FileEncoding);
            System.IO.File.WriteAllText(config, text.Replace(".DI.DI1", ".DI.DI1[1]"), MlbReader.FileEncoding);
            var io = IoConfiguratorReader.Read(dir);
            Assert.Contains("non-array", Assert.Single(io.Errors));
            Assert.DoesNotContain(io.Symbols, s => s.Alias == "Tlacitko");
            Assert.Contains(io.Symbols, s => s.Alias == "Teplota");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static IecCatalog IoCatalog() => IecCatalog.Merge(
    [
        MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb")),
        IoConfiguratorReader.Read(Fixture).ToCatalog(),
    ]);

    [Fact]
    public void Aliases_get_iec_paths_types_and_directions_from_the_configuration_and_descriptors()
    {
        var io = IoConfiguratorReader.Read(Fixture);
        Assert.Empty(io.Errors);
        var actual = io.Symbols.Select(s => $"{s.Alias} {s.Path} {s.Type} {s.Access} {(s.Public ? "P" : "-")}{(s.PublicApi ? "A" : "-")}").ToList();
        Assert.Equal(
        [
            "Ch1Count r0_p0_UNI_CH1_IN.Count INT ReadOnly --",          // serial channel inherits rack/position of the CPU
            "EthCount UNI_ETH1_UNI0_IN.Count INT ReadOnly --",          // {CHANNEL} under an Ethernet = <ethernet>_<channel>
            "Tlacitko r0_p1_IN.DI.DI1 BOOL ReadOnly P-",                // member of a dictionary type (.tod)
            "Teplota r0_p1_IN.AI1 REAL ReadOnly --",
            "Rele r0_p1_OUT.DOs.DO3 BOOL ReadWrite PA",                  // #x7000 object = output
            "ModulOut r0_p1_OUT T_MOD_OUT ReadWrite --",                // whole image: structure type
            "Ventil r0_p1_OUT.DOs.DO1 BOOL ReadWrite --",
            "CibStat r0_p3_CIB_STAT T_STAT_ARRAY ReadOnly --",          // object of a dictionary (.tod), array type
            "Svetlo r9_p4_OUT.DOs.DO2 BOOL ReadWrite P-",               // CIB: rack 8 + rackOffset 1
            "SvetloStav r9_p4_IN.Stav BYTE ReadOnly --",
        ], actual);
        Assert.DoesNotContain(io.Symbols, s => s.Alias == "Vypnuto"); // device with enabled="false"
    }

    [Fact]
    public void Problems_of_the_configuration_are_reported_not_guessed()
    {
        var dir = Directory.CreateTempSubdirectory("takt-io-").FullName;
        try
        {
            foreach (var f in Directory.GetFiles(Fixture)) System.IO.File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
            var config = Path.Combine(dir, "config.xml");
            var text = System.IO.File.ReadAllText(config, MlbReader.FileEncoding)
                .Replace("_OUT.DOs.DO3\"", "_OUT.DOs.DO9\"")                      // unknown member
                .Replace("CDEV_T.tdd", "MISSING.tdd")                           // missing descriptor
                .Replace(">Teplota<", ">Tlacitko<");                            // duplicate alias
            System.IO.File.WriteAllText(config, text, MlbReader.FileEncoding);

            var io = IoConfiguratorReader.Read(dir);
            Assert.Contains(io.Errors, e => e.Contains("alias 'Rele' (IB-TEST): type 'TBIN_DO4' has no member 'DO9'", StringComparison.Ordinal));
            Assert.Contains(io.Errors, e => e.Contains("MISSING.tdd: module descriptor not found", StringComparison.Ordinal));
            Assert.Contains(io.Errors, e => e.Contains("alias 'Tlacitko' is defined twice", StringComparison.Ordinal));
            Assert.Equal(3, io.Errors.Count);                                   // no follow-up errors for the device without descriptor
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Missing_configuration_is_an_error()
    {
        var io = IoConfiguratorReader.Read(Path.Combine(Fixture, "nothing-here"));
        Assert.Single(io.Errors);
        Assert.Empty(io.Symbols);
    }

    [Fact]
    public void Takt_programs_use_imported_symbols_as_IO_alias_and_the_code_refers_to_the_alias()
    {
        var catalog = IoCatalog();
        var c = Ok(Prog("IO.Rele = IO.Tlacitko; t = IO.Teplota;", "float t;"), catalog);
        var mos = XProBackend.Build(c, "T", new XProOptions(Generator: "takt-test")).Text!;
        Assert.Contains(" LD   Tlacitko", mos);
        Assert.Contains(" WR   Rele", mos);
        Assert.Contains(" LD   Teplota", mos);
    }

    [Fact]
    public void Inputs_are_read_only_and_unsupported_types_fail_where_used()
    {
        var catalog = IoCatalog();
        Expect(Prog("IO.Tlacitko = true;"), "TK3014", "IO.Tlacitko", catalog: catalog);
        Expect(Prog("x = IO.ModulOut;", "bool x;"), "TK1012", "IO.ModulOut", catalog: catalog);
        Ok(Prog("", "bool x;"), catalog);                                       // unused structure aliases do not hurt
    }

    [Fact]
    public void Project_file_reads_the_io_configuration()
    {
        var dir = Directory.CreateTempSubdirectory("takt-ioproj-").FullName;
        try
        {
            System.IO.File.WriteAllText(Path.Combine(dir, "Io.takt"), "program P { void Takt() { IO.Svetlo = IO.Tlacitko; } }");
            System.IO.File.WriteAllText(Path.Combine(dir, "Io.taktproj"),
                $$"""{ "name": "Io", "target": "F2", "sources": ["Io.takt"], "ioConfig": "{{Fixture.Replace("\\", "/")}}" }""");
            var project = Takt.Compiler.Project.TaktProject.Load(Path.Combine(dir, "Io.taktproj"));
            var (compilation, diagnostics) = ProjectLoader.Check(project);
            Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // --- [HaLight] on a light whose state is the output itself (D-038) -------------------------------------------

    private const string OutputLight = "type L { out bool state; void Takt() { } }";

    private Takt.Compiler.Exports.PublicExports Exports(string members, string top = "") =>
        Takt.Compiler.Exports.PublicExports.Compute(Ok(Prog("", members, OutputLight + top), IoCatalog()));

    [Fact]
    public void HaLight_on_an_output_bound_to_a_public_io_alias_names_the_alias()
    {
        var e = Exports("[HaLight(Name = \"Chodba\", Id = \"light_s003_control\")] L l = { state = IO.Rele };");
        Assert.Equal("light_s003_control", e.Entities.Single().Id);
        Assert.Equal("Rele", e.Entities.Single().Symbol);           // the PUBLIC alias itself, as in the existing catalog
        Assert.Empty(e.Cells);                                      // nothing to publish on the Takt side
    }

    [Fact]
    public void HaLight_on_an_output_bound_to_a_public_global_names_the_global()
    {
        var e = Exports("[HaLight(Name = \"A\", Id = \"a\")] L l = { state = g };", "[Public] global bool g;");
        Assert.Equal("g", e.Entities.Single().Symbol);
    }

    [Theory]
    [InlineData("[HaLight(Name = \"A\", Id = \"a\")] L l = { state = IO.Ventil };", "", "not PUBLIC in the IOConfigurator")]
    [InlineData("[HaLight(Name = \"A\", Id = \"a\")] L l = { state = g };", "global bool g;", "PUBLIC I/O alias or a [Public] global")]
    public void HaLight_on_an_output_needs_a_symbol_home_assistant_can_reach(string members, string top, string message)
    {
        var c = Compile(Prog("", members, OutputLight + top), IoCatalog());
        Assert.Contains(c.Diagnostics, d => d.Code == "TK5011" && d.Message.Contains(message, StringComparison.Ordinal));
    }

    private sealed class RealProjectFactAttribute : FactAttribute
    {
        public RealProjectFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TAKT_IOCONFIG_REAL")))
                Skip = "Set TAKT_IOCONFIG_REAL to the project's IOConfigurator directory.";
        }
    }

    /// <summary>
    /// Against a real Mosaic project (TAKT_IOCONFIG_REAL = its IOConfigurator folder): every alias must have the path
    /// CONFIG.ST gives it, and the direction of the CONFIG.ST section of its image. CONFIG.ST is only the oracle here.
    /// </summary>
    [RealProjectFact]
    public void Real_project_matches_its_generated_config_st()
    {
        var dir = Environment.GetEnvironmentVariable("TAKT_IOCONFIG_REAL");
        Assert.False(string.IsNullOrWhiteSpace(dir));

        var io = IoConfiguratorReader.Read(dir);
        Assert.Empty(io.Errors);
        var st = System.IO.File.ReadAllText(Path.Combine(dir, "CONFIG.ST"), MlbReader.FileEncoding);
        var aliases = Regex.Matches(st, @"^\s*(\w+)\s*(?:\{[^}]*\})?\s*AT\s+([\w.\[\]]+)\s*;", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        var sections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var line in st.Split('\n'))
        {
            var head = Regex.Match(line, @"^\s*(VAR_GLOBAL_INPUT|VAR_GLOBAL_OUTPUT|VAR_GLOBAL|END_VAR)\b");
            if (head.Success)
            {
                section = head.Groups[1].Value == "END_VAR" ? null : head.Groups[1].Value;
                continue;
            }

            var decl = Regex.Match(line, @"^\s*(\w+)\s*(?:\{[^}]*\})?\s*(?:AT\s+[\w.\[\]%]+\s*)?:");
            if (decl.Success && section is not null) sections.TryAdd(decl.Groups[1].Value, section);
        }

        Assert.Equal(aliases.Count, io.Symbols.Count);
        foreach (var s in io.Symbols)
        {
            Assert.True(aliases.TryGetValue(s.Alias, out var path), $"{s.Alias} not in CONFIG.ST");
            Assert.Equal(path, s.Path);
            var root = s.Path.Split('.')[0];
            var expected = sections.GetValueOrDefault(root) == "VAR_GLOBAL_INPUT" ? IecAccess.ReadOnly : IecAccess.ReadWrite;
            Assert.True(expected == s.Access, $"{s.Alias}: {s.Access}, CONFIG.ST section {sections.GetValueOrDefault(root)}");
        }
    }
}
