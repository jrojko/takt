using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-081: <c>date(y, m, d)</c>, <c>tod(h, m, s[, ms])</c> and <c>dt(y, m, d, h, m, s[, ms])</c>. Constant calls are folded
/// (checked here with <c>static assert</c>); the run-time functions are verified on the simulator
/// (tests/Integration/test_calendarparts.py).
/// </summary>
public class CalendarPartsTests : SemanticTestBase
{
    private static XProBackend.Result Build(string source)
    {
        var result = XProBackend.Build(Ok(source), "Calendar", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return result;
    }

    [Theory]
    [InlineData("date(1, 1, 1) == @0001-01-01")]
    [InlineData("date(1969, 12, 31) == @1969-12-31")]
    [InlineData("date(2400, 2, 29) == @2400-02-29")]
    [InlineData("date(9999, 12, 31) == @9999-12-31")]
    [InlineData("dt(9999, 12, 31, 23, 59, 59, 999) == @9999-12-31T23:59:59.999")]
    [InlineData("dt(1, 1, 1, 0, 0, 0, 1) == @0001-01-01T00:00:00.001")]
    [InlineData("(tod)(@1969-12-31T23:59:59.999) == @23:59:59.999")]
    [InlineData("date(1970, 1, 1) == @1970-01-01")]
    [InlineData("date(2106, 2, 6) == @2106-02-06")]
    [InlineData("date(2000, 2, 29) == @2000-02-29")]
    [InlineData("date(2024, 2, 29) == @2024-02-29")]
    [InlineData("date(2100, 2, 28) == @2100-02-28")]
    [InlineData("date(2100, 3, 1) == @2100-03-01")]
    [InlineData("date(2026, 1, 31) == @2026-01-31")]
    [InlineData("date(2026, 4, 30) == @2026-04-30")]
    [InlineData("date(2026, 2, 28) == @2026-02-28")]
    [InlineData("date(2026, 12, 31) == @2026-12-31")]
    [InlineData("tod(0, 0, 0) == @00:00")]
    [InlineData("tod(23, 59, 59) == @23:59:59")]
    [InlineData("tod(23, 59, 59, 999) == @23:59:59.999")]
    [InlineData("dt(1970, 1, 1, 0, 0, 0) == @1970-01-01T00:00")]
    [InlineData("dt(2024, 2, 29, 12, 34, 56, 789) == @2024-02-29T12:34:56.789")]
    [InlineData("dt(2106, 2, 6, 23, 59, 59, 999) == @2106-02-06T23:59:59.999")]
    public void Constant_parts_are_folded_like_a_literal(string condition)
    {
        Ok(Prog("", "", $"static assert({condition});"));
    }

    [Theory]
    [InlineData("date(0, 12, 31)", "year")]
    [InlineData("date(10000, 1, 1)", "year")]
    [InlineData("date(2024, 0, 1)", "month")]
    [InlineData("date(2024, 13, 1)", "month")]
    [InlineData("date(2024, 1, 0)", "day")]
    [InlineData("date(2024, 1, 32)", "day")]
    [InlineData("date(2024, 1, -1)", "day")]
    [InlineData("date(2023, 2, 29)", "no such calendar date")]
    [InlineData("date(2100, 2, 29)", "no such calendar date")]
    [InlineData("date(2024, 4, 31)", "no such calendar date")]
    [InlineData("date(1900, 2, 29)", "no such calendar date")]
    [InlineData("date(2300, 2, 29)", "no such calendar date")]
    [InlineData("tod(24, 0, 0)", "hour")]
    [InlineData("tod(0, 60, 0)", "minute")]
    [InlineData("tod(0, 0, 60)", "second")]
    [InlineData("tod(0, 0, 0, 1000)", "millisecond")]
    [InlineData("dt(2024, 2, 30, 0, 0, 0)", "no such calendar date")]
    [InlineData("dt(2024, 2, 1, 24, 0, 0)", "hour")]
    public void Invalid_constant_parts_are_TK0010(string call, string reason)
    {
        var type = call[..call.IndexOf('(')];
        var found = Expect(Prog($"v = {call};", $"{type} v;"), "TK0010", call);
        Assert.Contains(reason, found.Message);
    }

    [Theory]
    // a constant part which no value of the others can make valid
    [InlineData("date(n, 13, 1)")]
    [InlineData("date(n, 4, 31)")]
    [InlineData("date(2024, n, 32)")]
    [InlineData("date(0, n, 1)")]
    [InlineData("date(2106, 3, n + 1)", false)]
    [InlineData("date(2106, 3, 1)", false)]
    public void A_constant_part_is_checked_beside_run_time_parts(string call, bool invalid = true)
    {
        var source = Prog($"v = {call};", "int n; date v;");
        if (invalid) Expect(source, "TK0010", call);
        else Ok(source);
    }

    [Theory]
    [InlineData("date()")]
    [InlineData("date(1, 2)")]
    [InlineData("date(2024, 1, 1, 0)")]
    [InlineData("tod(1, 2)")]
    [InlineData("tod(1, 2, 3, 4, 5)")]
    [InlineData("dt(2024, 1, 1)")]
    [InlineData("dt(2024, 1, 1, 0, 0)")]
    [InlineData("dt(2024, 1, 1, 0, 0, 0, 0, 0)")]
    [InlineData("date(year: 2024, month: 1, day: 1)")]
    public void Other_argument_lists_are_TK2109(string call)
    {
        var type = call[..call.IndexOf('(')];
        Expect(Prog($"v = {call};", $"{type} v;"), "TK2109", call);
    }

    [Theory]
    [InlineData("float")]
    [InlineData("uint")]
    [InlineData("word")]
    [InlineData("time")]
    public void Parts_which_do_not_convert_to_int_are_TK2001(string type) =>
        Expect(Prog("v = date(2024, p, 1);", $"{type} p; date v;"), "TK2001", "p, 1");

    [Theory]
    [InlineData("byte")]
    [InlineData("sbyte")]
    [InlineData("short")]
    [InlineData("ushort")]
    [InlineData("int")]
    public void Narrower_integers_convert_without_a_cast(string type) =>
        Build(Prog("v = date(y, p, p);", $"ushort y; {type} p; date v;"));

    [Theory]
    [InlineData("(date)n", "uint n; date v;")]
    [InlineData("(date)86400", "date v;")]
    [InlineData("(date)w", "dt w; date v;")]
    [InlineData("(tod)n", "uint n; tod v;")]
    [InlineData("(dt)n", "uint n; dt v;")]
    [InlineData("date(2024, 2, 29)", "date v;")]
    [InlineData("tod(1, 2, 3)", "tod v;")]
    public void Conversions_and_constant_calls_add_no_function(string call, string members)
    {
        var result = Build(Prog($"v = {call};", members));
        Assert.DoesNotContain("taktCalendar", result.Text);
    }

    [Theory]
    [InlineData("date stamp = @0001-01-01;")]
    [InlineData("dt stamp = @9999-12-31T23:59:59.999;")]
    public void An_iec_adapter_rejects_initializers_outside_its_calendar_range(string field)
    {
        var source = Prog("", top: $"[IecExport] type Fb {{ {field} void Takt() {{ }} }}");
        var result = XProBackend.Build(Ok(source), "Calendar", new XProOptions(Generator: "takt-test"));
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("assign the value in Takt code instead"));
    }

