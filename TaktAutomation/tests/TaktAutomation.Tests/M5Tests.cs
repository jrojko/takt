using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using TaktAutomation.Hooks;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>Builds recorded in X-2, with programCompiledOk and pch added from the probe of the same run (data\x2-gui-facts.json).</summary>
internal static class X2Recorded
{
    public sealed record Case(string Name, string Source, string Outcome, string? Reason, JsonElement Facts);

    public static readonly IReadOnlyList<Case> All = Load();

    private static List<Case> Load()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "data", "x2-gui-facts.json")));
        return doc.RootElement.EnumerateArray().Select(e => new Case(e.GetProperty("name").GetString()!, e.GetProperty("source").GetString()!,
            e.GetProperty("outcome").GetString()!, e.GetProperty("reason").GetString(), e.GetProperty("facts").Clone())).ToList();
    }

    public static Case Get(string name) => All.Single(c => c.Name == name);
    public static BuildFacts Facts(Case c) => MosaicJson.Deserialize<BuildFacts>(c.Facts);
}

public class GuiClassifierTests
{
    private const string Qualified = "51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966";
    private static readonly MosaicProfile Gui = new(GuiBoundaryQualified: true, SimulatorDeploy: false);

    private static (string, string?) C(BuildFacts f, MosaicProfile? p = null)
    {
        var c = BuildClassifier.Classify(f, p ?? Gui);
        return (c.Outcome, c.Reason);
    }

    [Fact]
    public void Profile_QualifiedHash_GuiBoundaryQualified_OthersNot()
    {
        Assert.True(MosaicProfile.For(Qualified).GuiBoundaryQualified);
        Assert.False(MosaicProfile.For(new string('0', 64)).GuiBoundaryQualified);
        Assert.False(MosaicProfile.V1.GuiBoundaryQualified);
    }

    [Fact]
    public void Rule8a_NotCompiled_CompileFailed_EvenWithLinkAndFreshArtifact()
    {
        Assert.Equal(("compileFailed", "compileErrors"), C(F.Ok("gui") with { ProgramCompiledOk = false }));
        Assert.Equal(("compileFailed", "compileErrors"), C(F.Ok("gui") with { ProgramCompiledOk = false, Callbacks = new() { Start = true, End = true } }));
        Assert.Equal(("unknown", "guiBoundaryUnqualified"), C(F.Ok("gui") with { ProgramCompiledOk = false }, MosaicProfile.V1));
    }

    [Fact]
    public void Rule10a_NoCompiledSignal_Unknown() =>
        Assert.Equal(("unknown", "noCompiledSignal"), C(F.Ok("gui") with { ProgramCompiledOk = null }));

    public static TheoryData<string> PchNotWritten => ["noFact", "noBefore", "noAfter", "missing", "sameMtime"];

    [Theory]
    [MemberData(nameof(PchNotWritten))]
    public void Rule10b_PchNotNewlyWritten_ArtifactNotFresh(string variant)
    {
        var f = F.Ok("gui");
        var pch = f.Pch!;
        f = f with
        {
            Pch = variant switch
            {
                "noFact" => null,
                "noBefore" => pch with { Before = null },
                "noAfter" => pch with { After = null },
                "missing" => pch with { After = pch.After! with { Exists = false } },
                _ => pch with { After = pch.After! with { Mtime = pch.Before!.Mtime } },
            },
        };
        Assert.Equal(("unknown", "artifactNotFresh"), C(f));
    }

    [Fact]
    public void Rule10b_FirstPch_IsWritten_AndApiNeedsNeitherFact()
    {
        var f = F.Ok("gui");
        Assert.Equal("succeeded", C(f with { Pch = f.Pch! with { Before = new() { Exists = false } } }).Item1);
        var api = F.Ok();
        Assert.Null(api.Pch);
        Assert.Null(api.ProgramCompiledOk);
        Assert.Equal("succeeded", C(api).Item1);
    }

