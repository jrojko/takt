using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using TaktAutomation.Hooks;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>Test facts: a successful API build unless changed.</summary>
internal static class F
{
    public static readonly FileStateFacts Before = new() { Exists = true, Size = 100, Mtime = "1000", WriterFree = true };
    public static readonly FileStateFacts After = new() { Exists = true, Size = 120, Mtime = "2000", WriterFree = true };

    public static BuildFacts Ok(string origin = "api") => new()
    {
        BuildId = "b-" + Guid.NewGuid().ToString("N")[..8], Origin = origin, Mode = origin == "api" ? "standard" : null,
        StartedAt = "2026-11-25T10:00:00.000Z", EndedAt = "2026-11-25T10:00:01.250Z", Phase = "done",
        Project = new() { GroupPath = @"W:\g\K_group.mpr", GroupDir = @"W:\g\K_group", ProjectName = "K_C1_MIX", ProjectDir = @"W:\g\K_group\K_C1_MIX", EpochAtStart = 4, EpochAtEnd = 4 },
        Gate = new() { Ran = false, Decision = "allow", Reason = "ok" },
        Callbacks = new() { Start = true, Link = true, End = true },
        Compile = origin == "api" ? new() { Hresult = "0x00000000" } : null,
        ProgramCompiledOk = origin == "gui" ? true : null,
        Pch = origin == "gui" ? new() { Path = @"W:\g\K_group\K_C1_MIX\K_C1_MIX.pch", Before = Before with { Size = 367 }, After = After with { Size = 367 } } : null,
        Artifact = new() { Path = @"W:\g\K_group\K_C1_MIX\K_C1_MIX.prg", Before = Before, After = After, Attempts = 1 },
    };

    public static BuildFacts Deny(string reason) => Ok() with { Gate = new() { Ran = true, Decision = "deny", Reason = reason }, Compile = null };

    public static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
}

public class ClassifierTests
{
    private static Classification C(BuildFacts f, MosaicProfile? p = null, bool running = true) => BuildClassifier.Classify(f, p ?? MosaicProfile.V1, running);

    [Fact]
    public void Rule1_NotDone_MosaicRunning_Running()
    {
        var c = C(F.Ok() with { Phase = "compile" });
        Assert.Equal((Outcomes.Running, 1), (c.Outcome, c.Rule));
        Assert.False(c.IsTerminal);
    }

    [Theory]
    [InlineData("gate")]
    [InlineData("postBuild")]
    [InlineData("finalizing")]
    public void Rule2_NotDone_MosaicExited_Unknown(string phase)
    {
        var c = C(F.Ok() with { Phase = phase }, running: false);
        Assert.Equal((Outcomes.Unknown, "mosaicExited", 2), (c.Outcome, c.Reason, c.Rule));
    }

    [Fact]
    public void Rule3_DenyCancelled_Cancelled()
    {
        var c = C(F.Deny("cancelled"));
        Assert.Equal((Outcomes.Cancelled, 3), (c.Outcome, c.Rule));
    }

    [Theory]
    [InlineData("toolFailed")]
    [InlineData("rootNotAllowed")]
    [InlineData("untrusted")]
    [InlineData("nestedBuild")]
    [InlineData("projectConflict")]
    [InlineData("postBuildRunning")]
    [InlineData("hostVeto")]
    public void Rule4_DenyRejectReasons_Rejected(string reason)
    {
        var c = C(F.Deny(reason));
        Assert.Equal((Outcomes.Rejected, reason, 4), (c.Outcome, c.Reason, c.Rule));
        Assert.Equal(Outcomes.NotRun, c.CompilerOutcome);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("configError")]
    [InlineData("hostStartFailed")]
    [InlineData("hostProtocolError")]
    public void Rule5_DenyOtherReasons_IntegrationFailed(string reason)
    {
        var c = C(F.Deny(reason));
        Assert.Equal((Outcomes.IntegrationFailed, reason, 5), (c.Outcome, c.Reason, c.Rule));
    }

    [Fact]
    public void Rule5_DenyBeatsCompileFacts()
    {
        var c = C(F.Deny("timeout") with { Compile = new() { Hresult = "0x00000001", Errors = 3 } });
        Assert.Equal(5, c.Rule);
    }

    [Fact]
    public void Rule6_SFalse_CompileFailed()
    {
        var c = C(F.Ok() with { Compile = new() { Hresult = "0x00000001", Errors = 1 } });
        Assert.Equal((Outcomes.CompileFailed, 6), (c.Outcome, c.Rule));
        Assert.Equal(Outcomes.CompileFailed, c.CompilerOutcome);
    }

    [Fact]
    public void Rule6_ErrorsWithSOk_CompileFailed()
    {
        Assert.Equal(6, C(F.Ok() with { Compile = new() { Hresult = "0x00000000", Errors = 2 } }).Rule);
    }

    [Fact]
    public void Rule6_WarningsOnly_NotFailed()
    {
        Assert.Equal(Outcomes.Succeeded, C(F.Ok() with { Compile = new() { Hresult = "0x00000000", Warnings = 4 } }).Outcome);
    }

