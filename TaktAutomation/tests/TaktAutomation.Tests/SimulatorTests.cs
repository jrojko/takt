using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>Symbol file and value decoding.</summary>
public class SymbolMapTests
{
    private const string Sample = "; symbols\r\n" +
        "RL   0   :   3   = UDINT GRETAINCOUNT\t; \r\n" +
        "R   72   : 115   =PRGC1 C1\t; \r\n" +
        "\tRL72\t  >> UDINT  C1~ND~DEPTH\r\n" +
        "\tRL108\t  > UDINT  C1~CYCLES\r\n" +
        "R  120.3         = BOOL GFLAG\t; \r\n" +
        "RF 124   : 131   = LREAL GLREAL\t; \r\n" +
        "R  132   : 147   = UDINT GARR\t; \r\n" +
        "R  150           > SINT GSMALL\r\n" +
        "RW 152   : 153   = WORD GWORD\t; \r\n" +
        // the forms of Mosaic 2026.1(3) (M4, types.map)
        "R   72   \t = SINT TSINT\t\t; \r\n" +
        "RW  99   : 104   = INT TREALARR [3]{0..2}\t; \r\n" +
        "\tRW99\t  > INT TREALARR[0]{0}\r\n" +
        "R   98.0 \t = BOOL TBOOL\t\t; \r\n" +
        "RD  90   :  97   = LREAL TLREAL2\t; \r\n";

    [Fact]
    public void Parse_AllLineForms()
    {
        var m = SymbolMap.Parse(Sample);
        Assert.Equal((0, "UDINT"), (m["gretaincount"].Offset, m["GRETAINCOUNT"].Type));
        Assert.Equal(72, m["C1~ND~DEPTH"].Offset);
        Assert.Equal((108, 4), (SymbolMap.Resolve(m, "c1~cycles").Symbol.Offset, SymbolMap.Resolve(m, "c1~cycles").Size));
        Assert.Equal((124, 8), (SymbolMap.Resolve(m, "GLREAL").Symbol.Offset, SymbolMap.Resolve(m, "GLREAL").Size));
        Assert.Equal(1, SymbolMap.Resolve(m, "GSMALL").Size);
    }

    [Theory]
    [InlineData("GFLAG", ErrorCodes.Unsupported)]     // bit variable
    [InlineData("C1", ErrorCodes.Unsupported)]        // instance
    [InlineData("GARR", ErrorCodes.Unsupported)]      // array: the range is larger than the type
    [InlineData("GWORD", ErrorCodes.Unsupported)]     // type outside V1
    [InlineData("TREALARR", ErrorCodes.Unsupported)]  // array with its dimension after the name
    [InlineData("TREALARR[0]{0}", ErrorCodes.Unsupported)]
    [InlineData("TBOOL", ErrorCodes.Unsupported)]
    [InlineData("NOPE", ErrorCodes.NotFound)]
    public void Resolve_Refusals(string name, int code) =>
        Assert.Equal(code, Assert.Throws<MosaicException>(() => SymbolMap.Resolve(SymbolMap.Parse(Sample), name)).Code);

    [Fact]
    public void DuplicateWithDifferentAddress_IsAmbiguous()
    {
        var m = SymbolMap.Parse("RL 0 : 3 = UDINT X\r\nRL 4 : 7 = UDINT X\r\n");
        Assert.Equal(ErrorCodes.Unsupported, Assert.Throws<MosaicException>(() => SymbolMap.Resolve(m, "X")).Code);
    }

    [Theory]
    [InlineData("SINT", new byte[] { 0xFB }, "-5")]
    [InlineData("USINT", new byte[] { 0xFB }, "251")]
    [InlineData("INT", new byte[] { 0xD2, 0x04 }, "1234")]
    [InlineData("INT", new byte[] { 0x2E, 0xFB }, "-1234")]
    [InlineData("UINT", new byte[] { 0x2E, 0xFB }, "64302")]
    [InlineData("DINT", new byte[] { 0x15, 0xCD, 0x5B, 0x07 }, "123456789")]
    [InlineData("DINT", new byte[] { 0xEB, 0x32, 0xA4, 0xF8 }, "-123456789")]
    [InlineData("UDINT", new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, "4294967295")]
    [InlineData("REAL", new byte[] { 0x00, 0x00, 0x20, 0xC0 }, "-2.5")]
    [InlineData("LREAL", new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xF8, 0x3F }, "1.5")]
    [InlineData("REAL", new byte[] { 0x00, 0x00, 0xC0, 0x7F }, "\"NaN\"")]
    public void Decode_LittleEndian(string type, byte[] bytes, string json) =>
        Assert.Equal(json, SymbolMap.Decode(type, bytes).ToJsonString());
}

internal sealed class FakePlc : IPlcRunner
{
    public Func<IReadOnlyList<string>, PlcCall> Respond = _ => new PlcCall(0, "", "", 1);
    public readonly List<string> Calls = [];
    public PlcCall Run(IReadOnlyList<string> command, TimeSpan timeout)
    {
        lock (Calls) Calls.Add(string.Join(' ', command));
        return Respond(command);
    }

    public static PlcCall Ident(string id = "Sim   K") => new(0, JsonSerializer.Serialize(new { id_string = id, encrypted = false }), "", 1);
    public static readonly PlcCall Reset = new(1, "", "Error: ... (os error 10054)", 1);
}

/// <summary>IDENT, registers, port owner and the fixed target (12.3.2, 12.3.7).</summary>
public class SimulatorProbeTests
{
    [Theory]
    [InlineData(160, true)]
    [InlineData(162, true)]
    [InlineData(163, false)]
    [InlineData(168, false)]
    [InlineData(96, false)]
    [InlineData(null, false)]
    public void StatusVerification_OnlyIgnoresTheReservedBit(int? word, bool running) =>
        Assert.Equal(running, SimulatorProbe.MatchesStatusWord(word, SimulatorConstants.SwRun));

    [Fact]
    public void Target_IsAlwaysLoopback() =>
        Assert.Equal(["--json", "local", "--timeout", "2", "127.0.0.1:61682", "ident"], PlcExe.Arguments(["ident"]));

    [Fact]
    public void Ident_Simulator() => Assert.Equal("Sim   K", SimulatorProbe.Ident(new FakePlc { Respond = _ => FakePlc.Ident() }));

    [Theory]
    [InlineData("CPM-2B")]
    [InlineData("Sim K")]
    [InlineData("Sim   K ")]
    public void Ident_Other_NotVerified(string id)
    {
        var e = Assert.Throws<MosaicException>(() => SimulatorProbe.Ident(new FakePlc { Respond = _ => FakePlc.Ident(id) }));
        Assert.Equal((ErrorCodes.PermissionDenied, "simulatorNotVerified"), (e.Code, e.Reason));
    }