    [Fact]
    public void Rule10_StaysFirst_StaleArtifactWithWrittenPch_NotFresh()
    {
        var f = F.Ok("gui");
        Assert.Equal(("unknown", "artifactNotFresh"), C(f with { Artifact = f.Artifact with { After = F.After with { Mtime = F.Before.Mtime } } }));
    }

    [Fact]
    public void FactsOfOlderBridge_WithoutNewFields_AreNeverSucceeded()
    {
        var node = (JsonObject)MosaicJson.ToNode(F.Ok("gui"))!;
        Assert.True(node.Remove("programCompiledOk"));
        Assert.True(node.Remove("pch"));
        Assert.Equal(("unknown", "noCompiledSignal"), C(BuildFacts.Parse(node.ToJsonString())));
    }

    public static TheoryData<string> Recorded
    {
        get
        {
            var d = new TheoryData<string>();
            foreach (var c in X2Recorded.All) d.Add(c.Name);
            return d;
        }
    }

    [Theory]
    [MemberData(nameof(Recorded))]
    public void RecordedX2Facts_ClassifyAsExpected(string name)
    {
        var c = X2Recorded.Get(name);
        Assert.Equal((c.Outcome, c.Reason), C(X2Recorded.Facts(c), MosaicProfile.For(Qualified)));
    }

    [Fact]
    public void RecordedX2Data_ContainsTheThreeCrashes() => Assert.Equal(3, X2Recorded.All.Count(c => c.Name.EndsWith(" crash", StringComparison.Ordinal)));

    [Fact]
    public void Diagnostics_IntroWithoutOpeningBracket()
    {
        var d = DiagnosticsParser.ParseCompilerLine("W0 |Xpro:Hlášení] Spuštěn opakovaný překlad", p => p);
        Assert.Equal(("warning", "Xpro:Hlášení", "Spuštěn opakovaný překlad"), (d.Severity, d.Code, d.Message));
        var other = DiagnosticsParser.ParseCompilerLine(@"E3 W:\A.ST|Index [3] je mimo meze", p => p);
        Assert.Equal(((string?)null, "Index [3] je mimo meze"), (other.Code, other.Message));
    }
}

/// <summary>Fixture of the host tests of M5: a group with a configuration in a temporary directory.</summary>
public abstract class M5HostFixture : IDisposable
{
    private protected readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ma-m5-");
    private protected readonly AppPaths paths;
    private protected readonly string group, groupDir, projectDir, work, config;

    protected M5HostFixture()
    {
        paths = new AppPaths(Path.Combine(root.FullName, "appdata"));
        group = Path.Combine(root.FullName, "K_group.mpr");
        File.WriteAllText(group, "[group]");
        groupDir = Path.Combine(root.FullName, "K_group");
        projectDir = Path.Combine(groupDir, "K_C1_MIX");
        work = Path.Combine(root.FullName, "tmp");
        config = Path.Combine(root.FullName, "takt.automation.json");
        Directory.CreateDirectory(projectDir);
        Directory.CreateDirectory(work);
    }