    [Theory]
    [InlineData("0x80004005")]
    [InlineData("0x80010105")]
    [InlineData("garbage")]
    public void Rule7_OtherHresult_Unknown(string hr)
    {
        var c = C(F.Ok() with { Compile = new() { Hresult = hr } });
        Assert.Equal((Outcomes.Unknown, "compileHresult", 7), (c.Outcome, c.Reason, c.Rule));
    }

    [Fact]
    public void Rule7_ApiWithoutCompileFacts_Unknown()
    {
        Assert.Equal(7, C(F.Ok() with { Compile = null }).Rule);
    }

    [Fact]
    public void Rule8_Gui_Unqualified_Unknown()
    {
        var c = C(F.Ok("gui"));
        Assert.Equal((Outcomes.Unknown, "guiBoundaryUnqualified", 8), (c.Outcome, c.Reason, c.Rule));
    }

    [Fact]
    public void Rule8_Gui_Qualified_ContinuesToSucceeded()
    {
        var c = C(F.Ok("gui"), new MosaicProfile(true, false));
        Assert.Equal((Outcomes.Succeeded, 13), (c.Outcome, c.Rule));
    }

    [Fact]
    public void Rule8_GuiVeto_StillRejected()
    {
        var c = C(F.Ok("gui") with { Gate = new() { Ran = true, Decision = "deny", Reason = "toolFailed" } });
        Assert.Equal((Outcomes.Rejected, 4), (c.Outcome, c.Rule));
    }

    [Fact]
    public void Rule9_NoLink_Unknown()
    {
        var c = C(F.Ok() with { Callbacks = new() { Start = true, Link = false, End = true } });
        Assert.Equal((Outcomes.Unknown, "noLinkSignal", 9), (c.Outcome, c.Reason, c.Rule));
    }

    public static TheoryData<string> NotFresh => ["noEnd", "afterMissing", "writerBusy", "writerUnknown", "sameMtime", "epochChanged", "afterNull"];

    [Theory]
    [MemberData(nameof(NotFresh))]
    public void Rule10_NotFresh_Unknown(string variant)
    {
        var f = F.Ok();
        f = variant switch
        {
            "noEnd" => f with { Callbacks = new() { Start = true, Link = true, End = false } },
            "afterMissing" => f with { Artifact = f.Artifact with { After = F.After with { Exists = false } } },
            "writerBusy" => f with { Artifact = f.Artifact with { After = F.After with { WriterFree = false } } },
            "writerUnknown" => f with { Artifact = f.Artifact with { After = F.After with { WriterFree = null } } },
            "sameMtime" => f with { Artifact = f.Artifact with { After = F.After with { Mtime = F.Before.Mtime } } },
            "epochChanged" => f with { Project = f.Project with { EpochAtEnd = 5 } },
            "afterNull" => f with { Artifact = f.Artifact with { After = null } },
            _ => f,
        };
        var c = C(f);
        Assert.Equal((Outcomes.Unknown, "artifactNotFresh", 10), (c.Outcome, c.Reason, c.Rule));
    }

    [Fact]
    public void Rule10_NoArtifactBefore_IsFresh()
    {
        var f = F.Ok();
        Assert.Equal(13, C(f with { Artifact = f.Artifact with { Before = new() { Exists = false } } }).Rule);
        Assert.Equal(13, C(f with { Artifact = f.Artifact with { Before = null } }).Rule);
    }

    [Fact]
    public void Rule11_CompilerSucceeded()
    {
        var c = BuildClassifier.ClassifyCompiler(F.Ok() with { Phase = "postBuild" }, MosaicProfile.V1);
        Assert.Equal((Outcomes.Succeeded, 11), (c.CompilerOutcome, c.Rule));
    }

    public static TheoryData<string> PostFailures => ["phaseFailed", "exit1", "error", "noResult"];

    [Theory]
    [MemberData(nameof(PostFailures))]
    public void Rule12_PostBuildFailed_IntegrationFailed_CompilerSucceeded(string variant)
    {
        var ok = F.Json("""{"schemaVersion":1,"phase":"afterBuild","phaseOutcome":"failed","messages":[]}""");
        FactsPostBuild p = variant switch
        {
            "phaseFailed" => new() { Ran = true, HostExitCode = 0, Result = ok },
            "exit1" => new() { Ran = true, HostExitCode = 1, Result = F.Json("""{"phaseOutcome":"ok"}""") },
            "error" => new() { Ran = true, HostExitCode = null, Error = "timeout" },
            _ => new() { Ran = true, HostExitCode = 0, Result = null },
        };
        var c = C(F.Ok() with { PostBuild = p });
        Assert.Equal((Outcomes.IntegrationFailed, "postBuildFailed", Outcomes.Succeeded, 12), (c.Outcome, c.Reason, c.CompilerOutcome, c.Rule));
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("skipped")]
    public void Rule13_PostBuildOk_Succeeded(string phaseOutcome)
    {
        var p = new FactsPostBuild { Ran = true, HostExitCode = 0, Result = F.Json($$"""{"phaseOutcome":"{{phaseOutcome}}"}""") };
        Assert.Equal((Outcomes.Succeeded, 13), (C(F.Ok() with { PostBuild = p }).Outcome, C(F.Ok() with { PostBuild = p }).Rule));
    }

