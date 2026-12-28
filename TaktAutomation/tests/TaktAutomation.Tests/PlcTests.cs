using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using TaktAutomation.Config;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>Targets, allow-list and the CPU type of a project (deploy to a physical PLC).</summary>
public sealed class PlcTargetTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-plct-");
    public void Dispose() { try { dir.Delete(true); } catch (IOException) { } }

    [Theory]
    [InlineData("192.0.2.22", "192.0.2.22:61682")]
    [InlineData("192.0.2.22:61682", "192.0.2.22:61682")]
    [InlineData("192.168.1.5:1", "192.168.1.5:1")]
    public void Parse_Valid(string text, string canonical) => Assert.Equal(canonical, PlcTarget.Parse(text).ToString());

    [Theory]
    [InlineData("")]
    [InlineData(" 192.0.2.22")]
    [InlineData("192.0.2.22 ")]
    [InlineData("10.0.0")]
    [InlineData("192.0.2.022")]
    [InlineData("192.0.2.256")]
    [InlineData("192.0.2.22:0")]
    [InlineData("192.0.2.22:65536")]
    [InlineData("192.0.2.22:061682")]
    [InlineData("192.0.2.22:")]
    [InlineData("plc.local")]
    [InlineData("::1")]
    [InlineData("192.0.2.22:61682:1")]
    public void Parse_Invalid(string text) => Assert.False(PlcTarget.TryParse(text, out _));

    private UserSettings Settings(string json)
    {
        var f = Path.Combine(dir.FullName, "settings.json");
        File.WriteAllText(f, json);
        return UserSettings.Load(f);
    }

    [Fact]
    public void Settings_AllowedTargets()
    {
        var s = Settings("""{"schemaVersion":1,"plc":{"allowedTargets":["192.0.2.22","192.0.2.22:61682"]}}""");
        Assert.Null(s.PlcError);
        Assert.Equal([new PlcTarget("192.0.2.22", 61682)], s.PlcAllowedTargets);
        Assert.Empty(Settings("""{"schemaVersion":1}""").PlcAllowedTargets);
    }

    [Theory]
    [InlineData("""{"plc":{"allowedTargets":["192.0.2.22","plc.local"]}}""")]
    [InlineData("""{"plc":{"allowedTargets":"192.0.2.22"}}""")]
    [InlineData("""{"plc":[]}""")]
    public void Settings_InvalidPlcSection_AllowsNothing_AndKeepsTheRest(string json)
    {
        var s = Settings(json.Insert(1, "\"hooks\":{\"allowedRoots\":[\"C:\\\\x\"]},"));
        Assert.NotNull(s.PlcError);
        Assert.Empty(s.PlcAllowedTargets);
        Assert.Single(s.HookAllowedRoots);
    }

    [Fact]
    public void PlcExe_PhysicalArguments_HaveTheFixedTarget() =>
        Assert.Equal(["--json", "local", "--timeout", "3", "192.0.2.22:61682", "ident"], PlcExe.Arguments(new PlcTarget("192.0.2.22", 61682), ["ident"]));

    internal static void WriteProject(string projectDir, string name, string product = "CP-1001", string makCpm = "#useoption CPM = 10             ; Typ CPM: L")
    {
        Directory.CreateDirectory(Path.Combine(projectDir, "IOConfigurator"));
        File.WriteAllText(Path.Combine(projectDir, name + ".mak"), $";# test\r\n#useoption PLC = 1\r\n{makCpm}\r\n");
        // As IOConfigurator writes it: Windows-1250, no XML declaration, Czech text in attributes.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        File.WriteAllText(Path.Combine(projectDir, "IOConfigurator", "CONFIG.XML"), $"""
            <TecoConfiguration xmlns="http://www.tecomat.com">
              <Configuration version="2022.2" system="FOXTROT">
                <Device xmlns="http://www.tecomat.com" alias="Centrální jednotka" enabled="true" rack="0" position="0">
                  <Info><ProductCode>1001</ProductCode><ProductName>{product}</ProductName><DeviceGroup>CPU</DeviceGroup></Info>
                </Device>
                <Device xmlns="http://www.tecomat.com" alias="IO" enabled="true" rack="0" position="1">
                  <Info><ProductCode>1021</ProductCode><ProductName>OS-1021</ProductName><DeviceGroup>IO</DeviceGroup></Info>
                </Device>
              </Configuration>
            </TecoConfiguration>
            """, System.Text.Encoding.GetEncoding(1250));
    }

    [Fact]
    public void Expectation_ConfigWithUtf8Declaration_IsReadAsDeclared()
    {
        WriteProject(dir.FullName, "P");
        File.WriteAllText(Path.Combine(dir.FullName, "IOConfigurator", "CONFIG.XML"), """
            <?xml version="1.0" encoding="utf-8"?>
            <TecoConfiguration xmlns="http://www.tecomat.com"><Configuration>
              <Device alias="Centrální jednotka"><Info><ProductName>CP-1001</ProductName><DeviceGroup>CPU</DeviceGroup></Info></Device>
            </Configuration></TecoConfiguration>
            """, new System.Text.UTF8Encoding(false));
        Assert.Equal("CP1001L", PlcProject.Expectation(dir.FullName, "P").Ident);
    }

    [Fact]
    public void Expectation_CP1001L()
    {
        WriteProject(dir.FullName, "P");
        Assert.Equal(new PlcExpectation("CP-1001", 10, "CP1001L"), PlcProject.Expectation(dir.FullName, "P"));
    }

    [Fact]
    public void Expectation_UnqualifiedCpu_Unsupported()
    {
        WriteProject(dir.FullName, "P", makCpm: "#useoption CPM = 9");
        var e = Assert.Throws<MosaicException>(() => PlcProject.Expectation(dir.FullName, "P"));
        Assert.Equal((ErrorCodes.Unsupported, "cpuNotQualified"), (e.Code, e.Reason));
        WriteProject(dir.FullName, "P", product: "CP-1000");
        Assert.Equal("cpuNotQualified", Assert.Throws<MosaicException>(() => PlcProject.Expectation(dir.FullName, "P")).Reason);
    }

    [Theory]
    [InlineData("")]                                                    // no CPM
    [InlineData("#useoption CPM = 10\r\n#useoption CPM = 10")]          // repeated
    public void Expectation_CpmNotExactlyOnce_NotVerified(string mak)
    {
        WriteProject(dir.FullName, "P", makCpm: mak);
        Assert.Equal("identNotVerified", Assert.Throws<MosaicException>(() => PlcProject.Expectation(dir.FullName, "P")).Reason);
    }

    [Fact]
    public void Expectation_NoConfiguration_NotVerified()
    {
        WriteProject(dir.FullName, "P");
        File.Delete(Path.Combine(dir.FullName, "IOConfigurator", "CONFIG.XML"));
        Assert.Equal("identNotVerified", Assert.Throws<MosaicException>(() => PlcProject.Expectation(dir.FullName, "P")).Reason);
    }
}

/// <summary>plc status/deploy against a fake Bridge and a fake plc.exe: refusals before anything is sent.</summary>
[Collection("pipes")]
public sealed class PlcFlowTests : IDisposable
{
    private static readonly PlcTarget Cp1001 = new("192.0.2.22", 61682);
    private const string HousePlc = "192.0.2.11";

    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-plc-");
    private readonly AppPaths paths;
    private readonly Func<InstanceInfo, PlcTarget, IPlcRunner> savedFactory = ClientOperations.PhysicalPlcFactory;
    private readonly List<PlcTarget> contacted = [];
    private readonly FakePlc plc = new();
    private readonly string group, projectDir, prg;
    private readonly BuildFacts facts;
    private string plcAddress = "192.0.2.22";
    private string ident = "CP1001L";
    private string stateAfter = "run";
    private int? onlinechngs = 0;
    private string opResult = "ok";
    private ErrorInfo? opError;
    private string[] capabilities = ["project", "build", "simulator", "simulator.deployMethod", "simulator.programNameCheck", "plc.deploy"];
    private readonly HashSet<string> plcFiles = new(StringComparer.OrdinalIgnoreCase) { "WWW/", "WWW/TKREV.JS", "WWW/TKBIND.JS", "IFOXTROT.PUB" };
    private byte[] revOnPlc = "rev 2e778732"u8.ToArray();

    public PlcFlowTests()
    {
        paths = new AppPaths(Path.Combine(dir.FullName, "app"));
        Directory.CreateDirectory(paths.BaseDir);
        Allow("192.0.2.22:61682");
        group = Path.Combine(dir.FullName, "CP1001.mpr");
        projectDir = Path.Combine(dir.FullName, "CP1001", "TaktDumL");
        PlcTargetTests.WriteProject(projectDir, "TaktDumL");
        Directory.CreateDirectory(Path.Combine(projectDir, "SendRoot", "WWW"));
        File.WriteAllBytes(Path.Combine(projectDir, "SendRoot", "WWW", "TKREV.JS"), "rev 2e778732"u8.ToArray());
        File.WriteAllBytes(Path.Combine(projectDir, "SendRoot", "WWW", "TKBIND.JS"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(projectDir, "SendRoot", "iFoxtrot.pub"), new byte[300]);
        prg = Path.Combine(projectDir, "TaktDumL.prg");
        File.WriteAllBytes(prg, [1, 2, 3, 4]);
        var after = new FileStateFacts { Exists = true, Size = 4, Mtime = ((ulong)File.GetLastWriteTimeUtc(prg).ToFileTimeUtc()).ToString(), WriterFree = true };
        var f = F.Ok();
        facts = f with
        {
            BuildId = "b-plc", Project = f.Project with { GroupPath = group, GroupDir = group[..^4], ProjectName = "TaktDumL", ProjectDir = projectDir },
            Artifact = new() { Path = prg, Before = F.Before, After = after, Attempts = 1 },
        };
        plc.Respond = c => c[0] switch
        {
            "ident" => FakePlc.Ident(ident),
            "info" => new PlcCall(0, JsonSerializer.Serialize(new { ident, state = stateAfter }), "", 1),
            "list-files" => new PlcCall(0, JsonSerializer.Serialize(plcFiles.Where(x => c[1] == "//" ? !x.Contains('/') || x.EndsWith('/') && x.Count(ch => ch == '/') == 1
                                                                                                       : x.StartsWith(c[1][2..], StringComparison.OrdinalIgnoreCase) && x != c[1][2..])), "", 1),
            "download-file" => Download(c[1], c[3]),
            _ => new PlcCall(1, "", "unexpected", 1),
        };
        ClientOperations.PhysicalPlcFactory = (_, t) =>
        {
            lock (contacted) contacted.Add(t);
            return plc;
        };
    }

    private PlcCall Download(string plcFile, string local)
    {
        if (!string.Equals(plcFile, "//WWW/TKREV.JS", StringComparison.OrdinalIgnoreCase)) return new PlcCall(1, "", "offset", 1);
        File.WriteAllBytes(local, revOnPlc);
        return new PlcCall(0, "", "", 1);
    }

    public void Dispose()
    {
        ClientOperations.PhysicalPlcFactory = savedFactory;
        try { dir.Delete(true); } catch (IOException) { }
    }

    private void Allow(params string[] targets) =>
        File.WriteAllText(paths.SettingsFile, new JsonObject { ["schemaVersion"] = 1, ["plc"] = new JsonObject { ["allowedTargets"] = new JsonArray(targets.Select(t => (JsonNode)t).ToArray()) } }.ToJsonString());

    private object Status() => new
    {
        state = "idle", modal = false, interaction = (object?)null, activeOperationId = (string?)null, activeBuildId = (string?)null,
        project = new { groupPath = group, groupDir = group[..^4], projectName = "TaktDumL", projectDir, projectFile = projectDir + @"\TaktDumL.plc", projectEpoch = 4, conflict = false },
    };

    private object PlcStatus() => new
    {
        plcFile = new { connection = 2, mosaicplc = 0, networksel = 1, iptcp = 0, isdyn = 0, ipaddr = plcAddress, altport = 1, udpport = 61682, askrst = 1, genrst = 0, onlinechngs, autofiletransfer = 1 },
        target = new { address = plcAddress, port = 61682 }, targetProblem = (string?)null,
    };

    private object Operation() => new
    {
        operationId = "op-plc", kind = "plc.deploy", state = "completed", result = opResult, error = opError,
        buildId = (string?)"b-plc", acceptedAt = "2026-12-22T10:00:00.000Z", interaction = (object?)null,
        simulator = new { phase = "completed", restart = "cold", programState = opResult == "ok" ? "new" : "unknown", method = "standard", performed = "standard" },
    };

    private SimulatorFlowTests.SimFake Fake() => new(() => capabilities, (method, prms) => method switch
    {
        "instance.status" => Status(),
        "plc.status" => PlcStatus(),
        "build.get" => prms.GetProperty("buildId").GetString() == facts.BuildId ? MosaicJson.ToNode(facts)! : new SimulatorFlowTests.SimFake.Error(1003, "NotFound"),
        "build.list" => new[] { MosaicJson.ToNode(facts)! },
        "plc.deploy" => new { operationId = "op-plc" },
        "operation.get" => Operation(),
        _ => new SimulatorFlowTests.SimFake.Error(-32601, "MethodNotFound"),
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

    private (int, JsonObject, string?) Deploy(string? target = "192.0.2.22", string method = "standard", bool run = true) =>
        Run(o => o.PlcDeployOp(new InstanceSelector(), "b-plc", target, "cold", run, method, null, noWait: false, TimeSpan.FromSeconds(20)));

    private static int Sent(SimulatorFlowTests.SimFake f, string method) { lock (f.Methods) return f.Methods.Count(m => m == method); }

    [Fact]
    public async Task Deploy_Success_SentOnce_ToTheTarget_ThenVerified()
    {
        await using var f = Fake();
        var (exit, result, error) = Deploy();
        Assert.True(exit == 0, error);
        Assert.Equal(1, Sent(f, "plc.deploy"));
        var p = f.Params.Single(x => x.Method == "plc.deploy").Params;
        Assert.Equal("192.0.2.22", p.GetProperty("target").GetProperty("address").GetString());
        Assert.Equal(61682, p.GetProperty("target").GetProperty("port").GetInt32());
        Assert.Equal("standard", p.GetProperty("method").GetString());
        Assert.Equal("fail", p.GetProperty("ifProgramNameDiffers").GetString());
        Assert.Equal("cold", p.GetProperty("restart").GetString());
        Assert.Equal(group, p.GetProperty("expected").GetProperty("groupPath").GetString());
        Assert.All(contacted, t => Assert.Equal(Cp1001, t));
        Assert.Equal("run", result["verification"]!["state"]!.GetValue<string>());
        Assert.Equal(3, result["sendRoot"]!["present"]!.GetValue<int>());
        Assert.Equal(1, result["sendRoot"]!["contentVerified"]!.GetValue<int>());
        // IDENT before the send and again afterwards
        Assert.Equal(2, plc.Calls.Count(c => c == "ident"));
    }

    [Fact]
    public async Task Deploy_HousePlc_NotInAllowList_NeverContacted()
    {
        await using var f = Fake();
        var (exit, result, _) = Deploy(HousePlc);
        Assert.Equal((11, "targetNotAllowed"), (exit, result["reason"]!.GetValue<string>()));
        lock (f.Methods) Assert.Empty(f.Methods);      // not even the Bridge was asked
        Assert.Empty(contacted);
        Assert.Empty(plc.Calls);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"plc":{"allowedTargets":[]}}""")]
    [InlineData("""{"schemaVersion":1,"plc":{"allowedTargets":["192.0.2.22","bad"]}}""")]
    [InlineData("""{"schemaVersion":1,"plc":{"allowedTargets":["192.0.2.22:61683"]}}""")]
    public async Task Deploy_NotAllowed_NothingSent(string settings)
    {
        File.WriteAllText(paths.SettingsFile, settings);
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "targetNotAllowed"), (exit, result["reason"]!.GetValue<string>()));
        lock (f.Methods) Assert.Empty(f.Methods);
        Assert.Empty(contacted);
    }

    [Fact]
    public async Task Deploy_PlcFileNamesHousePlc_TargetMismatch_NothingSent()
    {
        plcAddress = HousePlc;                   // the project would talk to the house PLC
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "targetMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
        Assert.Empty(contacted);
        Assert.Empty(plc.Calls);
    }

    [Fact]
    public async Task Deploy_HousePlcAllowed_ButTargetAddressDiffers_TargetMismatch()
    {
        Allow("192.0.2.22", HousePlc);
        plcAddress = HousePlc;
        await using var f = Fake();
        var (exit, result, _) = Deploy("192.0.2.22");
        Assert.Equal((11, "targetMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
        Assert.Empty(contacted);
    }

    [Theory]
    [InlineData(1, "onlineChangesEnabled")]
    [InlineData(2, "onlineChangesEnabled")]
    [InlineData(null, "targetNotVerified")]
    public async Task Deploy_OnlineChangesNotOff_NothingSent_PlcNotContacted(int? setting, string reason)
    {
        onlinechngs = setting;
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, reason), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
        Assert.Empty(contacted);
        Assert.Empty(plc.Calls);
    }

    [Theory]
    [InlineData("CP1000K")]
    [InlineData("Sim   K")]
    [InlineData("CP1001L ")]
    public async Task Deploy_IdentMismatch_NothingSent(string other)
    {
        ident = other;
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "identMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
        Assert.Equal(["ident"], plc.Calls);
    }

    [Fact]
    public async Task Deploy_IdentFails_NothingSent()
    {
        plc.Respond = _ => new PlcCall(1, "", "timeout", 1, TimedOut: true);
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal((11, "identNotVerified"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
    }

    [Fact]
    public async Task Deploy_OldBridge_Unsupported_NothingSent()
    {
        capabilities = ["project", "build", "simulator", "simulator.deployMethod", "simulator.programNameCheck"];
        await using var f = Fake();
        var (exit, _, _) = Deploy();
        Assert.Equal(3, exit);
        Assert.Equal(0, Sent(f, "plc.deploy"));
        Assert.Empty(contacted);
    }

    [Theory]
    [InlineData(null, "standard")]
    [InlineData("10.0.0", "standard")]
    [InlineData("192.0.2.22", "online")]
    [InlineData("192.0.2.22", null)]
    public async Task Deploy_InvalidInput_NothingSent(string? target, string? method)
    {
        await using var f = Fake();
        var (exit, _, _) = Run(o => o.PlcDeployOp(new InstanceSelector(), "b-plc", target, "cold", true, method, null, false, TimeSpan.FromSeconds(5)));
        Assert.Equal(2, exit);
        lock (f.Methods) Assert.Empty(f.Methods);
    }

    [Fact]
    public async Task Deploy_WrongStateAfter_Unknown()
    {
        stateAfter = "halt";
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal(9, exit);
        Assert.False(result["verification"]!["modeVerified"]!.GetValue<bool>());
        Assert.Equal(1, Sent(f, "plc.deploy"));
    }

    [Fact]
    public async Task Deploy_NoRun_ExpectsHalt()
    {
        stateAfter = "halt";
        await using var f = Fake();
        var (exit, _, error) = Deploy(run: false);
        Assert.True(exit == 0, error);
        Assert.False(f.Params.Single(x => x.Method == "plc.deploy").Params.GetProperty("run").GetBoolean());
    }

    [Fact]
    public async Task Deploy_SendRootFileMissing_Unknown()
    {
        plcFiles.Remove("WWW/TKBIND.JS");
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal(9, exit);
        Assert.Equal("WWW/TKBIND.JS", result["sendRoot"]!["missing"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Deploy_SmallSendRootFileDiffers_Unknown()
    {
        revOnPlc = "rev 00000000"u8.ToArray();
        await using var f = Fake();
        var (exit, result, _) = Deploy();
        Assert.Equal(9, exit);
        Assert.Equal("WWW/TKREV.JS", result["sendRoot"]!["different"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Deploy_ProgramNameMismatch_Exit10_WithHint()
    {
        opResult = "failed";
        opError = new ErrorInfo { Code = ErrorCodes.ProgramNameMismatch, Name = "ProgramNameMismatch", Message = "Jméno programu se liší.", Reasons = ["programNameMismatch"] };
        await using var f = Fake();
        var (exit, _, error) = Deploy();
        Assert.Equal(10, exit);
        Assert.Contains("--if-program-name-differs replace", error);
    }

    private (int, JsonObject, string?) Control(string? restart, string? target = "192.0.2.22") =>
        Run(o => o.PlcControlOp(new InstanceSelector(), target, restart));

    /// <summary>The fake PLC changes its state after a command, unless <paramref name="works"/> is false.</summary>
    private void PlcObeys(string before, bool works = true, int exit = 0)
    {
        stateAfter = before;
        var respond = plc.Respond;
        plc.Respond = c =>
        {
            if (c[0] == "getsw") return new PlcCall(0, stateAfter == "run" ? "32928" : "32864", "", 1);   // CP-1001: bit 15 is set too
            if (c[0] is not ("halt" or "run" or "restart")) return respond(c);
            if (works) stateAfter = c[0] == "halt" ? "halt" : "run";
            return new PlcCall(exit, "", exit == 0 ? "" : "timeout", 1);
        };
    }

    [Theory]
    [InlineData(null, "run", "halt", "halt")]
    [InlineData("none", "halt", "run", "run")]
    [InlineData("warm", "halt", "restart hot", "run")]
    [InlineData("cold", "halt", "restart cold", "run")]
    public async Task Control_SentOnce_AfterIdent_ThenVerified(string? restart, string before, string command, string state)
    {
        PlcObeys(before);
        await using var f = Fake();
        var (exit, result, error) = Control(restart);
        Assert.True(exit == 0, error);
        Assert.Equal(["ident", "getsw", command, "getsw"], plc.Calls);
        Assert.All(contacted, t => Assert.Equal(Cp1001, t));
        Assert.Equal((before, state), (result["stateBefore"]!.GetValue<string>(), result["verification"]!["state"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
    }

    [Theory]
    [InlineData("warm", "restart hot")]
    [InlineData("cold", "restart cold")]
    public async Task Control_RestartOfARunningProgram_StopsItFirst(string restart, string command)
    {
        PlcObeys("run");
        await using var f = Fake();
        Assert.Equal(0, Control(restart).Item1);
        Assert.Equal(["ident", "getsw", "halt", "getsw", command, "getsw"], plc.Calls);
    }

    [Fact]
    public async Task Control_RestartFailsAfterHalt_SaysThatThePlcIsStopped()
    {
        var (release, settle) = (ClientOperations.ChannelRelease, ClientOperations.ControlSettle);
        ClientOperations.ChannelRelease = ClientOperations.ControlSettle = TimeSpan.Zero;
        try
        {
            PlcObeys("run");
            var respond = plc.Respond;
            plc.Respond = c => c[0] == "restart" ? new PlcCall(1, "", "another connection holds its programming channel", 1) : respond(c);
            await using var f = Fake();
            var (exit, result, error) = Control("cold");
            Assert.Equal(9, exit);
            Assert.Equal("halt", result["verification"]!["state"]!.GetValue<string>());
            Assert.DoesNotContain("Nothing has changed", error);
        }
        finally { (ClientOperations.ChannelRelease, ClientOperations.ControlSettle) = (release, settle); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("cold")]
    public async Task Control_NotAllowedOrOtherTargetOrOtherPlc_NothingSent(string? restart)
    {
        await using var f = Fake();
        var (exit, result, _) = Control(restart, HousePlc);
        Assert.Equal((11, "targetNotAllowed"), (exit, result["reason"]!.GetValue<string>()));
        lock (f.Methods) Assert.Empty(f.Methods);
        plcAddress = HousePlc;                   // allowed address, but the project points elsewhere
        (exit, result, _) = Control(restart);
        Assert.Equal((11, "targetMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Empty(contacted);
        plcAddress = "192.0.2.22";
        ident = "CP1000K";
        (exit, result, _) = Control(restart);
        Assert.Equal((11, "identMismatch"), (exit, result["reason"]!.GetValue<string>()));
        Assert.Equal(["ident"], plc.Calls);
    }

    [Theory]
    [InlineData(null, "cold")]
    [InlineData("10.0.0", "cold")]
    [InlineData("192.0.2.22", "hot")]
    public async Task Control_InvalidInput_NothingSent(string? target, string restart)
    {
        await using var f = Fake();
        Assert.Equal(2, Control(restart, target).Item1);
        lock (f.Methods) Assert.Empty(f.Methods);
        Assert.Empty(contacted);
    }

    [Fact]
    public async Task Control_ProgrammingChannelHeld_WaitsForItsRelease_ThenRefuses()
    {
        var release = ClientOperations.ChannelRelease;
        try
        {
            PlcObeys("run");
            var respond = plc.Respond;
            int refusals = 2;
            plc.Respond = c => c[0] == "halt" && refusals-- > 0 ? new PlcCall(1, "", "Error: the PLC refused this service: another connection holds its programming channel", 1) : respond(c);
            await using var f = Fake();
            Assert.Equal(0, Control(null).Item1);
            Assert.Equal(3, plc.Calls.Count(c => c == "halt"));

            refusals = int.MaxValue;
            ClientOperations.ChannelRelease = TimeSpan.Zero;
            var (exit, result, _) = Control(null);
            Assert.Equal((11, "plcChannelHeld"), (exit, result["reason"]!.GetValue<string>()));
        }
        finally { ClientOperations.ChannelRelease = release; }
    }

    [Theory]
    [InlineData(false, 0)]       // the command went through, the PLC did not stop
    [InlineData(true, 1)]        // the PLC stopped, but the answer was lost
    public async Task Control_NotConfirmed_Unknown_NotRepeated(bool works, int plcExit)
    {
        var settle = ClientOperations.ControlSettle;
        ClientOperations.ControlSettle = TimeSpan.Zero;
        try
        {
            PlcObeys("run", works, plcExit);
            await using var f = Fake();
            var (exit, result, _) = Control(null);
            Assert.Equal(9, exit);
            Assert.False(result["verification"]!["modeVerified"]!.GetValue<bool>());
            Assert.Single(plc.Calls, c => c == "halt");
        }
        finally { ClientOperations.ControlSettle = settle; }
    }

    [Fact]
    public async Task Status_TargetNotAllowed_NotContacted()
    {
        plcAddress = HousePlc;
        await using var f = Fake();
        var (exit, result, error) = Run(o => o.PlcStatusInfo(new InstanceSelector()));
        Assert.True(exit == 0, error);
        Assert.False(result["targetAllowed"]!.GetValue<bool>());
        Assert.Empty(contacted);
        Assert.Empty(plc.Calls);
    }

    [Fact]
    public async Task Status_AllowedTarget_ReadsIdentAndState()
    {
        await using var f = Fake();
        var (exit, result, error) = Run(o => o.PlcStatusInfo(new InstanceSelector()));
        Assert.True(exit == 0, error);
        Assert.Equal(("CP1001L", "CP1001L", "run"), (result["expectedIdent"]!.GetValue<string>(), result["ident"]!.GetValue<string>(), result["state"]!.GetValue<string>()));
        Assert.Equal(0, Sent(f, "plc.deploy"));
    }
}