    [Fact]
    public void Only_the_functions_in_use_reach_the_code()
    {
        var date = Build(Prog("v = date(y, 1, 1);", "int y; date v;"));
        Assert.Contains("F_taktCalendarDate", date.Text);
        Assert.DoesNotContain("F_taktCalendarTod", date.Text);
        Assert.DoesNotContain("F_taktCalendarDt", date.Text);

        var time = Build(Prog("v = tod(h, 1, 1);", "int h; tod v;"));
        Assert.Contains("F_taktCalendarTod", time.Text);
        Assert.DoesNotContain("F_taktCalendarDate", time.Text);

        var both = Build(Prog("v = dt(y, 1, 1, 0, 0, 0);", "int y; dt v;"));
        Assert.Contains("F_taktCalendarDt", both.Text);
        Assert.Contains("F_taktCalendarDate", both.Text);
    }

    [Fact]
    public void Two_calls_share_one_function_without_a_loop_and_without_the_IEC_library()
    {
        var text = Build(Prog("a = date(y, 1, 1); b = date(y, 2, 1);", "int y; date a; date b;")).Text!;
        Assert.Equal(1, text.Split("; function taktCalendarDate(").Length - 1);
        Assert.Equal(2, text.Split("CAL  F_taktCalendarDate_L0").Length - 1);
        var start = text.IndexOf("F_taktCalendarDate_L0:", StringComparison.Ordinal);
        var body = text[start..text.IndexOf("F_taktCalendarDate_L0_end:", StringComparison.Ordinal)];
        Assert.DoesNotContain("CAL ", body);
        Assert.DoesNotContain("SET_DATE", text);
    }

    [Fact]
    public void The_function_counts_in_the_call_depth()
    {
        var compilation = Ok(Prog("v = dt(y, 1, 1, 0, 0, 0);", "int y; dt v;"));
        var calls = compilation.Dependencies!.Edges.Count(edge => edge.To.Contains("taktCalendar", StringComparison.Ordinal)
            && edge.Kind == "call");
        Assert.True(calls >= 2, "program -> dt -> date");
    }

    [Fact]
    public void Run_time_parts_work_in_a_free_function_and_as_arguments_of_each_other()
    {
        var result = Build(Prog("v = F(y);", "int y; date v;",
            "date F(int y) { return date(date(y, 1, 1).Year, date(y, 2, 1).Month, 1); }"));
        Assert.Equal(3, result.Text!.Split("CAL  F_taktCalendarDate_L0").Length - 1);
    }
}
