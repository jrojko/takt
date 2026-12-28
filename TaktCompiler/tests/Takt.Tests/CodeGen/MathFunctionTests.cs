using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-072: sin, cos, tan, asin, acos, atan, sqrt, deg and rad of a float or a double.</summary>
public class MathFunctionTests : SemanticTestBase
{
    private static string Xpro(string body, string members)
    {
        var compilation = Ok(Prog(body, members));
        var result = XProBackend.Build(compilation, "Math", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return result.Text!;
    }

    [Fact]
    public void Constant_arguments_are_folded_in_the_type_of_the_argument()
    {
        Ok(Prog("", top: """
            static assert(sin(0.0) == 0.0 && cos(0.0) == 1.0 && tan(0.0) == 0.0);
            static assert(asin(0.0) == 0.0 && acos(1.0) == 0.0 && atan(0.0) == 0.0);
            static assert(sqrt(4.0) == 2.0 && sqrt(0.0) == 0.0);
            static assert(deg(atan(1.0)) == 45.0);
            static assert(rad(180.0) == (float)3.1415927410125732);
            static assert(sqrt((double)2.0) == 1.4142135623730951);
            static assert(deg((double)1.0) == 57.29577951308232 && rad((double)180.0) == 3.141592653589793);
            static assert(sin(rad((double)30.0)) < 0.5000000000000001 && sin(rad((double)30.0)) > 0.4999999999999999);
            static assert(sqrt(4) == 2.0);
            """));
    }

    [Fact]
    public void Exp_ln_log_abs_and_pow_fold_constants_that_have_a_finite_result()
    {
        Ok(Prog("", top: """
            static assert(exp(0.0) == 1.0 && ln(1.0) == 0.0 && log(100.0) == 2.0 && log(1.0) == 0.0);
            static assert(abs(-2.5) == 2.5 && abs(2.5) == 2.5 && abs((double)-0.25) == 0.25);
            static assert(abs(-5) == 5 && abs(7) == 7 && abs((short)-3) == 3 && abs((sbyte)-3) == 3);
            static assert(pow(2.0, 10.0) == 1024.0 && pow((double)2.0, 0.5) == 1.4142135623730951);
            static assert(pow(2, 3) == 8.0);
            """));
        // not folded, the PLC decides: no finite result, or the one int without a positive counterpart
        var text = Xpro("""
            f = ln(0.0); f = log(-1.0); f = exp(1000.0); f = pow(-1.0, 1.5);
            i = abs(-2147483647 - 1);
            """, "float f; int i;");
        Assert.Matches(@"(?m)^ LN\b", text);
        Assert.Matches(@"(?m)^ LOG\b", text);
        Assert.Matches(@"(?m)^ EXP\b", text);
        Assert.Matches(@"(?m)^ POW\b", text);
        Assert.Matches(@"(?m)^ ABSL\b", text);
    }

    [Fact]
    public void Abs_takes_signed_integers_and_pow_has_a_common_real_type()
    {
        Ok(Prog("""
            i = abs(i);
            i = abs(s);
            f = abs(f) + exp(f) + ln(f) + log(f) + pow(f, f);
            d = pow(f, d);
            d = pow(d, 2.0);
            f = pow(2, b);
            """, "int i; short s; byte b; float f; double d;"));
        Expect(Prog("var x = abs(u);", "uint u;"), "TK2067", "u)");
        Expect(Prog("var x = abs(b);", "byte b;"), "TK2067", "b)");
        Expect(Prog("var x = pow(f, i);", "float f; int i;"), "TK2067", "i)");
        Expect(Prog("f = pow(f, d);", "float f; double d;"), "TK2001", "pow(f, d)");
        Expect(Prog("var x = pow(1.0);"), "TK4006", "pow");
        Expect(Prog("var x = exp(1.0, 2.0);"), "TK4006", "exp");
        Expect(Prog("var x = pow(1.0, y: 2.0);"), "TK4007", "y");
    }

    [Fact]
    public void Abs_and_pow_are_instructions_of_the_type()
    {
        var text = Xpro("f = abs(f); d = abs(d); i = abs(i); d = exp(d); d = ln(d); d = log(d); f = pow(f, f); d = pow(d, d);",
            "float f; double d; int i;");
        foreach (var instruction in new[] { "ABS", "ABSD", "ABSL", "EXPD", "LND", "LOGD", "POW", "POWD" })
            Assert.Matches($@"(?m)^ {instruction}\b", text);
    }

    [Fact]
    public void The_result_has_the_type_of_the_argument()
    {
        Ok(Prog("""
            f = sin(f) + cos(f) * sqrt(f);
            d = atan(d) + deg(d);
            d = sin(f);
            f = rad(b);
            """, "float f; double d; byte b;"));
        Expect(Prog("f = sin(d);", "float f; double d;"), "TK2001", "sin(d)");
        Expect(Prog("var x = sin(i);", "int i;"), "TK2067", "i)");
        Expect(Prog("var x = sqrt(true);"), "TK2067", "true");
        Expect(Prog("var x = deg(\"a\");"), "TK2067", "\"a\"");
    }

    [Fact]
    public void Calls_are_checked_and_existing_names_win()
    {
        Expect(Prog("var x = sin(1.0, 2.0);"), "TK4006", "sin");
        Expect(Prog("var x = sqrt();"), "TK4006", "sqrt");
        Expect(Prog("sin(1.0);"), "TK4004", "sin(1.0)");
        Expect(Prog("var x = sin(value: 1.0);"), "TK4007", "value");
        Ok(Prog("float x = sin(1.0);", "float sin(float v) { return v; }"));
    }

    [Fact]
    public void Native_math_uses_the_instructions_of_the_type_of_the_argument()
    {
        var text = Xpro("""
            f = sin(f); f = cos(f); f = tan(f); f = asin(f); f = acos(f); f = atan(f); f = sqrt(f);
            d = sin(d); d = cos(d); d = tan(d); d = asin(d); d = acos(d); d = atan(d); d = sqrt(d);
            """, "float f; double d;");
        foreach (var instruction in new[] { "SIN", "COS", "TAN", "ASN", "ACS", "ATN", "SQR", "SIND", "COSD", "TAND", "ASND", "ACSD", "ATND", "SQRD" })
            Assert.Matches($@"(?m)^ {instruction}\b", text);
    }

    [Fact]
    public void Tangent_folds_constants_without_emitting_runtime_code_or_data()
    {
        var c = Ok(Prog("f = tan(2.0);", "float f;", """
            static assert(tan(2.0) < -2.18 && tan(2.0) > -2.19);
            static assert(tan(double.PositiveInfinity).IsNaN);
            """));
        var result = XProBackend.Build(c, "Tan", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain("taktMathTan", result.Text);
        Assert.DoesNotContain("taktMathTwoOverPi", result.Text);
    }

    [Fact]
    public void Tangent_shares_the_runtime_by_precision_and_counts_its_call_depth()
    {
        var single = Xpro("f = tan(f); f = tan(f);", "float f;");
        Assert.Equal(2, single.Split("CAL  F_taktRuntime_taktMathTanReal_L0").Length - 1);
        Assert.DoesNotContain("taktMathTanLreal", single);

        var both = Xpro("f = tan(f); d = tan(d);", "float f; double d;");
        Assert.Contains("CAL  F_taktRuntime_taktMathTanReal_L0", both);
        Assert.Contains("CAL  F_taktRuntime_taktMathTanLreal_L0", both);

        var compilation = Ok(Prog("f = tan(f);", "float f;"));
        Assert.Contains(compilation.Dependencies!.Edges, edge => edge.Kind == "call"
            && edge.To.Contains("taktMathTanReal", StringComparison.Ordinal));
    }

    [Fact]
    public void Tangent_runtime_is_hidden_and_does_not_use_user_math_functions()
    {
        var source = Prog("f = tan(f);", "float f;", """
            float taktMathTanReal(float x) { return x; }
            double abs(double x) { return -1.0; }
            """);
        var c = Ok(source);
        var result = XProBackend.Build(c, "Tan", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain("CAL  F_abs_L0", result.Text);
        Expect(Prog("f = tan(f); f = taktMathTanReal(f);", "float f;"), "TK1002", "taktMathTanReal(");
    }

    [Fact]
    public void Deg_and_rad_multiply_and_a_result_outside_the_domain_is_left_to_the_plc()
    {
        var text = Xpro("f = deg(f); f = rad(f); f = acos(2.0); f = sqrt(-1.0);", "float f;");
        Assert.Contains("LD   real 57.29578", text);
        Assert.Contains("LD   real 0.017453292", text);
        Assert.Matches(@"(?m)^ MUF\b", text);
        Assert.Matches(@"(?m)^ ACS\b", text);
        Assert.Matches(@"(?m)^ SQR\b", text);
    }

    [Fact]
    public void An_expression_of_the_shading_formula_nests_the_calls()
    {
        Ok(Prog("""
            float a = deg(atan(80.0 / 90.0));
            if ((sun > 0.0) && (sun < a))
            {
                a = sun + deg(acos(cos(rad(sun)) * 80.0 / 90.0));
                shade = clamp(a / 90.0, 0.0, 1.0);
            }
            else
            {
                shade = 1.0;
            }
            """, "float sun; float shade;"));
    }
}