    [Fact]
    public void Rule13_NoPostBuild_Succeeded()
    {
        var c = C(F.Ok());
        Assert.Equal((Outcomes.Succeeded, null, Outcomes.Succeeded, 13), (c.Outcome, c.Reason, c.CompilerOutcome, c.Rule));
    }

    [Fact]
    public void Deterministic_SameFactsSameResult_AfterJsonRoundTrip()
    {
        var f = F.Ok() with { Compile = new() { Hresult = "0x00000001", Errors = 1 } };
        var f2 = BuildFacts.Parse(MosaicJson.ToNode(f)!.ToJsonString());
        Assert.Equal(C(f), C(f2));
    }

    [Fact]
    public void UnknownHash_GetsConservativeProfile()
    {
        Assert.False(MosaicProfile.For("00").GuiBoundaryQualified);
        Assert.False(MosaicProfile.For(null).SimulatorDeploy);
    }
}

public class DiagnosticsTests
{
    private static string? Same(string p) => p;

    [Fact]
    public void CompilerLine_X1Example()
    {
        var d = DiagnosticsParser.ParseCompilerLine(@"E11 W:\T\K_GROUP\K_C1_MIX\LIB.ST|[ST:Chyba] LIB.ST (11): Nedovolený symbol ve výrazu", Same);
        Assert.Equal(("compiler", "error", "Nedovolený symbol ve výrazu", 11, "ST:Chyba"), (d.Source, d.Severity, d.Message, d.Line, d.Code));
        Assert.Equal(@"W:\T\K_GROUP\K_C1_MIX\LIB.ST", d.File);
        Assert.Null(d.Column);
    }

    [Fact]
    public void CompilerLine_EnglishMosaic()
    {
        // recorded from Mosaic in English: the same format, only the texts differ
        var d = DiagnosticsParser.ParseCompilerLine(@"E22 W:\T\K_GROUP\K_C1_MIX\LIB.ST|[ST:Error] LIB.ST (22): Illegal symbol in the expression", Same);
        Assert.Equal(("compiler", "error", "Illegal symbol in the expression", 22, "ST:Error"), (d.Source, d.Severity, d.Message, d.Line, d.Code));
        Assert.Equal(@"W:\T\K_GROUP\K_C1_MIX\LIB.ST", d.File);
    }

    [Fact]
    public void CompilerLine_EmptyFileName_TwoSpaces()
    {
        var d = DiagnosticsParser.ParseCompilerLine(@"W0 W:\T\A.ST|[GEN]  (0): varování bez souboru", Same);
        Assert.Equal(("warning", "varování bez souboru", "GEN", (int?)null), (d.Severity, d.Message, d.Code, d.Line));
    }

    [Fact]
    public void CompilerLine_BracketIntro()
    {
        var d = DiagnosticsParser.ParseCompilerLine(@"E3 W:\T\A.ST|[GEN001] Chybný vstup", Same);
        Assert.Equal(("Chybný vstup", "GEN001", 3), (d.Message, d.Code, d.Line));
    }

    [Fact]
    public void CompilerLine_PlainText()
    {
        var d = DiagnosticsParser.ParseCompilerLine(@"E2 W:\T\A.ST|něco jiného", Same);
        Assert.Equal(("něco jiného", (string?)null), (d.Message, d.Code));
    }

    [Fact]
    public void CompilerLine_OtherShape_Info()
    {
        var d = DiagnosticsParser.ParseCompilerLine("Překlad dokončen", Same);
        Assert.Equal(("info", "Překlad dokončen", (string?)null), (d.Severity, d.Message, d.File));
    }

