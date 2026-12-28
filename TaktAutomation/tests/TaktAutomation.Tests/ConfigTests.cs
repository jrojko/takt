using System.Text;
using TaktAutomation.Config;
using TaktAutomation.Hooks;
using Xunit;

namespace TaktAutomation.Tests;

public class ConfigTests
{
    private static ProjectConfig P(string json) => ProjectConfig.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void SpecExample72_Parses()
    {
        var c = P("""
        { "schemaVersion": 1,
          "hooks": {
            "beforeCompile": [
              { "id": "gen-config", "run": "C:\\Windows\\py.exe",
                "args": ["-I", "tools\\gen_config.py", "--data", "data\\io.csv", "--out", "${projectDir}\\generated\\config.st"],
                "timeoutMs": 10000, "protocol": "exitCode", "reload": ["*/generated/*.st"] } ],
            "afterSuccessfulBuild": [
              { "id": "archive", "run": "tools\\archive.exe", "args": ["--manifest", "${manifestFile}", "--to", "D:\\Releases"], "onFailure": "warn" } ]
          },
          "phaseTimeoutMs": { "beforeCompile": 30000 } }
        """);
        Assert.Single(c.BeforeCompile);
        Assert.Equal(HookProtocol.ExitCode, c.BeforeCompile[0].Protocol);
        Assert.Equal(OnFailure.Warn, c.AfterSuccessfulBuild[0].OnFailure);
        Assert.Equal(30000, c.PhaseTimeoutBeforeCompile);
        Assert.Equal(64, c.Sha256.Length);
    }

    [Theory]
    [InlineData("""{"hooks":{}}""", "schemaVersion")]
    [InlineData("""{"schemaVersion":2}""", "schemaVersion")]
    [InlineData("""{"schemaVersion":1,"hook":{}}""", "field hook: unknown field")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a b","run":"x"}]}}""", "hooks.beforeCompile[0].id")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a","run":"x"},{"id":"a","run":"y"}]}}""", "hooks.beforeCompile[1].id")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a"}]}}""", "hooks.beforeCompile[0].run: required")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a","run":"x","timeoutMs":0}]}}""", "hooks.beforeCompile[0].timeoutMs")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a","run":"x","protocol":"text"}]}}""", "hooks.beforeCompile[0].protocol")]
    [InlineData("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a","run":"x","args":[1]}]}}""", "hooks.beforeCompile[0].args[0]")]
    [InlineData("""{"schemaVersion":1,""", "invalid JSON")]
    public void InvalidConfig_NamesField(string json, string expected)
    {
        var e = Assert.Throws<ConfigException>(() => P(json));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void Expander_Variables()
    {
        var x = new VariableExpander(new Dictionary<string, string?> { ["groupDir"] = @"C:\G", ["manifestFile"] = null }, n => n == "FOO" ? "bar" : null);
        Assert.Equal(@"C:\G\a $ bar", x.Expand("${groupDir}\\a $$ ${env:FOO}", "f"));
        Assert.Equal("${groupDir}", x.Expand("$${groupDir}", "f"));  // $$ is a literal $, no recursion
        Assert.Contains("unknown variable ${nope}", Assert.Throws<ConfigException>(() => x.Expand("${nope}", "f")).Message);
        Assert.Contains("is not available in this phase", Assert.Throws<ConfigException>(() => x.Expand("${manifestFile}", "f")).Message);
        Assert.Contains("a single '$' character", Assert.Throws<ConfigException>(() => x.Expand("a$b", "f")).Message);
        Assert.Equal("${manifestFile}", x.Expand("${manifestFile}", "f", keepUnavailable: true));
    }

    [Fact]
    public void MsBuildLines()
    {
        var m = HookHost.ParseMsBuildLines("noise\nsrc\\a.takt(12,5): error T0102: Neznámý symbol\r\nb.st(3): warning: pozor\n", "takt", @"C:\G");
        Assert.Equal(2, m.Count);
        Assert.Equal(new HostMessage("error", "takt T0102: Neznámý symbol", @"C:\G\src\a.takt", 12, 5), m[0]);
        Assert.Equal(new HostMessage("warning", "takt: pozor", @"C:\G\b.st", 3, null), m[1]);
    }

    [Fact]
    public void HookAllowedRoots_ParsedAndValidated()
    {
        var dir = Directory.CreateTempSubdirectory("ma-roots-");
        try
        {
            var file = Path.Combine(dir.FullName, "settings.json");
            Assert.Empty(UserSettings.Load(file).HookAllowedRoots);               // default: no folder, no hooks
            File.WriteAllText(file, """{"schemaVersion":1,"hooks":{"allowedRoots":["W:\\Work\\"]},"mcp":{"allowedRoots":["W:\\Other"]}}""");
            var s = UserSettings.Load(file);
            Assert.Equal([@"W:\Work"], s.HookAllowedRoots);                   // separate from mcp.allowedRoots
            Assert.Equal([@"W:\Other"], s.McpAllowedRoots);
            File.WriteAllText(file, """{"schemaVersion":1,"hooks":{"allowedRoots":["relative\\dir"]}}""");
            Assert.Contains("hooks.allowedRoots", Assert.Throws<ConfigException>(() => UserSettings.Load(file)).Message);
            File.WriteAllText(file, """{"schemaVersion":1,"hooks":{"allowedRoots":"W:\\Work"}}""");
            Assert.Throws<ConfigException>(() => UserSettings.Load(file));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void HookRootsEdit_KeepsOtherSettings_NoDuplicates_CaseInsensitive()
    {
        var dir = Directory.CreateTempSubdirectory("ma-roots-");
        try
        {
            var file = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(file, """{"schemaVersion":1,"hooks":{"defaultTimeoutMs":5000},"mcp":{"allowedRoots":["W:\\M"]}}""");
            Assert.Equal([@"W:\A"], HookRoots.Edit(file, @"W:\A\", add: true));
            Assert.Equal([@"W:\A", @"W:\B"], HookRoots.Edit(file, @"W:\B", add: true));
            Assert.Equal([@"W:\A", @"W:\B"], HookRoots.Edit(file, @"w:\a", add: true));   // already there: unchanged
            var s = UserSettings.Load(file);
            Assert.Equal(5000, s.DefaultHookTimeoutMs);
            Assert.Equal([@"W:\M"], s.McpAllowedRoots);
            Assert.Equal([@"W:\A", @"W:\B"], s.HookAllowedRoots);
            Assert.Equal([@"W:\A"], HookRoots.Edit(file, @"W:\b", add: false));
            Assert.Equal([@"W:\A"], HookRoots.Edit(file, @"W:\nothing", add: false));
            File.WriteAllText(file, "{broken");
            Assert.Throws<ConfigException>(() => HookRoots.Edit(file, @"W:\A", add: true));  // an invalid file is not rewritten
            Assert.Equal("{broken", File.ReadAllText(file));
        }
        finally { dir.Delete(true); }
    }
}
