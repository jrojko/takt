using System.IO.Pipelines;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using ModelContextProtocol.Server;
using TaktAutomation.Config;
using TaktAutomation.Mcp;
using Xunit;

namespace TaktAutomation.Tests;

/// <summary>mcp.allowedRoots.</summary>
public sealed class McpPolicyTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-mcp-policy-");
    private string Settings => Path.Combine(dir.FullName, "settings.json");

    public void Dispose()
    {
        try { dir.Delete(true); } catch (IOException) { }
    }

    [Theory]
    [InlineData(@"W:\Projects\K\K_group.mpr", true)]
    [InlineData(@"w:\projects\k\k_group.MPR", true)]
    [InlineData(@"W:\Projects\K_group.mpr", true)]
    [InlineData(@"W:\Projects\a\..\K_group.mpr", true)]
    [InlineData(@"W:\Projects2\K_group.mpr", false)]          // sibling with the same prefix
    [InlineData(@"W:\Projects", false)]                       // the root itself is not a group file
    [InlineData(@"W:\Projects\..\Other\K_group.mpr", false)]  // .. leaves the root
    [InlineData(@"W:\Other\K_group.mpr", false)]
    [InlineData(@"K_group.mpr", false)]                       // relative
    [InlineData(@"\Projects\K_group.mpr", false)]             // rooted, not fully qualified
    [InlineData(@"\\?\W:\Projects\K_group.mpr", false)]       // device path (no normalization)
    [InlineData(@"\\.\W:\Projects\K_group.mpr", false)]
    [InlineData(@"\\srv\share\Projects\K_group.mpr", false)]
    [InlineData(@"\\srv\share\P\x\K_group.mpr", true)]
    [InlineData("", false)]
    public void IsUnderAnyRoot(string path, bool expected) =>
        Assert.Equal(expected, McpPolicy.IsUnderAnyRoot(path, [@"W:\Projects\", @"\\srv\share\P"]));

    [Fact]
    public void NoSettingsFile_DeniesAllMutations_WithGuide()
    {
        var e = Assert.Throws<MosaicException>(() => new McpPolicy(Settings).RequireAllowed(@"W:\Projects\K_group.mpr", "test"));
        Assert.Equal(ErrorCodes.PermissionDenied, e.Code);
        Assert.Contains("mcp.allowedRoots", e.Message);
        Assert.Contains(Settings, e.Message);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"mcp":{"allowedRoots":[]}}""")]
    [InlineData("""{"schemaVersion":1,"mcp":{}}""")]
    public void EmptyRoots_DenyAllMutations(string json)
    {
        File.WriteAllText(Settings, json);
        Assert.Equal(ErrorCodes.PermissionDenied, Assert.Throws<MosaicException>(() => new McpPolicy(Settings).Roots()).Code);
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"mcp":{"allowedRoots":["relative\\dir"]}}""")]
    [InlineData("""{"schemaVersion":1,"mcp":{"allowedRoots":"W:\\Projects"}}""")]
    [InlineData("""{"schemaVersion":1,"mcp":{"allowedRoots":[42]}}""")]
    [InlineData("""{"schemaVersion":1,"mcp":{"allowedRoots":["\\\\?\\W:\\Projects"]}}""")]
    [InlineData("""{"schemaVersion":1,"mcp":[]}""")]
    [InlineData("""{ not json""")]
    public void InvalidSettings_DenyMutations(string json)
    {
        File.WriteAllText(Settings, json);
        var e = Assert.Throws<MosaicException>(() => new McpPolicy(Settings).RequireAllowed(@"W:\Projects\K_group.mpr", "test"));
        Assert.Equal(ErrorCodes.PermissionDenied, e.Code);
        Assert.Contains("settings.json", e.Message);
    }

    [Fact]
    public void InvalidMcpSection_DoesNotBreakHookSettings()
    {
        File.WriteAllText(Settings, """{"schemaVersion":1,"hooks":{"defaultTimeoutMs":1234},"mcp":{"allowedRoots":["rel"]},"cli":{"buildTimeout":"9s"}}""");
        var s = UserSettings.Load(Settings);
        Assert.Equal(1234, s.DefaultHookTimeoutMs);
        Assert.Equal("9s", s.CliBuildTimeout);
        Assert.Empty(s.McpAllowedRoots);
        Assert.NotNull(s.McpError);
    }

    [Fact]
    public void ValidRoots_AllowBelow_DenyOutside()
    {
        File.WriteAllText(Settings, """{"schemaVersion":1,"mcp":{"allowedRoots":["W:\\Projects\\"]}}""");
        var p = new McpPolicy(Settings);
        Assert.Equal([@"W:\Projects"], p.Roots());
        p.RequireAllowed(@"W:\Projects\K\K_group.mpr", "test");
        var e = Assert.Throws<MosaicException>(() => p.RequireAllowed(@"W:\Other\K_group.mpr", "test"));
        Assert.Equal(ErrorCodes.PermissionDenied, e.Code);
        Assert.Contains(@"W:\Other\K_group.mpr", e.Message);
        Assert.Equal(ErrorCodes.PermissionDenied, Assert.Throws<MosaicException>(() => p.RequireAllowed(null, "test")).Code);
    }
}

