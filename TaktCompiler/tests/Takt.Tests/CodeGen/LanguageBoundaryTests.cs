using System.Globalization;
using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Syntax.Text;

namespace Takt.Tests.CodeGen;

public class LanguageBoundaryTests
{
    /// <summary>The LREAL constants a module loads, in order: <c>LDQ lreal</c> text or the exact bytes a <c>LEA</c> points to (R3-09).</summary>
    internal static double[] LoadedDoubles(string mos)
    {
        var bytes = Regex.Matches(mos, @"#data byte (\S+) = ([\d,]+)").ToDictionary(m => m.Groups[1].Value,
            m => m.Groups[2].Value.Split(',').Select(x => byte.Parse(x, CultureInfo.InvariantCulture)).ToArray());
        return Regex.Matches(mos, @"\bLDQ\s+lreal\s+(\S+)|\bLEA\s+(R_lreal\d+)")
            .Select(m => m.Groups[1].Success
                ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                : BitConverter.ToDouble(bytes[m.Groups[2].Value]))
            .ToArray();
    }

    [Theory]
    [InlineData(TargetPlatform.F2)]
    [InlineData(TargetPlatform.K)]
    [InlineData(TargetPlatform.L)]
    public void Constant_integer_width_and_double_precision_survive_lowering(TargetPlatform target)
    {
        var mos = Build("""
            const int a = ~(((byte)1) + 1);
            const int b = ~(1 + ((byte)1));
            const int c = 1 + ((byte)255);
            static assert(a == -3 && b == -3 && c == 256);
            static assert(~((ushort)1 + 1) == ~(1 + (ushort)1));
            static assert(~((uint)1 + 1) == ~(1 + (uint)1));
            const double good = 1.0 / (16777217.0 - 16777216.0 - 0.5);
            const double single = (float)(1.0 / (16777217.0 - 16777216.0 - 1.0));
            static assert(good == 2.0 && single == -1.0);
            global double result;
            program { void Takt(){result=1.0 / (16777217.0 - 16777216.0 - 1.0);} }
            """, target);
        Assert.DoesNotMatch(@"\bLDQ\s+lreal\s+-1\b", mos);
    }

    private static string[] Errors(string source, string file = "test.takt")
    {
        var (_, diagnostics) = Compilation.FromSources([new SourceText(file, source)]);
        return diagnostics.Where(d => d.IsError).Select(d => d.Code).ToArray();
    }

    private static Compilation Analyze(string source, TargetPlatform target, string file = "test.takt")
    {
        var (compilation, diagnostics) = Compilation.FromSources([new SourceText(file, source)],
            options: new CompilationOptions(target));
        Assert.True(compilation is { HasErrors: false }, string.Join("\n", diagnostics));
        return compilation;
    }

    private static string Build(string source, TargetPlatform target)
    {
        var result = XProBackend.Build(Analyze(source, target), "Boundary");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Text!;
    }

    [Fact]
    public void Integral_zero_divisors_are_reported_once_even_for_variable_dividends()
    {
        var errors = Errors("""
            global int x; global uint y; global time t;
            program { void Takt() {
                x = x / (3 - 3); x = x % (int)0; y = y / 0; y = y % (1 - 1); t = t / 0;
                x = 1 / 0; x = 2 % 0; t = 1s / 0;
                x = x / x; y = y % y; t = t / x;
            } }
            """);
        Assert.Equal(Enumerable.Repeat("TK2022", 8), errors);
    }

    [Theory]
    [InlineData(TargetPlatform.F2)]
    [InlineData(TargetPlatform.K)]
    [InlineData(TargetPlatform.L)]
    public void Real_literal_expressions_in_double_context_are_not_limited_by_real_folding(TargetPlatform target)
    {
        var mos = Build("""
            const double product = 1e30 * 1e30;
            const double quotient = 1.0 / (1.00000001 - 1.0);
            global double a, b, c, d, e, f;
            program { void Takt() {
                a = product; b = quotient; c = 1e30 * 1e30; d = 1.0 / (1.00000001 - 1.0);
                e = (double)(1e30 * 1e30); f = (double)(1.0 / (1.00000001 - 1.0));
            } }
            """, target);
        var values = LoadedDoubles(mos);
        Assert.Equal(Enumerable.Repeat(new[] { 1e30 * 1e30, 1.0 / (1.00000001 - 1.0) }, 3).SelectMany(a => a), values);
        Assert.DoesNotMatch(@"\b(MUF|DIF|FDF)\b", mos);
    }

    [Fact]
    public void Double_context_does_not_change_integer_division_or_runtime_real_arithmetic()
    {
        var mos = Build("""
            global float x; global double a, b;
            program { void Takt() { a = 1 / 3; b = x * x; } }
            """, TargetPlatform.F2);
        Assert.Matches(@"\bLDQ\s+lreal\s+0\b", mos);
        Assert.Matches(@"(?s)\bMUF\b.*\bFDF\b", mos);
    }

