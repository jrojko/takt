using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

/// <summary>
/// T04: the operators of time and tod behave like those of int - a constant out of range is an error and nothing is
/// limited at run time. Saturation of time is requested by saturatingAdd and saturatingSub.
/// </summary>
public class TimeOverflowTests : SemanticTestBase
{
    private const string Limits = "const time Max = 2147483647ms;\nconst time Min = -2147483647ms - 1ms;";

    [Theory]
    [InlineData("var x = Max + 1ms;", "Max + 1ms")]
    [InlineData("var x = Min - 1ms;", "Min - 1ms")]
    [InlineData("var x = Max * 2;", "Max * 2")]
    [InlineData("var x = Min / -1;", "Min / -1")]
    [InlineData("var x = -Min;", "-Min")]
    public void Constant_time_overflow_is_an_error(string body, string at) =>
        Expect(Prog(body, top: Limits), "TK2004", at);

    [Fact]
    public void Saturating_functions_limit_constant_time_values()
    {
        Ok(Prog("", top: Limits + """

            static assert(saturatingAdd(Max, 1ms) == Max && saturatingSub(Min, 1ms) == Min);
            static assert(saturatingSub(Max, Min) == Max && saturatingSub(Min, Max) == Min);
            static assert(saturatingAdd(1s, 500ms) == 1500ms);
            """));
        Expect(Prog("var x = 1s / 0;"), "TK2022", "1s / 0");
    }

    [Theory]
    [InlineData("a = saturatingAdd(t, a);", "TK2067", "t, a")]
    [InlineData("a = clamp(a, 0ms, 1s);", "TK2067", "a, 0ms")]
    public void Time_of_day_and_clamp_of_time_stay_unsupported(string body, string code, string at) =>
        Expect(Prog(body, "time a; tod t;"), code, at);

    [Fact]
    public void Runtime_operators_are_not_limited()
    {
        var plain = Ok(Prog("a = a + b; a = a * n; a = a / n; a = -a; t = t + a; a = t - t;", "time a; time b; int n; tod t;"));
        var result = XProBackend.Build(plain, "TimePlain", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain("ILDF", result.Text);
    }

    [Fact]
    public void Runtime_saturating_time_is_computed_in_lreal()
    {
        var compilation = Ok(Prog("a = saturatingAdd(a, b); a = saturatingSub(a, b);", "time a; time b;"));
        var result = XProBackend.Build(compilation, "TimeSaturating", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains("ILDF", result.Text);
        Assert.Contains("2147483647.0", result.Text);
    }
}
