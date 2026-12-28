using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-057: a project without a Takt program but with [IecExport] types is a library for ST programs of the Mosaic project.
/// Takt generates the adapters and the methods and initialises in P 58; the task configuration of the Mosaic project runs
/// the ST programs, so there is no P 0 (experiment X17).
/// </summary>
public sealed class LibraryTests : SemanticTestBase
{
    private const string Counter = """
        [IecExport]
        type Counter
        {
            in bool pulse;
            out int count;
            int step = 2;
            bool last;
            void Takt() { if (pulse && !last) count = count + step; last = pulse; }
        }
        """;

    private static XProBackend.Result Build(string source)
    {
        var result = XProBackend.Build(Ok(source), "Lib");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    [Fact]
    public void A_project_with_iec_export_types_and_no_program_is_a_library()
    {
        var c = Ok(Counter);
        Assert.True(c.IsLibrary);
        Assert.Null(c.Program);
    }

    [Fact]
    public void A_project_without_program_or_iec_export_has_no_cyclic_process()
    {
        var result = Build("type T { int v; }");
        Assert.True(result.Module!.IsLibrary);
        Assert.DoesNotMatch(@"(?m)^P\s+0\b", result.Text!);
    }

    [Fact]
    public void A_library_has_the_st_adapter_and_no_cyclic_process()
    {
        var result = Build(Counter);
        Assert.True(result.Module!.IsLibrary);
        Assert.Contains("FUNCTION_BLOCK Counter", result.IecAdapters);
        Assert.Contains("step : DINT := 2;", result.IecAdapters);           // initial value in the adapter (TKT-05)
        Assert.DoesNotMatch(@"(?m)^P\s+0\b", result.Text!);
        Assert.Contains("library (D-057): no cyclic process", result.Text);
        Assert.DoesNotMatch(@"(?m)^P\s+58\b", result.Text!);                 // nothing to initialise
    }

    [Fact]
    public void Globals_of_a_library_are_initialised_in_p58_also_when_published()
    {
        var result = Build(Counter + """
            namespace Lib { global int version = 7; [Public] global int published = 3; global int[2] pair = [4, 5]; }
            """);
        Assert.Matches(@"(?ms)^P\s+58\b.*LD\s+dint 7\s+WR\s+G_Lib_version.*CAL\s+I_library.*^E\s+58", result.Text!);
        Assert.Matches(@"(?s)I_library:.*LD\s+dint 3\s+WR\s+Lib~published", result.Text!);   // PUBLIC mirror cell (D-034)
        Assert.Matches(@"(?s)I_library:.*LD\s+dint 5", result.Text!);                          // global array initializer (D-051)
        Assert.Contains("published {PUBLIC} : DINT;", result.PublicSt);
        Assert.Contains("#defpou P_library", result.Text);
    }

    [Fact]
    public void The_ir_of_a_library_has_no_entry()
    {
        var (module, _) = IrLowering.Lower(Ok(Counter), "Lib");
        Assert.Null(module!.Entry);
        Assert.Contains("entry (library: none)", IrPrinter.Print(module));
    }

    [Fact]
    public void Call_depth_of_an_exported_type_counts_the_st_program_and_warns_without_reserve()
    {
        static string Chain(int n) => string.Concat(Enumerable.Range(1, n).Select(i =>
            i == n ? $"int F{i}(int v) {{ return v; }}\n" : $"int F{i}(int v) {{ return F{i + 1}(v); }}\n"));

        // Takt() + 14 functions = 15, + the ST program = 16 of 17 (F2): within the limit, reserve below 2 -> TK4018
        var near = Compile(Chain(14) + "[IecExport] type Deep { out int r; void Takt() { r = F1(1); } }");
        Assert.DoesNotContain(near.Diagnostics, d => d.IsError);
        var warning = Assert.Single(near.Diagnostics, d => d.Code == "TK4018");
        Assert.Contains("at least 16", warning.Message);

        // Takt() + 17 functions + the ST program = 19 > 17
        var deep = Compile(Chain(17) + "[IecExport] type Deep { out int r; void Takt() { r = F1(1); } }");
        var error = Assert.Single(deep.Diagnostics, d => d.Code == "TK4010");
        Assert.Contains("ST program -> Deep.Takt -> F1", error.Message);
    }

    [Fact]
    public void A_shallow_library_has_no_depth_warning()
    {
        Assert.DoesNotContain(Ok(Counter).Diagnostics, d => d.Code is "TK4010" or "TK4018");
    }
}