    [Fact]
    public void CompilerFile_MappedToRealCasing()
    {
        var dir = Directory.CreateTempSubdirectory("ma-diag-");
        try
        {
            var f = Path.Combine(dir.FullName, "lib.ST");
            File.WriteAllText(f, "x");
            var d = DiagnosticsParser.ParseCompilerLine($"E1 {f.ToUpperInvariant()}|[ST:Chyba] LIB.ST (1): x");
            Assert.Equal(f, d.File, ignoreCase: false);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void FromFacts_GateMessagesAndCompiler_EchoRemoved()
    {
        var gate = F.Json("""{"schemaVersion":1,"decision":"allow","messages":[{"severity":"warning","text":"gen W001: pozor","file":"W:\\g\\x.gen","line":2}]}""");
        var raw = "W2 W:\\G\\X.GEN|[TaktAutomation] X.GEN (2): gen W001: pozor\r\nE11 W:\\G\\LIB.ST|[ST:Chyba] LIB.ST (11): Nedovolený symbol\r\n";
        var f = F.Ok() with
        {
            Gate = new() { Ran = true, Decision = "allow", Reason = "ok", Result = gate },
            Compile = new() { Hresult = "0x00000001", Errors = 1 },
            CompilerMessages = new() { Available = true, Raw = raw },
        };
        var list = DiagnosticsParser.FromFacts(f, Same);
        Assert.Equal(2, list.Count);
        Assert.Equal(("hook", "gen", "W001", "pozor", 2), (list[0].Source, list[0].HookId, list[0].Code, list[0].Message, list[0].Line));
        Assert.Equal(("compiler", 11), (list[1].Source, list[1].Line));
    }

    [Fact]
    public void FromFacts_DenyWithoutErrorMessage_AddsBridgeDiagnostic()
    {
        var list = DiagnosticsParser.FromFacts(F.Deny("timeout"), Same);
        Assert.Equal(("bridge", "error", "timeout"), (list.Single().Source, list.Single().Severity, list.Single().Code));
    }

    [Fact]
    public void FromFacts_PostBuildError_AddsBridgeDiagnostic()
    {
        var list = DiagnosticsParser.FromFacts(F.Ok() with { PostBuild = new() { Ran = true, Error = "hostStartFailed" } }, Same);
        Assert.Equal("hostStartFailed", list.Single().Code);
    }
}

public sealed class ManifestTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-manifest-");
    private string Builds => Path.Combine(dir.FullName, "builds");

    public void Dispose()
    {
        try { dir.Delete(true); } catch (IOException) { }
    }

    private BuildFacts Facts(string artifact)
    {
        var fi = new FileInfo(artifact);
        var after = new FileStateFacts { Exists = true, Size = fi.Length, Mtime = ((ulong)fi.LastWriteTimeUtc.ToFileTimeUtc()).ToString(), WriterFree = true };
        var f = F.Ok();
        return f with { Artifact = f.Artifact with { Path = artifact, After = after } };
    }

    private string Artifact(string content = "PRG-DATA")
    {
        var p = Path.Combine(dir.FullName, "K_C1_MIX.prg");
        File.WriteAllText(p, content);
        return p;
    }

    [Fact]
    public void Write_HashMatches_AndShapeIsKap9()
    {
        var a = Artifact();
        var f = Facts(a);
        var m = ManifestWriter.Write(Builds, f, "inst-1", "abc", "2026.1(3)");
        Assert.Equal("ok", m.ArtifactState);
        var expected = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(a)));
        Assert.Equal(expected, m.Sha256);
        var doc = JsonNode.Parse(File.ReadAllText(m.ManifestFile!))!;
        Assert.Equal(1, doc["schemaVersion"]!.GetValue<int>());
        Assert.Equal(f.BuildId, doc["buildId"]!.GetValue<string>());
        Assert.Equal("succeeded", doc["compilerOutcome"]!.GetValue<string>());
        Assert.Equal("program", doc["artifacts"]![0]!["role"]!.GetValue<string>());
        Assert.Equal(expected, doc["artifacts"]![0]!["sha256"]!.GetValue<string>());
        Assert.Equal(4, doc["project"]!["projectEpoch"]!.GetValue<int>());
        Assert.Empty(Directory.GetFiles(Builds, "*.tmp"));
    }

    [Fact]
    public void Write_NeverOverwritesExisting()
    {
        var a = Artifact();
        var f = Facts(a);
        var m1 = ManifestWriter.Write(Builds, f, "inst-1", "abc", "v");
        var bytes = File.ReadAllBytes(m1.ManifestFile!);
        File.WriteAllText(a, "CHANGED-CONTENT");
        var m2 = ManifestWriter.Write(Builds, Facts(a) with { BuildId = f.BuildId }, "inst-2", "def", "v2");
        Assert.Equal("existing", m2.ArtifactState);
        Assert.Equal(m1.Sha256, m2.Sha256);
        Assert.Equal(bytes, File.ReadAllBytes(m1.ManifestFile!));
    }

    [Fact]
    public void Write_ArtifactChangedSinceFacts_Superseded_NoManifest()
    {
        var a = Artifact();
        var f = Facts(a);
        File.WriteAllText(a, "NEWER-BUILD-OUTPUT");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddSeconds(5));
        var m = ManifestWriter.Write(Builds, f, "i", "s", "v");
        Assert.Equal(("superseded", (string?)null), (m.ArtifactState, m.ManifestFile));
        Assert.False(File.Exists(ManifestWriter.PathFor(Builds, f.BuildId)));
    }

    [Fact]
    public void Write_ArtifactMissing_NoManifest()
    {
        var f = Facts(Artifact());
        File.Delete(f.Artifact.Path);
        Assert.Equal("missing", ManifestWriter.Write(Builds, f, "i", "s", "v").ArtifactState);
    }

    [Fact]
    public void Prune_KeepsNewest()
    {
        Directory.CreateDirectory(Builds);
        for (int i = 0; i < 10; i++)
        {
            var p = Path.Combine(Builds, $"b{i}.json");
            File.WriteAllText(p, "{}");
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(i));
        }
        ManifestWriter.Prune(Builds, 4);
        Assert.Equal(["b6.json", "b7.json", "b8.json", "b9.json"], Directory.GetFiles(Builds).Select(p => Path.GetFileName(p)!).Order().ToArray());
    }

    [Fact]
    public void Report_FailedBuild_HasNoManifest()
    {
        var a = Artifact();
        var f = Facts(a) with { Compile = new() { Hresult = "0x00000001", Errors = 1 } };
        var inst = new InstanceInfo { InstanceId = "i", MosaicSha256 = "s", MosaicVersion = "v" };
        var (report, c) = BuildReport.Create(f, inst, true, Builds);
        Assert.Equal(Outcomes.CompileFailed, c.Outcome);
        Assert.Null(report["manifestFile"]);
        Assert.False(Directory.Exists(Builds) && Directory.GetFiles(Builds).Length > 0);
    }

    [Fact]
    public void Report_Succeeded_WritesManifest_AndShape()
    {
        var f = Facts(Artifact());
        var inst = new InstanceInfo { InstanceId = "i", MosaicSha256 = "s", MosaicVersion = "v" };
        var (report, c) = BuildReport.Create(f, inst, true, Builds);
        Assert.Equal(Outcomes.Succeeded, c.Outcome);
        foreach (var k in new[] { "buildId", "operationId", "origin", "mode", "outcome", "reason", "compilerOutcome", "project", "diagnostics", "artifact", "manifestFile", "hooks", "durationMs" })
            Assert.True(report.ContainsKey(k), k);
        Assert.Equal(1250, report["durationMs"]!.GetValue<long>());
        Assert.True(File.Exists(report["manifestFile"]!.GetValue<string>()));
    }

    [Fact]
    public void Report_CodeBytes_FromBridgeFacts_InReportAndManifest()
    {
        var node = JsonSerializer.SerializeToNode(Facts(Artifact()), MosaicJson.Options)!.AsObject();
        node["codeBytes"] = 80250;   // as Bridge 0.6.6 writes it
        node["mode"] = "full";       // build --all (Bridge 0.6.7)
        var f = BuildFacts.Parse(node.ToJsonString());
        Assert.Equal(80250, f.CodeBytes);
        var inst = new InstanceInfo { InstanceId = "i", MosaicSha256 = "s", MosaicVersion = "v" };
        var (report, _) = BuildReport.Create(f, inst, true, Builds);
        Assert.Equal(80250, report["codeBytes"]!.GetValue<long>());
        var manifest = JsonNode.Parse(File.ReadAllText(report["manifestFile"]!.GetValue<string>()))!;
        Assert.Equal(80250, manifest["artifacts"]![0]!["codeBytes"]!.GetValue<long>());
        Assert.Equal("full", manifest["mode"]!.GetValue<string>());

        var (without, _) = BuildReport.Create(Facts(Artifact()), inst, true, Builds);   // older Bridge or no result shown
        Assert.True(without.ContainsKey("codeBytes"));
        Assert.Null(without["codeBytes"]);
        Assert.Null(JsonNode.Parse(File.ReadAllText(without["manifestFile"]!.GetValue<string>()))!["artifacts"]![0]!["codeBytes"]);
    }
}

