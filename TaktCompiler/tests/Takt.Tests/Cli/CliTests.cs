using System.Text;
using System.Text.Json;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Cli;

/// <summary>
/// Command line: options on top of a project file (--target replaces "target", --lib/--symbols add to the project) and
/// sources named explicitly in "sources" that do not exist (TK0100).
/// </summary>
[Collection(nameof(CliTests))]   // Console redirection is process-wide: never in parallel with itself
public sealed class CliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "takt-cli-" + Guid.NewGuid().ToString("N")[..8]);

    public CliTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static (int Exit, string Output) Run(params string[] args) => RunWithInput(null, args);

    private static (int Exit, string Output) RunWithInput(string? input, params string[] args)
    {
        var (oldIn, oldOut, oldErr) = (Console.In, Console.Out, Console.Error);
        var oldEncoding = Console.InputEncoding;
        var buffer = new StringWriter();
        try
        {
            if (input is not null)
            {
                Console.InputEncoding = Encoding.UTF8;
                Console.SetIn(new StringReader(input));
            }
            Console.SetOut(buffer);
            Console.SetError(buffer);
            var exit = Takt.Cli.Program.Main(args);
            return (exit, buffer.ToString());
        }
        finally
        {
            if (input is not null)
            {
                Console.InputEncoding = oldEncoding;
                Console.SetIn(oldIn);
            }
            Console.SetOut(oldOut);
            Console.SetError(oldErr);
        }
    }

    [Fact]
    public void Version_includes_the_assembly_build_identity_without_replacing_the_numeric_and_language_versions()
    {
        var assembly = typeof(Takt.Cli.Program).Assembly;
        var identity = ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
            assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute))!).InformationalVersion;
        var (exit, message) = Run("--version");
        Assert.Equal(0, exit);
        Assert.Equal($"takt {assembly.GetName().Version} (Takt language 0.3-draft) build {identity}", message.Trim());
    }

    [Theory]
    [InlineData("part.st")]
    [InlineData("PART.ST")]
    [InlineData("Main.public.st")]
    public void Standalone_build_rejects_flattened_source_collisions_before_writing(string other)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "a"));
        Directory.CreateDirectory(Path.Combine(_dir, "b"));
        Write("a/part.st", "FUNCTION First : DINT\r\nFirst := 1;\r\nEND_FUNCTION\r\n");
        Write("b/" + other, "FUNCTION Second : DINT\r\nSecond := 2;\r\nEND_FUNCTION\r\n");
        Write("main.takt", "[Public] global int reading; program House { void Takt() { reading = 42; } }");
        var project = Write("main.taktproj", $$"""{"name":"Main","sources":["main.takt"],"iecSources":["a/part.st","b/{{other}}"]}""");
        var output = Path.Combine(_dir, "gen");
        var (exit, message) = Run("build", project, "-o", output, "--target", "F2");
        Assert.Equal(1, exit);
        Assert.Contains("b/" + other, message);
        Assert.Contains(other == "Main.public.st" ? "generated" : "a/part.st", message);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Rebuild_replaces_symbolic_inputs_and_gives_anonymous_program_a_stable_root()
    {
        var project = Write("main.taktproj", """{"name":"Main","sources":["main.takt"],"target":"F2","export":{"strategy":"split"}}""");
        var output = Path.Combine(_dir, "gen");
        const string source = """
            [Device("light")] type Lamp { bool state; [Control("on")] bool On { get => state; set { state = value; } } }
            program { [HaLight(Name="New", Id="new_light")] Lamp lamp; void Takt() {} }
            """;
        const string sensor = """[HaSensor(Name="Old", Id="old_sensor")] global int oldSensor; """;
        foreach (var withSensor in new[] { true, false, true })
        {
            Write("main.takt", (withSensor ? sensor : "") + source);
            var (exit, message) = Run("build", project, "-o", output);
            Assert.True(exit == 0, message);
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "Main.export.json")));
            Assert.Equal(withSensor ? 1 : 0, doc.RootElement.GetProperty("symbolicEntities").GetArrayLength());
            Assert.Equal(withSensor, File.Exists(Path.Combine(output, "entities.json")));
            Assert.Equal("TaktProgram.lamp", doc.RootElement.GetProperty("devices")[0].GetProperty("path").GetString());
            Assert.Contains("TaktProgram :", File.ReadAllText(Path.Combine(output, "Main.public.st")));
            Assert.Contains("~TaktProgram~lamp~", File.ReadAllText(Path.Combine(output, "Main.mos")));
        }
    }

    [Fact]
    public void Plain_build_keeps_another_controllers_symbolic_file()
    {
        var project = Write("main.taktproj", """{"name":"Main","sources":["main.takt"],"target":"F2"}""");
        var output = Path.Combine(_dir, "gen");
        Directory.CreateDirectory(output);
        const string foreign = """{"schema_version":1,"controller_id":"other","revision":"12345678","entities":[]}""";
        var existing = Write("gen/entities.json", foreign);
        Write("main.takt", "program { void Takt() {} }");
        Assert.Equal(0, Run("build", project, "-o", output).Exit);
        Assert.Equal(foreign, File.ReadAllText(existing));
    }

    [Fact]
    public void Optimization_report_is_written_for_a_build_and_rejected_for_check()
    {
        Write("main.takt", "program Main { int value; void Takt() { value = value + 7; } }");
        var project = Write("main.taktproj", """{"name":"Main","sources":["main.takt"],"target":"K","optimizations":["O12"]}""");
        var report = Path.Combine(_dir, "reports", "optimization.json");

        var build = Run("build", project, "--optimization-report", report);
        Assert.True(build.Exit == 0, build.Output);
        Assert.Contains("Takt optimization report", build.Output);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var root = json.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Main", root.GetProperty("program").GetString());
        Assert.Equal("K", root.GetProperty("target").GetString());
        Assert.Equal("O12", Assert.Single(root.GetProperty("enabled").EnumerateArray()).GetString());
        Assert.Contains(root.GetProperty("rules").EnumerateArray(), rule =>
            rule.GetProperty("rule").GetString() == "immediate-operands" && rule.GetProperty("count").GetInt32() == 1);
        var instructions = root.GetProperty("instructions");
        Assert.Equal(instructions.GetProperty("beforePeephole").GetInt32() - 1, instructions.GetProperty("afterPeephole").GetInt32());

        Assert.NotEqual(0, Run("check", project, "--optimization-report", report).Exit);
    }

    [Fact]
    public void Project_optimization_report_is_relative_to_project_and_cli_can_override_it()
    {
        Write("main.takt", Program);
        var project = Write("main.taktproj", """{"sources":["main.takt"],"optimizationReport":"reports/optimization.json"}""");
        var report = Path.Combine(_dir, "reports", "optimization.json");
        var cliReport = Path.Combine(_dir, "cli.json");

        Assert.Equal(0, Run("check", project).Exit);
        Assert.False(File.Exists(report));

        var withOverride = Run("build", project, "--optimization-report", cliReport);
        Assert.True(withOverride.Exit == 0, withOverride.Output);
        Assert.True(File.Exists(cliReport));
        Assert.False(File.Exists(report));

        var build = Run("build", project);
        Assert.True(build.Exit == 0, build.Output);
        Assert.Equal(File.ReadAllText(cliReport), File.ReadAllText(report));
    }

    [Fact]
    public void Native_frontend_writes_project_optimization_report_without_listing_it_as_generated_source()
    {
        Write("main.takt", Program);
        var project = Write("main.taktproj", """{"sources":["main.takt"],"optimizationReport":"reports/optimization.json"}""");
        var report = Path.Combine(_dir, "reports", "optimization.json");
        var response = Path.Combine(_dir, "frontend.json");
        var previousValue = Environment.GetEnvironmentVariable("MOSAIC_HOOK_RESULT");
        try
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", response);
            var (exit, output) = Run("mosaic-frontend", project);
            Assert.True(exit == 0, output);
            using var json = JsonDocument.Parse(File.ReadAllText(report));
            Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.DoesNotContain("optimization.json", File.ReadAllText(response));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", previousValue);
        }
    }

    [Fact]
    public void Dependency_export_includes_cycles_and_is_replaced_after_compile_or_syntax_failure()
    {
        var source = "program Main { void Takt() { /* 😀 */ Takt(); } }";
        var file = Write("main.takt", source);
        var project = Write("main.taktproj", """{"sources":["main.takt"]}""");
        var output = Path.Combine(_dir, "out", "dependencies.json");

        Assert.Equal(1, Run("check", project, "--dependency-graph", output).Exit);
        using var broken = JsonDocument.Parse(File.ReadAllText(output));
        var graph = broken.RootElement;
        Assert.Equal(1, graph.GetProperty("schemaVersion").GetInt32());
        var diagnostic = Assert.Single(graph.GetProperty("diagnostics").EnumerateArray());
        Assert.Equal("TK4009", diagnostic.GetProperty("code").GetString());
        var site = diagnostic.GetProperty("source");
        Assert.Equal(file, site.GetProperty("file").GetString());
        Assert.Equal(source.LastIndexOf("Takt", StringComparison.Ordinal), site.GetProperty("start").GetProperty("character").GetInt32());

        File.WriteAllText(file, "program Main { void Takt() {} }");
        Assert.Equal(0, Run("build", project, "--dependency-graph", output).Exit);
        using var valid = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Empty(valid.RootElement.GetProperty("cycles").EnumerateArray());
        Assert.NotEqual(graph.GetProperty("revision").GetString(), valid.RootElement.GetProperty("revision").GetString());

        File.WriteAllText(file, "program");
        Assert.Equal(1, Run("check", project, "--dependency-graph", output).Exit);
        using var unavailable = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Equal("unavailable", unavailable.RootElement.GetProperty("analysis").GetProperty("status").GetString());
    }

    [Fact]
    public void Dependency_export_counts_generated_initializers_in_their_own_entry_chain()
    {
        var nested = string.Concat(Enumerable.Range(2, 15).Select(i => $"type N{i} {{ N{i - 1} child; }}\n"));
        var source = Write("main.takt", "type N1 { int value = 1; }\n" + nested + "program Main { N16 tree; void Takt() {} }");
        var output = Path.Combine(_dir, "dependencies.json");
        var result = Run("build", source, "--target", "K", "--dependency-graph", output);
        Assert.Equal(1, result.Exit);
        using var json = JsonDocument.Parse(File.ReadAllText(output));
        var init = Assert.Single(json.RootElement.GetProperty("depthResults").EnumerateArray(),
            result => result.GetProperty("nodeId").GetString()!.StartsWith("generated:", StringComparison.Ordinal));
        Assert.Equal(17, init.GetProperty("knownFrames").GetInt32());
        Assert.Equal(16, init.GetProperty("limit").GetInt32());
        Assert.Equal(16, init.GetProperty("edgeIds").GetArrayLength());
        Assert.Contains(json.RootElement.GetProperty("diagnostics").EnumerateArray(),
            message => message.GetProperty("classification").GetString() == "depthLimit");
    }

    [Fact]
    public void Project_dependency_export_writes_structured_control_flow_types_and_st_initializers()
    {
        var nested = string.Concat(Enumerable.Repeat("if (ready) {", 20));
        var closing = new string('}', 20);
        Write("main.takt", $"interface I {{ void Step(); }} type Unused : I {{ void Step() {{}} }} " +
            $"program Main {{ bool ready; void Step() {{}} void Takt() {{ {nested} Step(); {closing} }} }}");
        Write("user.st", """
            PROGRAM UserTask
              VAR value : DINT := 1; END_VAR
            END_PROGRAM
            """);
        var project = Write("main.taktproj", """{"sources":["main.takt"],"iecPrograms":["UserTask"],"iecSources":["user.st"]}""");
        var output = Path.Combine(_dir, "dependencies.json");
        var check = Run("check", project, "--dependency-graph", output);
        Assert.True(check.Exit == 0, check.Output);
        using var json = JsonDocument.Parse(File.ReadAllText(output), new JsonDocumentOptions { MaxDepth = 200 });
        var root = json.RootElement;
        Assert.Contains(root.GetProperty("entryPoints").EnumerateArray(), entry =>
            entry.GetProperty("process").GetString() == "P 58" &&
            entry.GetProperty("nodeId").GetString() == "stProgramInit:USERTASK.__INSTANCEINIT__");
        Assert.Contains(root.GetProperty("edges").EnumerateArray(), edge =>
            edge.GetProperty("kind").GetString() == "implements" && edge.GetProperty("from").GetString() == "type:Unused");
        var body = Assert.Single(root.GetProperty("sequenceBodies").EnumerateArray(),
            body => body.GetProperty("ownerId").GetString() == "method:Main.Takt");
        var steps = body.GetProperty("steps");
        for (var i = 0; i < 20; i++)
        {
            var choice = steps[0];
            Assert.Equal("choice", choice.GetProperty("kind").GetString());
            Assert.Equal("If", choice.GetProperty("label").GetString());
            Assert.Equal("ready", choice.GetProperty("condition").GetString());
            steps = choice.GetProperty("steps")[0].GetProperty("steps");
        }
        var interaction = steps[0];
        Assert.Equal("interaction", interaction.GetProperty("kind").GetString());
        Assert.Equal("Step()", interaction.GetProperty("label").GetString());
        Assert.Contains(root.GetProperty("edges").EnumerateArray(),
            edge => edge.GetProperty("siteId").GetString() == interaction.GetProperty("siteId").GetString());
    }

    [Fact]
    public void Dependency_export_orders_process_entries_and_records_mosaic_task_configuration()
    {
        Write("main.takt", """
            program Main
            {
                int seed = 1;
                [Task] void Work() { Tasks.Work.Disable(); }
                [Phase1] void Phase() {}
                [WarmRestart, ColdRestart] void Restart() {}
                [Startup] void Start() {}
                [CycleEnd] void End() {}
                [Cycle] void Tick() { Tasks.Work.Enable(); }
                [CycleStart] void Begin() {}
            }
            """);
        Write("user.st", "PROGRAM UserTask VAR value : DINT := 1; END_VAR END_PROGRAM");
        const string configuration = """
            CONFIGURATION App
              RESOURCE CPM
                TASK IecTask(Number := 10);
                PROGRAM Iec WITH IecTask : UserTask ();
              END_RESOURCE
            END_CONFIGURATION
            """;
        Write("App.PLC", "[project]\n");
        var mcf = Write("App.mcf", configuration);
        var project = Write("main.taktproj", """
            {"sources":["main.takt"],"iecSources":["user.st"],"iecPrograms":["UserTask"],"mosaicProject":"."}
            """);
        var output = Path.Combine(_dir, "dependencies.json");
        var check = Run("check", project, "--dependency-graph", output);
        Assert.True(check.Exit == 0, check.Output);
        using var snapshot = JsonDocument.Parse(File.ReadAllText(output));
        var root = snapshot.RootElement;
        var entries = root.GetProperty("entryPoints").EnumerateArray().ToArray();
        var nodes = root.GetProperty("nodes").EnumerateArray()
            .ToDictionary(node => node.GetProperty("id").GetString()!, node => node.GetProperty("name").GetString());
        string?[] EntriesIn(string process) => entries.Where(entry => entry.GetProperty("process").GetString() == process)
            .Select(entry => nodes[entry.GetProperty("nodeId").GetString()!]).ToArray();
        Assert.Equal("P 0", entries[0].GetProperty("process").GetString());
        Assert.Equal(new[] { "Begin", "Tick", "End", "UserTask" }, EntriesIn("P 0"));
        Assert.Equal(new[] { "Restart" }, EntriesIn("P 62"));
        Assert.Equal(new[] { "Restart" }, EntriesIn("P 63"));
        Assert.Equal("Start", EntriesIn("P 58")[^1]);
        Assert.Equal(new[] { "Work" }, EntriesIn("P 11"));
        Assert.Contains(root.GetProperty("configurationFiles").EnumerateArray(), file => file.GetString() == mcf);
        Assert.Empty(root.GetProperty("cycles").EnumerateArray());
        var steps = root.GetProperty("sequenceBodies").EnumerateArray()
            .Single(body => body.GetProperty("ownerId").GetString() == "method:Main.Tick").GetProperty("steps");
        Assert.Equal("note", steps[0].GetProperty("kind").GetString());
        Assert.Contains("Tasks.Work.Enable() · P11", steps[0].GetProperty("label").GetString());

        File.WriteAllText(mcf, configuration.Replace(":= 10", ":= 11", StringComparison.Ordinal));
        Assert.Equal(0, Run("check", project, "--dependency-graph", output).Exit);
        using var revised = JsonDocument.Parse(File.ReadAllText(output));
        Assert.NotEqual(root.GetProperty("revision").GetString(), revised.RootElement.GetProperty("revision").GetString());
        Assert.Contains(revised.RootElement.GetProperty("entryPoints").EnumerateArray(), entry =>
            entry.GetProperty("nodeId").GetString() == "method:Main/Work" && entry.GetProperty("process").GetString() == "P 10");
    }

    [Fact]
    public void Editor_projects_finds_source_owners_instead_of_the_nearest_project_file()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "source"));
        var source = Write("source/Active.takt", "program Active { void Takt() {} }");
        Write("source/Other.takt", "program Other { void Takt() {} }");
        var nearest = Write("source/Nearby.taktproj", """{"sources":["Other.takt"]}""");
        var owner = Write("Owner.taktproj", """{"sources":["source/Act*.takt"]}""");
        var invalid = Write("Invalid.taktproj", "{");
        var request = JsonSerializer.Serialize(new { filePath = source, projects = new[] { nearest, invalid, owner, owner } });
        var (exit, output) = RunWithInput(request, "editor-projects");
        Assert.True(exit == 0, output);
        Assert.Equal(new[] { owner }, JsonSerializer.Deserialize<string[]>(output));
    }

    [Fact]
    public void Editor_inactive_uses_the_unsaved_buffer_and_the_project_that_contains_the_source()
    {
        var filePath = Write("main.takt", "#if false\nonly on disk\n#endif");
        var unrelated = Write("unrelated.taktproj", """{"target":"F2","sources":["other.takt"]}""");
        var project = Write("project.taktproj", """
            {
                // The editor uses the compiler's project parser and source patterns.
                "target": "K",
                "sources": ["**/*.takt"],
                "defines": ["FEATURE"],
            }
            """);
        var text = """
            /*
            #if false
            comment
            #endif
            */
            #if TAKT && FOXTROT_K && !FOXTROT_2 && FEATURE
            visible
            #elif true
            😀 inactive
            #if true
            still inactive
            #endif
            #else
            also inactive
            #endif
            #undef FEATURE
            #if FEATURE
            locally inactive
            #endif
            """.ReplaceLineEndings("\r\n");
        var input = JsonSerializer.Serialize(new { filePath, text, projects = new[] { unrelated, project } });
        var (exit, output) = RunWithInput(input, "editor-inactive");
        Assert.True(exit == 0, output);
        using var json = JsonDocument.Parse(output);
        var inactive = json.RootElement.EnumerateArray().Select(range =>
            text[range.GetProperty("start").GetInt32()..range.GetProperty("end").GetInt32()]);
        Assert.Equal(["😀 inactive", "still inactive", "also inactive", "locally inactive"], inactive);

        var ambiguous = JsonSerializer.Serialize(new { filePath, text, projects = new[] { project, Write("another.taktproj", "{}") } });
        var result = RunWithInput(ambiguous, "editor-inactive");
        Assert.Equal((0, "[]"), (result.Exit, result.Output.Trim()));
    }

    private JsonDocument EditorMembers(string filePath, string text, string[] projects, int? offset = null,
        string? mode = null, object[]? overlays = null)
    {
        var input = JsonSerializer.Serialize(new { filePath, text, projects, offset, mode, overlays });
        var (exit, output) = RunWithInput(input, "editor-members");
        Assert.True(exit == 0, output);
        return JsonDocument.Parse(output);
    }

    [Fact]
    public void Editor_members_scope_prefers_the_nearest_local_and_projects_user_signatures()
    {
        var file = Write("scope.takt", """
            int Pick(int value) { return value; }
            program Main {
                int item;
                void Takt() {
                    int item;
                    item = Pick(1);
                }
            }
            """);
        var project = Write("scope.taktproj", """{"sources":["scope.takt"]}""");
        var text = File.ReadAllText(file);
        var offset = text.IndexOf("item =", StringComparison.Ordinal);

        using var json = EditorMembers(file, text, [project], offset, "scope");
        var root = json.RootElement;
        Assert.True(root.GetProperty("analyzed").GetBoolean());
        var members = root.GetProperty("members").EnumerateArray().ToArray();
        var item = Assert.Single(members, member => member.GetProperty("name").GetString() == "item");
        Assert.Equal("int", item.GetProperty("returnType").GetString());
        var pick = Assert.Single(members, member => member.GetProperty("name").GetString() == "Pick");
        Assert.Equal("function", pick.GetProperty("kind").GetString());
        Assert.Contains("int", pick.GetProperty("signature").GetString());
        Assert.Equal("value", Assert.Single(pick.GetProperty("parameters").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public void Editor_members_uses_navigate_case_sensitive_user_symbols_across_sibling_overlays()
    {
        var sibling = Write("sibling.takt", "type Device { int Count; }");
        var edited = Write("main.takt", "program Main { Device d; string text; void Takt() { d.Count = d.Count; text = text.Left(1); } }");
        var project = Write("p.taktproj", """{"sources":["main.takt","sibling.takt"]}""");
        var overlay = "type Device { int Count; int Ready; }";
        var source = File.ReadAllText(edited);

        using var json = EditorMembers(edited, source, [project], overlays: [new { filePath = sibling, text = overlay }]);
        var root = json.RootElement;
        Assert.True(root.GetProperty("analyzed").GetBoolean());
        var symbols = root.GetProperty("symbols").EnumerateArray().ToArray();
        var typeUse = Assert.Single(symbols, item => item.GetProperty("member").GetProperty("name").GetString() == "Device");
        Assert.Equal(Path.GetFullPath(sibling), typeUse.GetProperty("member").GetProperty("declaration").GetProperty("filePath").GetString());
        var countUses = symbols.Where(item => item.GetProperty("member").GetProperty("name").GetString() == "Count").ToArray();
        Assert.Equal(2, countUses.Length);
        Assert.All(countUses, item => Assert.Equal(Path.GetFullPath(sibling),
            item.GetProperty("member").GetProperty("declaration").GetProperty("filePath").GetString()));
        var builtinUse = Assert.Single(root.GetProperty("uses").EnumerateArray());
        Assert.Equal("Left", builtinUse.GetProperty("member").GetProperty("name").GetString());

        using var completion = EditorMembers(edited, source, [project], source.IndexOf("d.Count", StringComparison.Ordinal) + 2,
            overlays: [new { filePath = sibling, text = overlay }]);
        Assert.Equal("Device", completion.RootElement.GetProperty("receiverType").GetString());
        Assert.Contains(completion.RootElement.GetProperty("members").EnumerateArray(),
            member => member.GetProperty("name").GetString() == "Ready");

        using var wrongCase = EditorMembers(edited, source.Replace("d.Count", "d.count", StringComparison.Ordinal), [project],
            overlays: [new { filePath = sibling, text = overlay }]);
        Assert.Contains(wrongCase.RootElement.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "TK1007");
        Assert.DoesNotContain(wrongCase.RootElement.GetProperty("symbols").EnumerateArray(),
            item => item.GetProperty("member").GetProperty("name").GetString() == "Count");
    }

    [Fact]
    public void Editor_members_projects_iec_function_signatures_and_diagnostics_without_semantic_noise_on_recovery()
    {
        var file = Write("iec.takt", """
            program Main {
                TON timer;
                void Takt() {
                    time value;
                    value = ADD_TIME(1s, 2s);
                    timer(IN: true, PT: value);
                }
            }
            """);
        var project = Write("iec.taktproj", """{"sources":["iec.takt"],"libraries":["StdLib_fixture.mlb"]}""");
        File.Copy(RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb"), Path.Combine(_dir, "StdLib_fixture.mlb"));
        var text = File.ReadAllText(file);

        using var valid = EditorMembers(file, text, [project]);
        var function = Assert.Single(valid.RootElement.GetProperty("symbols").EnumerateArray(),
            item => item.GetProperty("member").GetProperty("name").GetString() == "ADD_TIME").GetProperty("member");
        Assert.Equal("function", function.GetProperty("kind").GetString());
        Assert.NotEmpty(function.GetProperty("parameters").EnumerateArray());
        var timer = Assert.Single(valid.RootElement.GetProperty("symbols").EnumerateArray(),
            item => item.GetProperty("member").GetProperty("name").GetString() == "timer").GetProperty("member");
        Assert.True(timer.GetProperty("callable").GetBoolean());
        Assert.Equal(new[] { "IN", "PT" }, timer.GetProperty("parameters").EnumerateArray()
            .Select(parameter => parameter.GetProperty("name").GetString()).ToArray());

        var broken = text.Replace("value = ADD_TIME", "missing = ADD_TIME", StringComparison.Ordinal);
        using var diagnosed = EditorMembers(file, broken, [project]);
        Assert.Contains(diagnosed.RootElement.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "TK1002");

        var recovered = broken.Replace("time value;", "time value", StringComparison.Ordinal);
        using var syntax = EditorMembers(file, recovered, [project]);
        Assert.Contains(syntax.RootElement.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("severity").GetString() == "error");
        Assert.DoesNotContain(syntax.RootElement.GetProperty("diagnostics").EnumerateArray(),
            diagnostic => diagnostic.GetProperty("code").GetString() == "TK1002");
    }

    private const string Program = "program Main { int x; void Takt() { x = x + 1; } }";

    [Theory]
    [InlineData(true, "interface I { void Off(); } interface J { void Off(); } type A : I, J { void Off() { } } " + Program,
        "Off() {", "method 'A.Off' implementing the same method of multiple interfaces (I, J) is not supported by the xPRO target")]
    [InlineData(true, "[IecExport] type Fb { void Takt() { int[2] scratch; } }",
        "scratch;", "local array 'scratch' in a method of [IecExport] type 'Fb' (ST adapter VAR_TEMP layout) is not supported by the xPRO target")]
    [InlineData(true, "type Inner { int value; } [IecExport] type Fb { Inner child; void Takt() { } }",
        "child;", "nested Takt component in member 'child' of [IecExport] type 'Fb' (ST adapter layout) is not supported by the xPRO target")]
    [InlineData(true, "type Group { ref bool[] items; } program Main { bool b; Group[2] groups = [{ items = [&b] }, { items = [&b] }]; void Takt() { } }",
        "groups =", "instance array 'groups' of type 'Group' with inferred-length reference array ports (items) is not supported by the xPRO target")]
    public void Xpro_limitations_are_reported_by_the_expected_command(bool rejectedByCheck, string source, string marker, string message)
    {
        Write("limited.takt", source);
        var project = Write("p.taktproj", """{ "sources": ["limited.takt"] }""");
        var column = source.IndexOf(marker, StringComparison.Ordinal) + 1;
        Assert.True(column > 0);
        var diagnostic = $"limited.takt(1,{column}): error TK9001: {message}";
        static string ErrorLine(string output) =>
            Assert.Single(output.ReplaceLineEndings("\n").Split('\n'), line => line.Contains(": error ", StringComparison.Ordinal));

        var (checkExit, checkOutput) = Run("check", project);
        Assert.Equal(rejectedByCheck ? 1 : 0, checkExit);
        Assert.Equal(rejectedByCheck ? diagnostic : "check: OK", rejectedByCheck ? ErrorLine(checkOutput) : checkOutput.Trim());

        var (buildExit, buildOutput) = Run("build", project);
        Assert.Equal(1, buildExit);
        Assert.Equal(diagnostic, ErrorLine(buildOutput));
        Assert.False(Directory.Exists(Path.Combine(_dir, "out")));
    }

    [Fact]
    public void Two_runtime_indices_can_select_a_scalar_array_element()
    {
        Write("supported.takt", """
            type Group { int[3] values; }
            program Main { Group[2] groups; int i; int j; void Takt() { groups[i].values[j] = 1; } }
            """);
        var project = Write("p.taktproj", """{ "name": "Indexed", "sources": ["supported.takt"] }""");
        var (checkExit, checkOutput) = Run("check", project);
        Assert.True(checkExit == 0, checkOutput);
        var (buildExit, buildOutput) = Run("build", project);
        Assert.True(buildExit == 0, buildOutput);
        var mos = File.ReadAllText(Path.Combine(_dir, "out", "Indexed.mos"));
        Assert.Matches(@"(?s)RCHK\s+1\b.*RCHK\s+2\b.*WRIL", mos);
    }

    [Fact]
    public void Project_and_cli_preprocessor_symbols_use_the_effective_target_and_file_scope()
    {
        Write("a.takt", """
            #define LOCAL
            #undef FEATURE
            #if LOCAL && !FEATURE
            global int value;
            #endif
            """);
        Write("b.takt", """
            #if FEATURE && EXTRA && !LOCAL && TAKT && FOXTROT_K && !FOXTROT_2
            program Main { void Takt() { value = 1; } }
            #else
            #error wrong build symbols
            #endif
            """);
        var project = Write("p.taktproj", """{ "sources": ["*.takt"], "defines": ["FEATURE"], "target": "F2" }""");
        var (exit, output) = Run("check", project, "--target", "K", "--define", "EXTRA");
        Assert.True(exit == 0, output);

        Write("b.takt", """
            #if FOXTROT_L && !FOXTROT_K && !FOXTROT_2
            program Main { void Takt() { value = 1; } }
            #else
            #error wrong build symbols
            #endif
            """);
        var seriesL = Write("l.taktproj", """{ "sources": ["*.takt"], "target": "L" }""");
        (exit, output) = Run("check", seriesL);
        Assert.True(exit == 0, output);
        (exit, output) = Run("check", project, "--target", "l");
        Assert.True(exit == 0, output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Native_frontend_returns_one_xpro_file_and_the_project_sources(bool extraSource)
    {
        var source = Write("a.takt", Program);
        var additional = extraSource ? Write("b.takt", "global int other;") : null;
        var project = Write("p.taktproj", """{ "sources": ["*.takt"] }""");
        var response = Path.Combine(_dir, "frontend.json");
        var xpro = Path.ChangeExtension(response, ".xpro");
        var previousValue = Environment.GetEnvironmentVariable("MOSAIC_HOOK_RESULT");
        try
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", response);
            var (exit, _) = Run("mosaic-frontend", project);
            Assert.Equal(0, exit);
            Assert.False(Directory.Exists(Path.Combine(_dir, "out")));
            using var result = JsonDocument.Parse(File.ReadAllText(response));
            var paths = result.RootElement.GetProperty("sources").EnumerateArray().Select(path => path.GetString());
            Assert.Equal(additional is null ? [source] : new[] { source, additional }, paths);
            Assert.NotEmpty(File.ReadAllBytes(xpro));
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", previousValue);
        }
    }

    [Fact]
    public void Native_frontend_does_not_list_the_runtime_sources_of_the_compiler()
    {
        // a date composed from numbers pulls in the calendar runtime (D-081); it is in the xPRO, but no file of the project
        var source = Write("a.takt", "program Main { int year = 2000; date day; void Takt() { day = date(year, 1, 1); } }");
        var project = Write("p.taktproj", """{ "sources": ["a.takt"] }""");
        var response = Path.Combine(_dir, "frontend.json");
        var previousValue = Environment.GetEnvironmentVariable("MOSAIC_HOOK_RESULT");
        try
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", response);
            var (exit, output) = Run("mosaic-frontend", project);
            Assert.True(exit == 0, output);
            using var result = JsonDocument.Parse(File.ReadAllText(response));
            Assert.Equal([source], result.RootElement.GetProperty("sources").EnumerateArray().Select(path => path.GetString()));
            Assert.Contains("taktCalendarDate", File.ReadAllText(Path.ChangeExtension(response, ".xpro")), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", previousValue);
        }
    }

    private const string LibrarySource = """
        [Public] global int published = 3;

        [IecExport]
        type Counter
        {
            in bool pulse;
            out int count;
            int step = 2;
            void Takt() { if (pulse) count = step; }
        }
        """;

    /// <summary>Runs mosaic-frontend like the hook does, for a Mosaic project "P" in the test folder.</summary>
    private (int Exit, string Output, string[] Generated) Frontend(string project, params string[] make)
    {
        if (make.Length > 0) Write("P.mak", string.Join("\r\n", make.Select(file => $"#usefile \"{file}\", 'auto'")));
        var response = Path.Combine(_dir, "frontend.json");
        File.Delete(response);
        var request = Write("request.json", JsonSerializer.Serialize(new { projectDir = _dir, projectName = "P" }));
        var previous = (Environment.GetEnvironmentVariable("MOSAIC_HOOK_RESULT"), Environment.GetEnvironmentVariable("MOSAIC_HOOK_REQUEST"));
        try
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", response);
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_REQUEST", request);
            var (exit, output) = Run("mosaic-frontend", project);
            if (exit != 0) return (exit, output, []);
            using var result = JsonDocument.Parse(File.ReadAllText(response));
            return (exit, output, [.. result.RootElement.GetProperty("generated").EnumerateArray()
                .Select(file => Path.GetRelativePath(_dir, file.GetString()!))]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_RESULT", previous.Item1);
            Environment.SetEnvironmentVariable("MOSAIC_HOOK_REQUEST", previous.Item2);
        }
    }

    private static readonly string[] Generated = [@"out\p.public.st", @"out\p.decl.mos", @"out\p.iec.st"];

    [Fact]
    public void Native_frontend_writes_the_ST_files_the_Mosaic_project_includes()
    {
        Write("a.takt", LibrarySource);
        Write("user.st", "PROGRAM prgUser\r\nEND_PROGRAM\r\n");
        var project = Write("p.taktproj", """{ "sources": ["a.takt"], "iecSources": ["user.st"] }""");

        var (exit, output, files) = Frontend(project, [.. Generated, "user.st", "a.takt"]);

        Assert.True(exit == 0, output);
        Assert.Equal(Generated, files);
        Assert.Contains("FUNCTION_BLOCK", File.ReadAllText(Path.Combine(_dir, Generated[2])));
        Assert.False(File.Exists(Path.Combine(_dir, "out", "p.mos")));   // the xPRO goes to the hook only

        // an unchanged file keeps its time stamp and Mosaic is not told to reload it
        var stamp = new DateTime(2000, 1, 1);
        File.SetLastWriteTime(Path.Combine(_dir, Generated[2]), stamp);
        var unchanged = Frontend(project);
        Assert.Equal(0, unchanged.Exit);
        Assert.Empty(unchanged.Generated);
        Assert.Equal(stamp, File.GetLastWriteTime(Path.Combine(_dir, Generated[2])));

        // only the files with a new content are reported
        File.WriteAllText(Path.Combine(_dir, Generated[2]), "(* stale *)");
        Assert.Equal([Generated[2]], Frontend(project).Generated);
    }

    [Fact]
    public void Native_frontend_empties_included_files_which_the_build_no_longer_needs()
    {
        Write("a.takt", "program Main { void Takt() { } }");
        var project = Write("p.taktproj", """{ "sources": ["a.takt"] }""");

        var (exit, output, files) = Frontend(project, [.. Generated, "a.takt"]);

        Assert.True(exit == 0, output);
        Assert.Equal(Generated, files);
        Assert.StartsWith("(* takt:", File.ReadAllText(Path.Combine(_dir, Generated[0])));
        Assert.StartsWith("; takt:", File.ReadAllText(Path.Combine(_dir, Generated[1])));
    }

    [Theory]
    [InlineData("a.takt", "add to the project")]
    [InlineData(@"out\p.public.st|out\p.decl.mos|out\p.iec.st|a.takt", @"#usefile ""user.st""")]
    [InlineData(@"out\p.decl.mos|out\p.public.st|out\p.iec.st|user.st|a.takt", "has to follow")]
    [InlineData(@"user.st|out\p.public.st|out\p.decl.mos|out\p.iec.st|a.takt", "has to follow")]
    [InlineData(@"out\p.public.st|out\p.decl.mos|a.takt|out\p.iec.st|user.st", "has to follow")]
    public void Native_frontend_refuses_a_project_which_does_not_include_the_files_in_order(string make, string message)
    {
        Write("a.takt", LibrarySource);
        Write("user.st", "PROGRAM prgUser\r\nEND_PROGRAM\r\n");
        var project = Write("p.taktproj", """{ "sources": ["a.takt"], "iecSources": ["user.st"] }""");

        var (exit, output, _) = Frontend(project, make.Split('|'));

        Assert.Equal(1, exit);
        Assert.Contains("P.mak", output);
        Assert.Contains(message, output);
        Assert.False(Directory.Exists(Path.Combine(_dir, "out")));
    }

    [Fact]
    public void Native_frontend_names_the_missing_Mosaic_project_file()
    {
        Write("a.takt", LibrarySource);
        var project = Write("p.taktproj", """{ "sources": ["a.takt"] }""");

        var (exit, output, _) = Frontend(project);

        Assert.Equal(1, exit);
        Assert.Contains("P.mak", output);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("build")]
    [InlineData("dump-ir")]
    public void Project_diagnostic_paths_can_be_absolute_without_changing_the_default(string command)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sub dir"));
        var relative = Path.Combine("sub dir", "broken.takt");
        var source = Write(relative, "program Main { void Takt() { missing = 0; } }");
        var project = Write("p.taktproj", """{ "sources": ["sub dir/broken.takt"] }""");

        var (exit, output) = Run(command, project);
        var (absoluteExit, absoluteOutput) = Run(command, project, "--absolute-diagnostics");

        Assert.Equal(1, exit);
        Assert.Equal(exit, absoluteExit);
        Assert.Contains($"\n{relative}(", "\n" + output);
        Assert.Equal(output.Replace(relative + "(", source + "("), absoluteOutput);
    }

    // --- sources -----------------------------------------------------------------------------

    [Fact]
    public void Missing_source_named_explicitly_is_TK0100_even_when_another_source_exists()
    {
        Write("a.takt", Program);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt", "chybi.takt"] }""");

        var (exit, output) = Run("check", project);

        Assert.Equal(1, exit);
        Assert.Contains("p.taktproj(1,1): error TK0100: source file 'chybi.takt' not found", output);
        Assert.DoesNotContain("no source files match", output);
    }

    [Fact]
    public void Missing_source_is_reported_by_the_project_loader()
    {
        Write("a.takt", Program);
        var project = TaktProject.Load(Write("p.taktproj", """{ "name": "P", "sources": ["a.takt", "sub/b.takt"] }"""));

        Assert.Equal(["sub/b.takt"], project.MissingSources());
        var (compilation, diagnostics) = ProjectLoader.Check(project);
        Assert.Null(compilation);
        var d = Assert.Single(diagnostics);
        Assert.Equal("TK0100", d.Code);
        Assert.Equal("source file 'sub/b.takt' not found", d.Message);
    }

    [Fact]
    public void Pattern_matching_nothing_is_fine_when_the_project_has_sources()
    {
        Write("a.takt", Program);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt", "src/**/*.takt"] }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);
    }

    [Fact]
    public void Project_without_any_source_still_reports_no_match()
    {
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["src/*.takt"] }""");

        var (exit, output) = Run("check", project);

        Assert.Equal(1, exit);
        Assert.Contains("error TK0100: no source files match src/*.takt", output);
    }

    [Fact] // TKT-12
    public void Missing_iec_source_is_TK0100_in_check_and_build()
    {
        Write("a.takt", Program);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "iecSources": ["chybi.st"] }""");
        var output = Path.Combine(_dir, "out");
        const string expected = "p.taktproj(1,1): error TK0100: ST source file 'chybi.st' (iecSources) not found";

        var check = Run("check", project);
        var build = Run("build", project, "-o", output);

        Assert.Equal(1, check.Exit);
        Assert.Contains(expected, check.Output);
        Assert.Equal(1, build.Exit);
        Assert.Contains(expected, build.Output);
        Assert.Contains("build: failed (no xPRO generated)", build.Output);
        Assert.DoesNotContain("Exception", build.Output);
        Assert.False(Directory.Exists(output));
    }

    [Fact] // TKT-14
    public void Iec_program_not_declared_in_iec_sources_is_TK0100()
    {
        Write("a.takt", Program);
        Write("user.st", "PROGRAM prgOther\nEND_PROGRAM\n");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "iecSources": ["user.st"], "iecPrograms": ["prgUser"] }""");

        var (exit, output) = Run("check", project);

        Assert.Equal(1, exit);
        Assert.Contains("error TK0100: ST program 'prgUser' (iecPrograms) is not declared in iecSources", output);
    }

    [Fact] // O-06: the build number covers the content of the linked libraries
    public void Build_number_changes_with_the_content_of_a_library()
    {
        Write("h.takt", "program Main { [HaSwitch(Name = \"S\", Id = \"s\")] bool s; TON t; void Takt() { t(IN: s, PT: 1s); } }");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["h.takt"], "libraries": ["LocalLib/StdLib_fixture.mlb"] }""");
        Directory.CreateDirectory(Path.Combine(_dir, "LocalLib"));
        var lib = Path.Combine(_dir, "LocalLib", "StdLib_fixture.mlb");
        File.Copy(RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb"), lib);

        string Revision(string output)
        {
            var (exit, text) = Run("build", project, "-o", Path.Combine(_dir, output));
            Assert.True(exit == 0, text);
            return System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_dir, output, "entities.json")))
                .RootElement.GetProperty("revision").GetString()!;
        }

        var first = Revision("out1");
        Assert.Equal(first, Revision("out2"));                                      // deterministic
        File.AppendAllText(lib, " ");                                                // another build of the same library
        var changed = Revision("out3");

        Assert.NotEqual(first, changed);
        // the generated code differs only in the build number itself
        static string WithoutRevision(string mos) => System.Text.RegularExpressions.Regex.Replace(mos, @"udint \d+ +; build number \w+", "");
        Assert.Equal(WithoutRevision(File.ReadAllText(Path.Combine(_dir, "out1", "P.mos"))),
            WithoutRevision(File.ReadAllText(Path.Combine(_dir, "out3", "P.mos"))));
    }

    [Fact]
    public void Existing_iec_source_is_copied_with_crlf_and_listed_in_the_files()
    {
        Write("a.takt", Program);
        Write("user.st", "PROGRAM prgUser\nEND_PROGRAM");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "iecSources": ["user.st"] }""");
        var output = Path.Combine(_dir, "out");

        var (exit, text) = Run("build", project, "-o", output);

        Assert.True(exit == 0, text);
        Assert.Equal("PROGRAM prgUser\r\nEND_PROGRAM\r\n", File.ReadAllText(Path.Combine(output, "user.st")));
        Assert.Equal(["user.st", "P.mos"], File.ReadAllLines(Path.Combine(output, "P.files")));
    }

    // --- options on top of a project ----------------------------------------------------------

    /// <summary>program.Takt() → F1 → … → F16: call depth 17, the limit of F2 (17) but over the limit of K (16).</summary>
    private static string Depth17()
    {
        var functions = string.Concat(Enumerable.Range(1, 16).Select(i =>
            i < 16 ? $"void F{i}() {{ F{i + 1}(); }}\n" : $"void F{i}() {{ }}\n"));
        return functions + "program Main { void Takt() { F1(); } }";
    }

    [Fact]
    public void Target_option_replaces_the_target_of_the_project()
    {
        Write("deep.takt", Depth17());
        var project = Write("p.taktproj", """{ "name": "P", "target": "F2", "sources": ["deep.takt"] }""");

        var f2 = Run("check", project);
        var k = Run("check", project, "--target", "K");

        Assert.True(f2.Exit == 0, f2.Output);
        Assert.Equal(1, k.Exit);
        Assert.Contains("error TK4010: call depth 17 exceeds the limit 16 of target K", k.Output);
    }

    [Fact]
    public void Lib_option_adds_a_library_to_the_project()
    {
        Write("t.takt", "program Main { TON t; void Takt() { t(IN: true, PT: 1s); } }");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["t.takt"] }""");
        var lib = RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb");

        var without = Run("check", project);
        var with = Run("check", project, "--lib", lib);

        Assert.Equal(1, without.Exit);
        Assert.Contains("error TK1003: type 'TON' not found", without.Output);
        Assert.True(with.Exit == 0, with.Output);
    }

    [Fact]
    public void Symbols_option_adds_a_symbol_catalog_to_the_project()
    {
        Write("e.takt", "extern bool ExistingAlarmState;\nprogram Main { bool a; void Takt() { a = ExistingAlarmState; } }");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["e.takt"] }""");
        var symbols = RepoPath("tests", "Takt.Tests", "TestData", "iec", "io.symbols.json");

        var without = Run("check", project);
        var with = Run("check", project, "--symbols", symbols);

        Assert.Equal(1, without.Exit);
        Assert.Contains("error TK1009", without.Output);
        Assert.True(with.Exit == 0, with.Output);
    }

    [Fact]
    public void Project_file_cannot_be_combined_with_other_inputs()
    {
        var source = Write("a.takt", Program);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"] }""");

        var (exit, output) = Run("check", project, source);

        Assert.Equal(2, exit);
        Assert.Contains("a project file cannot be combined with other input files", output);
    }

    // --- library projects (D-057) -------------------------------------------------------------

    private const string UserSt = "PROGRAM prgUser\r\n  VAR fb : Counter; END_VAR\r\n  fb(pulse := TRUE);\r\nEND_PROGRAM\r\n";

    private const string Library = "[IecExport] type Counter { in bool pulse; out int count; void Takt() { if (pulse) count = count + 1; } }";

    [Fact]
    public void A_library_project_builds_adapter_and_xpro_without_p0()
    {
        Write("lib.takt", Library);
        Write("user.st", UserSt);
        var project = Write("Lib.taktproj", """{ "name": "Lib", "sources": ["lib.takt"], "iecSources": ["user.st"] }""");

        var (exit, output) = Run("build", project);

        Assert.True(exit == 0, output);
        var outDir = Path.Combine(_dir, "out");
        Assert.Equal(["Lib.decl.mos", "Lib.iec.st", "user.st", "Lib.mos"], File.ReadAllLines(Path.Combine(outDir, "Lib.files")));
        Assert.DoesNotMatch(@"(?m)^P\s+0", File.ReadAllText(Path.Combine(outDir, "Lib.mos")));
    }

    [Fact]
    public void Iec_programs_in_a_library_project_are_TK0100_in_check()
    {
        Write("lib.takt", Library);
        Write("user.st", UserSt);
        var project = Write("Lib.taktproj", """{ "name": "Lib", "sources": ["lib.takt"], "iecSources": ["user.st"], "iecPrograms": ["prgUser"] }""");

        var (exit, output) = Run("check", project);

        Assert.Equal(1, exit);
        Assert.Contains("error TK0100: \"iecPrograms\" needs a Takt 'program'", output);
    }

    [Fact]
    public void A_web_view_in_a_library_project_is_TK5012()
    {
        Write("lib.takt", Library + " global bool lamp;");
        Write("v.webview.json", """{ "name": "web_v", "command": "web_cmd", "groups": [ { "name": "bits", "kind": "bits", "items": [ { "symbol": "lamp" } ] } ] }""");
        var project = Write("Lib.taktproj", """{ "name": "Lib", "sources": ["lib.takt"], "webViews": ["v.webview.json"] }""");

        var (exit, output) = Run("build", project);

        Assert.Equal(1, exit);
        Assert.Contains("TK5012", output);
        Assert.Contains("web views need a 'program'", output);
    }

    // --- settings of the Mosaic project (D-058) ---------------------------------------------------

    private const string Published = "[Public] global int counter = 1;\nprogram Main { void Takt() { counter = counter + 1; } }";

    private const string AllOff = "[filesystem]\r\nautofiletransfer=1\r\nsendpux=0\r\nsendexp=0\r\nsendpub=0\r\ngenpuxver=0\r\npuxutf8=0\r\ngeniecexp=0\r\ngenpub=0\r\n";

    private const string AllOn = "[compiler]\r\ngenpub=0\r\n[filesystem]\r\nautofiletransfer=1\r\nsendpux=1\r\nsendexp=1\r\nsendpub=1\r\ngenpuxver=3\r\npuxutf8=1\r\ngeniecexp=1\r\ngenpub=1\r\nshortedsend=\"www\\var\"\r\n";

    private string MosaicProject(string plc)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Dum"));
        return Write(Path.Combine("Dum", "DUM.PLC"), plc);
    }

    [Fact]
    public void Settings_needed_for_published_variables_are_TK0101_warnings_in_check()
    {
        MosaicProject(AllOff);
        Write("a.takt", Published);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Dum" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);   // warnings only
        Assert.Contains("warning TK0101: Mosaic project DUM.PLC: 'Assembler (soubor .pub)' is off (genpub=0)", output);
        Assert.Contains("'XML (soubor .pux)' version V3 with UTF-8 is recommended (genpuxver=0, puxutf8=0)", output);
        Assert.Contains("'IEC 1131 (soubor .exp)' is off (geniecexp=0)", output);
        Assert.Contains("files are not sent to the PLC (sendpub=0, sendpux=0, sendexp=0)", output);
        Assert.Equal(4, output.Split('\n').Count(l => l.Contains("TK0101")));
    }

    [Fact]
    public void A_mosaic_project_with_the_required_settings_gets_no_warning()
    {
        MosaicProject(AllOn);
        Write("a.takt", Published);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Dum/DUM.PLC" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("TK0101", output);   // only [filesystem] counts, not genpub=0 of another section
    }

    [Theory]
    [InlineData("\"ExportPilot\"", "'ExportPilot'")]
    [InlineData("\"webstranky\\\\var\"", "'webstranky'")]
    public void A_short_name_part_longer_than_8_characters_is_TK0101(string shortName, string part)
    {
        MosaicProject(AllOn.Replace("shortedsend=\"www\\var\"", "shortedsend=" + shortName));
        Write("a.takt", Published);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Dum" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);   // a warning
        Assert.Contains("warning TK0101: Mosaic project DUM.PLC: the short name for sending files to the PLC", output);
        Assert.Contains($"has a part longer than 8 characters ({part})", output);
        Assert.Single(output.Split('\n'), l => l.Contains("TK0101"));
    }

    [Fact]
    public void A_long_short_name_without_sending_files_is_not_checked()
    {
        MosaicProject(AllOn.Replace("autofiletransfer=1", "autofiletransfer=0").Replace("shortedsend=\"www\\var\"", "shortedsend=\"ExportPilot\""));
        Write("a.takt", Published);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Dum" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);
        Assert.Contains("files are not sent to the PLC (autofiletransfer=0)", output);
        Assert.DoesNotContain("short name", output);
    }

    [Fact]
    public void A_program_without_published_variables_needs_no_settings()
    {
        MosaicProject(AllOff);
        Write("a.takt", Program);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Dum" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);
        Assert.DoesNotContain("TK0101", output);
    }

    [Fact]
    public void A_mosaic_project_without_plc_file_is_TK0100()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Prazdny"));
        Write("a.takt", Published);
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "mosaicProject": "Prazdny" }""");

        var (exit, output) = Run("check", project);

        Assert.Equal(1, exit);
        Assert.Contains("error TK0100: Mosaic project 'Prazdny' (mosaicProject): no single .PLC file found", output);
    }

    [Fact]
    public void The_mosaic_project_is_found_above_the_io_configurator_folder()
    {
        MosaicProject(AllOff);
        var io = Path.Combine(_dir, "Dum", "IOConfigurator");
        Directory.CreateDirectory(io);
        foreach (var f in Directory.GetFiles(RepoPath("tests", "Takt.Tests", "TestData", "ioconfig", "IOConfigurator")))
        {
            File.Copy(f, Path.Combine(io, Path.GetFileName(f)));
        }

        Write("a.takt", "[Public] global bool copy;\nprogram Main { void Takt() { copy = IO.Tlacitko; } }");
        var project = Write("p.taktproj", """{ "name": "P", "sources": ["a.takt"], "ioConfig": "Dum/IOConfigurator" }""");

        var (exit, output) = Run("check", project);

        Assert.True(exit == 0, output);
        Assert.Contains("warning TK0101: Mosaic project DUM.PLC: 'Assembler (soubor .pub)' is off", output);
    }
}