    public void Dispose()
    {
        try { root.Delete(true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}

/// <summary>Acceptance criteria 5.6: the host phase afterBuild over recorded GUI builds.</summary>
public sealed class GuiAfterBuildTests : M5HostFixture
{
    private HostResult Run(string name, bool projectLevel = false, bool allow = true)
    {
        // the hook would leave a marker: it must not exist for the crash builds
        var marker = Path.Combine(groupDir, "hook-ran.txt");
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var file = projectLevel ? Path.Combine(projectDir, "takt.automation.json") : config;
        if (projectLevel) marker = Path.Combine(projectDir, "hook-ran.txt");
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            hooks = new { afterSuccessfulBuild = new[] { new { id = "mark", run = cmd, args = new[] { "/c", "echo ran> hook-ran.txt" }, protocol = "exitCode" } } },
        }));
        if (allow) HookRoots.Edit(paths.SettingsFile, projectLevel ? projectDir : root.FullName, add: true);
        File.Delete(marker);
        // recorded facts, with the artifact replaced by a file of this test that matches the recorded "after" state
        var f = X2Recorded.Facts(X2Recorded.Get(name));
        var prg = Path.Combine(projectDir, "K_C1_MIX.prg");
        File.WriteAllBytes(prg, new byte[(int)f.Artifact.After!.Size]);
        File.SetLastWriteTimeUtc(prg, DateTime.FromFileTimeUtc((long)f.Artifact.After.MtimeValue));
        f = f with { Phase = "postBuild", Project = f.Project with { GroupPath = group, GroupDir = groupDir, ProjectDir = projectDir }, Artifact = f.Artifact with { Path = prg } };
        return new HookHost(paths).AfterBuild(new HostRequest
        {
            Phase = "afterBuild", BuildId = f.BuildId, Origin = "gui", InstanceId = "inst", MosaicSha256 = "51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966",
            GroupPath = group, GroupDir = groupDir, ProjectName = "K_C1_MIX", ProjectDir = projectDir, DeadlineMs = 300000,
            ResultFile = Path.Combine(work, "afterBuild-result.json"), FactsJson = MosaicJson.ToNode(f)!.ToJsonString(),
        });
    }

    [Theory]
    [InlineData("pchcrash3 #2 crash")]
    [InlineData("pchcrash3 #4 crash")]
    [InlineData("pchcrash3 #6 crash")]
    public void CrashAfterPrg_NoManifest_NoAfterSuccessfulBuild(string name)
    {
        var r = Run(name);
        Assert.Equal(("skipped", "unknown", (string?)null), (r.PhaseOutcome, r.CompilerOutcome, r.ManifestFile));
        Assert.Empty(r.Hooks);
        Assert.False(File.Exists(Path.Combine(groupDir, "hook-ran.txt")));
        Assert.False(Directory.Exists(paths.BuildsDir) && Directory.GetFiles(paths.BuildsDir).Length > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProjectConfiguration_AfterSuccessfulBuild(bool allowed)
    {
        var r = Run("pchcrash3 #3 ok", projectLevel: true, allow: allowed);
        Assert.Equal(allowed ? "ok" : "failed", r.PhaseOutcome);
        Assert.Equal(allowed, File.Exists(Path.Combine(projectDir, "hook-ran.txt")));
        if (!allowed) Assert.Contains("hooks.allowedRoots", r.Messages.Single().Text);
    }

    [Fact]
    public void SuccessfulGuiBuild_WritesManifest_RunsAfterSuccessfulBuild()
    {
        var r = Run("pchcrash3 #3 ok");
        Assert.Equal(("ok", "succeeded", "ok"), (r.PhaseOutcome, r.CompilerOutcome, r.ArtifactState));
        Assert.True(File.Exists(r.ManifestFile));
        Assert.True(File.Exists(Path.Combine(groupDir, "hook-ran.txt")));
    }
}

/// <summary>The approval dialog of Bridge 0.5.x asked the host for phase describeTrust; since D-093 the host refuses it.</summary>
public sealed class RemovedDescribeTrustTests : M5HostFixture
{
    [Fact]
    public void HostPhaseDescribeTrust_IsNotSupported()
    {
        File.WriteAllText(config, "{\"schemaVersion\":1}");
        var result = Path.Combine(work, "describeTrust-result.json");
        var request = Path.Combine(work, "describeTrust-request.json");
        File.WriteAllText(request, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, phase = "describeTrust", buildId = Guid.NewGuid().ToString(), groupPath = group, groupDir, resultFile = result,
        }));
        Assert.Equal(3, new HookHost(paths).RunFromFile(request));
        Assert.False(File.Exists(result));
    }
}