    [Fact]
    public void Ident_ConnectionReset_IsOff()
    {
        var e = Assert.Throws<MosaicException>(() => SimulatorProbe.Ident(new FakePlc { Respond = _ => FakePlc.Reset }));
        Assert.Equal((ErrorCodes.PermissionDenied, "simulatorOff"), (e.Code, e.Reason));
    }

    [Fact]
    public void Ident_OtherFailure_NotVerified()
    {
        var e = Assert.Throws<MosaicException>(() => SimulatorProbe.Ident(new FakePlc { Respond = _ => new PlcCall(1, "", "boom", 1) }));
        Assert.Equal("simulatorNotVerified", e.Reason);
    }

    [Fact]
    public void ReadRegisters_HexBytes_AndWrongLengthFails()
    {
        var plc = new FakePlc { Respond = _ => new PlcCall(0, "[\"67\",\"2B\",\"00\",\"00\"]", "", 1) };
        Assert.Equal(new byte[] { 0x67, 0x2B, 0, 0 }, SimulatorProbe.ReadRegisters(plc, 68, 4));
        Assert.Equal("readn R 68 4", plc.Calls.Single());
        Assert.Throws<MosaicException>(() => SimulatorProbe.ReadRegisters(plc, 68, 8));
    }

    [Fact]
    public void PortOwner_OnlyTheInstance()
    {
        SimulatorProbe.RequirePortOwner([42], 42);
        Assert.Equal("simulatorOff", Assert.Throws<MosaicException>(() => SimulatorProbe.RequirePortOwner([], 42)).Reason);
        Assert.Equal("simulatorNotVerified", Assert.Throws<MosaicException>(() => SimulatorProbe.RequirePortOwner([42, 43], 42)).Reason);
    }

    [Fact]
    public void UdpOwners_FindsOwnSocket()
    {
        using var s = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        int port = ((System.Net.IPEndPoint)s.Client.LocalEndPoint!).Port;
        Assert.Equal([Environment.ProcessId], UdpPorts.Owners(port));
    }
}

/// <summary>Manifest: the symbols artifact of M4 (ch. 9).</summary>
public sealed class SymbolManifestTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-sym-");
    public void Dispose() { try { dir.Delete(true); } catch (IOException) { } }

    private BuildFacts Facts(DateTime prgTime, DateTime? mapTime)
    {
        var projectDir = Path.Combine(dir.FullName, "P");
        Directory.CreateDirectory(Path.Combine(projectDir, "Sysgen"));
        var prg = Path.Combine(projectDir, "P.prg");
        File.WriteAllBytes(prg, [1, 2, 3]);
        File.SetLastWriteTimeUtc(prg, prgTime);
        if (mapTime is { } t)
        {
            var map = Path.Combine(projectDir, "Sysgen", "P.map");
            File.WriteAllText(map, "RL 0 : 3 = UDINT X\r\n");
            File.SetLastWriteTimeUtc(map, t);
        }
        var after = new FileStateFacts { Exists = true, Size = 3, Mtime = ((ulong)File.GetLastWriteTimeUtc(prg).ToFileTimeUtc()).ToString(), WriterFree = true };
        var f = F.Ok();
        return f with { Project = f.Project with { ProjectDir = projectDir, ProjectName = "P" }, Artifact = f.Artifact with { Path = prg, After = after } };
    }

    private JsonObject Write(BuildFacts f)
    {
        var builds = Path.Combine(dir.FullName, "builds");
        Assert.Equal("ok", ManifestWriter.Write(builds, f, "i", "s", "v").ArtifactState);
        return ManifestWriter.TryRead(builds, f.BuildId)!;
    }

    [Fact]
    public void Map_OfTheSameBuild_IsIncluded()
    {
        var now = DateTime.UtcNow;
        var m = Write(Facts(now, now.AddMilliseconds(-200)));
        var sym = ManifestWriter.Artifact(m, "symbols")!;
        Assert.EndsWith(@"Sysgen\P.map", sym["path"]!.GetValue<string>());
        Assert.Equal(64, sym["sha256"]!.GetValue<string>().Length);
        Assert.Equal("program", m["artifacts"]![0]!["role"]!.GetValue<string>());
    }

    [Fact]
    public void Map_NewerThanProgram_OrMissing_IsLeftOut()
    {
        var now = DateTime.UtcNow;
        Assert.Null(ManifestWriter.Artifact(Write(Facts(now.AddSeconds(-10), now)), "symbols"));
        File.Delete(Path.Combine(dir.FullName, "P", "Sysgen", "P.map"));
        Assert.Null(ManifestWriter.Artifact(Write(Facts(now, null) with { BuildId = "b-nomap" }), "symbols"));
    }
}

