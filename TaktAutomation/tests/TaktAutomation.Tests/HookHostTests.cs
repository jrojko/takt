using System.Diagnostics;
using System.Text.Json;
using TaktAutomation.Hooks;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>End-to-end tests of the beforeCompile phase with the test hook testing\m1tool\out\m1tool.exe.</summary>
public sealed class HookHostTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ma-host-");
    private readonly AppPaths paths;
    private readonly string group, groupDir, projectDir, work;
    private static readonly string Tool = FindTool();

    public HookHostTests()
    {
        paths = new AppPaths(Path.Combine(root.FullName, "appdata"));
        group = Path.Combine(root.FullName, "K_group.mpr");
        File.WriteAllText(group, "[group]");
        groupDir = Path.Combine(root.FullName, "K_group");
        projectDir = Path.Combine(groupDir, "K_C1_MIX");
        Directory.CreateDirectory(projectDir);
        work = Path.Combine(root.FullName, "tmp");
        Directory.CreateDirectory(work);
    }

    public void Dispose()
    {
        try { root.Delete(true); } catch (IOException) { }
    }

    private static string FindTool()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "testing", "m1tool"))) d = d.Parent;
        var p = d is null ? "" : Path.Combine(d.FullName, "testing", "m1tool", "out", "m1tool.exe");
        return File.Exists(p) ? p : throw new InvalidOperationException("m1tool.exe not built (testing\\m1tool\\build.cmd)");
    }

    private void Config(string json, bool allow = true)
    {
        var path = Path.Combine(root.FullName, "takt.automation.json");
        File.WriteAllText(path, json.Replace("$TOOL", Tool.Replace("\\", "\\\\")));
        if (allow) HookRoots.Edit(paths.SettingsFile, root.FullName, add: true);
    }

    private string ConfigFile => Path.Combine(root.FullName, "takt.automation.json");

    private HostRequest Req(string? groupPath = null, string? groupDirectory = null, string? projectDirectory = null) => new()
    {
        Phase = "beforeCompile", BuildId = Guid.NewGuid().ToString(), GroupPath = groupPath ?? group, GroupDir = groupDirectory ?? groupDir,
        ProjectName = "K_C1_MIX", ProjectDir = projectDirectory ?? projectDir, DeadlineMs = 300000, ResultFile = Path.Combine(work, "beforeCompile-result.json"),
    };

    private HostResult Run() => new HookHost(paths).BeforeCompile(Req());

    [Fact]
    public void NoConfig_Allows()
    {
        var r = Run();
        Assert.Equal("allow", r.Decision);
        Assert.Empty(r.Hooks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Takt_frontend_requires_fresh_xpro_in_the_hook_result_directory(bool writeXpro)
    {
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var source = Path.Combine(projectDir, "program.takt");
        File.WriteAllText(source, "program Main { void Takt() {} }");
        File.WriteAllText(Path.Combine(work, "hook-takt-result.xpro"), "; stale result");
        var script = """
            $result = $env:MOSAIC_HOOK_RESULT
            $json = @{schemaVersion=1; sources=@($env:TEST_TAKT_SOURCE)} | ConvertTo-Json
            [IO.File]::WriteAllText($result, $json)
            """;
        if (writeXpro) script += "\n[IO.File]::WriteAllText([IO.Path]::ChangeExtension($result, '.xpro'), '; xPRO')";
        var hook = new
        {
            id = "takt",
            run = shell,
            args = new[] { "-NoProfile", "-Command", script.Replace("$", "$$") },
            env = new Dictionary<string, string> { ["TEST_TAKT_SOURCE"] = source },
            protocol = "taktFrontend",
        };
        Config(JsonSerializer.Serialize(new { schemaVersion = 1, hooks = new { beforeCompile = new[] { hook } } }));

        var res = Run();
        Assert.Equal(writeXpro ? "allow" : "deny", res.Decision);
        if (writeXpro)
        {
            Assert.Equal([source], res.Frontend!.Sources);
            Assert.Equal(Path.Combine(work, "hook-takt-result.xpro"), res.Frontend.Xpro);
            Assert.Equal("; xPRO", File.ReadAllText(res.Frontend.Xpro));
            Assert.NotNull(res.ToJson()["frontend"]);
        }
        else
        {
            Assert.Equal("protocolError", Assert.Single(res.Hooks).Outcome);
            Assert.Null(res.ToJson()["frontend"]);
        }
    }

    [Theory]
    [InlineData("generated.iec.st", true)]
    [InlineData("generated.decl.mos", true)]
    [InlineData("missing.st", false)]
    [InlineData(@"..\outside.st", false)]
    [InlineData("generated.txt", false)]
    public void Takt_frontend_reloads_the_files_it_wrote_into_the_project(string name, bool accepted)
    {
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var source = Path.Combine(projectDir, "program.takt");
        File.WriteAllText(source, "program Main { void Takt() {} }");
        var file = Path.GetFullPath(Path.Combine(projectDir, name));
        if (name != "missing.st") File.WriteAllText(file, "");
        var script = """
            $result = $env:MOSAIC_HOOK_RESULT
            $json = @{schemaVersion=1; sources=@($env:TEST_TAKT_SOURCE); generated=@($env:TEST_GENERATED)} | ConvertTo-Json
            [IO.File]::WriteAllText($result, $json)
            [IO.File]::WriteAllText([IO.Path]::ChangeExtension($result, '.xpro'), '; xPRO')
            """;
        var hook = new
        {
            id = "takt",
            run = shell,
            args = new[] { "-NoProfile", "-Command", script.Replace("$", "$$") },
            env = new Dictionary<string, string> { ["TEST_TAKT_SOURCE"] = source, ["TEST_GENERATED"] = file },
            protocol = "taktFrontend",
        };
        Config(JsonSerializer.Serialize(new { schemaVersion = 1, hooks = new { beforeCompile = new[] { hook } } }));

        var res = Run();
        Assert.Equal(accepted ? "allow" : "deny", res.Decision);
        if (accepted) Assert.Equal([file], res.Reload);
        else Assert.Empty(res.Reload);
    }

    private const string OkHook = """{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"ok","run":"$TOOL","args":["exit","0"]}]}}""";

    [Fact]
    public void NoAllowedRoots_DeniesWithShortGuide_NothingRuns()
    {
        Config(OkHook, allow: false);
        var r = Run();
        Assert.Equal(("deny", HookHost.RootNotAllowed), (r.Decision, r.Reason));
        Assert.Empty(r.Hooks);
        var text = r.Messages.Single().Text;
        Assert.Contains(ConfigFile, text);
        Assert.Contains("hooks.allowedRoots", text);
        Assert.Contains($"allow-root \"{root.FullName}\"", text);
        Assert.Contains(paths.SettingsFile, text);
        Assert.EndsWith("The build was stopped.", text);
    }

    [Fact]
    public void ConfigOutsideTheRoots_Denied_InsideAllowed_CaseAndTrailingSeparatorIgnored()
    {
        var other = Directory.CreateTempSubdirectory("ma-other-");
        try
        {
            Config(OkHook, allow: false);
            HookRoots.Edit(paths.SettingsFile, other.FullName, add: true);
            var r = Run();
            Assert.Equal(("deny", HookHost.RootNotAllowed), (r.Decision, r.Reason));
            Assert.Contains(other.FullName, r.Messages.Single().Text);    // lists the roots

            // a sibling with the same prefix is not inside ("...\ma-host-x" does not allow "...\ma-host-x2")
            HookRoots.Edit(paths.SettingsFile, root.FullName + "2", add: true);
            Assert.Equal(HookHost.RootNotAllowed, Run().Reason);

            HookRoots.Edit(paths.SettingsFile, root.FullName.ToUpperInvariant() + "\\", add: true);
            Assert.Equal("allow", Run().Decision);
            // any edit of the configuration keeps it allowed: no approval bound to the bytes any more
            File.AppendAllText(ConfigFile, " ");
            Assert.Equal("allow", Run().Decision);
        }
        finally { other.Delete(true); }
    }

    [Fact]
    public void OldTrustJson_IsIgnored()
    {
        Config(OkHook, allow: false);
        Directory.CreateDirectory(paths.BaseDir);
        File.WriteAllText(Path.Combine(paths.BaseDir, "trust.json"),
            JsonSerializer.Serialize(new { schemaVersion = 1, trusted = new[] { new { groupPath = group, configSha256 = Util.Sha256File(ConfigFile) } } }));
        Assert.Equal(HookHost.RootNotAllowed, Run().Reason);
    }

    [Fact]
    public void InvalidSettings_DeniesWithConfigError()
    {
        Config(OkHook);
        File.WriteAllText(paths.SettingsFile, """{"schemaVersion":1,"hooks":{"allowedRoots":["relative"]}}""");
        var r = Run();
        Assert.Equal(("deny", "configError"), (r.Decision, r.Reason));
        Assert.Empty(r.Hooks);
    }

    [Fact]
    public void ProjectOfTheGroupOutsideTheRoots_Denied()
    {
        // the configuration lies next to the group, the project folder somewhere else
        var outside = Directory.CreateTempSubdirectory("ma-proj-");
        try
        {
            Config(OkHook);
            var r = new HookHost(paths).BeforeCompile(Req(projectDirectory: outside.FullName));
            Assert.Equal(("deny", HookHost.RootNotAllowed), (r.Decision, r.Reason));
            Assert.Contains(outside.FullName, r.Messages.Single().Text);
            Assert.Equal("allow", Run().Decision);                     // the project inside the group folder runs
        }
        finally { outside.Delete(true); }
    }

    [Fact]
    public void ReparsePoints_AreResolved()
    {
        // allowed: root\allowed; a junction root\allowed\link points to root\outside where the group lies
        var allowed = Directory.CreateDirectory(Path.Combine(root.FullName, "allowed")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(root.FullName, "outside")).FullName;
        var link = Path.Combine(allowed, "link");
        var rootLink = Path.Combine(root.FullName, "rootlink");
        try
        {
            Junction(link, outside);
            HookRoots.Edit(paths.SettingsFile, allowed, add: true);
            var g = Path.Combine(link, "K.mpr");
            File.WriteAllText(g, "[group]");
            var pd = Directory.CreateDirectory(Path.Combine(link, "K", "P")).FullName;
            File.WriteAllText(Path.Combine(link, "takt.automation.json"), OkHook.Replace("$TOOL", Tool.Replace("\\", "\\\\")));
            var req = Req(g, Path.Combine(link, "K"), pd);
            Assert.Equal(HookHost.RootNotAllowed, new HookHost(paths).BeforeCompile(req).Reason);

            // a root given through a junction allows its target
            Junction(rootLink, outside);
            HookRoots.Edit(paths.SettingsFile, rootLink, add: true);
            Assert.Equal("allow", new HookHost(paths).BeforeCompile(req).Decision);
        }
        finally
        {
            // a junction is removed on its own, without its target
            foreach (var j in new[] { link, rootLink }) if (Directory.Exists(j)) Directory.Delete(j);
        }
    }

    private static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
    }

    [Fact]
    public void ExitZero_Allows_ExitOne_Denies()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"ok","run":"$TOOL","args":["exit","0"]},{"id":"bad","run":"$TOOL","args":["exit","1"]}]}}""");
        var r = Run();
        Assert.Equal(("deny", "toolFailed"), (r.Decision, r.Reason));
        Assert.Equal(["ok", "failed"], r.Hooks.Select(h => h.Outcome));
        Assert.Contains(r.Messages, m => m.Severity == "error" && m.Text.StartsWith("bad:"));
    }

    [Fact]
    public void ConfigError_NamesField()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"x","run":"$TOOL","args":["${nope}"]}]}}""");
        var r = Run();
        Assert.Equal(("deny", "configError"), (r.Decision, r.Reason));
        Assert.Contains("hooks.beforeCompile[0].args[0]", r.Messages.Single().Text);
    }

    [Fact]
    public void Generator_ErrorWithFileAndLine_ThenGoodWithGlobReload()
    {
        var input = Path.Combine(groupDir, "demo.gen");
        var tpl = Path.Combine(groupDir, "lib.tpl");
        var output = Path.Combine(projectDir, "lib.ST");
        File.WriteAllText(tpl, "FUNCTION x\r\nsum := sum + x;\r\nEND_FUNCTION\r\n");
        File.WriteAllText(output, "old");
        File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddMinutes(-5));
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"gen","run":"$TOOL","args":["gen","--input","demo.gen","--template","lib.tpl","--output","${projectDir}\\lib.ST"],"reload":["K_C1_MIX/*.ST"]}]}}""");

        File.WriteAllText(input, "SEQ=1\r\nok\r\nERROR here\r\n");
        var bad = Run();
        Assert.Equal(("deny", "toolFailed"), (bad.Decision, bad.Reason));
        var m = Assert.Single(bad.Messages);
        Assert.Equal(("error", input, 3), (m.Severity, m.File, m.Line ?? 0));
        Assert.StartsWith("gen GEN001:", m.Text);
        Assert.Empty(bad.Reload);
        Assert.Equal("old", File.ReadAllText(output));

        File.WriteAllText(input, "SEQ=2\r\n");
        var good = Run();
        Assert.Equal("allow", good.Decision);
        Assert.Equal([Path.GetFullPath(output)], good.Reload);
        Assert.StartsWith("(* m1tool gen seq=2 *)", File.ReadAllText(output));
    }

    [Fact]
    public void Timeout_KillsTreeAndDeniesQuickly()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"sleepy","run":"$TOOL","args":["sleep","60000","--child"],"timeoutMs":2000}]}}""");
        var sw = Stopwatch.StartNew();
        var r = Run();
        sw.Stop();
        Assert.Equal(("deny", "toolFailed"), (r.Decision, r.Reason));
        Assert.True(r.Hooks.Single().TimedOut);
        Assert.InRange(sw.ElapsedMilliseconds, 1900, 3000);
        Thread.Sleep(300);
        Assert.Empty(Process.GetProcessesByName("m1tool"));
    }

    [Fact]
    public void PhaseTimeout_ReasonTimeout()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"sleepy","run":"$TOOL","args":["sleep","60000"],"timeoutMs":20000}]},"phaseTimeoutMs":{"beforeCompile":1500}}""");
        var r = Run();
        Assert.Equal(("deny", "timeout"), (r.Decision, r.Reason));
    }

    [Fact]
    public void PhaseExhaustedBeforeLaterHook_DeniesTimeout_KeepsReloadOfEarlierHook()
    {
        var input = Path.Combine(groupDir, "demo.gen");
        var output = Path.Combine(projectDir, "lib.ST");
        File.WriteAllText(Path.Combine(groupDir, "lib.tpl"), "FUNCTION x\r\nEND_FUNCTION\r\n");
        File.WriteAllText(output, "old");
        File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddMinutes(-5));
        File.WriteAllText(input, "SEQ=3\r\n");
        Config("""
            {"schemaVersion":1,"phaseTimeoutMs":{"beforeCompile":1500},"hooks":{"beforeCompile":[
              {"id":"gen","run":"$TOOL","args":["gen","--input","demo.gen","--template","lib.tpl","--output","${projectDir}\\lib.ST"],"reload":["K_C1_MIX/*.ST"]},
              {"id":"slow","run":"$TOOL","args":["sleep","8000"],"timeoutMs":5000,"onFailure":"warn"},
              {"id":"late","run":"$TOOL","args":["exit","0"]}]}}
            """);
        var r = Run();
        Assert.Equal(("deny", "timeout"), (r.Decision, r.Reason));
        Assert.Equal(["ok", "timeout"], r.Hooks.Select(h => h.Outcome));
        Assert.Contains(r.Messages, m => m.Severity == "error" && m.Text.Contains("'late'"));
        Assert.Equal([Path.GetFullPath(output)], r.Reload);
    }

    [Fact]
    public void OnFailureWarn_Continues_AndProjectsFilterSkips()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"w","run":"$TOOL","args":["exit","5"],"onFailure":"warn"},{"id":"other","run":"$TOOL","args":["exit","1"],"projects":["K_D2_TON"]}]}}""");
        var r = Run();
        Assert.Equal("allow", r.Decision);
        Assert.Equal(["failed", "skipped"], r.Hooks.Select(h => h.Outcome));
        Assert.All(r.Messages, m => Assert.Equal("warning", m.Severity));
    }

    [Fact]
    public void ExitCodeProtocol_ParsesMsBuildLines()
    {
        var input = Path.Combine(groupDir, "demo.gen");
        File.WriteAllText(input, "ERROR\r\n");
        File.WriteAllText(Path.Combine(groupDir, "lib.tpl"), "x");
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"gen","protocol":"exitCode","run":"$TOOL","args":["gen","--input","${groupDir}\\demo.gen","--template","lib.tpl","--output","out.st"]}]}}""");
        var r = Run();
        Assert.Equal("deny", r.Decision);
        var m = Assert.Single(r.Messages);
        Assert.Equal((input, 1, 1), (m.File, m.Line ?? 0, m.Column ?? 0));
    }

    [Fact]
    public void ResultFile_WrittenAndExitCodes()
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"ok","run":"$TOOL","args":["exit","0"]}]}}""");
        var req = Req();
        var reqFile = Path.Combine(work, "beforeCompile-request.json");
        File.WriteAllText(reqFile, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, phase = "beforeCompile", buildId = req.BuildId, origin = "gui", groupPath = group, groupDir,
            projectName = "K_C1_MIX", projectDir, deadlineMs = 300000, facts = (object?)null, resultFile = req.ResultFile,
        }));
        Assert.Equal(0, new HookHost(paths).RunFromFile(reqFile));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(req.ResultFile));
        Assert.Equal("allow", doc.RootElement.GetProperty("decision").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("hooks")[0].GetProperty("exitCode").GetInt32());
        Assert.True(File.Exists(Path.Combine(paths.HookLogDir, $"{req.BuildId}-ok.log")));
        Assert.Equal(3, new HookHost(paths).RunFromFile(Path.Combine(work, "missing.json")));
    }
}
