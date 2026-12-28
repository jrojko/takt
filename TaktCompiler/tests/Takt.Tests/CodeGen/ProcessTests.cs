using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Compiler coverage for native PLC processes and Tasks.</summary>
public sealed class ProcessTests : SemanticTestBase
{
    [Theory]
    [InlineData("nodes[1].dst")]
    [InlineData("nodes[0].inner.item")]
    [InlineData("src")]
    public void Reference_copy_requires_initialized_owner(string path)
    {
        const string prefix = """
            struct S {int n;}
            global S[2] cells;
            global int result;
            type Leaf {ref S item; int Read(){return item.n;}}
            type Mid {ref S dst; Leaf inner={item=dst};}
            program House {
            """;
        const string nodes = "Mid[2] nodes=[{dst=cells[0]},{dst=cells[1]}];";
        const string suffix = "void Takt(){result=copy.Read();}}";
        var start = prefix + (path == "src" ? "alias src=nodes[1].dst;" : "");
        var copy = "Leaf copy={item=" + path + "};";
        Assert.Contains(Compile(start + copy + nodes + suffix).Diagnostics, d => d.Code == "TK3009");
        Ok(start + nodes + copy + suffix);
        Ok(prefix + "Leaf copy={item=cells[1]};" + nodes + suffix);
    }

    [Theory]
    [InlineData(64, true, false)]
    [InlineData(1, true, true)]
    [InlineData(64, false, true)]
    public void Generated_export_respects_IEC_occupancy(int occupied, bool export, bool success)
    {
        var source = """
            [Device("light")] type Box {
                bool flag;
                [Control("on")] bool On {get => flag; set => flag=value;}
            }
            program House {int x;
            """ + (export ? "[Web] Box b;" : "") + "void Takt(){x++;}}";
        var c = Compile(source, options: new CompilationOptions(TargetPlatform.F2)
            { OccupiedIecProcesses = new HashSet<int> { occupied } });
        Assert.Empty(c.Diagnostics);
        var result = XProBackend.Build(c, "Processes", new XProOptions(Generator: "process-tests"));
        Assert.Equal(success, result.Success);
        if (!success) Assert.Contains(result.Diagnostics, d => d.Code == "TK4028");
    }