/// <summary>Line framing of the client (4.3): one JSON-RPC message per line, LF terminated; responses may arrive in pieces.</summary>
[Collection("pipes")]
public sealed class FramingTests
{
    private static string StartTime() =>
        System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    private static string Hello(JsonElement id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0", id,
        result = new { instanceId = "t", pid = Environment.ProcessId, processStartTime = StartTime(), sessionId = 1, mosaicPath = "x", mosaicVersion = "2026.1(3)",
                       mosaicSha256 = "s", qualified = true, bridgeVersion = "0.2.0", protocolVersion = 1, codePage = 1250, capabilities = new[] { "project" } },
    });

    /// <summary>Fake Bridge: records each received line and answers through <paramref name="respond"/>.</summary>
    private static NamedPipeServerStream Pipe(string name) =>
        new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

    private static async Task<List<string>> Serve(NamedPipeServerStream s, Func<JsonElement, string, string> respond, Func<Stream, string, Task> write, int requests)
    {
        var lines = new List<string>();
        await using var _ = s;
        await s.WaitForConnectionAsync();
        var buf = new List<byte>();
        var one = new byte[4096];
        while (lines.Count < requests)
        {
            int n = await s.ReadAsync(one);
            if (n == 0) break;
            buf.AddRange(one.AsSpan(0, n).ToArray());
            int nl;
            while ((nl = buf.IndexOf((byte)'\n')) >= 0)
            {
                var line = Encoding.UTF8.GetString(buf.GetRange(0, nl).ToArray());
                buf.RemoveRange(0, nl + 1);
                lines.Add(line);
                using var doc = JsonDocument.Parse(line);
                var id = doc.RootElement.GetProperty("id").Clone();
                var method = doc.RootElement.GetProperty("method").GetString()!;
                await write(s, (method == "hello" ? Hello(id) : respond(id, method)) + "\n");
            }
        }
        return lines;
    }

    private static string Status(JsonElement id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0", id, result = new { state = "idle", modal = false, interaction = (object?)null, project = (object?)null, activeOperationId = (string?)null, activeBuildId = "ěščřžýáíé" },
    });

    [Fact]
    public async Task Requests_AreSingleLines_ResponsesInBytePieces_AreReassembled()
    {
        var name = TestPipes.NewName();
        var pipe = Pipe(name);
        var server = Task.Run(() => Serve(pipe, (id, m) => Status(id), async (s, text) =>
        {
            // byte-by-byte writes split the UTF-8 sequences of the Czech characters too
            foreach (var b in Encoding.UTF8.GetBytes(text)) { await s.WriteAsync(new[] { b }); await s.FlushAsync(); }
        }, 3));
        await using (var c = await MosaicConnection.OpenAsync(name, "test", "1", 5000))
        {
            Assert.Equal(Environment.ProcessId, c.Instance!.Pid);
            for (int i = 0; i < 2; i++) Assert.Equal("ěščřžýáíé", (await c.StatusAsync()).ActiveBuildId);
        }
        var lines = await server.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => { Assert.DoesNotContain('\r', l); Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(l).RootElement.ValueKind); });
        Assert.Contains("\"method\":\"instance.status\"", lines[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerThatNeverAnswers_CallEnds(bool cancelledByCaller)
    {
        var name = TestPipes.NewName();
        await using var pipe = Pipe(name);
        var server = Task.Run(async () =>
        {
            await pipe.WaitForConnectionAsync();
            using var r = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            while (await r.ReadLineAsync() is { } line)      // reads every request, answers only hello
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.GetProperty("method").GetString() == "hello")
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(Hello(doc.RootElement.GetProperty("id")) + "\n"));
            }
        });
        await using (var c = await MosaicConnection.OpenAsync(name, "test", "1", 5000))
        {
            using var caller = new CancellationTokenSource();
            var call = c.CallAsync<JsonElement>("instance.status", new { }, caller.Token, TimeSpan.FromSeconds(cancelledByCaller ? 60 : 0.3));
            if (cancelledByCaller)
            {
                caller.CancelAfter(300);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
            }
            else
                Assert.Equal(ErrorCodes.Timeout, (await Assert.ThrowsAsync<MosaicException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)))).Code);
        }
        await server.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task BridgeError_BecomesMosaicException_WithReason()
    {
        var name = TestPipes.NewName();
        var pipe = Pipe(name);
        var server = Task.Run(() => Serve(pipe, (id, m) => JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id, error = new { code = 1001, message = "Busy", data = new { name = "Busy", reason = "buildRunning" } },
        }), async (s, text) => { await s.WriteAsync(Encoding.UTF8.GetBytes(text)); await s.FlushAsync(); }, 2));
        await using (var c = await MosaicConnection.OpenAsync(name, "test", "1", 5000))
        {
            var e = await Assert.ThrowsAsync<MosaicException>(() => c.BuildStartAsync(@"W:\g.mpr", "P", null));
            Assert.Equal((ErrorCodes.Busy, "buildRunning"), (e.Code, e.Reason));
            Assert.Equal(10, ClientCommands.ExitForError(e.Code));
        }
        await server.WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task HelloWithForeignPid_IsRejected()
    {
        var name = TestPipes.NewName();
        var s = Pipe(name);
        var server = Task.Run(async () =>
        {
            await using var _ = s;
            await s.WaitForConnectionAsync();
            using var r = new StreamReader(s, leaveOpen: true);
            var line = await r.ReadLineAsync();
            var id = JsonDocument.Parse(line!).RootElement.GetProperty("id").Clone();
            var fake = Hello(id).Replace($"\"pid\":{Environment.ProcessId}", "\"pid\":4");
            await s.WriteAsync(Encoding.UTF8.GetBytes(fake + "\n"));
            await s.FlushAsync();
            try { await r.ReadLineAsync(); } catch (IOException) { }
        });
        var e = await Assert.ThrowsAsync<MosaicException>(() => MosaicConnection.OpenAsync(name, "test", "1", 5000));
        Assert.Equal(ErrorCodes.ConnectionFailed, e.Code);
        await server.WaitAsync(TimeSpan.FromSeconds(20));
    }
}