/// <summary>CLI/MCP flows against a fake Bridge: what is sent, how often, and the exit codes (12.3).</summary>
[Collection("pipes")]
public sealed class SimulatorFlowTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-sim-");
    private readonly AppPaths paths;
    private readonly FakePlc plc = new();
    private readonly Func<InstanceInfo, IPlcRunner> savedPlc = ClientOperations.PlcFactory;
    private readonly Func<List<int>> savedOwners = ClientOperations.SimulatorPortOwners;
    private readonly string group, projectDir, prg, map;
    private BuildFacts facts;
    private string opState = "completed", opResult = "ok";
    private ErrorInfo? opError;
    private string programState = "new";
    private int plcConnection = 3, buildsSinceDeploy;
    private string lastBuildId;
    private bool loaded;
    private string? activeOperation;
    private object? onlineChange;
    private object? nameCheck;
    private int askrst = 1, genrst = 2;
    private bool halted, haltWorks = true, startWorks = true;
    private string? restartApplied = "cold";
    private string[] capabilities = ["project", "build", "simulator", "simulator.deployMethod"];

    public SimulatorFlowTests()
    {
        paths = new AppPaths(Path.Combine(dir.FullName, "app"));
        Directory.CreateDirectory(paths.BaseDir);
        group = Path.Combine(dir.FullName, "K_group.mpr");
        projectDir = Path.Combine(dir.FullName, "K_group", "K_C1_MIX");
        Directory.CreateDirectory(Path.Combine(projectDir, "Sysgen"));
        prg = Path.Combine(projectDir, "K_C1_MIX.prg");
        map = Path.Combine(projectDir, "Sysgen", "K_C1_MIX.map");
        File.WriteAllText(map, "RL 68 : 71 = UDINT GMARKER\r\n");
        File.SetLastWriteTimeUtc(map, DateTime.UtcNow.AddSeconds(-5));
        File.WriteAllBytes(prg, [1, 2, 3, 4]);
        var after = new FileStateFacts { Exists = true, Size = 4, Mtime = ((ulong)File.GetLastWriteTimeUtc(prg).ToFileTimeUtc()).ToString(), WriterFree = true };
        var f = F.Ok();
        facts = f with
        {
            BuildId = "b-sim", Project = f.Project with { GroupPath = group, GroupDir = group[..^4], ProjectDir = projectDir },
            Artifact = new() { Path = prg, Before = F.Before, After = after, Attempts = 1 },
        };
        lastBuildId = facts.BuildId;
        plc.Respond = c => c[0] switch
        {
            "ident" => FakePlc.Ident(),
            "getsw" => new PlcCall(0, halted ? "96" : "160", "", 1),
            "readn" => new PlcCall(0, "[\"67\",\"2B\",\"00\",\"00\"]", "", 1),
            _ => new PlcCall(1, "", "unexpected", 1),
        };
        ClientOperations.PlcFactory = _ => plc;
        ClientOperations.SimulatorPortOwners = () => [Environment.ProcessId];
    }

    public void Dispose()
    {
        ClientOperations.PlcFactory = savedPlc;
        ClientOperations.SimulatorPortOwners = savedOwners;
        try { dir.Delete(true); } catch (IOException) { }
    }

    private object Status() => new
    {
        state = activeOperation is null ? "idle" : "busy", modal = false, interaction = (object?)null, activeOperationId = activeOperation, activeBuildId = (string?)null,
        project = new { groupPath = group, groupDir = group[..^4], projectName = "K_C1_MIX", projectDir, projectFile = projectDir + @"\K_C1_MIX.mpc", projectEpoch = 4, conflict = false },
    };

    private object SimStatus() => new
    {
        communication = "on", connectionStatus = 1, run = true, statusAt = "2026-11-26T10:00:00.000Z",
        plcFile = new { connection = plcConnection, mosaicplc = 1, askrst, genrst, onlinechngs = 1 }, portOwners = new[] { Environment.ProcessId },
        simulatorVerified = true,
        lastDeploy = loaded ? new { buildId = "b-sim", operationId = "op-sim", restart = "cold", completedAt = "x" } : null,
        buildsSinceDeploy,
    };

    private object Operation(string kind) => new
    {
        operationId = "op-sim", kind, state = opState, result = opState == "completed" ? opResult : null, error = opError,
        buildId = (string?)"b-sim", acceptedAt = "2026-11-26T10:00:00.000Z", interaction = (object?)null,
        simulator = new { phase = opState == "completed" ? "completed" : "confirming", restart = "cold", restartApplied, programState, onlineChange, nameCheck },
    };

    /// <summary>simulator.halt and simulator.run change the state that getsw reports.</summary>
    private object Accept(string method)
    {
        if (method == "simulator.halt" && haltWorks) halted = true;
        if (method is "simulator.run" or "simulator.deploy" && startWorks) halted = false;
        return new { operationId = "op-sim" };
    }

    private static string[] Mutations(SimFake f) { lock (f.Methods) return f.Methods.Where(m => m is "simulator.halt" or "simulator.run" or "simulator.deploy").ToArray(); }
    private (int Exit, JsonObject Result, string? Error) RunRestart(string restart, bool noWait = false) =>
        Run(o => o.SimulatorRunOp(Sel, restart, noWait, TimeSpan.FromSeconds(20)));

    private SimFake Fake(string kind = "simulator.deploy") => new(() => capabilities, (method, prms) => method switch
    {
        "instance.status" => Status(),
        "simulator.status" => SimStatus(),
        "build.get" => prms.GetProperty("buildId").GetString() == facts.BuildId ? MosaicJson.ToNode(facts)! : new SimFake.Error(1003, "NotFound"),
        "build.list" => new[] { MosaicJson.ToNode(facts with { BuildId = lastBuildId })! },
        "simulator.deploy" or "simulator.run" or "simulator.halt" or "simulator.connect" => Accept(method),
        "build.start" => new { operationId = "op-build", buildId = "b-new" },
        "operation.get" => Operation(kind),
        "operation.cancel" => new { effect = "none" },
        _ => new SimFake.Error(-32601, "MethodNotFound"),
    });

    private (int Exit, JsonObject Result, string? Error) Run(Func<ClientOperations, int> op)
    {
        var result = new JsonObject();
        var ops = new ClientOperations(paths, result, _ => { }, null, () => CancellationToken.None);
        try { return (op(ops), result, null); }
        catch (Exception e)
        {
            var (code, _, message) = ErrorReport.Describe(e, false);
            return (code, result, message);
        }
    }

    private static InstanceSelector Sel => new();
    private (int, JsonObject, string?) Deploy(string id = "b-sim", double timeout = 20) =>
        Run(o => o.SimulatorDeployOp(Sel, id, "cold", run: true, "standard", null, noWait: false, TimeSpan.FromSeconds(timeout)));

    private static int Sent(SimFake f, string method) { lock (f.Methods) return f.Methods.Count(m => m == method); }

    [Fact]
    public async Task Deploy_Success_SentOnce_WithArtifact_AndStatusWord()
    {
        await using var f = Fake();
        var (exit, result, error) = Deploy();
        Assert.True(exit == 0, error);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
        var p = f.Params.Single(x => x.Method == "simulator.deploy").Params;
        Assert.Equal("cold", p.GetProperty("restart").GetString());
        Assert.Equal(facts.Artifact.After!.Mtime, p.GetProperty("artifact").GetProperty("mtime").GetString());
        Assert.Equal(group, p.GetProperty("expected").GetProperty("groupPath").GetString());
        Assert.Equal(160, result["verification"]!["statusWord"]!.GetValue<int>());
        Assert.Contains("ident", plc.Calls);
    }

    [Theory]
    [InlineData(2, "simulatorNotVerified")]
    [InlineData(4, "simulatorNotVerified")]
    public async Task Deploy_RealConnection_RefusedBeforeSending(int connection, string reason)
    {
        plcConnection = connection;
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, reason), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "simulator.deploy"));
        Assert.Empty(plc.Calls);                       // not even IDENT
    }

    [Fact]
    public async Task Deploy_CommunicationOff_SimulatorOff_NothingSent()
    {
        plc.Respond = _ => FakePlc.Reset;
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "simulatorOff"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "simulator.deploy"));
    }

    [Fact]
    public async Task Deploy_OlderBuild_Stale_NothingSent()
    {
        lastBuildId = "b-newer";
        await using var f = Fake();
        Assert.Equal(10, Deploy().Item1);
        Assert.Equal(0, Sent(f, "simulator.deploy"));
    }

    [Fact]
    public async Task Deploy_FailedBuild_Stale()
    {
        facts = facts with { Compile = new() { Hresult = "0x00000001", Errors = 1 } };
        await using var f = Fake();
        Assert.Equal(10, Deploy().Item1);
        Assert.Equal(0, Sent(f, "simulator.deploy"));
    }

    [Fact]
    public async Task Deploy_ChangedArtifact_SameSizeAndTime_HashMismatch_NothingSent()
    {
        await using var f = Fake();
        Assert.Equal(0, Deploy().Item1);               // writes the manifest
        var time = File.GetLastWriteTimeUtc(prg);
        File.WriteAllBytes(prg, [1, 2, 3, 5]);
        File.SetLastWriteTimeUtc(prg, time);
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "artifactMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    [Fact]
    public async Task Deploy_ClientTimeout_Exit7_SentExactlyOnce_AndOperationStateLater()
    {
        opState = "running";
        await using var f = Fake();
        var (exit, result, error) = Deploy(timeout: 1);
        Assert.Equal(7, exit);
        Assert.Equal("op-sim", result["operationId"]!.GetValue<string>());
        Assert.Contains("simulator status --operation op-sim", error);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
        Assert.Equal(0, Sent(f, "operation.cancel"));  // a client timeout never stops the download

        var running = Run(o => o.SimulatorOperationState(Sel, "op-sim"));
        Assert.Equal(0, running.Exit);
        opState = "completed";
        opResult = "cancelled";
        var done = Run(o => o.SimulatorOperationState(Sel, "op-sim"));
        Assert.Equal(8, done.Exit);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    [Theory]
    [InlineData("cancelled", null, null, 8)]
    [InlineData("failed", 1009, "restartFixedByProject", 11)]
    [InlineData("failed", 1002, null, 10)]
    [InlineData("failed", -32603, "unverified", 9)]
    [InlineData("failed", 1001, "communicationOn", 10)]
    public async Task Deploy_OperationResults_ExitCodes(string opRes, int? code, string? reason, int exit)
    {
        opResult = opRes;
        opError = code is null ? null : new ErrorInfo { Code = code.Value, Name = "x", Message = "m", Reason = reason };
        await using var f = Fake();
        Assert.Equal(exit, Deploy().Item1);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    /// <summary>Z-68: with an unknown program the client claims neither a loaded nor a cancelled program.</summary>
    [Theory]
    [InlineData("cancelled", null, "unknown", 8, true)]
    [InlineData("failed", "unverified", "unknown", 9, true)]
    [InlineData("cancelled", null, "new", 8, false)]          // Cancel on D2 (M4 4.8): unchanged
    [InlineData("failed", "unverified", "new", 9, false)]
    public async Task Deploy_ProgramState_InTheMessage(string opRes, string? reason, string state, int exit, bool unknown)
    {
        opResult = opRes;
        programState = state;
        opError = reason is null ? null : new ErrorInfo { Code = -32603, Name = "x", Message = "Nahrání se nepodařilo ověřit.", Reason = reason };
        await using var f = Fake();
        var (code, result, error) = Deploy();
        Assert.Equal(exit, code);
        Assert.Equal(unknown, error!.Contains("The state of the program in the PLC is unknown, load the build again"));
        if (unknown) Assert.DoesNotContain("was cancelled", error);
        Assert.Equal(state, result["operation"]!["simulator"]!["programState"]!.GetValue<string>());
        Assert.DoesNotContain(plc.Calls, c => c == "getsw");   // a status word would prove nothing
    }

    /// <summary>Z-68: the Bridge keeps no record of a loaded build, so nothing is read from the registers.</summary>
    [Fact]
    public async Task Read_NoRecordOfALoadedBuild_Stale_NothingRead()
    {
        await using var f = Fake();
        var (exit, result, _) = Run(o => o.SimulatorRead(Sel, ["gMarker"]));
        Assert.Equal(10, exit);
        Assert.Null(result["values"]);
        Assert.DoesNotContain(plc.Calls, c => c.StartsWith("readn"));
    }

    private (int Exit, JsonObject Result, string? Error) DeployWith(string? method, string? ifOnlineUnavailable, bool run = true) =>
        Run(o => o.SimulatorDeployOp(Sel, "b-sim", "cold", run, method, ifOnlineUnavailable, noWait: false, TimeSpan.FromSeconds(20)));

    /// <summary>Z-70: method has no default, ifOnlineUnavailable belongs to "online" only, run=false to "standard" only.</summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("auto", null, true)]
    [InlineData("Standard", null, true)]
    [InlineData("standard", "fail", true)]
    [InlineData("online", null, true)]
    [InlineData("online", "force", true)]
    [InlineData("online", "fail", false)]
    [InlineData("online", "standard", false)]
    public async Task Deploy_InvalidMethodParameters_Exit2_NothingSent(string? method, string? unavailable, bool run)
    {
        await using var f = Fake();
        Assert.Equal(2, DeployWith(method, unavailable, run).Exit);
        lock (f.Methods) Assert.Empty(f.Methods);
        Assert.Empty(plc.Calls);
    }

    [Theory]
    [InlineData("standard", null)]
    [InlineData("online", "fail")]
    [InlineData("online", "standard")]
    public async Task Deploy_MethodParameters_AreSent(string method, string? unavailable)
    {
        await using var f = Fake();
        var (exit, _, error) = DeployWith(method, unavailable);
        Assert.True(exit == 0, error);
        var p = f.Params.Single(x => x.Method == "simulator.deploy").Params;
        Assert.Equal(method, p.GetProperty("method").GetString());
        Assert.Equal(unavailable, p.TryGetProperty("ifOnlineUnavailable", out var u) ? u.GetString() : null);
    }

    /// <summary>An older Bridge would ignore "method" and could answer "online" with a standard send: nothing is sent.</summary>
    [Fact]
    public async Task Deploy_BridgeWithoutTheCapability_Unsupported_NothingSent()
    {
        capabilities = ["project", "build", "simulator"];
        await using var f = Fake();
        var (exit, _, error) = DeployWith("online", "fail");
        Assert.Equal(3, exit);
        Assert.Contains("does not know the parameter method", error);
        Assert.Equal(0, Sent(f, "simulator.deploy"));
        Assert.Empty(plc.Calls);
    }

    private int BuildFor(string expectedGroup, string expectedName, params string[] other)
    {
        var args = new Args(["build", "for", expectedGroup, expectedName, "--timeout", "5s", .. other]);
        return new ClientCommands(paths, new Output("build", true), args).Build(args.Positional[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildFor_ChangedGroupOrProject_DoesNotStart(bool otherGroup)
    {
        await using var f = Fake();
        var error = Assert.Throws<MosaicException>(() =>
            BuildFor(otherGroup ? group + ".other" : group, otherGroup ? "K_C1_MIX" : "Other", "--no-wait"));
        Assert.Equal(ErrorCodes.StaleProject, error.Code);
        Assert.Equal(0, Sent(f, "build.start"));
    }

    [Fact]
    public async Task BuildFor_SendsVerifiedTargetAndChangedFiles()
    {
        capabilities = ["project", "build", "build.checkedReload"];
        await using var f = Fake();
        var file = Path.Combine(projectDir, "my source.st");
        Assert.Equal(0, BuildFor(group.ToUpperInvariant(), "k_c1_mix", "--changed", file, "--no-wait"));
        var p = f.Params.Single(x => x.Method == "build.start").Params;
        Assert.Equal(group, p.GetProperty("expected").GetProperty("groupPath").GetString());
        Assert.Equal("K_C1_MIX", p.GetProperty("expected").GetProperty("projectName").GetString());
        Assert.Equal(file, p.GetProperty("changedFiles")[0].GetString());
    }

    [Fact]
    public async Task BuildFor_OldBridge_RefusesOnlyWhenReloadNeeded()
    {
        await using var f = Fake();
        var error = Assert.Throws<MosaicException>(() => BuildFor(group, "K_C1_MIX", "--changed", "a.st", "--no-wait"));
        Assert.Equal(ErrorCodes.Unsupported, error.Code);
        Assert.Equal(0, Sent(f, "build.start"));
        Assert.Equal(0, BuildFor(group, "K_C1_MIX", "--no-wait"));
        Assert.Equal(1, Sent(f, "build.start"));
    }

    [Fact]
    public async Task BuildFor_ReloadFailure_ReportsPathWithoutFetchingOrRetryingBuild()
    {
        capabilities = ["project", "build", "build.checkedReload"];
        var file = Path.Combine(projectDir, "missing.st");
        opResult = "failed";
        opError = new ErrorInfo { Code = ErrorCodes.InternalError, Name = "InternalError", Message = $"Soubory nelze přenačíst: {file} (0x80070002)", Reason = "editorReloadFailed" };
        await using var f = Fake("build");
        var error = Assert.Throws<MosaicException>(() => BuildFor(group, "K_C1_MIX", "--changed", file));
        Assert.Equal("editorReloadFailed", error.Reason);
        Assert.Contains(file, error.Message);
        Assert.Equal(1, Sent(f, "build.start"));
        Assert.Equal(0, Sent(f, "build.get"));
    }

    /// <summary>build --all: "Přeložit vše" goes to the Bridge as mode "full"; the standard build sends no mode (older Bridges).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Build_All_SendsModeFull_OnlyWhenAsked(bool all)
    {
        capabilities = ["project", "build", "build.full", "simulator"];
        await using var f = Fake();
        var (exit, result, error) = Run(o => o.Build(Sel, [], noWait: true, TimeSpan.FromSeconds(20), full: all));
        Assert.True(exit == 0, error);
        Assert.Equal("b-new", result["buildId"]!.GetValue<string>());
        var p = f.Params.Single(x => x.Method == "build.start").Params;
        Assert.Equal(all ? "full" : null, p.TryGetProperty("mode", out var m) ? m.GetString() : null);
        Assert.Equal(group, p.GetProperty("expected").GetProperty("groupPath").GetString());
    }

    /// <summary>An older Bridge ignores mode: build --all must not end as a standard build, nothing is sent.</summary>
    [Fact]
    public async Task Build_All_BridgeWithoutTheCapability_Unsupported_NothingSent()
    {
        capabilities = ["project", "build", "simulator"];
        await using var f = Fake();
        var (exit, _, error) = Run(o => o.Build(Sel, [], noWait: true, TimeSpan.FromSeconds(20), full: true));
        Assert.Equal(3, exit);
        Assert.Contains("Build all", error);
        Assert.Equal(0, Sent(f, "build.start"));
    }

    /// <summary>Z-72: OnlineChangeUnavailable carries the reasons, is never retried and never followed by a standard send.</summary>
    [Fact]
    public async Task Deploy_OnlineChangeUnavailable_Exit10_WithReasons_SentOnce()
    {
        opResult = "failed";
        programState = "old";
        opError = new ErrorInfo { Code = 1011, Name = "OnlineChangeUnavailable", Message = "Online změnu nelze provést.", Reasons = ["plcMapMismatch"] };
        onlineChange = new { enabledInProject = true, verdict = "unavailable", reasons = new[] { "plcMapMismatch" }, messages = new[] { "[Info] CPM: K" } };
        await using var f = Fake();
        var result = new JsonObject();
        var lines = new List<string>();
        var ops = new ClientOperations(paths, result, lines.Add, null, () => CancellationToken.None);
        var e = Assert.Throws<MosaicException>(() => ops.SimulatorDeployOp(Sel, "b-sim", "cold", true, "online", "fail", false, TimeSpan.FromSeconds(20)));
        Assert.Equal((1011, "OnlineChangeUnavailable", 10), (e.Code, e.Name, ClientOperations.ExitForError(e.Code)));
        Assert.Contains("standard", e.Message);
        Assert.Equal("plcMapMismatch", result["reasons"]!.AsArray().Single()!.GetValue<string>());
        Assert.Equal("plcMapMismatch", result["operation"]!["error"]!["reasons"]![0]!.GetValue<string>());
        Assert.Equal("[Info] CPM: K", result["operation"]!["simulator"]!["onlineChange"]!["messages"]![0]!.GetValue<string>());
        Assert.Contains(lines, l => l.Contains("reasons: plcMapMismatch"));
        Assert.Contains(lines, l => l.Contains("[Info] CPM: K"));
        Assert.Equal(1, Sent(f, "simulator.deploy"));
        Assert.DoesNotContain(plc.Calls, c => c == "getsw");
    }

    private (int Exit, JsonObject Result, string? Error) DeployNamed(string? ifProgramNameDiffers) =>
        Run(o => o.SimulatorDeployOp(Sel, "b-sim", "cold", true, "standard", null, noWait: false, TimeSpan.FromSeconds(20),
                                     ifProgramNameDiffers: ifProgramNameDiffers));

    /// <summary>X-6: ifProgramNameDiffers is optional (the Bridge's default is fail) and goes to the Bridge only when given.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("fail")]
    [InlineData("replace")]
    public async Task Deploy_IfProgramNameDiffers_SentOnlyWhenGiven(string? value)
    {
        capabilities = ["project", "build", "simulator", "simulator.deployMethod", "simulator.programNameCheck"];
        await using var f = Fake();
        var (exit, _, error) = DeployNamed(value);
        Assert.True(exit == 0, error);
        var p = f.Params.Single(x => x.Method == "simulator.deploy").Params;
        Assert.Equal(value, p.TryGetProperty("ifProgramNameDiffers", out var n) ? n.GetString() : null);
    }

    [Theory]
    [InlineData("Replace")]
    [InlineData("standard")]
    [InlineData("")]
    public async Task Deploy_IfProgramNameDiffers_Invalid_Exit2_NothingSent(string value)
    {
        await using var f = Fake();
        Assert.Equal(2, DeployNamed(value).Exit);
        lock (f.Methods) Assert.Empty(f.Methods);
        Assert.Empty(plc.Calls);
    }

    /// <summary>X-6: an older Bridge would leave the dialog to a person, so "replace" is not sent to it; the default is.</summary>
    [Fact]
    public async Task Deploy_Replace_BridgeWithoutTheCapability_Unsupported_NothingSent()
    {
        await using var f = Fake();
        var (exit, _, error) = DeployNamed("replace");
        Assert.Equal(3, exit);
        Assert.Contains("does not know the parameter ifProgramNameDiffers", error);
        Assert.Equal(0, Sent(f, "simulator.deploy"));
        Assert.True(DeployNamed("fail").Exit == 0);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    /// <summary>X-6: the PLC runs a program of another name and the Bridge answered No: exit 10, reason, hint, nothing retried.</summary>
    [Fact]
    public async Task Deploy_ProgramNameMismatch_Exit10_WithReason_SentOnce()
    {
        opResult = "failed";
        programState = "old";
        opError = new ErrorInfo { Code = 1012, Name = "ProgramNameMismatch", Message = "Jméno programu v PLC se liší od nahrávaného programu.",
                                  Reasons = ["programNameMismatch"] };
        nameCheck = new { reason = "programNameMismatch", answer = "no" };
        await using var f = Fake();
        var result = new JsonObject();
        var lines = new List<string>();
        var ops = new ClientOperations(paths, result, lines.Add, null, () => CancellationToken.None);
        var e = Assert.Throws<MosaicException>(() => ops.SimulatorDeployOp(Sel, "b-sim", "cold", true, "standard", null, false, TimeSpan.FromSeconds(20)));
        Assert.Equal((1012, "ProgramNameMismatch", 10), (e.Code, e.Name, ClientOperations.ExitForError(e.Code)));
        Assert.Contains("--if-program-name-differs replace", e.Message);
        Assert.Equal("programNameMismatch", result["reasons"]!.AsArray().Single()!.GetValue<string>());
        Assert.Equal("no", result["operation"]!["simulator"]!["nameCheck"]!["answer"]!.GetValue<string>());
        Assert.Contains(lines, l => l.Contains("another program name") && l.Contains("nothing will be uploaded"));
        Assert.Equal(1, Sent(f, "simulator.deploy"));
        Assert.DoesNotContain(plc.Calls, c => c == "getsw");
    }

    /// <summary>Z-72 / 6.8: a lost communication is reported as unknown.</summary>
    [Fact]
    public async Task Deploy_CommunicationLost_Unknown()
    {
        opResult = "failed";
        programState = "unknown";
        opError = new ErrorInfo { Code = -32603, Name = "InternalError", Message = "Komunikace se ztratila.", Reason = "communicationLost" };
        await using var f = Fake();
        var (exit, result, error) = Deploy();
        Assert.Equal((9, "communicationLost"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Contains("The state of the program in the PLC is unknown, load the build again", error);
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    [Fact]
    public async Task Status_ReportsOnlineChangesSetting()
    {
        await using var f = Fake();
        var (exit, result, error) = Run(o => o.SimulatorStatusInfo(Sel));
        Assert.True(exit == 0, error);
        Assert.Equal(1, result["plcFile"]!["onlinechngs"]!.GetValue<int>());
    }

    [Fact]
    public async Task Deploy_WrongStatusWord_Unknown()
    {
        plc.Respond = c => c[0] == "ident" ? FakePlc.Ident() : new PlcCall(0, "96", "", 1);
        await using var f = Fake();
        Assert.Equal(9, Deploy().Item1);
    }

    [Fact]
    public async Task RunAndHalt_RequireIdent_AndVerifyStatusWord()
    {
        haltWorks = false;
        await using var f = Fake("simulator.run");
        Assert.Equal(0, Run(o => o.SimulatorRunOp(Sel, "none", false, TimeSpan.FromSeconds(20))).Exit);
        Assert.Equal(9, Run(o => o.SimulatorHaltOp(Sel, false, TimeSpan.FromSeconds(20))).Exit);   // getsw 160 is not HALT
        Assert.Equal(2, Run(o => o.SimulatorRunOp(Sel, "", false, TimeSpan.FromSeconds(20))).Exit);
        Assert.Equal(1, Sent(f, "simulator.run"));
        Assert.Equal(1, Sent(f, "simulator.halt"));
    }

    [Theory]
    [InlineData("cold", false)]
    [InlineData("warm", false)]
    [InlineData("cold", true)]
    public async Task Run_RestartOfARunningProgram_StopsItFirst(string restart, bool noWait)
    {
        loaded = true;
        restartApplied = restart;
        await using var f = Fake("simulator.run");
        var (exit, _, error) = RunRestart(restart, noWait);
        Assert.True(exit == 0, error);
        Assert.Equal(["simulator.halt", "simulator.run"], Mutations(f));
        lock (f.Methods) Assert.Equal(restart, f.Params.Single(p => p.Method == "simulator.run").Params.GetProperty("restart").GetString());
        Assert.False(halted);
    }

    [Theory]
    [InlineData("cold", true)]
    [InlineData("warm", true)]
    [InlineData("none", false)]
    public async Task Run_StoppedProgramOrNoRestart_SendsOnlyRun(string restart, bool stopped)
    {
        loaded = true;
        halted = stopped;
        restartApplied = restart;
        await using var f = Fake("simulator.run");
        var (exit, _, error) = RunRestart(restart);
        Assert.True(exit == 0, error);
        Assert.Equal(["simulator.run"], Mutations(f));
    }

    [Fact]
    public async Task Run_RestartNotMade_IsAnError()
    {
        loaded = true;
        restartApplied = null;
        await using var f = Fake("simulator.run");
        var (exit, result, error) = RunRestart("cold");
        Assert.Equal(9, exit);
        Assert.Equal("restartNotApplied", result["reason"]!.GetValue<string>());
        Assert.Contains("did not make the restart cold", error);
    }

    [Fact]
    public async Task Run_HaltNotReached_NoRestartIsSent()
    {
        loaded = true;
        haltWorks = false;
        await using var f = Fake("simulator.run");
        Assert.Equal(9, RunRestart("cold").Exit);
        Assert.Equal(["simulator.halt"], Mutations(f));
    }

    [Fact]
    public async Task Run_StartFailsAfterTheStop_TheMessageSaysSo()
    {
        loaded = true;
        startWorks = false;
        await using var f = Fake("simulator.run");
        var (exit, _, error) = RunRestart("cold");
        Assert.Equal(9, exit);
        Assert.Contains("The program was stopped before the restart", error);
        Assert.Equal(["simulator.halt", "simulator.run"], Mutations(f));
    }

    [Theory]
    [InlineData("cold", false, 0, 11, "restartFixedByProject")]   // askrst=0 with genrst=2: only none is possible
    [InlineData("warm", true, 1, 10, null)]                      // another build since the upload
    public async Task Run_RestartThatWouldBeRefused_DoesNotStopTheProgram(string restart, bool otherBuild, int ask, int exit, string? reason)
    {
        loaded = true;
        buildsSinceDeploy = otherBuild ? 1 : 0;
        askrst = ask;
        await using var f = Fake("simulator.run");
        var r = RunRestart(restart);
        Assert.Equal(exit, r.Exit);
        Assert.Equal(reason, r.Result["reason"]?.GetValue<string>());
        Assert.Empty(Mutations(f));
        Assert.False(halted);
    }

    [Theory]
    [InlineData("cold")]
    [InlineData("warm")]
    public async Task Deploy_OfTheLoadedBuildThatRuns_StopsItFirst(string restart)
    {
        loaded = true;
        restartApplied = restart;
        await using var f = Fake();
        var (exit, _, error) = Run(o => o.SimulatorDeployOp(Sel, "b-sim", restart, run: true, "standard", null, noWait: false, TimeSpan.FromSeconds(20)));
        Assert.True(exit == 0, error);
        Assert.Equal(["simulator.halt", "simulator.deploy"], Mutations(f));
        Assert.False(halted);
    }

    [Theory]
    [InlineData(false, 0, false, "cold", "standard")]   // a build that is not loaded: the upload restarts by itself
    [InlineData(true, 1, false, "cold", "standard")]    // loaded, but another build has run since: sent again
    [InlineData(true, 0, true, "cold", "standard")]     // already stopped
    [InlineData(true, 0, false, "none", "standard")]    // no restart asked for
    [InlineData(true, 0, false, "cold", "online")]      // online must not stop the program
    public async Task Deploy_OtherCases_AreNotStoppedFirst(bool isLoaded, int builds, bool stopped, string restart, string method)
    {
        (loaded, buildsSinceDeploy, halted) = (isLoaded, builds, stopped);
        restartApplied = method == "standard" && restart != "none" ? restart : null;
        await using var f = Fake();
        var (exit, _, error) = Run(o => o.SimulatorDeployOp(Sel, "b-sim", restart, run: true, method, method == "online" ? "fail" : null, noWait: false, TimeSpan.FromSeconds(20)));
        Assert.True(exit == 0, error);
        Assert.Equal(["simulator.deploy"], Mutations(f));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deploy_RestartNotMade_IsAnError(bool isLoaded)
    {
        loaded = isLoaded;
        restartApplied = null;
        await using var f = Fake();
        var (exit, result, error) = Deploy();
        Assert.Equal(9, exit);
        Assert.Equal("restartNotApplied", result["reason"]!.GetValue<string>());
        Assert.Contains("did not make the restart cold", error);
    }

    [Fact]
    public async Task Deploy_RestartThatWouldBeRefused_DoesNotStopTheProgram()
    {
        loaded = true;
        askrst = 0;
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal(11, exit);
        Assert.Equal("restartFixedByProject", result["reason"]!.GetValue<string>());
        Assert.Empty(Mutations(f));
    }

    [Fact]
    public async Task Run_RestartFixedByTheProject_TheSameTypeIsMade()
    {
        loaded = true;
        (askrst, genrst, restartApplied) = (0, 1, "warm");
        await using var f = Fake("simulator.run");
        Assert.Equal(0, RunRestart("warm").Exit);
        Assert.Equal(["simulator.halt", "simulator.run"], Mutations(f));
    }

    [Fact]
    public async Task Read_LoadedBuild_DecodesValues()
    {
        await using var f = Fake();
        Assert.Equal(0, Deploy().Item1);
        loaded = true;
        var (exit, result, error) = Run(o => o.SimulatorRead(Sel, ["gMarker"]));
        Assert.True(exit == 0, error);
        Assert.Equal(11111u, result["values"]!["gMarker"]!.GetValue<uint>());
        Assert.Equal("b-sim", result["buildId"]!.GetValue<string>());
        Assert.Equal(2, Run(o => o.SimulatorRead(Sel, ["nope"])).Exit);

        File.AppendAllText(map, "; changed\r\n");     // another translation rewrote the symbols
        Assert.Equal(10, Run(o => o.SimulatorRead(Sel, ["gMarker"])).Exit);
    }

    [Fact]
    public async Task Read_AfterAnotherBuild_Stale_NothingRead()
    {
        loaded = true;
        buildsSinceDeploy = 1;
        await using var f = Fake();
        Assert.Equal(10, Run(o => o.SimulatorRead(Sel, ["gMarker"])).Exit);
        Assert.DoesNotContain(plc.Calls, c => c.StartsWith("readn"));
    }

    [Fact]
    public async Task Read_ForeignPortOwner_Denied()
    {
        loaded = true;
        ClientOperations.SimulatorPortOwners = () => [Environment.ProcessId, 4];
        await using var f = Fake();
        var (exit, result, _) = Run(o => o.SimulatorRead(Sel, ["gMarker"]));
        Assert.Equal((11, "simulatorNotVerified"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Empty(plc.Calls);
    }

    [Fact]
    public async Task Mutations_WhileASimulatorOperationRuns_Busy_NoIdent_NothingSent()
    {
        activeOperation = "op-sim";
        opState = "running";
        await using var f = Fake();
        Assert.Equal(10, Deploy().Item1);
        Assert.Equal(10, Run(o => o.SimulatorRunOp(Sel, "cold", false, TimeSpan.FromSeconds(5))).Exit);
        Assert.Equal(10, Run(o => o.SimulatorHaltOp(Sel, false, TimeSpan.FromSeconds(5))).Exit);
        Assert.Equal(10, Run(o => o.SimulatorConnectOp(Sel, false, TimeSpan.FromSeconds(5))).Exit);
        Assert.Equal(10, Run(o => o.SimulatorRead(Sel, ["gMarker"])).Exit);
        Assert.Empty(plc.Calls);
        lock (f.Methods) Assert.DoesNotContain(f.Methods, m => m is "simulator.deploy" or "simulator.run" or "simulator.halt" or "simulator.connect");
    }

    [Fact]
    public async Task Connect_VerifiesIdentAfterwards()
    {
        await using var f = Fake("simulator.connect");
        var (exit, result, error) = Run(o => o.SimulatorConnectOp(Sel, false, TimeSpan.FromSeconds(20)));
        Assert.True(exit == 0, error);
        Assert.Equal("Sim   K", result["verification"]!["ident"]!.GetValue<string>());
        Assert.Equal(1, Sent(f, "simulator.connect"));
    }

    [Fact]
    public async Task Mcp_ProjectOutsideRoots_AllSimulatorToolsDenied_NothingSent()
    {
        File.WriteAllText(paths.SettingsFile, """{"schemaVersion":1,"mcp":{"allowedRoots":["W:\\Allowed"]}}""");
        await using var f = Fake();
        await using var s = new McpServerTests.Session(paths);
        await s.Init();
        foreach (var (tool, args) in McpSimulatorCalls)
        {
            var (isError, doc) = await s.Call(tool, JsonSerializer.Deserialize<JsonElement>(args));
            Assert.True(isError, tool);
            Assert.Equal("PermissionDenied", doc.GetProperty("error").GetProperty("name").GetString());
        }
        lock (f.Methods) Assert.DoesNotContain(f.Methods, m => m.StartsWith("simulator.") || m == "operation.get");
    }

    internal static readonly (string, string)[] McpSimulatorCalls =
    [
        ("mosaic_simulator_status", "{}"), ("mosaic_simulator_connect", "{}"), ("mosaic_simulator_deploy", """{"buildId":"b-sim","restart":"cold","method":"standard"}"""),
        ("mosaic_simulator_run", """{"restart":"warm"}"""), ("mosaic_simulator_halt", "{}"), ("mosaic_simulator_operation", """{"operationId":"op-sim"}"""),
        ("mosaic_simulator_read", """{"names":["gMarker"]}"""),
    ];

    [Fact]
    public async Task Mcp_Deploy_InsideRoots_SameOperationAsCli_AndTimeoutReturnsOperation()
    {
        File.WriteAllText(paths.SettingsFile, JsonSerializer.Serialize(new { schemaVersion = 1, mcp = new { allowedRoots = new[] { dir.FullName } } }));
        opState = "running";
        await using var f = Fake();
        await using var s = new McpServerTests.Session(paths);
        await s.Init();
        var (isError, doc) = await s.Call("mosaic_simulator_deploy", new { buildId = "b-sim", restart = "cold", method = "standard", timeoutSeconds = 1 });
        Assert.True(isError);
        Assert.Equal((7, "Timeout"), (doc.GetProperty("error").GetProperty("code").GetInt32(), doc.GetProperty("error").GetProperty("name").GetString()));
        Assert.Equal("op-sim", doc.GetProperty("result").GetProperty("operationId").GetString());
        opState = "completed";
        var done = await s.Call("mosaic_simulator_operation", new { operationId = "op-sim" });
        Assert.False(done.IsError, done.Doc.GetRawText());
        Assert.Equal("ok", done.Doc.GetProperty("operation").GetProperty("result").GetString());
        Assert.Equal(1, Sent(f, "simulator.deploy"));
    }

    /// <summary>Fake Bridge with the simulator capability, serving sequential and parallel connections.</summary>
    internal sealed class SimFake : IAsyncDisposable
    {
        public sealed record Error(int Code, string Name);
        public readonly List<string> Methods = [];
        public readonly List<(string Method, JsonElement Params)> Params = [];
        private readonly CancellationTokenSource cts = new();
        private readonly Task loop;
        private readonly string name = TestPipes.NewName();

        private readonly Func<string[]> capabilities;

        public SimFake(Func<string[]> capabilities, Func<string, JsonElement, object> respond)
        {
            this.capabilities = capabilities;
            var first = Instance();   // listed before the constructor returns: the tests connect immediately
            loop = Task.Run(() => Loop(first, respond));
        }

        private NamedPipeServerStream Instance() =>
            new(name, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);

        private object Hello() => new
        {
            instanceId = "sim", pid = Environment.ProcessId,
            processStartTime = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            sessionId = 1, mosaicPath = @"C:\fake\Mosaic.exe", mosaicVersion = "2026.1(3)",
            mosaicSha256 = "51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966",
            qualified = true, bridgeVersion = "0.5.0", protocolVersion = 1, codePage = 1250, capabilities = capabilities(),
        };

        private async Task Loop(NamedPipeServerStream s, Func<string, JsonElement, object> respond)
        {
            var handlers = new List<Task>();
            while (true)   // also after a cancel: only WaitForConnectionAsync ends the loop, and then the listening pipe is closed
            {
                try { await s.WaitForConnectionAsync(cts.Token); }
                catch (OperationCanceledException) { await s.DisposeAsync(); break; }
                var connected = s;
                s = Instance();   // before the handler: it may close the connected instance at once, and the pipe must not vanish
                handlers.Add(Task.Run(() => Handle(connected, respond)));
            }
            await Task.WhenAll(handlers);
        }

        private async Task Handle(NamedPipeServerStream s, Func<string, JsonElement, object> respond)
        {
            await using var _ = s;
            using var r = new StreamReader(s, Encoding.UTF8, leaveOpen: true);
            try
            {
                while (await r.ReadLineAsync(cts.Token) is { } line)
                {
                    using var doc = JsonDocument.Parse(line);
                    var method = doc.RootElement.GetProperty("method").GetString()!;
                    var prms = doc.RootElement.TryGetProperty("params", out var p) ? p.Clone() : default;
                    lock (Methods) { Methods.Add(method); Params.Add((method, prms)); }
                    var res = method == "hello" ? Hello() : respond(method, prms);
                    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                    var json = res is Error e
                        ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id = doc.RootElement.GetProperty("id"), error = new { code = e.Code, message = e.Name, data = new { name = e.Name } } })
                        : JsonSerializer.Serialize(new { jsonrpc = "2.0", id = doc.RootElement.GetProperty("id"), result = res }, options);
                    await s.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), cts.Token);
                    await s.FlushAsync(cts.Token);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            try { await loop.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { }
        }
    }
}
