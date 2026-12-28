using System.Text.Json;
using System.Text.Json.Nodes;
using TaktAutomation.Config;
using TaktAutomation.Hooks;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>takt.automation.json in a project folder, next to or instead of the one of the group.</summary>
public sealed class ProjectConfigLevelTests : M5HostFixture
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private string ProjectConfigFile => Path.Combine(projectDir, "takt.automation.json");

    /// <summary>A hook which appends one line to a file relative to its working directory.</summary>
    private static object Echo(string id, string word, string file) =>
        new { id, run = Cmd, args = new[] { "/c", $"echo {word}>> {file}" }, protocol = "exitCode" };

    private static string Json(params object[] beforeCompile) =>
        JsonSerializer.Serialize(new { schemaVersion = 1, hooks = new { beforeCompile } });

    private void Allow(string folder) => HookRoots.Edit(paths.SettingsFile, folder, add: true);

    private void GroupConfig(string json, bool allow = true)
    {
        File.WriteAllText(config, json);
        if (allow) Allow(root.FullName);
    }

    private void ProjectLevel(string json, bool allow = true)
    {
        File.WriteAllText(ProjectConfigFile, json);
        if (allow) Allow(projectDir);
    }

    private HostResult Run() => new HookHost(paths).BeforeCompile(new HostRequest
    {
        Phase = "beforeCompile", BuildId = Guid.NewGuid().ToString(), GroupPath = group, GroupDir = groupDir,
        ProjectName = "K_C1_MIX", ProjectDir = projectDir, DeadlineMs = 300000, ResultFile = Path.Combine(work, "beforeCompile-result.json"),
    });

    [Fact]
    public void ProjectConfigAlone_RunsInTheProjectFolder_WhenTheFolderIsAllowed()
    {
        File.WriteAllText(Path.Combine(projectDir, "tool.cmd"), "@echo run>> ran.txt\r\n");
        ProjectLevel("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"local","run":"tool.cmd","protocol":"exitCode"}]}}""", allow: false);
        var denied = Run();
        Assert.Equal(("deny", HookHost.RootNotAllowed), (denied.Decision, denied.Reason));
        var text = Assert.Single(denied.Messages).Text;
        Assert.Contains(ProjectConfigFile, text);
        Assert.Contains($"allow-root \"{projectDir}\"", text);
        Assert.False(File.Exists(Path.Combine(projectDir, "ran.txt")));

        Allow(projectDir);
        Assert.Equal("allow", Run().Decision);
        Assert.True(File.Exists(Path.Combine(projectDir, "ran.txt")));      // relative run and default cwd: the project
    }

    [Fact]
    public void RootOfTheProjectOnly_DoesNotAllowTheGroupConfiguration()
    {
        GroupConfig(Json(Echo("g", "g", "g.txt")), allow: false);
        ProjectLevel(Json(Echo("p", "p", "p.txt")));                     // projectDir allowed, the group file lies above it
        var r = Run();
        Assert.Equal(("deny", HookHost.RootNotAllowed), (r.Decision, r.Reason));
        Assert.Contains(config, Assert.Single(r.Messages).Text);
        Assert.Empty(r.Hooks);                                           // the allowed one does not run alone
        Allow(root.FullName);
        Assert.Equal("allow", Run().Decision);
    }

    [Fact]
    public void BothConfigurations_UnderOneRoot_GroupHooksRunFirst()
    {
        var log = Path.Combine(root.FullName, "order.txt");       // relative to the folder of each configuration
        GroupConfig(Json(Echo("same", "group", @"..\order.txt")));
        ProjectLevel(Json(Echo("same", "project", @"..\..\order.txt")), allow: false);
        var ok = Run();
        Assert.Equal("allow", ok.Decision);
        Assert.Equal(["ok", "ok"], ok.Hooks.Select(h => h.Outcome));
        Assert.Equal(["group", "project"], File.ReadAllLines(log).Select(l => l.Trim()));
    }

    [Fact]
    public void ProjectsFilter_IsRejectedInAProjectConfiguration()
    {
        ProjectLevel("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"a","run":"x.exe","projects":["K_C1_MIX"]}]}}""");
        var r = Run();
        Assert.Equal(("deny", "configError"), (r.Decision, r.Reason));
        var text = Assert.Single(r.Messages).Text;
        Assert.Contains(ProjectConfigFile, text);
        Assert.Contains("hooks.beforeCompile[0].projects", text);
    }

    [Fact]
    public void OneTaktFrontendPerBuild_AlsoAcrossTheTwoFiles()
    {
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var source = Path.Combine(projectDir, "program.takt");
        File.WriteAllText(source, "program Main { void Takt() {} }");
        var script = """
            $result = $env:MOSAIC_HOOK_RESULT
            $json = @{schemaVersion=1; sources=@($env:TEST_TAKT_SOURCE)} | ConvertTo-Json
            [IO.File]::WriteAllText($result, $json)
            [IO.File]::WriteAllText([IO.Path]::ChangeExtension($result, '.xpro'), '; xPRO')
            """;
        var json = Json(new
        {
            id = "takt", run = shell, args = new[] { "-NoProfile", "-Command", script.Replace("$", "$$") },
            env = new Dictionary<string, string> { ["TEST_TAKT_SOURCE"] = source }, protocol = "taktFrontend",
        });
        GroupConfig(json);
        ProjectLevel(json);
        var r = Run();
        Assert.Equal(("deny", "configError"), (r.Decision, r.Reason));
        Assert.Equal(["ok", "ok"], r.Hooks.Select(h => h.Outcome));      // two files, two result files
        Assert.True(File.Exists(Path.Combine(work, "hook-project@takt-result.json")));
    }

    [Fact]
    public void ProjectInTheFolderOfTheGroupFile_HasOneConfiguration()
    {
        Assert.Empty(ConfigLocation.Existing(group, groupDir, root.FullName));
        File.WriteAllText(config, "{\"schemaVersion\":1}");
        Assert.False(Assert.Single(ConfigLocation.Existing(group, groupDir, root.FullName)).IsProject);
        Assert.False(Assert.Single(ConfigLocation.Existing(group, groupDir, "")).IsProject);
    }

    [Fact]
    public void CommandLine_AllowRootDenyRootAndRoots()
    {
        ProjectLevel(Json(Echo("p", "p", "p.txt")), allow: false);
        var output = new Output("allow-root", json: true);
        var commands = new Commands(paths, output);
        Assert.Equal(0, commands.AllowRoot(groupDir + "\\"));
        Assert.Equal([groupDir], UserSettings.Load(paths.SettingsFile).HookAllowedRoots);
        Assert.Equal("allow", Run().Decision);
        Assert.Equal(0, commands.Roots());
        Assert.Equal(0, commands.DenyRoot(groupDir.ToUpperInvariant()));
        Assert.Empty(UserSettings.Load(paths.SettingsFile).HookAllowedRoots);
        Assert.Equal(HookHost.RootNotAllowed, Run().Reason);
        Assert.Throws<UserException>(() => commands.AllowRoot(Path.Combine(root.FullName, "missing")));
        Assert.Throws<UserException>(() => commands.AllowRoot(null));
    }
}