public class CliTests
{
    [Theory]
    [InlineData("300s", 300_000)]
    [InlineData("5m", 300_000)]
    [InlineData("1500ms", 1500)]
    [InlineData("90", 90_000)]
    public void ParseDuration(string s, double ms) => Assert.Equal(ms, ClientCommands.ParseDuration(s).TotalMilliseconds);

    [Theory]
    [InlineData("succeeded", 0)]
    [InlineData("compileFailed", 4)]
    [InlineData("rejected", 5)]
    [InlineData("integrationFailed", 6)]
    [InlineData("cancelled", 8)]
    [InlineData("unknown", 9)]
    public void ExitForOutcome(string outcome, int exit) => Assert.Equal(exit, ClientCommands.ExitForOutcome(outcome));

    [Theory]
    [InlineData(ErrorCodes.InstanceAmbiguous, 2)]
    [InlineData(ErrorCodes.InvalidParams, 2)]
    [InlineData(ErrorCodes.InstanceNotFound, 3)]
    [InlineData(ErrorCodes.Unsupported, 3)]
    [InlineData(ErrorCodes.ProtocolMismatch, 3)]
    [InlineData(ErrorCodes.ConnectionFailed, 3)]
    [InlineData(ErrorCodes.Busy, 10)]
    [InlineData(ErrorCodes.InteractionRequired, 10)]
    [InlineData(ErrorCodes.GroupOpen, 10)]
    [InlineData(ErrorCodes.StaleProject, 10)]
    [InlineData(ErrorCodes.NoProject, 10)]
    [InlineData(ErrorCodes.PermissionDenied, 11)]
    public void ExitForError(int code, int exit) => Assert.Equal(exit, ClientCommands.ExitForError(code));

