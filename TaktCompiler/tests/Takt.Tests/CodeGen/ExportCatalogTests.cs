using System.Text;
using System.Text.Json.Nodes;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

/// <summary>
/// Block 5 (D-092): the export catalog, the export report, the web templates and bindings, entities.json version 2, and the verification
/// after the Mosaic compile (layout gate in the compiler, identity of the catalog, addresses).
/// </summary>
public class ExportCatalogTests : SemanticTestBase
{
    private const uint Revision = 0x5510b2c3;   // the build number in TestData/export/EXPORTCOMMANDS.lst (F2 compile of ExportCommands)

    private static void Golden(string actual, string file)
    {
        var path = RepoPath("tests", "Takt.Tests", "Golden", file);
        actual = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("TAKT_UPDATE_GOLDEN") == "1") System.IO.File.WriteAllText(path, actual);
        Assert.True(System.IO.File.Exists(path), $"Golden file missing: {path} (run with TAKT_UPDATE_GOLDEN=1)");
        Assert.Equal(System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    private static byte[] Gunzip(byte[] data)
    {
        using var input = new System.IO.Compression.GZipStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static Compilation Example(string name)
    {
        var project = TaktProject.Load(RepoPath("tests", "verify", name + ".taktproj"));
        var (sources, _, _) = ProjectLoader.Load(project);
        var (compilation, diagnostics) = Compilation.FromSources(sources, Catalog, new CompilationOptions(project.Target) { Export = project.Export });
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        return compilation!;
    }

    private static (ExportCatalog Catalog, XProBackend.Result Result) Build(Compilation c, string name, uint revision = Revision)
    {
        var result = XProBackend.Build(c, name, new XProOptions(Generator: "takt-test", Revision: revision));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var catalog = ExportCatalog.Create(c.DeviceExports, result.Export!, c.Options.Export, name, c.Options.Target.ToString(), revision,
            ExportCatalog.Hash(result.Layout!), new CatalogController(HaCatalog.DefaultControllerId(name), name));
        return (catalog, result);
    }

    private static Compilation With(string source, ExportStrategy strategy = ExportStrategy.Split)
    {
        var c = Compile(source, options: new CompilationOptions { Export = ExportOptions.Default with { Strategy = strategy } });
        Assert.True(!c.HasErrors, "unexpected diagnostics:\n" + string.Join("\n", c.Diagnostics));
        return c;
    }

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

    [Fact]
    public void Catalog_and_report_of_the_examples_match_golden_files()
    {
        var (full, _) = Build(Example("ExportFull"), "ExportFull");
        Golden(full.Write(), "ExportFull.export.json.txt");
        Golden(ExportReport.Write(full), "ExportFull.export.txt");
        var (commands, _) = Build(Example("ExportCommands"), "ExportCommands");
        Golden(commands.Write(), "ExportCommands.export.json.txt");
        Golden(ExportReport.Write(commands), "ExportCommands.export.txt");
    }

    [Fact]
    public void Web_files_and_the_home_assistant_slice_of_a_resolved_catalog_match_golden_files()
    {
        var (catalog, _) = Build(Example("ExportFull"), "ExportFull");
        var resolved = catalog.Resolve(1, 75, 255);
        var web = new StringBuilder();
        var files = WebExport.Files(resolved, WebBindings.Full);
        Assert.Equal(files.Single(f => f.Name == WebExport.Bindings).Content, Gunzip(files.Single(f => f.Name == WebExport.CompressedBindings).Content));
        foreach (var (name, content) in files.Where(f => f.Name != WebExport.CompressedBindings))   // readable; compact: ContractCatalogTests
        {
            var text = name.EndsWith(".XML") ? Encoding.GetEncoding(1250).GetString(content) : Encoding.UTF8.GetString(content);
            web.Append("==== ").Append(name).Append('\n').Append(text.ReplaceLineEndings("\n"));
        }

        Golden(web.ToString(), "ExportFull.www.txt");
        var legacy = new JsonArray(new JsonObject { ["id"] = "s307", ["name"] = "S307", ["platform"] = "binary_sensor", ["symbol"] = "S307" });
        Golden(HaExport.Write(resolved, legacy), "ExportFull.entities.json.txt");
    }

    [Fact]
    public void Catalog_is_deterministic_and_reads_back_unchanged()
    {
        var (a, _) = Build(Example("ExportFull"), "ExportFull");
        var (b, _) = Build(Example("ExportFull"), "ExportFull");
        Assert.Equal(a.Write(), b.Write());
        Assert.Equal(a.Write(), ExportCatalog.Parse(a.Write()).Write());
        var resolved = a.Resolve(1, 75, 255);
        Assert.Equal(resolved.Write(), ExportCatalog.Parse(resolved.Write()).Write());
        Assert.Equal(a.Write(), resolved.Unresolve().Write());
    }

    [Theory]
    [InlineData("\"schema\": \"takt-export\"", "\"schema\": \"other\"", "not an export catalog")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "version 2 is not supported")]
    [InlineData("{", "[", "not valid JSON")]
    public void Parse_rejects_another_schema_or_version(string from, string to, string message)
    {
        var (catalog, _) = Build(Example("ExportCommands"), "ExportCommands");
        var text = catalog.Write();
        var index = text.IndexOf(from, StringComparison.Ordinal);
        var e = Assert.Throws<InvalidDataException>(() => ExportCatalog.Parse(text[..index] + to + text[(index + from.Length)..]));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void Logical_devices_do_not_change_when_command_ids_and_offsets_do()
    {
        var one = With(Light + """
            program House {
                [Web, HaLight(Name = "Obývák", Id = "obyvak")] Lamp obyvak;
                void Takt() { }
            }
            """);
        var two = With(Light + """
            program House {
                [Web] Lamp chodba;
                [Web, HaLight(Name = "Obývák", Id = "obyvak")] Lamp obyvak;
                void Takt() { }
            }
            """);
        var (a, _) = Build(one, "T");
        var (b, _) = Build(two, "T");
        var deviceA = a.Device("House.obyvak");
        var deviceB = b.Device("House.obyvak");
        Assert.Equal(deviceA with { Members = [], Targets = [] }, deviceB with { Members = [], Targets = [] });
        Assert.Equal(deviceA.Targets, deviceB.Targets);
        Assert.Equal(deviceA.Members.Select(r => (r.Name, r.Kind, r.Type, r.Min, r.Max, r.Read, r.Write)),
            deviceB.Members.Select(r => (r.Name, r.Kind, r.Type, r.Min, r.Max, r.Read, r.Write)));
        // the physical part of the build differs: offsets and command ids
        Assert.NotEqual(a.Placement("House.obyvak", "on")!.Offset, b.Placement("House.obyvak", "on")!.Offset);
        Assert.NotEqual(a.Command("House.obyvak", "on")!.Id, b.Command("House.obyvak", "on")!.Id);
    }

    [Fact]
    public void Catalog_describes_properties_rights_ranges_and_commands()
    {
        var (catalog, _) = Build(Example("ExportCommands"), "ExportCommands");
        Assert.False(catalog.Resolved);
        Assert.All(catalog.Layout.Properties, r => Assert.Null(r.Address));
        var blind = catalog.Device("House.zaluzie");
        Assert.Equal(("cover", "split"), (blind.Profile, blind.Strategy));
        Assert.Equal(["web", "ha"], blind.Targets);
        Assert.Equal(("zaluzie", "Žaluzie", "cover"), (blind.Ha!.Id, blind.Ha.Name, blind.Ha.Platform));
        var position = blind.Members.Single(r => r.Name == "position");
        Assert.Equal(("status", "INT", "integer", true, false, 0d, 100d), (position.Kind, position.Type, position.Value, position.Read, position.Write,
            position.Min!.Value, position.Max!.Value));
        Assert.Null(position.Parameters);
        var set = blind.Members.Single(r => r.Name == "set_position");
        Assert.Equal(("command", (string?)null, false, true), (set.Kind, set.Type, set.Read, set.Write));
        Assert.Equal(["position", "tilt"], set.Parameters!.Select(p => p.Name));
        Assert.Equal(("REAL", "real", -90d, 90d), (set.Parameters![1].Type, set.Parameters[1].Value, set.Parameters[1].Min, set.Parameters[1].Max));
        var command = catalog.Command("House.zaluzie", "set_position")!;
        Assert.Equal(["web", "ha"], command.Clients);
        Assert.Equal(["ha", "web", "web2"], catalog.Commands!.Mailboxes.Select(m => m.Client));
        Assert.Equal(["ack", "result", .. CommandMailbox.Words, "cmd", "arg1", "arg2", "seq"], catalog.Commands.Mailboxes[0].Members.Select(m => m.Name));
        Assert.Equal(2, catalog.Commands.Results["revision"]);
        Assert.Equal(("TaktRevision", "UDINT"), (catalog.Plc.Revision.Symbol, catalog.Plc.Revision.Type));
        Assert.Equal("5510b2c3", catalog.Revision);
    }

    [Fact]
    public void Resolve_adds_addresses_from_the_roots()
    {
        var (catalog, _) = Build(Example("ExportFull"), "ExportFull");
        var r = catalog.Resolve(1000, 2000, 3000);
        Assert.True(r.Resolved);
        Assert.Equal((1000, 1008), (r.Segment("fast").Address!.Value, r.Segment("fast").DataAddress!.Value));
        Assert.Equal(1000 + 50, r.Segment("slow").Address);
        var property = r.Placement("House.zaluzie", "position")!;
        Assert.Equal(1000 + r.Segment("slow").Offset + 8 + property.Offset, property.Address);
        var web = r.Commands!.Mailbox("web")!;
        Assert.Equal(2000 + web.Offset + web.Member("seq").Offset, web.Member("seq").Address);
        Assert.Equal(3000, r.Plc.Revision.Address);
        Assert.All(r.Layout.Blocks, b => Assert.Equal(1000 + r.Segment(b.Segment).Offset + 8 + b.Offset, b.Address));
    }

    [Fact]
    public void Report_shows_strategy_source_sizes_and_estimates()
    {
        var (catalog, _) = Build(Example("ExportFull"), "ExportFull");
        var costs = ExportReport.Costs(catalog).ToDictionary(c => c.Device);
        Assert.Equal(("full", 6, 2, 4, 0), (costs["House.chodba"].Strategy, costs["House.chodba"].Transferred, costs["House.chodba"].Values,
            costs["House.chodba"].Helper, costs["House.chodba"].References));
        Assert.Equal(2, costs["House.chodba"].Other);   // ~split: one bool byte + the brightness byte
        Assert.Equal(("split", 1), (costs["House.split"].Strategy, costs["House.split"].Transferred));
        Assert.Equal((2, 6), (costs["House.zaluzie"].Materialized, costs["House.zaluzie"].MaterializedBytes));
        Assert.Equal(4, costs["House.pub"].References);
        var types = catalog.Types.ToDictionary(t => t.Type);
        Assert.Equal(("project", "type"), (types["DimmableLight"].StrategySource, types["SplitLight"].StrategySource));
        var text = ExportReport.Write(catalog);
        Assert.Contains("fast     100 ms", text);
        Assert.Contains("Commands: 18 id(s)", text);
    }

    [Fact]
    public void Home_assistant_reads_join_segments_and_never_cut_a_property()
    {
        var source = new StringBuilder("""
            [Device("light")]
            type Dim
            {
                bool isOn;
                int level;

                [Control("on")]
                bool On { get => isOn; set => isOn = value; }

                [Control("brightness", Max = 100000)]
                int Brightness { get => level; set => level = value; }
            }

            program House {

            """);
        for (var i = 0; i < 60; i++) source.Append($"    [HaLight(Name = \"L{i}\", Id = \"l{i}\")] Dim l{i};\n");
        source.Append("    [Web(Segment = \"slow\"), HaLight(Name = \"S\", Id = \"s\")] Dim s;\n    void Takt() { }\n}\n");
        var (catalog, _) = Build(With(source.ToString()), "T");
        var resolved = catalog.Resolve(100, 900, 2000);
        var segments = resolved.Segments;
        var reads = HaExport.Reads(resolved, segments);
        Assert.True(reads.Count > 1);
        Assert.All(reads, r => Assert.True(r.Length <= ExportReport.EpsnetFrame));
        Assert.Equal(100, reads[0].Address);
        Assert.Equal(segments.Sum(s => s.Size), reads.Sum(r => r.Length));   // fast and slow follow each other: one range
        for (var i = 1; i < reads.Count; i++) Assert.Equal(reads[i - 1].Address + reads[i - 1].Length, reads[i].Address);
        foreach (var read in reads.Skip(1))
            Assert.DoesNotContain(resolved.Layout.Properties, p => p.Address < read.Address && read.Address < p.Address + p.Size);
        Assert.Contains("slow", reads[^1].Segments);
    }

    [Fact]
    public void Web_templates_respect_the_page_limit_and_name_fields_by_address()
    {
        var (catalog, _) = Build(Example("ExportCommands"), "ExportCommands");
        var files = WebExport.Files(catalog.Resolve(0, 22, 226)).ToDictionary(f => f.Name, f => Encoding.GetEncoding(1250).GetString(f.Content));
        Assert.Equal(["TKD1.XML", "TKRUN.XML", "TKCMD.XML", "TKBIND.JS", "TKBIND.GZ", "TKREV.JS"], files.Keys);   // one segment: no combined template
        Assert.Contains("<DATA NAME=\"__R0_UDINT_u\" VALUE=\"0\" ML=\"20\" />\r\n", files["TKD1.XML"]);
        Assert.Contains("<INPUT NAME=\"__R226_UDINT_u\" VALUE=\"0\" />", files["TKD1.XML"]);
        Assert.Contains("<INPUT NAME=\"__R138_UINT_u\" VALUE=\"0\" />", files["TKCMD.XML"]);    // web cmd (map: RW138)
        Assert.Contains("<INPUT NAME=\"__R140_LREAL_f\" VALUE=\"0\" />", files["TKCMD.XML"]);   // web arg1 (map: RD140)
        Assert.Contains("\"revision\":\"5510b2c3\"", files["TKBIND.JS"]);
        foreach (var page in new[] { "TKD1.XML", "TKRUN.XML", "TKCMD.XML" })   // D-107: every answer shows the program that gave it
            foreach (var field in new[] { "__S2_USINT_u", "__S70_UDINT_u", "__S4_USINT_u", "__R226_UDINT_u" })
                Assert.Contains($"<INPUT NAME=\"{field}\" VALUE=\"0\" />", files[page]);
        var hash = System.Text.RegularExpressions.Regex.Match(files["TKBIND.JS"], "\"contentHash\":\"([0-9a-f]{16})\"").Groups[1].Value;
        Assert.Equal(16, hash.Length);
        Assert.EndsWith($"window.TaktRevision = \"5510b2c3\";\nwindow.TaktBindings = \"{hash}\";\n", files["TKREV.JS"]);
        // The same program at other addresses is another file for the browser cache.
        Assert.DoesNotContain(hash, Encoding.UTF8.GetString(WebExport.Files(catalog.Resolve(8, 30, 234)).Single(f => f.Name == WebExport.Revision).Content));
        Assert.DoesNotContain("pracovna", files["TKBIND.JS"]);   // Home Assistant only: not in the web slice
        Assert.True(WebExport.IsGenerated("TKD12.XML") && WebExport.IsGenerated("TKREV.JS") && WebExport.IsGenerated("TKBIND.GZ") && !WebExport.IsGenerated("INDEX.HTM") && !WebExport.IsGenerated("TKDX.XML"));
    }

    [Fact]
    public void Entities_json_version_2_only_with_profile_entities()
    {
        var (catalog, _) = Build(With(Light + """
            program House {
                [Web] Lamp chodba;
                void Takt() { }
            }
            """), "T");
        Assert.False(HaExport.Applies(catalog));
        var (withHa, _) = Build(Example("ExportCommands"), "ExportCommands");
        Assert.True(HaExport.Applies(withHa));
        var v2 = JsonNode.Parse(HaExport.Write(withHa.Resolve(0, 22, 226), null))!;
        Assert.Equal(2, v2["schema_version"]!.GetValue<int>());
        Assert.Equal(["pracovna", "obyvak", "zaluzie"], v2["devices"]!.AsArray().Select(d => d!["id"]!.GetValue<string>()));
        Assert.Equal(22, v2["mailbox"]!["address"]!.GetValue<int>());                       // map: TAKTCOMMAND~HA~ACK at RW22
        Assert.Equal(66, v2["mailbox"]!["members"]!["rev"]!["address"]!.GetValue<int>());   // map: RL66
        Assert.Empty(v2["entities"]!.AsArray());
        Assert.Empty(v2["devices"]![2]!["commands"]!["open"]!["parameters"]!.AsArray());   // a command without parameters
    }

    // ---- verification after the Mosaic compile, against the map of an F2 compile of ExportCommands ----

    private sealed class Output : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("takt-verify-").FullName;
        public string Map => Path.Combine(Dir, "Sysgen", "EXPORTCOMMANDS.map");
        public string Listing => Path.ChangeExtension(Map, ".lst");

        public Output(ExportCatalog catalog, string layout, bool listing = true)
        {
            System.IO.File.WriteAllText(ExportVerification.LayoutPath(Dir, "ExportCommands"), layout, new UTF8Encoding(false));
            System.IO.File.WriteAllText(ExportVerification.CatalogPath(Dir, "ExportCommands"), catalog.Write(), new UTF8Encoding(false));
            Directory.CreateDirectory(Path.GetDirectoryName(Map)!);
            System.IO.File.Copy(RepoPath("tests", "Takt.Tests", "TestData", "export", "EXPORTCOMMANDS.map"), Map);
            if (listing) System.IO.File.Copy(RepoPath("tests", "Takt.Tests", "TestData", "export", "EXPORTCOMMANDS.lst"), Listing);
            System.IO.File.SetLastWriteTimeUtc(Map, DateTime.UtcNow.AddMinutes(1));   // compiled after takt wrote the catalog
        }

        public ExportVerification.Result Run(string? webCopyDir = null, string? haCopyDir = null) =>
            ExportVerification.Run(Dir, "ExportCommands", Map, webCopyDir: webCopyDir, haCopyDir: haCopyDir);

        public string Catalog => System.IO.File.ReadAllText(ExportVerification.CatalogPath(Dir, "ExportCommands"));

        public void Dispose()
        {
            try { Directory.Delete(Dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Map_parser_reads_cells_extents_and_the_listing()
    {
        var map = MosaicMap.Load(RepoPath("tests", "Takt.Tests", "TestData", "export", "EXPORTCOMMANDS.map"));
        Assert.Equal(new MosaicMap.Cell("BOOL", 8, 0), map.Find("TaktExport~fast~House~chodba~on"));
        Assert.Equal(new MosaicMap.Cell("UDINT", 226, null), map.Find("TaktRevision"));
        Assert.Equal((0, 19), map.ExtentOf("TaktExport"));
        Assert.Equal((22, 225), map.ExtentOf("TAKTCOMMAND"));
        Assert.Equal(Revision, MosaicMap.ListingRevision(RepoPath("tests", "Takt.Tests", "TestData", "export", "EXPORTCOMMANDS.lst")));
    }

    /// <summary>Moves the manifest offset of House.zaluzie.position by one byte (the map keeps the compiled one).</summary>
    private static string Shift(string layout)
    {
        var cell = layout.IndexOf("\"TaktExport.fast.House.zaluzie.position\"", StringComparison.Ordinal);
        Assert.True(cell > 0);
        var offset = layout.IndexOf("\"offset\": 6,", cell, StringComparison.Ordinal);
        Assert.True(offset > cell && offset - cell < 120);
        return layout[..offset] + "\"offset\": 7," + layout[(offset + 12)..];
    }

    [Fact]
    public void Layout_gate_in_the_compiler_passes_on_the_real_map_and_fails_on_a_changed_manifest()
    {
        var (_, result) = Build(Example("ExportCommands"), "ExportCommands");
        var map = MosaicMap.Load(RepoPath("tests", "Takt.Tests", "TestData", "export", "EXPORTCOMMANDS.map"));
        var gate = LayoutVerifier.Verify(result.Layout!, map);
        Assert.True(gate.Ok, string.Join("\n", gate.Problems));
        Assert.True(gate.Checks >= 59);   // as many as layout_verify.py counted on F2 (block 3)

        var shifted = LayoutVerifier.Verify(Shift(result.Layout!), map);
        Assert.Contains(shifted.Problems, p => p.Contains("House.zaluzie.position"));
        var length = LayoutVerifier.Verify(result.Layout!.Replace("\"length\": 16", "\"length\": 17"), map);
        Assert.Contains(length.Problems, p => p.Contains("is not data 12 + 4"));
        Assert.True(LayoutVerifier.Verify(result.Layout!, map, required: true).Ok);
        Assert.False(LayoutVerifier.Verify(result.Layout!.Replace("\"rule\": 1", "\"rule\": 99"), map, required: true).Ok);
        var box = LayoutVerifier.Verify(result.Layout!.Replace("\"seq\": 66", "\"seq\": 67"), map);
        Assert.Contains(box.Problems, p => p.Contains("seq at byte"));
    }

    [Fact]
    public void Verification_writes_addresses_web_files_and_entities_json()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var r = o.Run();
        Assert.True(r.Ok, string.Join("\n", r.Problems));
        var resolved = ExportCatalog.Parse(o.Catalog);
        Assert.True(resolved.Resolved);
        Assert.Equal((0, 22, 226), (resolved.Plc.Export.Address!.Value, resolved.Plc.Commands!.Address!.Value, resolved.Plc.Revision.Address!.Value));
        Assert.Equal(16, resolved.Placement("House.zaluzie", "tilt")!.Address);   // map: RF16
        Assert.True(System.IO.File.Exists(Path.Combine(ExportVerification.WebDir(o.Dir), "TKCMD.XML")));
        Assert.Equal(2, JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(o.Dir, "entities.json")))!["schema_version"]!.GetValue<int>());
    }

    [Fact]
    public void Verification_uses_only_this_builds_symbolic_entities_and_can_recover_after_failure()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        var symbolic = JsonNode.Parse("""[{"id":"a","name":"A","platform":"sensor","symbol":"G_LIGHTCALLS"}]""")!.AsArray();
        using var o = new Output(catalog with { SymbolicEntities = symbolic }, result.Layout!);
        var path = Path.Combine(o.Dir, "entities.json");
        System.IO.File.WriteAllText(path, """{"schema_version":1,"revision":"00000001","controller_id":"other","entities":[{"symbol":"stale"}]}""");
        Assert.True(o.Run().Ok);
        var first = System.IO.File.ReadAllText(path);
        Assert.True(JsonNode.DeepEquals(symbolic, JsonNode.Parse(first)!["entities"]));
        Assert.False(ExportVerification.Run(o.Dir, "ExportCommands", "missing.map").Ok);
        Assert.False(System.IO.File.Exists(path));
        Assert.True(o.Run().Ok);
        Assert.Equal(first, System.IO.File.ReadAllText(path));
    }

    [Fact]
    public void Missing_symbolic_input_requires_rebuild_instead_of_guessing_from_an_old_publication()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog with { SymbolicEntities = null }, result.Layout!);
        Assert.Contains(o.Run().Problems, p => p.Contains("symbolicEntities"));
    }

    [Fact]
    public void Missing_catalog_or_explicit_listing_withdraws_both_publications_but_layout_only_remains_valid()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var ha = Path.Combine(o.Dir, "ha");
        var web = Path.Combine(o.Dir, "web");
        Assert.True(o.Run(web, ha).Ok);
        Assert.False(ExportVerification.Run(o.Dir, "ExportCommands", o.Map, o.Listing + ".absent", web, ha).Ok);
        Assert.Empty(Directory.GetFiles(ha));
        Assert.Empty(Directory.GetFiles(web));
        Assert.True(o.Run(web, ha).Ok);
        System.IO.File.Delete(ExportVerification.CatalogPath(o.Dir, "ExportCommands"));
        Assert.Contains(o.Run(web, ha).Problems, p => p.Contains("export catalog"));
        Assert.Empty(Directory.GetFiles(ha));
        Assert.Empty(Directory.GetFiles(web));
        var layout = ExportVerification.LayoutPath(o.Dir, "ExportCommands");
        System.IO.File.WriteAllText(layout, """{"objects":[]}""");
        Assert.True(o.Run().Ok);
        foreach (var invalid in new[] { "{}", """{"rule":1,"objects":[]}""", """{"rule":99,"objects":[]}""" })
        {
            System.IO.File.WriteAllText(layout, invalid);
            Assert.False(ExportVerification.Run(o.Dir, "ExportCommands", o.Map, requireLayout: true).Ok);
        }
        System.IO.File.Delete(layout);
        Assert.False(ExportVerification.Run(o.Dir, "ExportCommands", o.Map, requireCatalog: true).Ok);
        Assert.False(ExportVerification.Run(o.Dir, "ExportCommands", o.Map, requireLayout: true).Ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Corrupt_layout_or_map_withdraws_generated_files_and_preserves_user_files(bool corruptLayout)
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var ha = Path.Combine(o.Dir, "ha");
        var web = Path.Combine(o.Dir, "web");
        Assert.True(o.Run(web, ha).Ok);
        System.IO.File.WriteAllText(Path.Combine(web, "index.html"), "page");
        System.IO.File.WriteAllText(Path.Combine(ha, "readme.txt"), "notes");
        if (corruptLayout) System.IO.File.WriteAllText(ExportVerification.LayoutPath(o.Dir, "ExportCommands"), "{");
        else System.IO.File.WriteAllText(o.Map, "RL 999999999999999999999 : 42 = UDINT TAKTREVISION");
        var failed = o.Run(web, ha);
        Assert.False(failed.Ok);
        Assert.False(ExportCatalog.Parse(o.Catalog).Resolved);
        Assert.Equal("index.html", Path.GetFileName(Assert.Single(Directory.GetFiles(web))));
        Assert.Equal("readme.txt", Path.GetFileName(Assert.Single(Directory.GetFiles(ha))));
    }

    /// <summary>D-125: the Mosaic window writes no listing; the revision is in the compiled sources and in the program file.</summary>
    [Fact]
    public void Without_a_listing_the_revision_comes_from_the_compiled_sources_and_the_program()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!, listing: false);
        var sysgen = Path.GetDirectoryName(o.Map)!;
        var program = Path.Combine(o.Dir, "EXPORTCOMMANDS.prg");
        void Source(string file, uint revision, int minutes)
        {
            var path = Path.Combine(sysgen, file);
            System.IO.File.WriteAllText(path, $" LD   udint {revision}          ; build number {revision:x8} = revision of entities.json (D-039)\r\n");
            System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(minutes));
        }
        void Program(uint revision)
        {
            System.IO.File.WriteAllBytes(program, [0x46, 0, 0x9c, (byte)(revision >> 24), (byte)(revision >> 16), (byte)(revision >> 8), (byte)revision, 4]);
            System.IO.File.SetLastWriteTimeUtc(program, DateTime.UtcNow.AddMinutes(1));
        }

        var none = o.Run();
        Assert.True(none.Ok);
        Assert.Contains("the program revision was not checked", none.Note);

        Source("MAIN$16.mas", Revision + 1, minutes: -60);   // older than the build of Takt
        var old = o.Run();   // an incremental compile of Mosaic that kept the old source: the program has the old logic
        Assert.Contains(old.Problems, p => p.Contains("the compiled program has revision 5510b2c4, the catalog 5510b2c3") && p.Contains("Build all"));
        Assert.False(ExportCatalog.Parse(o.Catalog).Resolved);
        Assert.False(System.IO.File.Exists(Path.Combine(o.Dir, "entities.json")));
        Source("MAIN$20.mas", Revision, minutes: -30);   // compiled before the last build of Takt, which changed nothing
        var sources = o.Run();
        Assert.True(sources.Ok, string.Join("\n", sources.Problems));
        Assert.Null(sources.Note);
        Assert.Equal(none.Checks + 1, sources.Checks);

        Program(Revision);
        var both = o.Run();
        Assert.True(both.Ok);
        Assert.Null(both.Note);
        Assert.Equal(none.Checks + 2, both.Checks);
        Program(Revision + 1);
        var other = o.Run();
        Assert.True(other.Ok);   // the format of .prg is not documented, so it only gives a note
        Assert.Contains("was not found in EXPORTCOMMANDS.prg", other.Note);

        Source("MAIN$22.mas", Revision + 1, minutes: 1);
        Assert.False(o.Run().Ok);
    }

    [Fact]
    public void Verification_runs_again_on_the_same_build()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        System.IO.File.SetLastWriteTimeUtc(ExportVerification.LayoutPath(o.Dir, "ExportCommands"), DateTime.UtcNow.AddHours(-1));
        System.IO.File.SetLastWriteTimeUtc(o.Map, DateTime.UtcNow.AddMinutes(-30));
        Assert.True(o.Run().Ok);
        var again = o.Run();   // the resolved catalog is now newer than the map: still the same build
        Assert.True(again.Ok, string.Join("\n", again.Problems));
    }

    [Fact]
    public void Verification_copies_the_web_files_into_the_web_directory_and_keeps_the_page()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var send = Path.Combine(o.Dir, "SendRoot", "WWW");
        Directory.CreateDirectory(send);
        System.IO.File.WriteAllText(Path.Combine(send, "PILOT.HTM"), "page");
        System.IO.File.WriteAllText(Path.Combine(send, "TKD9.XML"), "stale");   // a segment of an older build
        var r = o.Run(send);
        Assert.True(r.Ok, string.Join(Environment.NewLine, r.Problems));
        var generated = Directory.GetFiles(ExportVerification.WebDir(o.Dir)).Select(Path.GetFileName).Order().ToArray();
        var copied = Directory.GetFiles(send).Select(Path.GetFileName).Where(f => f != "PILOT.HTM").Order().ToArray();
        Assert.Equal(generated, copied);
        Assert.Contains("TKBIND.JS", copied);
        Assert.Contains(r.Written, f => f == Path.Combine(send, "TKBIND.JS"));
        foreach (var f in copied)
            Assert.Equal(System.IO.File.ReadAllBytes(Path.Combine(ExportVerification.WebDir(o.Dir), f!)), System.IO.File.ReadAllBytes(Path.Combine(send, f!)));
        Assert.Equal("page", System.IO.File.ReadAllText(Path.Combine(send, "PILOT.HTM")));
    }

    [Fact]
    public void Failed_verification_removes_the_web_files_from_the_web_directory()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var send = Path.Combine(o.Dir, "SendRoot", "WWW");
        Assert.True(o.Run(send).Ok);
        Assert.True(System.IO.File.Exists(Path.Combine(send, "TKBIND.JS")));
        System.IO.File.WriteAllText(Path.Combine(send, "PILOT.HTM"), "page");
        System.IO.File.SetLastWriteTimeUtc(o.Map, DateTime.UtcNow.AddHours(-1));   // the map of an older compile
        Assert.False(o.Run(send).Ok);
        Assert.Equal(new[] { "PILOT.HTM" }, Directory.GetFiles(send).Select(f => Path.GetFileName(f)).ToArray());
    }

    [Fact]
    public void Verification_writes_entities_json_into_the_ha_directory_and_a_failure_removes_it()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        var ha = Path.Combine(o.Dir, "SendRoot", "TAKT");
        Directory.CreateDirectory(ha);
        System.IO.File.WriteAllText(Path.Combine(ha, HaExport.PlcPubName), "stale");   // a .pub of an older build with version-1 entities
        var r = o.Run(haCopyDir: ha);
        Assert.True(r.Ok, string.Join(Environment.NewLine, r.Problems));
        Assert.Equal(System.IO.File.ReadAllBytes(Path.Combine(o.Dir, HaExport.FileName)), System.IO.File.ReadAllBytes(Path.Combine(ha, HaExport.PlcFileName)));
        Assert.False(System.IO.File.Exists(Path.Combine(ha, HaExport.PlcPubName)));   // no version-1 entities: no .pub
        Assert.Contains(r.Written, f => f == Path.Combine(ha, HaExport.PlcFileName));
        System.IO.File.SetLastWriteTimeUtc(o.Map, DateTime.UtcNow.AddHours(-1));
        Assert.False(o.Run(haCopyDir: ha).Ok);
        Assert.Empty(Directory.GetFiles(ha));
    }

    [Fact]
    public void Verification_checks_each_used_pub_symbol_against_the_map_before_copying()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        var symbolic = JsonNode.Parse("""[{"symbol":"G_LIGHTCALLS"},{"symbol":"Panel.lamps[0].on"},{"symbol":"Panel.text"},{"symbol":"counter"},{"symbol":"value"}]""")!.AsArray();
        using var o = new Output(catalog with { SymbolicEntities = symbolic }, result.Layout!);
        System.IO.File.AppendAllText(o.Map, "\r\n\tR375.3 >> BOOL PANEL~LAMPS[0]{0}~ON\r\n\tR376 >> STRING PANEL~TEXT[0]{0}\r\n\tR377 >> STRING PANEL~TEXT[1]{1}\r\nR378 = SINT COUNTER\r\nRD379 : 386 = LREAL VALUE\r\n");
        var ha = Path.Combine(o.Dir, "SendRoot", "TAKT");
        Assert.Contains(o.Run(haCopyDir: ha).Problems, p => p.Contains("EXPORTCOMMANDS.pub") && p.Contains("version-1 entities"));
        var pub = Path.Combine(o.Dir, "EXPORTCOMMANDS.pub");
        const string good = "G_LIGHTCALLS R L 230 DINT PUB_INOUT\r\nTaktRevision R L 226 UDINT PUB_OUT ; revision\r\n" +
            "Panel.lamps[0].on R B 375 .3 BOOL PUB_INOUT\r\nPanel.text R B 376 STRING[1] PUB_INOUT\r\ncounter R B 378 SINT PUB_INOUT\r\nvalue R D 379 LREAL PUB_INOUT\r\n";
        System.IO.File.WriteAllText(pub, good);
        Assert.Equal(pub, ExportVerification.PubOf(o.Map));
        var r = o.Run(haCopyDir: ha);
        Assert.True(r.Ok, string.Join(Environment.NewLine, r.Problems));
        Assert.Equal(good, System.IO.File.ReadAllText(Path.Combine(ha, HaExport.PlcPubName)));
        foreach (var bad in new[] { good.Replace("230 DINT", "228 DINT"), good.Replace("226 UDINT", "227 UDINT"),
                     good.Replace("230 DINT", "230 DWORD"), good.Replace("R L 230", "X L 230"), good.Replace(".3 BOOL", ".4 BOOL"),
                     good.Replace("STRING[1]", "STRING[2]"), good.Replace("TaktRevision", "Other"), good + good })
        {
            System.IO.File.WriteAllText(pub, bad);
            Assert.Contains(o.Run(haCopyDir: ha).Problems, p => p.Contains(".pub"));
            Assert.Empty(Directory.GetFiles(ha));
        }
    }

    [Fact]
    public void Project_reads_the_web_directory_of_the_export()
    {
        var dir = Directory.CreateTempSubdirectory("takt-webdir-").FullName;
        try
        {
            var file = Path.Combine(dir, "P.taktproj");
            System.IO.File.WriteAllText(file, """{ "name": "P", "export": { "strategy": "split", "webDirectory": "SendRoot/WWW" } }""");
            var project = Takt.Compiler.Project.TaktProject.Load(file);
            Assert.Equal(2, project.Export.WebMailboxes);
            foreach (var count in new[] { 0, 1, 6, 7 })
            {
                System.IO.File.WriteAllText(file, $$"""{ "name": "P", "commands": { "webMailboxes": {{count}} } }""");
                if (count is 1 or 6)
                    Assert.Equal(count, Takt.Compiler.Project.TaktProject.Load(file).Export.WebMailboxes);
                else
                    Assert.Throws<InvalidDataException>(() => Takt.Compiler.Project.TaktProject.Load(file));
            }
            Assert.Equal("SendRoot/WWW", project.ExportWebDirectory);
            Assert.Equal(Path.GetFullPath(Path.Combine(dir, "SendRoot", "WWW")), project.ExportWebDirectoryPath);
            Assert.Equal(ExportOptions.Default.Segments, project.Export.Segments);
            Assert.Null(project.ExportHaDirectoryPath);
            System.IO.File.WriteAllText(file, """{ "name": "P", "export": { "haDirectory": "SendRoot/TAKT" } }""");
            Assert.Equal(Path.GetFullPath(Path.Combine(dir, "SendRoot", "TAKT")), Takt.Compiler.Project.TaktProject.Load(file).ExportHaDirectoryPath);
            System.IO.File.WriteAllText(file, """{ "name": "P" }""");
            Assert.Null(Takt.Compiler.Project.TaktProject.Load(file).ExportWebDirectoryPath);
            System.IO.File.WriteAllText(file, """{ "name": "P", "export": { "webDirectory": " " } }""");
            Assert.Throws<InvalidDataException>(() => Takt.Compiler.Project.TaktProject.Load(file));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Verification_refuses_another_revision_of_the_compiled_program()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands", revision: 0x01020304);
        using var o = new Output(catalog, result.Layout!);
        var r = o.Run();
        Assert.Contains(r.Problems, p => p.Contains("the compiled program has revision 5510b2c3, the catalog 01020304"));
        Assert.False(ExportCatalog.Parse(o.Catalog).Resolved);
        Assert.False(Directory.Exists(ExportVerification.WebDir(o.Dir)) && Directory.GetFiles(ExportVerification.WebDir(o.Dir)).Length > 0);
        Assert.False(System.IO.File.Exists(Path.Combine(o.Dir, "entities.json")));
    }

    [Fact]
    public void Verification_refuses_a_catalog_of_another_takt_build_and_an_old_map()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using (var o = new Output(catalog with { LayoutHash = "00" }, result.Layout!))
            Assert.Contains(o.Run().Problems, p => p.Contains("come from different takt builds"));
        using (var o = new Output(catalog, result.Layout!))
        {
            System.IO.File.SetLastWriteTimeUtc(o.Map, DateTime.UtcNow.AddHours(-1));
            Assert.Contains(o.Run().Problems, p => p.Contains("is older than the takt build"));
        }
    }

    [Fact]
    public void Verification_without_a_map_or_with_a_changed_layout_blocks_and_removes_resolved_files()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands");
        using var o = new Output(catalog, result.Layout!);
        Assert.True(o.Run().Ok);   // resolved files exist now
        var missing = ExportVerification.Run(o.Dir, "ExportCommands", Path.Combine(o.Dir, "none.map"));
        Assert.Contains(missing.Problems, p => p.Contains("map of the Mosaic compile was not found"));
        Assert.False(ExportCatalog.Parse(o.Catalog).Resolved);
        Assert.False(System.IO.File.Exists(Path.Combine(ExportVerification.WebDir(o.Dir), "TKCMD.XML")));
        Assert.False(System.IO.File.Exists(Path.Combine(o.Dir, "entities.json")));

        var layout = Shift(result.Layout!);
        using var changed = new Output(catalog with { LayoutHash = ExportCatalog.Hash(layout) }, layout);
        Assert.Contains(changed.Run().Problems, p => p.Contains("House.zaluzie.position"));
    }

    [Fact]
    public void Verification_without_a_listing_still_checks_layout_and_identity()
    {
        var (catalog, result) = Build(Example("ExportCommands"), "ExportCommands", revision: 0x01020304);
        using var o = new Output(catalog, result.Layout!, listing: false);
        Assert.True(o.Run().Ok);   // K and L (GUI) write no listing: the revision is checked by the clients and the PLC (D-090)
    }
}
