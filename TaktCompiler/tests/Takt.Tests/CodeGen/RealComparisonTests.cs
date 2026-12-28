using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-062: comparisons of reals follow IEEE 754 by default or the platform instructions.</summary>
public class RealComparisonTests : SemanticTestBase
{
    private static string Method(string type, string expression, RealComparisonMode mode)
    {
        var source = Prog($"result = {expression};", $"{type} a; {type} b; {type} c; bool result;");
        var compilation = Compile(source, options: new CompilationOptions { RealComparisons = mode });
        var result = XProBackend.Build(compilation, "Reals", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return IrPrinter.Print(result.Module!) + "\n" + result.Text;
    }

    private static IrBinary Comparison(string type, string expression, RealComparisonMode mode,
        TargetPlatform target = TargetPlatform.F2)
    {
        var source = Prog($"result = {expression};", $"{type} a; {type} b; bool result;");
        var compilation = Compile(source, options: new CompilationOptions(target) { RealComparisons = mode });
        var result = XProBackend.Build(compilation, "Reals", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        return Assert.IsType<IrBinary>(Assert.Single(body.OfType<IrAssign>()).Value);
    }

    private static string Field(IrExpr operand) => Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(operand).Place).Field;

    [Theory] // F2: <= of reals by the equality flag (GTF/GTDF fixed, December 2026)
    [InlineData("float", "a > b", IrBinaryOp.Lt, "b", "a")]
    [InlineData("float", "a >= b", IrBinaryOp.LeByEqualFlag, "b", "a")]
    [InlineData("double", "a > b", IrBinaryOp.Lt, "b", "a")]
    [InlineData("double", "a >= b", IrBinaryOp.LeByEqualFlag, "b", "a")]
    [InlineData("float", "a < b", IrBinaryOp.Lt, "a", "b")]
    [InlineData("float", "a <= b", IrBinaryOp.LeByEqualFlag, "a", "b")]
    [InlineData("double", "a <= b", IrBinaryOp.LeByEqualFlag, "a", "b")]
    [InlineData("int", "a > b", IrBinaryOp.Gt, "a", "b")]
    [InlineData("int", "a >= b", IrBinaryOp.Ge, "a", "b")]
    [InlineData("int", "a <= b", IrBinaryOp.Le, "a", "b")]
    public void Ieee_mirrors_only_greater_comparisons_of_reals(
        string type, string expression, IrBinaryOp op, string left, string right)
    {
        var comparison = Comparison(type, expression, RealComparisonMode.Ieee);
        Assert.Equal(op, comparison.Op);
        Assert.Equal(left, Field(comparison.Left));
        Assert.Equal(right, Field(comparison.Right));
    }

    [Theory] // K and L: <= stays GTF/GTDF negated, which the real CP-1001 gives by IEEE 754 (D-083)
    [InlineData("float", "a >= b", "b", "a")]
    [InlineData("float", "a <= b", "a", "b")]
    [InlineData("double", "a >= b", "b", "a")]
    [InlineData("double", "a <= b", "a", "b")]
    public void Ieee_keeps_negated_greater_for_less_or_equal_on_K_and_L(string type, string expression, string left, string right)
    {
        foreach (var target in new[] { TargetPlatform.K, TargetPlatform.L })
        {
            var comparison = Comparison(type, expression, RealComparisonMode.Ieee, target);
            Assert.Equal(IrBinaryOp.Le, comparison.Op);
            Assert.Equal(left, Field(comparison.Left));
            Assert.Equal(right, Field(comparison.Right));
        }
    }

    [Theory]
    [InlineData("float", "LTF", "GTF")]
    [InlineData("double", "LTDF", "GTDF")]
    public void Less_or_equal_uses_the_equality_flag_only_on_F2(string type, string less, string greater)
    {
        string Text(TargetPlatform target) => Build("result = a <= b;", $"{type} a; {type} b; bool result;", target).Text!;
        var f2 = Text(TargetPlatform.F2);
        Assert.Matches($@"\n {less}\s*\n LD   %S0\.0[^\n]*\n OR\b", f2);
        Assert.DoesNotContain($" {greater}", f2);
        Assert.DoesNotContain("NEG", f2);
        foreach (var target in new[] { TargetPlatform.K, TargetPlatform.L })
        {
            var text = Text(target);
            Assert.Matches($@"\n {greater}\s*\n NEG\b", text);
            Assert.DoesNotContain("%S0.0", text);
        }
    }

    [Theory] // F2: <= and >= of reals as the ST compiler builds them since the fix of GTF/GTDF
    [InlineData("float", "a > b", IrBinaryOp.Gt, IrBinaryOp.Gt)]
    [InlineData("float", "a >= b", IrBinaryOp.GeByEqualFlag, IrBinaryOp.Ge)]
    [InlineData("float", "a <= b", IrBinaryOp.LeByEqualFlag, IrBinaryOp.Le)]
    [InlineData("double", "a > b", IrBinaryOp.Gt, IrBinaryOp.Gt)]
    [InlineData("double", "a >= b", IrBinaryOp.GeByEqualFlag, IrBinaryOp.Ge)]
    [InlineData("double", "a <= b", IrBinaryOp.LeByEqualFlag, IrBinaryOp.Le)]
    [InlineData("int", "a >= b", IrBinaryOp.Ge, IrBinaryOp.Ge)]
    public void Platform_keeps_the_written_comparison(string type, string expression, IrBinaryOp onF2, IrBinaryOp onKAndL)
    {
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K, TargetPlatform.L })
        {
            var comparison = Comparison(type, expression, RealComparisonMode.Platform, target);
            Assert.Equal(target == TargetPlatform.F2 ? onF2 : onKAndL, comparison.Op);
            Assert.Equal("a", Field(comparison.Left));
            Assert.Equal("b", Field(comparison.Right));
        }
    }

    [Theory]
    [InlineData("float", "<=", "LTF", "GTF")]
    [InlineData("float", ">=", "GTF", "LTF")]
    [InlineData("double", "<=", "LTDF", "GTDF")]
    [InlineData("double", ">=", "GTDF", "LTDF")]
    public void Platform_on_F2_follows_the_ST_compiler(string type, string op, string flagged, string negated)
    {
        string Text(TargetPlatform target) => Build($"result = a {op} b;", $"{type} a; {type} b; bool result;", target,
            RealComparisonMode.Platform).Text!;
        var f2 = Text(TargetPlatform.F2);
        Assert.Matches($@"\n {flagged}\s*\n LD   %S0\.0[^\n]*\n OR\b", f2);
        Assert.DoesNotContain("NEG", f2);
        foreach (var target in new[] { TargetPlatform.K, TargetPlatform.L })
        {
            var text = Text(target);
            Assert.Matches($@"\n {negated}\s*\n NEG\b", text);
            Assert.DoesNotContain("%S0.0", text);
        }
    }

    [Theory]
    [InlineData("a > b > c")]
    [InlineData("a in b..c")]
    [InlineData("a switch { > 1.0 => true, >= 0.5 => false, _ => true }")]
    public void The_mode_also_applies_to_chains_ranges_and_switch_labels(string expression)
    {
        var ieee = Method("float", expression, RealComparisonMode.Ieee);
        var platform = Method("float", expression, RealComparisonMode.Platform);
        Assert.NotEqual(ieee, platform);
        Assert.DoesNotContain("(gt.bool", ieee);
        Assert.DoesNotContain("(ge.bool", ieee);
    }

    private static XProBackend.Result Build(string body, string members, TargetPlatform target,
        RealComparisonMode mode = RealComparisonMode.Ieee)
    {
        var compilation = Compile(Prog(body, members),
            options: new CompilationOptions(target) { RealComparisons = mode });
        var result = XProBackend.Build(compilation, "Reals", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private static List<IrStmt> Body(XProBackend.Result result) =>
        result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.ToList();

    /// <summary>
    /// Runs the straight-line IR of one comparison. The instructions give for NaN what was measured for <c>float</c> and
    /// <c>double</c>: on the real CP-1001 only <c>!=</c> and the instructions behind <c>&gt;</c> and <c>&gt;=</c> (which
    /// the IEEE mode does not use) are true; on F2 with the fixed GTF/GTDF (simulator 2.6.083) every comparison
    /// instruction and the equality flag are false, so the negated GTF/GTDF of <c>&lt;=</c> is true.
    /// </summary>
    private static bool Run(List<IrStmt> body, double a, double b, TargetPlatform target)
    {
        var values = new Dictionary<string, object> { ["a"] = a, ["b"] = b };
        static string Key(IrPlace place) => place switch
        {
            IrFieldPlace f => f.Field,
            IrLocalPlace l => l.Name,
            _ => throw new InvalidOperationException(place.ToString()),
        };
        bool Instruction(IrBinaryOp op, double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y))
                return op is IrBinaryOp.Ne || op is IrBinaryOp.Le && target == TargetPlatform.F2;
            return op switch
            {
                IrBinaryOp.Eq => x == y,
                IrBinaryOp.Ne => x != y,
                IrBinaryOp.Lt => x < y,
                IrBinaryOp.Le or IrBinaryOp.LeByEqualFlag => x <= y,
                _ => throw new InvalidOperationException($"{op} must have been mirrored"),
            };
        }

        object Value(IrExpr e) => e switch
        {
            IrConst c => c.Value,
            IrLoad load => values[Key(load.Place)],
            IrBinary x => Instruction(x.Op, (double)Value(x.Left), (double)Value(x.Right)),
            _ => throw new InvalidOperationException(e.ToString()),
        };

        foreach (var assign in body.OfType<IrAssign>()) values[Key(assign.Target)] = Value(assign.Value);
        return (bool)values["result"];
    }

    private static readonly double[] Samples =
        [double.NaN, double.NegativeInfinity, -1.0, -0.0, 0.0, 1.0, double.PositiveInfinity];

    [Theory]
    [InlineData("==")]
    [InlineData("!=")]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void Every_comparison_of_reals_gives_the_IEEE_result(string op)
    {
        Func<double, double, bool> ieee = op switch
        {
            "==" => (x, y) => x == y,
            "!=" => (x, y) => x != y,
            "<" => (x, y) => x < y,
            "<=" => (x, y) => x <= y,
            ">" => (x, y) => x > y,
            _ => (x, y) => x >= y,
        };
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.L })
        foreach (var type in new[] { "float", "double" })
        {
            var body = Body(Build($"result = a {op} b;", $"{type} a; {type} b; bool result;", target));
            foreach (var a in Samples)
                foreach (var b in Samples)
                    Assert.True(ieee(a, b) == Run(body, a, b, target), $"{target} {type}: {a} {op} {b}");
        }
    }

    [Theory] // the same code for K and L (the real CP-1001, D-083); F2 differs only in <= and >= of reals
    [InlineData("result = a == b;")]
    [InlineData("result = a != b;")]
    [InlineData("result = a <= b <= a;")]
    [InlineData("switch (a) { case 1.0: result = true; break; default: result = false; break; }")]
    [InlineData("result = a switch { >= 1.0 => true, _ => false };")]
    [InlineData("result = changed(a);")]
    [InlineData("result = a in 1.0..b;")]
    [InlineData("result = a in values;")]
    public void All_series_get_the_same_comparisons(string body)
    {
        var members = "float a; float b; float[3] values; bool result;";
        foreach (var mode in new[] { RealComparisonMode.Ieee, RealComparisonMode.Platform })
        {
            var k = IrPrinter.Print(Build(body, members, TargetPlatform.K, mode).Module!);
            Assert.Equal(k, IrPrinter.Print(Build(body, members, TargetPlatform.L, mode).Module!));
            var f2 = IrPrinter.Print(Build(body, members, TargetPlatform.F2, mode).Module!);
            Assert.Equal(k.Replace("(le.bool", "(lebyequalflag.bool").Replace("(ge.bool", "(gebyequalflag.bool"), f2);
        }
    }

    [Theory]
    [InlineData("", RealComparisonMode.Ieee)]
    [InlineData(", \"realComparisons\": \"ieee\"", RealComparisonMode.Ieee)]
    [InlineData(", \"realComparisons\": \"Platform\"", RealComparisonMode.Platform)]
    public void The_project_file_selects_the_mode(string property, RealComparisonMode expected)
    {
        var path = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, $$"""{ "name": "P"{{property}} }""");
            var project = TaktProject.Load(path);
            Assert.Equal(expected, project.RealComparisons);
            Assert.Equal(expected, project.WithCommandLine(null, [], []).RealComparisons);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void The_project_file_rejects_an_unknown_mode()
    {
        var path = Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllText(path, """{ "realComparisons": "st" }""");
            var error = Assert.Throws<InvalidDataException>(() => TaktProject.Load(path));
            Assert.Contains("realComparisons", error.Message);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