    [Fact]
    public void Selection_NoSelector_TwoInstances_Ambiguous_OneInstance_Automatic()
    {
        DiscoveredInstance I(int pid, string group) => new($"p{pid}", new InstanceInfo { InstanceId = $"i{pid}", Pid = pid },
            new InstanceStatus { Project = new ProjectInfo { GroupPath = group, ProjectName = "P" } });
        var a = I(10, @"W:\a\K_group.mpr");
        var b = I(20, @"W:\b\K_group.mpr");
        Assert.Equal(10, InstanceDiscovery.Select([a], new()).Info.Pid);
        Assert.Equal(ErrorCodes.InstanceAmbiguous, Assert.Throws<MosaicException>(() => InstanceDiscovery.Select([a, b], new())).Code);
        Assert.Equal(20, InstanceDiscovery.Select([a, b], new(GroupPath: @"w:\B\k_group.MPR")).Info.Pid);
        Assert.Equal(10, InstanceDiscovery.Select([a, b], new(Pid: 10)).Info.Pid);
        Assert.Equal(20, InstanceDiscovery.Select([a, b], new(InstanceId: "i20")).Info.Pid);
        Assert.Equal(ErrorCodes.InstanceNotFound, Assert.Throws<MosaicException>(() => InstanceDiscovery.Select([a, b], new(Pid: 30))).Code);
        Assert.Equal(ErrorCodes.InstanceNotFound, Assert.Throws<MosaicException>(() => InstanceDiscovery.Select([], new())).Code);
    }
}