    private static XProBackend.Result Build(string source, TargetPlatform target = TargetPlatform.F2)
    {
        var compilation = Compile(source, options: new CompilationOptions(target));
        Assert.Empty(compilation.Diagnostics);
        var result = XProBackend.Build(compilation, "Processes", new XProOptions(Generator: "process-tests"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    [Fact]
    public void Fixed_processes_register_methods_in_declaration_order_and_share_program_state()
    {
        const string source = """
            program App {
                int shared;
                [Cycle] void First() { shared = shared + 1; }
                [Cycle] void Second() { shared = shared + 1; }
                [WarmRestart] [ColdRestart] void Initialize() { shared = 0; }
                [Phase1] void Phase() { shared = shared + 1; }
                [Every400ms, Every3200ms, Every25600ms, Every204800ms, Every1638400ms]
                void Timed() { shared = shared + 1; }
                [EndCycle] void Finish() { shared = shared + 1; }
            }
            """;
        var compilation = Compile(source);
        Assert.Empty(compilation.Diagnostics);
        Assert.Equal(new[] { "First", "Second" }, compilation.ProcessMethods
            .Where(m => m.Process == 0).Select(m => m.Method.Name));

        var output = XProBackend.Build(compilation, "Processes", new XProOptions(Generator: "process-tests")).Text!;
        Assert.Contains("P     0", output);
        Assert.Contains("P     1", output);
        foreach (var process in Enumerable.Range(5, 5))
            Assert.Contains($"P     {process}", output);
        Assert.Contains("P     62", output);
        Assert.Contains("P     63", output);
        Assert.Contains("P     64", output);
        Assert.True(output.IndexOf("App.First", StringComparison.Ordinal) < output.IndexOf("App.Second", StringComparison.Ordinal));
    }

    [Fact]
    public void Implicit_takt_is_suppressed_by_explicit_cycle_and_absent_program_has_no_p0()
    {
        var implicitTakt = Build("program P { void Takt() { } }").Text!;
        Assert.Contains("P     0", implicitTakt);
        Assert.Contains("P.Takt", implicitTakt);

        var explicitCycle = Build("program P { void Takt() { } [Cycle] void Control() { } }").Text!;
        Assert.Equal(1, Count(explicitCycle, "P     0"));
        Assert.DoesNotContain("P.Takt", explicitCycle);

        var noCycle = Build("program { [Phase1] void Takt() { } }").Text!;
        Assert.DoesNotContain("P     0", noCycle);
        Assert.Contains("P     1", noCycle);

        var noProgram = Build("type Worker { void Takt() { } }").Text!;
        Assert.DoesNotContain("P     0", noProgram);
    }

    [Fact]
    public void Task_operations_use_native_activation_bits_and_repeat_translation_is_deterministic()
    {
        const string source = """
            program App {
                [Task] void Alpha() { Tasks.Beta.Disable(); }
                [Task] void Beta() { }
                bool wasEnabled;
                void Takt() {
                    Tasks.Alpha.Enable();
                    wasEnabled = Tasks.Beta.Enabled;
                }
            }
            """;
        var first = Build(source).Text!;
        var second = Build(source).Text!;
        Assert.Equal(first, second);
        Assert.Contains("P     10", first);
        Assert.Contains("P     11", first);
        Assert.Contains("%S25.1", first);
        Assert.Contains("%S25.2", first);
    }

    [Theory]
    [InlineData("[Cycle] int Bad() { return 1; }", "TK5002")]
    [InlineData("[Cycle] void Bad(int x) { }", "TK5002")]
    [InlineData("[Cycle] [Cycle] void Bad() { }", "TK5007")]
    [InlineData("[NoSuchProcess] void Bad() { }", "TK5001")]
    [InlineData("int Takt() { return 1; }", "TK4012")]
    public void Invalid_process_declarations_report_expected_diagnostics(string method, string code)
    {
        var compilation = Compile("program P { " + method + " }");
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void Target_platform_process_mapping_is_compiled_for_f2_and_k()
    {
        const string source = "program P { [Task] void Work() { } }";
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K })
        {
            var compilation = Compile(source, options: new CompilationOptions(target));
            Assert.Empty(compilation.Diagnostics);
            var result = XProBackend.Build(compilation, "Processes", new XProOptions(Generator: "process-tests"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains("P     10", result.Text);
        }
    }

    [Fact]
    public void Task_references_report_missing_members_operations_and_read_only_writes()
    {
        foreach (var (statement, expectedCode) in new[]
        {
            ("Tasks.Missing.Enable();", "TK2111"),
            ("Tasks.Worker.Start();", "TK2111"),
            ("Tasks.Worker.Enabled = true;", "TK3014"),
            ("var invalid = Tasks.Worker;", "TK2111"),
            ("int Tasks = 0;", "TK2111"),
        })
        {
            var compilation = Compile("program P { [Task] void Worker() { } void Takt() { " + statement + " } }");
            Assert.Contains(compilation.Diagnostics, d => d.Code == expectedCode);
        }
    }

    [Fact]
    public void Occupied_and_exhausted_native_task_slots_are_diagnosed()
    {
        var occupied = Compile("program P { [Phase1] void Busy() { } }",
            options: new CompilationOptions { OccupiedIecProcesses = new HashSet<int> { 1 } });
        Assert.Contains(occupied.Diagnostics, d => d.Code == "TK4028");

        var methods = string.Join("\n", Enumerable.Range(0, 32).Select(i => $"[Task] void Task{i}() {{ }}"));
        var full = Compile("program P { " + methods + " }");
        Assert.Contains(full.Diagnostics, d => d.Code == "TK4028");
    }

    [Fact]
    public void Process_attributes_outside_program_and_task_attribute_combination_are_diagnosed()
    {
        var outside = Compile("[Cycle] void Tick() { }");
        Assert.Contains(outside.Diagnostics, d => d.Code == "TK5002");

        var combination = Compile("program P { [Task] [Cycle] void Worker() { } }");
        Assert.Contains(combination.Diagnostics, d => d.Code == "TK5007");
    }

    [Fact]
    public void Enabling_a_task_is_not_a_synchronous_call_edge()
    {
        var compilation = Ok("program P { [Task] void Work() { } void Takt() { Tasks.Work.Enable(); } }");
        var graph = compilation.Dependencies!;
        Assert.Contains(graph.Edges, edge => edge.Kind == "taskEnable");
        Assert.DoesNotContain(graph.Edges, edge => edge.Kind == "call");
    }

    private static int Count(string text, string value) =>
        (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length) / value.Length;
}