/// <summary>
/// The MCP server in-process over in-memory streams (official SDK server, raw JSON-RPC client): tool list of ch. 11,
/// result envelope, policy before any IPC, and against a fake Bridge: build denied outside allowedRoots without build.start,
/// build inside allowedRoots with the same result as the CLI operation.
/// </summary>
[Collection("pipes")]
public sealed class McpServerTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ma-mcp-");
    private readonly AppPaths paths;

    public McpServerTests()
    {
        paths = new AppPaths(Path.Combine(dir.FullName, "appdata"));
        Directory.CreateDirectory(paths.BaseDir);
    }

    public void Dispose()
    {
        try { dir.Delete(true); } catch (IOException) { }
    }

    /// <summary>Spec ch. 11, M3 and M4 rows.</summary>
    private static readonly Dictionary<string, (string[] Props, string[] Required)> Kap11 = new()
    {
        ["mosaic_list_instances"] = ([], []),
        ["mosaic_project_info"] = (["instanceId", "groupPath"], []),
        ["mosaic_open_project"] = (["groupPath", "projectName", "instanceId"], ["groupPath"]),
        ["mosaic_build"] = (["instanceId", "groupPath", "changedFiles", "timeoutSeconds", "all"], []),
        ["mosaic_build_result"] = (["buildId", "instanceId"], ["buildId"]),
        ["mosaic_build_diagnostics"] = (["buildId", "instanceId", "maxItems"], ["buildId"]),
        ["mosaic_close_project"] = (["instanceId", "groupPath"], []),
        ["mosaic_simulator_status"] = (["instanceId", "groupPath"], []),
        ["mosaic_simulator_connect"] = (["instanceId", "groupPath", "timeoutSeconds"], []),
        ["mosaic_simulator_deploy"] = (["buildId", "restart", "method", "ifOnlineUnavailable", "run", "instanceId", "groupPath", "timeoutSeconds", "ifProgramNameDiffers"], ["buildId", "restart", "method"]),
        ["mosaic_simulator_run"] = (["restart", "instanceId", "groupPath", "timeoutSeconds"], ["restart"]),
        ["mosaic_simulator_halt"] = (["instanceId", "groupPath", "timeoutSeconds"], []),
        ["mosaic_simulator_operation"] = (["operationId", "instanceId", "groupPath"], ["operationId"]),
        ["mosaic_simulator_read"] = (["names", "instanceId", "groupPath"], ["names"]),
    };

    internal sealed class Session : IAsyncDisposable
    {
        private readonly Pipe toServer = new(), toClient = new();
        private readonly StreamReader reader;
        private readonly Stream writer;
        private readonly McpServer server;
        private readonly Task run;
        private readonly CancellationTokenSource cts = new();
        private int id;

        public Session(AppPaths paths)
        {
            var transport = new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream(), "test");
            server = McpServer.Create(transport, McpServerHost.CreateOptions(paths, _ => { }));
            run = server.RunAsync(cts.Token);
            reader = new StreamReader(toClient.Reader.AsStream(), Encoding.UTF8);
            writer = toServer.Writer.AsStream();
        }

        public async Task<JsonElement> Request(string method, object? prms)
        {
            int rid = ++id;
            await Send(new { jsonrpc = "2.0", id = rid, method, @params = prms });
            while (true)
            {
                var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) ?? throw new IOException("server closed");
                var doc = JsonDocument.Parse(line).RootElement.Clone();
                if (doc.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == rid) return doc;
            }
        }

        public async Task Send(object msg)
        {
            await writer.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(msg) + "\n"));
            await writer.FlushAsync();
        }

        public async Task<JsonElement> Init()
        {
            var r = await Request("initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "t", version = "1" } });
            await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
            return r;
        }

        /// <summary>tools/call → (isError, parsed text content).</summary>
        public async Task<(bool IsError, JsonElement Doc)> Call(string tool, object args)
        {
            var r = (await Request("tools/call", new { name = tool, arguments = args })).GetProperty("result");
            var text = r.GetProperty("content")[0].GetProperty("text").GetString()!;
            var doc = JsonDocument.Parse(text).RootElement.Clone();
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(doc.GetRawText()), JsonNode.Parse(r.GetProperty("structuredContent").GetRawText())));
            return (r.TryGetProperty("isError", out var e) && e.GetBoolean(), doc);
        }

        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            try { await run.WaitAsync(TimeSpan.FromSeconds(10)); } catch (Exception) { }
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task ToolList_IsExactlyKap11_WithInputs_AndNothingElse()
    {
        await using var s = new Session(paths);
        var init = await s.Init();
        Assert.Equal("TaktAutomation", init.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        var tools = (await s.Request("tools/list", new { })).GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        Assert.Equal(Kap11.Keys.Order(), tools.Select(t => t.GetProperty("name").GetString()!).Order());
        Assert.Equal(Kap11.Keys.Order(), MosaicTools.Names.Order());
        foreach (var t in tools)
        {
            var (props, req) = Kap11[t.GetProperty("name").GetString()!];
            var schema = t.GetProperty("inputSchema");
            var actual = schema.TryGetProperty("properties", out var p) ? p.EnumerateObject().Select(x => x.Name).ToArray() : [];
            Assert.Equal(props.Order(), actual.Order());
            var required = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).ToArray() : [];
            Assert.Equal(req.Order(), required.Order());
            bool mutation = t.GetProperty("name").GetString() is "mosaic_open_project" or "mosaic_build" or "mosaic_close_project"
                or "mosaic_simulator_connect" or "mosaic_simulator_deploy" or "mosaic_simulator_run" or "mosaic_simulator_halt";
            Assert.Equal(!mutation, t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        }
        // ch. 11: no trust, installation, quit, process start or COM; M4 never switches communication off
        Assert.DoesNotContain(tools, t => t.GetProperty("name").GetString()! is var n &&
            (n.Contains("trust") || n.Contains("install") || n.Contains("quit") || n.Contains("start") || n.Contains("com") || n.Contains("disconnect")));
        // 12.3.1: the restart type is required and the description warns about "none"
        var restart = tools.Single(t => t.GetProperty("name").GetString() == "mosaic_simulator_deploy")
            .GetProperty("inputSchema").GetProperty("properties").GetProperty("restart").GetProperty("description").GetString()!;
        Assert.Contains("none = clears NOTHING", restart);
    }

    [Theory]
    [InlineData("mosaic_simulator_status", "{}")]
    [InlineData("mosaic_simulator_connect", "{}")]
    [InlineData("mosaic_simulator_deploy", """{"buildId":"b","restart":"cold","method":"standard"}""")]
    [InlineData("mosaic_simulator_run", """{"restart":"warm"}""")]
    [InlineData("mosaic_simulator_halt", "{}")]
    [InlineData("mosaic_simulator_operation", """{"operationId":"x"}""")]
    [InlineData("mosaic_simulator_read", """{"names":["x"]}""")]
    [InlineData("mosaic_open_project", """{"groupPath":"W:\\Projects\\K_group.mpr"}""")]
    [InlineData("mosaic_build", """{}""")]
    [InlineData("mosaic_build", """{"changedFiles":["W:\\Projects\\K_group\\P\\lib.ST"],"timeoutSeconds":5}""")]
    [InlineData("mosaic_close_project", """{}""")]
    public async Task EmptyAllowedRoots_MutationsDenied_BeforeAnyIpc(string tool, string args)
    {
        await using var s = new Session(paths);   // no settings.json = empty allowedRoots
        await s.Init();
        var (isError, doc) = await s.Call(tool, JsonSerializer.Deserialize<JsonElement>(args));
        Assert.True(isError);
        Assert.Equal(11, doc.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("PermissionDenied", doc.GetProperty("error").GetProperty("name").GetString());
        Assert.Contains("mcp.allowedRoots", doc.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, doc.GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("mosaic_open_project", """{"groupPath":"relative.mpr"}""")]
    [InlineData("mosaic_project_info", """{"groupPath":"K_group.mpr"}""")]
    [InlineData("mosaic_build_result", """{"buildId":""}""")]
    [InlineData("mosaic_build_diagnostics", """{"buildId":"x","maxItems":-1}""")]
    public async Task InvalidArguments_InvalidInput(string tool, string args)
    {
        File.WriteAllText(paths.SettingsFile, """{"schemaVersion":1,"mcp":{"allowedRoots":["W:\\Projects"]}}""");
        await using var s = new Session(paths);
        await s.Init();
        var (isError, doc) = await s.Call(tool, JsonSerializer.Deserialize<JsonElement>(args));
        Assert.True(isError);
        Assert.Equal((2, "InvalidInput"), (doc.GetProperty("error").GetProperty("code").GetInt32(), doc.GetProperty("error").GetProperty("name").GetString()));
    }

    // ------------------------------------------------------------------------------------------------
    // against a fake Bridge
    // ------------------------------------------------------------------------------------------------

    /// <summary>Fake Bridge serving sequential connections; answers from <paramref name="respond"/> and records methods.</summary>
    private sealed class FakeBridge : IAsyncDisposable
    {
        public readonly List<string> Methods = [];
        private readonly CancellationTokenSource cts = new();
        private readonly Task loop;
        public string Name { get; } = TestPipes.NewName();

        public FakeBridge(Func<string, JsonElement, object> respond) => loop = Task.Run(() => Loop(respond));

        private static object Hello() => new
        {
            instanceId = "fake", pid = Environment.ProcessId,
            processStartTime = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            sessionId = 1, mosaicPath = "x", mosaicVersion = "2026.1(3)", mosaicSha256 = "51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966",
            qualified = true, bridgeVersion = "0.2.0", protocolVersion = 1, codePage = 1250, capabilities = new[] { "project", "build" },
        };

        private async Task Loop(Func<string, JsonElement, object> respond)
        {
            // a listening instance must exist at all times: discovery and ConnectAsync open connections back to back
            var handlers = new List<Task>();
            NamedPipeServerStream Instance() =>
                new(Name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
            var s = Instance();
            while (true)
            {
                try { await s.WaitForConnectionAsync(cts.Token); }
                catch (OperationCanceledException) { await s.DisposeAsync(); break; }
                var connected = s;
                s = Instance();   // before the handler: it may close the connected instance at once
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
                    lock (Methods) Methods.Add(method);
                    var res = method == "hello" ? Hello() : respond(method, prms);
                    var json = res is JsonRpcErrorReply e
                        ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id = doc.RootElement.GetProperty("id"), error = new { code = e.Code, message = e.Message, data = new { name = e.Name } } })
                        : JsonSerializer.Serialize(new { jsonrpc = "2.0", id = doc.RootElement.GetProperty("id"), result = res }, MosaicJsonOptions);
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

    private sealed record JsonRpcErrorReply(int Code, string Name, string Message);

    private static readonly JsonSerializerOptions MosaicJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static object Status(string group) => new
    {
        state = "idle", modal = false, interaction = (object?)null, activeOperationId = (string?)null, activeBuildId = (string?)null,
        project = new { groupPath = group, groupDir = group[..^4], projectName = "K_C1_MIX", projectDir = group[..^4] + @"\K_C1_MIX",
                        projectFile = group[..^4] + @"\K_C1_MIX\K_C1_MIX.mpc", projectEpoch = 4, conflict = false },
    };

    private static BuildFacts CompileFailed(string group)
    {
        var f = F.Ok();
        var gdir = group[..^4];
        return f with
        {
            BuildId = "b-mcp", OperationId = "op-mcp",
            Project = f.Project with { GroupPath = group, GroupDir = gdir, ProjectDir = gdir + @"\K_C1_MIX" },
            Callbacks = new() { Start = true, Link = false, End = true },
            Compile = new() { Hresult = "0x00000001", Errors = 1 },
            Artifact = f.Artifact with { After = F.Before },
            CompilerMessages = new() { Available = true, Raw = $"E11 {gdir.ToUpperInvariant()}\\K_C1_MIX\\LIB.ST|[ST:Chyba] LIB.ST (11): Nedovolený symbol ve výrazu\r\n" },
        };
    }

    private FakeBridge Fake(string group) => new((method, _) => method switch
    {
        "instance.status" => Status(group),
        "build.start" => new { operationId = "op-mcp", buildId = "b-mcp" },
        "project.close" => new { operationId = "op-close" },
        "operation.get" => new { operationId = "op-mcp", kind = "build", state = "completed", result = "ok", buildId = "b-mcp", acceptedAt = "2026-11-25T10:00:00.000Z" },
        "build.get" => MosaicJson.ToNode(CompileFailed(group))!,
        _ => new JsonRpcErrorReply(-32601, "MethodNotFound", method),
    });

    [Fact]
    public async Task BridgeErrors_InvalidParamsAndMethodNotFound_KeepTheirCodes()
    {
        await using var fake = new FakeBridge((method, _) => method == "editor.reload"
            ? new JsonRpcErrorReply(-32602, "InvalidParams", "files: soubor neexistuje")
            : new JsonRpcErrorReply(-32601, "MethodNotFound", method));
        MosaicConnection? open = null;
        for (int i = 0; open is null; i++)   // the fake creates its pipe on another thread
        {
            try { open = await MosaicConnection.OpenAsync(fake.Name, "test", "1", verify: false); }
            catch (MosaicException) when (i < 100) { await Task.Delay(50); }
        }
        await using var c = open;
        var invalid = await Assert.ThrowsAsync<MosaicException>(() => c.EditorReloadAsync(@"W:\g.mpr", "P", [@"W:\a.st"]));
        Assert.Equal(ErrorCodes.InvalidParams, invalid.Code);
        Assert.Contains("neexistuje", invalid.Message);
        var unknown = await Assert.ThrowsAsync<MosaicException>(() => c.StatusAsync());
        Assert.Equal(ErrorCodes.MethodNotFound, unknown.Code);
    }

    [Fact]
    public async Task Build_GroupOutsideAllowedRoots_PermissionDenied_NoBuildStart_ReadsWork()
    {
        File.WriteAllText(paths.SettingsFile, """{"schemaVersion":1,"mcp":{"allowedRoots":["W:\\Allowed"]}}""");
        await using var fake = Fake(@"W:\Outside\K_group.mpr");
        await using var s = new Session(paths);
        await s.Init();
        foreach (var tool in new[] { "mosaic_build", "mosaic_close_project" })
        {
            var (isError, doc) = await s.Call(tool, new { });
            Assert.True(isError, tool);
            Assert.Equal("PermissionDenied", doc.GetProperty("error").GetProperty("name").GetString());
            Assert.Contains(@"W:\Outside\K_group.mpr", doc.GetProperty("error").GetProperty("message").GetString());
        }
        var open = await s.Call("mosaic_open_project", new { groupPath = @"W:\Outside\Other.mpr" });
        Assert.Equal("PermissionDenied", open.Doc.GetProperty("error").GetProperty("name").GetString());
        lock (fake.Methods)
        {
            Assert.DoesNotContain("build.start", fake.Methods);
            Assert.DoesNotContain("project.close", fake.Methods);
            Assert.DoesNotContain("project.open", fake.Methods);
        }
        // reads work
        var info = await s.Call("mosaic_project_info", new { });
        Assert.False(info.IsError);
        Assert.Equal(@"W:\Outside\K_group.mpr", info.Doc.GetProperty("project").GetProperty("groupPath").GetString());
        var list = await s.Call("mosaic_list_instances", new { });
        Assert.False(list.IsError);
        Assert.Single(list.Doc.GetProperty("instances").EnumerateArray());
        var result = await s.Call("mosaic_build_result", new { buildId = "b-mcp" });
        Assert.False(result.IsError);
        Assert.Equal("compileFailed", result.Doc.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task BuildResult_AcceptedBuildStillQueued_IsRunning_NotNotFound()
    {
        const string group = @"W:\Allowed\Fix\K_group.mpr";
        await using var fake = new FakeBridge((method, prms) => method switch
        {
            "instance.status" => new { state = "busy", modal = false, interaction = (object?)null, activeOperationId = "op-q", activeBuildId = "b-q",
                                       project = ((dynamic)Status(group)).project },
            "build.get" => new JsonRpcErrorReply(1003, "NotFound", "unknown buildId"),
            _ => new JsonRpcErrorReply(-32601, "MethodNotFound", method),
        });
        await using var s = new Session(paths);
        await s.Init();
        var (isError, doc) = await s.Call("mosaic_build_result", new { buildId = "b-q" });
        Assert.False(isError, doc.GetRawText());
        Assert.Equal(("running", "queued", "op-q"), (doc.GetProperty("outcome").GetString(), doc.GetProperty("phase").GetString(), doc.GetProperty("operationId").GetString()));
        var other = await s.Call("mosaic_build_result", new { buildId = "b-other" });
        Assert.True(other.IsError);
        Assert.Equal(("NotFound", 2), (other.Doc.GetProperty("error").GetProperty("name").GetString(), other.Doc.GetProperty("error").GetProperty("code").GetInt32()));
    }

    [Fact]
    public async Task BuildResult_BuildQueuedBeforeGate_PendingOperation_IsRunning()
    {
        // The real Bridge sets activeBuildId only from the gate on; a queued build is visible only as the pending operation.
        const string group = @"W:\Allowed\Fix\K_group.mpr";
        await using var fake = new FakeBridge((method, prms) => method switch
        {
            "instance.status" => new { state = "ready", modal = false, interaction = (object?)null, activeOperationId = "op-q", activeBuildId = (string?)null,
                                       project = ((dynamic)Status(group)).project },
            "build.get" => new JsonRpcErrorReply(1003, "NotFound", "unknown buildId"),
            "operation.get" => new { operationId = "op-q", kind = "build", state = "queued", result = (string?)null, buildId = "b-q", acceptedAt = "2026-11-25T10:00:00.000Z" },
            _ => new JsonRpcErrorReply(-32601, "MethodNotFound", method),
        });
        await using var s = new Session(paths);
        await s.Init();
        var (isError, doc) = await s.Call("mosaic_build_result", new { buildId = "b-q" });
        Assert.False(isError, doc.GetRawText());
        Assert.Equal(("running", "queued", "op-q"), (doc.GetProperty("outcome").GetString(), doc.GetProperty("phase").GetString(), doc.GetProperty("operationId").GetString()));
        var other = await s.Call("mosaic_build_result", new { buildId = "b-other" });
        Assert.Equal(("NotFound", true), (other.Doc.GetProperty("error").GetProperty("name").GetString(), other.IsError));
    }

    [Fact]
    public async Task Build_InsideAllowedRoots_SameResultAsCliOperation()
    {
        const string group = @"W:\Allowed\Fix\K_group.mpr";
        File.WriteAllText(paths.SettingsFile, """{"schemaVersion":1,"mcp":{"allowedRoots":["W:\\Allowed"]}}""");
        await using var fake = Fake(group);
        await using var s = new Session(paths);
        await s.Init();
        var (isError, doc) = await s.Call("mosaic_build", new { timeoutSeconds = 30 });
        Assert.False(isError, doc.GetRawText());
        Assert.Equal("compileFailed", doc.GetProperty("outcome").GetString());
        var item = doc.GetProperty("diagnostics").GetProperty("items")[0];
        Assert.Equal(11, item.GetProperty("line").GetInt32());
        lock (fake.Methods) Assert.Single(fake.Methods, m => m == "build.start");

        // the CLI path: the same operation through ClientCommands' implementation
        var cli = new JsonObject();
        int exit = new ClientOperations(paths, cli, _ => { }, null, () => CancellationToken.None)
            .Build(new InstanceSelector(), [], false, TimeSpan.FromSeconds(30));
        Assert.Equal(4, exit);
        Assert.Equal(cli["outcome"]!.ToJsonString(), doc.GetProperty("outcome").GetRawText());
        Assert.Equal(cli["diagnostics"]!.ToJsonString(), JsonNode.Parse(doc.GetProperty("diagnostics").GetRawText())!.ToJsonString());
        Assert.Equal(cli.Select(k => k.Key).Order(), doc.EnumerateObject().Select(p => p.Name).Order());

        var diag = await s.Call("mosaic_build_diagnostics", new { buildId = "b-mcp", maxItems = 0 });
        Assert.Equal(1, diag.Doc.GetProperty("diagnostics").GetProperty("errors").GetInt32());
        Assert.Empty(diag.Doc.GetProperty("diagnostics").GetProperty("items").EnumerateArray());
    }
}
