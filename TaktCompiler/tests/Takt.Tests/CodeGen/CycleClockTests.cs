using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-082: <c>Cycle.Now/Delta/Count/First</c> and <c>elapsed(start)</c>. The run-time behaviour is verified on the
/// simulators (tests/Integration/test_cycletime.py).
/// </summary>
public class CycleClockTests : SemanticTestBase
{
    private static XProBackend.Result Build(string source, TargetPlatform target = TargetPlatform.F2)
    {
        var compilation = Compile(source, options: new CompilationOptions { Target = target });
        Assert.Empty(compilation.Diagnostics);
        var result = XProBackend.Build(compilation, "Clock", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return result;
    }

    private static string Cyclic(string mos)
    {
        mos = mos.ReplaceLineEndings("\n");
        var start = mos.IndexOf("\nP     0", StringComparison.Ordinal);
        return mos[start..mos.IndexOf("\nE     0", start, StringComparison.Ordinal)];
    }

    [Fact]
    public void A_program_which_does_not_use_the_time_base_gets_nothing_for_it()
    {
        var result = Build(Prog("", "bool done;"));
        Assert.Null(result.Module!.CycleDelta);
        Assert.Null(result.Module.CycleCount);
        Assert.DoesNotContain("%SL52", result.Text!);
        Assert.DoesNotContain("cycle", result.Text!.Replace("cyclic process: program.Takt() once per cycle", ""));
    }

    [Fact]
    public void Cycle_now_and_elapsed_read_the_register_and_allocate_nothing()
    {
        var result = Build(Prog("if (elapsed(start) >= 4s) start = Cycle.Now;", "time start;"));
        Assert.Null(result.Module!.CycleDelta);
        Assert.Null(result.Module.CycleCount);
        Assert.Null(result.Module.FirstCycle);
        Assert.Empty(result.Module.Globals);
        Assert.DoesNotContain("%SL52", Cyclic(result.Text!));
        Assert.Contains("MIN", result.Text!);
    }

    [Fact]
    public void Delta_and_count_are_computed_at_the_start_of_the_cycle_only_when_read()
    {
        var delta = Build(Prog("last = Cycle.Delta;", "time last;"));
        Assert.NotNull(delta.Module!.CycleDelta);
        Assert.Null(delta.Module.CycleCount);
        var cycle = Cyclic(delta.Text!);
        Assert.True(cycle.IndexOf("%SL52", StringComparison.Ordinal) < cycle.IndexOf("CAL", StringComparison.Ordinal));

        var count = Build(Prog("n = Cycle.Count + Cycle.Count;", "uint n;"));
        Assert.Null(count.Module!.CycleDelta);
        Assert.NotNull(count.Module.CycleCount);
        Assert.Single(count.Module.Globals);
        Assert.DoesNotContain("%SL52", count.Text!);
    }

    [Theory]
    [InlineData(TargetPlatform.F2)]
    [InlineData(TargetPlatform.K)]
    [InlineData(TargetPlatform.L)]
    public void Both_series_get_the_same_code(TargetPlatform target)
    {
        var result = Build(Prog("last = Cycle.Delta; n = Cycle.Count; since = elapsed(last);", "time last; time since; uint n;"), target);
        var cycle = Cyclic(result.Text!);
        Assert.Contains("AND", cycle);
        Assert.Contains("udint 4294967295", cycle);
        Assert.Contains("MIN", result.Text!);
    }

    [Fact]
    public void Cycle_first_is_the_same_flag_as_firstCycle()
    {
        var a = Build(Prog("done = Cycle.First;", "bool done;"));
        var b = Build(Prog("done = firstCycle();", "bool done;"));
        // the listings differ only in the quoted source lines
        static string Code(XProBackend.Result result) => string.Join('\n',
            IrPrinter.Print(result.Module!).ReplaceLineEndings("\n").Split('\n').Where(line => !line.TrimStart().StartsWith('#')));
        Assert.Equal(Code(b), Code(a));
    }

    [Fact]
    public void Names_of_the_program_win_over_Cycle_and_elapsed()
    {
        var result = Build(Prog("""
            Cycle.Now = 5;
            n = elapsed(Cycle.Now);
            """, "Clock Cycle; int n; int elapsed(int x) { return x + 1; }", "struct Clock { int Now; }"));
        Assert.DoesNotContain("%SL52", result.Text!);
    }

    [Theory]
    [InlineData("t = Cycle.Nov;", "TK1007", "Nov")]
    [InlineData("t = elapsed();", "TK4006", "elapsed()")]
    [InlineData("t = elapsed(t, t);", "TK4006", "elapsed(t, t)")]
    [InlineData("t = elapsed(n);", "TK2001", "n)")]
    [InlineData("static if (Cycle.Count > 0) { }", "TK2110", "Cycle.Count")]
    public void Wrong_use_is_reported(string statement, string code, string marker)
    {
        Expect(Prog(statement, "time t; int n;"), code, marker);
    }

    [Theory]
    [InlineData("Cycle.Now = 0ms;")]
    [InlineData("Cycle.Count = 0;")]
    [InlineData("elapsed(t);")]
    [InlineData("Cycle.Now();")]
    public void The_values_are_read_only(string statement)
    {
        Assert.True(Compile(Prog(statement, "time t;")).HasErrors);
    }

    [Theory]
    [InlineData("global time g = Cycle.Now;")]
    [InlineData("const time C = Cycle.Now;")]
    [InlineData("global uint g = Cycle.Count;")]
    public void A_run_time_value_is_required(string declaration)
    {
        Assert.True(Compile(Prog("", "", declaration)).HasErrors);
    }

    private const string Library = """
        [IecExport]
        type Counter
        {
            out time since;
            time start;
            void Takt() { since = elapsed(start); EXPRESSION }
        }
        """;

    [Fact]
    public void A_library_has_Cycle_now_and_elapsed()
    {
        var result = XProBackend.Build(Ok(Library.Replace("EXPRESSION", "start = Cycle.Now;")), "Lib");
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    [Theory]
    [InlineData("start = Cycle.Delta;")]
    [InlineData("if (Cycle.Count > 0) start = 0ms;")]
    [InlineData("if (Cycle.First) start = 0ms;")]
    public void A_library_has_no_cycle_of_its_own(string statement)
    {
        Assert.Contains(Compile(Library.Replace("EXPRESSION", statement)).Diagnostics, d => d.Code == "TK2110");
    }

    [Fact]
    public void The_editor_completes_and_marks_the_members_of_Cycle()
    {
        var text = Prog("last = Cycle.Delta;", "time last;");
        var use = Assert.Single(Takt.Cli.EditorMembers.Analyze(null, text, null, null).Uses);
        Assert.Equal(("Cycle", "Delta"), (use.ReceiverType, use.Member.Name));

        var typed = text.Replace("Cycle.Delta;", "Cycle.");
        var completion = Takt.Cli.EditorMembers.Analyze(null, typed, null, typed.IndexOf("Cycle.", StringComparison.Ordinal) + 6);
        Assert.Equal("Cycle", completion.ReceiverType);
        Assert.Equal(["Now", "Delta", "Count", "First"], completion.Members.Select(m => m.Name));
    }

    /// <summary>elapsed() over the IR: the unsigned difference, limited to the largest time.</summary>
    [Theory]
    [InlineData(1000u, 1000u, 0L)]
    [InlineData(5000u, 1000u, 4000L)]
    [InlineData(100u, uint.MaxValue - 99, 200L)]                       // over the wrap of the counter
    [InlineData(0u, uint.MaxValue, 1L)]
    [InlineData(2147483647u, 0u, 2147483647L)]
    [InlineData(2147483648u, 0u, 2147483647L)]                          // stops
    [InlineData(999u, 1000u, 2147483647L)]                             // 2^32 - 1 ms
    [InlineData(2147483000u, uint.MaxValue - 999, 2147483647L)]
    public void Elapsed_survives_the_wrap_and_stops_at_the_largest_time(uint now, uint start, long expected)
    {
        var result = Build(Prog("probe.Check();", "Probe probe;",
            "type Probe { time start; time since; void Check() { since = elapsed(start); } }"));
        var assignment = result.Module!.Functions.Single(f => f.Name == "Probe.Check").Body.OfType<IrAssign>().Single();

        Assert.Equal(expected, Eval(assignment.Value));

        long Eval(IrExpr expression) => expression switch
        {
            IrLoad { Place: IrExternPlace { PlcSymbol: "%SL52" } } => now,
            IrLoad { Place: IrFieldPlace { Field: "start" } } => start,
            IrBinary { Op: IrBinaryOp.Sub } b => unchecked((uint)(Eval(b.Left) - Eval(b.Right))),
            IrUnary { Op: IrUnaryOp.LimitElapsed } u => Math.Min(Eval(u.Operand), int.MaxValue),
            _ => throw new InvalidOperationException(expression.ToString()),
        };
    }
}