    [Theory]
    [InlineData(TargetPlatform.F2)]
    [InlineData(TargetPlatform.K)]
    [InlineData(TargetPlatform.L)]
    public void Only_explicit_word_conversions_limit_the_width_of_arithmetic_intermediates(TargetPlatform target)
    {
        var mos = Build("""
            global byte x; global ushort y; global bool a, b, c, d, e;
            program { void Takt() {
                a = (word)(x - 1) == 65535; b = (word)(y + 1) == 0;
                c = (word)(uint)(x - 1) == 65535; d = (word)(uint)(y + 1) == 0;
                e = y + 1 == 0;
            } }
            """, target);
        Assert.Equal(4, Regex.Count(mos, @"\bLD\s+udint \$0000FFFF\s+AND\b"));
    }

    [Theory]
    [InlineData("1.0 / (16777217.0 - 16777216.0 - 1.0)")]
    [InlineData("(double)(1.0 / (16777217.0 - 16777216.0 - 1.0))")]
    [InlineData("2.0 + 1.0 / (16777217.0 - 16777216.0 - 1.0)")]
    [InlineData("1e300 * 1e300")]
    [InlineData("1.0 / 0.0")]
    public void Nonfinite_double_results_do_not_become_constants(string expression)
    {
        Assert.Equal("TK3007", Assert.Single(Errors("const double v = " + expression + "; program { void Takt() {} }")));
    }

    [Fact]
    public void Explicit_float_cast_is_a_precision_boundary()
    {
        var mos = Build("""
            global double a, b;
            program { void Takt() {
                a = (double)(float)(1.00000001 - 1.0);
                b = (double)(float)(1e30 * 1e30);
            } }
            """, TargetPlatform.F2);
        Assert.Matches(@"\bLDQ\s+lreal\s+0\.0\s+WR\s+G_a\b", mos);
        Assert.Matches(@"\bMUF\s+FDF\b", mos);
    }

    [Fact]
    public void Explicit_word_cast_is_distinct_from_an_ordinary_word_load()
    {
        var mos = Build("""
            global word x; global bool a, b;
            program { void Takt() { a = (word)x == 0; b = x == 0; } }
            """, TargetPlatform.F2);
        Assert.Matches(@"\bLD\s+G_x\s+LD\s+udint \$0000FFFF\s+AND\b", mos);
        Assert.Matches(@"\bLD\s+G_x\s+LD\s+udint 0\s+EQ\s+WR\s+G_b\b", mos);
    }

    [Theory]
    [InlineData("item = 9;", "TK3014")]
    [InlineData("item++;", "TK3014")]
    [InlineData("Take(ref item);", "TK4016")]
    [InlineData("Store(out item);", "TK4016")]
    [InlineData("ref int dst = &item;", "TK3003")]
    public void Read_only_element_cannot_be_modified_or_forwarded_as_writable(string action, string error)
    {
        var errors = Errors($$"""
            type T {
                in int[2] items;
                void Take(ref int x) { x = 9; }
                void Store(out int x) { x = 9; }
                void Test() { foreach (ref int item in items) { {{action}} } }
            }
            program {
                readonly int a = 1; readonly int b = 2;
                T t = { items = [&a, &b] };
                void Takt() { t.Test(); }
            }
            """);
        Assert.Equal(error, Assert.Single(errors));
    }

    [Fact]
    public void Read_only_element_protects_its_struct_fields()
    {
        var errors = Errors("""
            struct Entry { int value; }
            type T { in Entry[2] items; void Test() { foreach (ref Entry item in items) { item.value = 9; } } }
            global Entry a, b;
            program { T t = { items = [&a, &b] }; void Takt() { t.Test(); } }
            """);
        Assert.Equal("TK3014", Assert.Single(errors));
    }

    [Fact]
    public void Read_only_port_can_be_read_and_ref_port_remains_writable()
    {
        Build("""
            type T {
                in int[2] inputs; ref int[2] outputs;
                void Test() {
                    int total = 0;
                    foreach (ref int item in inputs) { total = total + item; }
                    foreach (ref int item in outputs) { item = total; }
                }
            }
            global int a, b, c, d;
            program { T t = { inputs = [&a, &b], outputs = [&c, &d] }; void Takt() { t.Test(); } }
            """, TargetPlatform.F2);
    }

    [Theory]
    [InlineData("ordinary.takt")]
    [InlineData("takt-calendar-runtime.takt")]
    [InlineData("takt-json-runtime.takt")]
    [InlineData("<takt-tangent-runtime>")]
    [InlineData("project/takt-calendar-runtime.takt")]
    public void User_source_name_neither_grants_runtime_privileges_nor_hides_libraries(string file)
    {
        const string invalid = "global date d; global double x; program { void Takt() { d = (date)x; } }";
        Assert.Equal("TK2023", Assert.Single(Errors(invalid, file)));

        const string valid = """
            global date d; global int y; global bool ok; global string[100] msg; global double x;
            program { void Takt() { ok = json.tryGet(msg, "year", out y); d = date(y,2,29); x = tan(x); } }
            """;
        var compilation = Analyze(valid, TargetPlatform.F2, file);
        Assert.Equal(valid, compilation.SourceTexts[file]);
        Assert.False(compilation.IsBuiltInSource(file));
        Assert.Equal(3, compilation.SourceTexts.Keys.Count(compilation.IsBuiltInSource));
    }
}