/// <summary>Host phase afterBuild (8.4, ch. 9) with the test hook m1tool.exe.</summary>
public sealed class AfterBuildHostTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ma-after-");
    private readonly AppPaths paths;
    private readonly string group, groupDir, projectDir, work, artifact;
    private static readonly string Tool = FindTool();

    public AfterBuildHostTests()
    {
        paths = new AppPaths(Path.Combine(root.FullName, "appdata"));
        group = Path.Combine(root.FullName, "K_group.mpr");
        File.WriteAllText(group, "[group]");
        groupDir = Path.Combine(root.FullName, "K_group");
        projectDir = Path.Combine(groupDir, "K_C1_MIX");
        Directory.CreateDirectory(projectDir);
        work = Path.Combine(root.FullName, "tmp");
        Directory.CreateDirectory(work);
        artifact = Path.Combine(projectDir, "K_C1_MIX.prg");
        File.WriteAllText(artifact, "PRG");
        File.WriteAllText(Path.Combine(groupDir, "t.tpl"), "tpl");
    }

    public void Dispose()
    {
        try { root.Delete(true); } catch (IOException) { }
    }

    private static string FindTool()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "testing", "m1tool"))) d = d.Parent;
        return d is null ? "" : Path.Combine(d.FullName, "testing", "m1tool", "out", "m1tool.exe");
    }

    private void Config(string json)
    {
        var path = Path.Combine(root.FullName, "takt.automation.json");
        File.WriteAllText(path, json.Replace("$TOOL", Tool.Replace("\\", "\\\\")));
        HookRoots.Edit(paths.SettingsFile, root.FullName, add: true);
    }

    private BuildFacts Facts(string origin = "api")
    {
        var fi = new FileInfo(artifact);
        var f = F.Ok(origin);
        return f with
        {
            Phase = "postBuild",
            Project = f.Project with { GroupPath = group, GroupDir = groupDir, ProjectDir = projectDir },
            Artifact = f.Artifact with { Path = artifact, After = F.After with { Size = fi.Length, Mtime = ((ulong)fi.LastWriteTimeUtc.ToFileTimeUtc()).ToString() } },
        };
    }

    private HostResult Run(BuildFacts f) => new HookHost(paths).AfterBuild(new HostRequest
    {
        Phase = "afterBuild", BuildId = f.BuildId, Origin = f.Origin, InstanceId = "inst", GroupPath = group, GroupDir = groupDir,
        ProjectName = "K_C1_MIX", ProjectDir = projectDir, DeadlineMs = 300000, ResultFile = Path.Combine(work, "afterBuild-result.json"),
        FactsJson = MosaicJson.ToNode(f)!.ToJsonString(),
    });

    [Fact]
    public void Succeeded_WritesManifest_RunsHookWithManifestFile()
    {
        Config("""{"schemaVersion":1,"hooks":{"afterSuccessfulBuild":[{"id":"consume","run":"$TOOL","args":["gen","--input","${manifestFile}","--template","t.tpl","--output","${groupDir}\\out-${buildId}.txt"]}]}}""");
        var f = Facts();
        var r = Run(f);
        Assert.Equal(("ok", "succeeded", "ok"), (r.PhaseOutcome, r.CompilerOutcome, r.ArtifactState));
        Assert.Equal(ManifestWriter.PathFor(paths.BuildsDir, f.BuildId), r.ManifestFile);
        Assert.True(File.Exists(Path.Combine(groupDir, $"out-{f.BuildId}.txt")));
        Assert.Equal("ok", r.Hooks.Single().Outcome);
        var json = r.ToJson();
        Assert.Equal("afterBuild", json["phase"]!.GetValue<string>());
        Assert.Equal("allow", json["decision"]!.GetValue<string>());
    }

    [Fact]
    public void CompileFailed_NoManifest_NoHooks()
    {
        Config("""{"schemaVersion":1,"hooks":{"afterSuccessfulBuild":[{"id":"x","run":"$TOOL","args":["exit","0"]}]}}""");
        var f = Facts() with { Compile = new() { Hresult = "0x00000001", Errors = 1 } };
        var r = Run(f);
        Assert.Equal(("skipped", "compileFailed", (string?)null), (r.PhaseOutcome, r.CompilerOutcome, r.ManifestFile));
        Assert.Empty(r.Hooks);
        Assert.False(Directory.Exists(paths.BuildsDir) && Directory.GetFiles(paths.BuildsDir).Length > 0);
    }

    [Fact]
    public void HookFails_OnFailureFail_PhaseFailed_ClassifiesIntegrationFailed()
    {
        Config("""{"schemaVersion":1,"hooks":{"afterSuccessfulBuild":[{"id":"bad","run":"$TOOL","args":["exit","3"]}]}}""");
        var f = Facts();
        var r = Run(f);
        Assert.Equal("failed", r.PhaseOutcome);
        Assert.NotNull(r.ManifestFile);
        var done = f with { Phase = "done", PostBuild = new() { Ran = true, HostExitCode = 0, Result = F.Json(r.ToJson().ToJsonString()) } };
        var c = BuildClassifier.Classify(done, MosaicProfile.V1);
        Assert.Equal((Outcomes.IntegrationFailed, Outcomes.Succeeded), (c.Outcome, c.CompilerOutcome));
    }

    [Fact]
    public void HookFails_OnFailureWarn_PhaseOk()
    {
        Config("""{"schemaVersion":1,"hooks":{"afterSuccessfulBuild":[{"id":"bad","run":"$TOOL","args":["exit","3"],"onFailure":"warn"}]}}""");
        var r = Run(Facts());
        Assert.Equal("ok", r.PhaseOutcome);
        Assert.Contains(r.Messages, m => m.Severity == "warning");
    }

    [Fact]
    public void GuiBuild_Unqualified_Skipped_NoManifest()
    {
        Config("""{"schemaVersion":1,"hooks":{"afterSuccessfulBuild":[{"id":"x","run":"$TOOL","args":["exit","0"]}]}}""");
        var r = Run(Facts("gui"));
        Assert.Equal(("skipped", "unknown"), (r.PhaseOutcome, r.CompilerOutcome));
        Assert.Empty(r.Hooks);
    }

    [Fact]
    public void NoConfig_ManifestWritten_PhaseSkipped()
    {
        var r = Run(Facts());
        Assert.Equal(("skipped", "ok"), (r.PhaseOutcome, r.ArtifactState));
        Assert.NotNull(r.ManifestFile);
    }

    /// <summary>A taktFrontend hook of the build and its result in the work directory of the build (as beforeCompile left it).</summary>
    private void Frontend(string? afterBuild)
    {
        Config("""{"schemaVersion":1,"hooks":{"beforeCompile":[{"id":"takt","run":"$TOOL","args":["mosaic-frontend","X.taktproj"],"protocol":"taktFrontend"}]}}""");
        var result = afterBuild is null
            ? """{"schemaVersion":1,"sources":["a.takt"]}"""
            : $$"""{"schemaVersion":1,"sources":["a.takt"],"afterBuild":{{afterBuild}}}""";
        File.WriteAllText(Path.Combine(work, "hook-takt-result.json"), result);
    }

    [Fact]
    public void Takt_frontend_verification_fails_the_phase_and_the_build_is_not_deployable()
    {
        Frontend("""["exit","3"]""");
        var f = Facts();
        var r = Run(f);
        Assert.Equal("failed", r.PhaseOutcome);
        var hook = Assert.Single(r.Hooks);
        Assert.Equal(("takt.verify", (int?)3), (hook.Id, hook.ExitCode));
        Assert.Contains(r.Messages, m => m.Severity == "error" && m.Text.Contains("must not be uploaded"));
        var done = f with { Phase = "done", PostBuild = new() { Ran = true, HostExitCode = 0, Result = F.Json(r.ToJson().ToJsonString()) } };
        var c = BuildClassifier.Classify(done, MosaicProfile.V1);
        Assert.Equal((Outcomes.IntegrationFailed, "postBuildFailed"), (c.Outcome, c.Reason));
    }

    [Fact]
    public void Takt_frontend_verification_passes_before_the_hooks_of_the_configuration()
    {
        Frontend("""["exit","0"]""");
        var r = Run(Facts());
        Assert.Equal("ok", r.PhaseOutcome);
        var hook = Assert.Single(r.Hooks);
        Assert.Equal(("takt.verify", (int?)0), (hook.Id, hook.ExitCode));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("[1,2]")]
    [InlineData("\"mosaic-verify\"")]
    public void Takt_frontend_without_a_valid_afterBuild_adds_no_step(string? afterBuild)
    {
        Frontend(afterBuild);
        var r = Run(Facts());
        Assert.Equal("ok", r.PhaseOutcome);
        Assert.Empty(r.Hooks);
    }
}
