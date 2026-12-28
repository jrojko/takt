using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

/// <summary>T05: Year, Month and Day of date and dt.</summary>
public class CalendarPartTests : SemanticTestBase
{
    [Fact]
    public void Constant_calendar_parts_follow_the_gregorian_calendar()
    {
        var checks = new System.Text.StringBuilder();
        for (var day = new DateOnly(1970, 1, 1); day <= new DateOnly(2106, 1, 31); day = day.AddDays(37))
        {
            var literal = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            checks.AppendLine($"static assert(@{literal}.Year == {day.Year} && @{literal}.Month == {day.Month} && @{literal}.Day == {day.Day});");
        }

        foreach (var literal in new[] { "2000-02-29", "2024-02-29", "2100-02-28", "2100-03-01", "2026-12-31" })
        {
            var parts = literal.Split('-').Select(int.Parse).ToArray();
            checks.AppendLine($"static assert(@{literal}T23:59:59.999.Year == {parts[0]} && @{literal}.Month == {parts[1]} && @{literal}.Day == {parts[2]});");
        }

        checks.AppendLine("static assert((@1970-01-01 - 1ms).Year == 1969 && (@1970-01-01 - 1ms).Month == 12 && (@1970-01-01 - 1ms).Day == 31);");
        Ok(Prog("", top: checks.ToString()));
    }

    [Fact]
    public void Runtime_calendar_parts_build_for_the_target()
    {
        var compilation = Ok(Prog("y = Now().Year; m = d.Month; day = d.Day; flag = flag && d.Year > 2000;",
            "int y; int m; int day; date d; bool flag; dt Now() { return d + 1s; }"));
        var result = XProBackend.Build(compilation, "CalendarParts", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains("146097", result.Text);
        Assert.True(Compile(Prog("var x = t.Year;", "tod t;")).HasErrors);
    }
}
