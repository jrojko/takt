using System.IO.Pipes;
using System.Text.Json;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;

namespace Mosaic.Client;

/// <summary>
/// Typed JSON-RPC 2.0 client of one Bridge instance. Transport: named pipe, one compact JSON message per line
/// (StreamJsonRpc NewLineDelimitedMessageHandler with System.Text.Json). Mutations are never retried automatically (4.6).
/// </summary>
public sealed class MosaicConnection : IAsyncDisposable, IDisposable
{
    public const int ProtocolVersion = 1;
    public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(15);

    private readonly NamedPipeClientStream stream;
    private readonly JsonRpc rpc;

    /// <summary>Keeps error.data as raw JSON: the default deserializes it into CommonErrorData and loses {name, reason} (4.5).</summary>
    private sealed class BridgeRpc(IJsonRpcMessageHandler handler) : JsonRpc(handler)
    {
        protected override Type? GetErrorDetailsDataType(JsonRpcError error) => typeof(JsonElement);
    }

    private MosaicConnection(string pipeName, NamedPipeClientStream stream)
    {
        PipeName = pipeName;
        this.stream = stream;
        var formatter = new SystemTextJsonFormatter();
        formatter.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        var handler = new NewLineDelimitedMessageHandler(stream, stream, formatter) { NewLine = NewLineDelimitedMessageHandler.NewLineStyle.Lf };
        rpc = new BridgeRpc(handler);
        rpc.StartListening();
    }

    public string PipeName { get; }
    public InstanceInfo? Instance { get; private set; }
    public int? ServerPid { get; private set; }
    public bool IsConnected => stream.IsConnected && !rpc.IsDisposed && rpc.Completion is { IsCompleted: false };

    /// <summary>Connects (timeout 1 s by default) and calls hello. Verifies the server PID and process start time (4.2).</summary>
    public static async Task<MosaicConnection> OpenAsync(string pipeName, string clientName, string clientVersion, int connectTimeoutMs = 1000,
                                                         bool verify = true, CancellationToken ct = default)
    {
        NamedPipeClientStream s;
        try { s = PipeNative.Connect(pipeName, connectTimeoutMs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MosaicException(ErrorCodes.ConnectionFailed, Tr($"Connecting to {pipeName} failed: {e.Message}"), inner: e);
        }
        var c = new MosaicConnection(pipeName, s);
        try
        {
            c.ServerPid = PipeNative.ServerProcessId(s);
            c.Instance = await c.CallAsync<InstanceInfo>("hello", new { protocolVersion = ProtocolVersion, client = new { name = clientName, version = clientVersion } }, ct).ConfigureAwait(false);
            if (verify) Verify(c);
            return c;
        }
        catch
        {
            await c.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static void Verify(MosaicConnection c)
    {
        var info = c.Instance!;
        if (c.ServerPid is null || c.ServerPid != info.Pid)
            throw new MosaicException(ErrorCodes.ConnectionFailed, Tr($"{c.PipeName}: the PID of the pipe server ({c.ServerPid}) does not match hello ({info.Pid})."));
        DateTime start;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(info.Pid);
            start = p.StartTime.ToUniversalTime();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new MosaicException(ErrorCodes.ConnectionFailed, Tr($"{c.PipeName}: process {info.Pid} cannot be verified ({e.Message})."));
        }
        if (!DateTime.TryParse(info.ProcessStartTime, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var reported) ||
            Math.Abs((reported - start).TotalSeconds) > 1)
            throw new MosaicException(ErrorCodes.ConnectionFailed, Tr($"{c.PipeName}: the start time of process {info.Pid} does not match hello."));
    }

    /// <summary>Invokes a method with named parameters. Bridge errors become <see cref="MosaicException"/>.</summary>
    public async Task<T> CallAsync<T>(string method, object? parameters, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? DefaultCallTimeout);
        try
        {
            // Cancelling the token only asks the server to cancel: StreamJsonRpc then still waits for its answer, for ever when
            // Mosaic does not respond. WaitAsync ends the call here; the abandoned task ends when the connection is closed.
            var pending = rpc.InvokeWithParameterObjectAsync<JsonElement>(method, parameters ?? new { }, cts.Token);
            _ = pending.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            var r = await pending.WaitAsync(cts.Token).ConfigureAwait(false);
            return typeof(T) == typeof(JsonElement) ? (T)(object)r.Clone() : MosaicJson.Deserialize<T>(r);
        }
        catch (RemoteInvocationException e)
        {
            string? reason = null;
            if (e.ErrorData is JsonElement d && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("reason", out var rr) && rr.ValueKind == JsonValueKind.String)
                reason = rr.GetString();
            else if (e.DeserializedErrorData is JsonElement d2 && d2.ValueKind == JsonValueKind.Object && d2.TryGetProperty("reason", out var r2) && r2.ValueKind == JsonValueKind.String)
                reason = r2.GetString();
            throw new MosaicException(e.ErrorCode, e.Message, reason, inner: e);
        }
        catch (RemoteMethodNotFoundException e)
        {
            // StreamJsonRpc uses this type for MethodNotFound and also for InvalidParams (ch. 10: exit 3 and 2)
            throw new MosaicException(e.ErrorCode is { } code ? (int)code : ErrorCodes.MethodNotFound, e.Message, inner: e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new MosaicException(ErrorCodes.Timeout, Tr($"{method}: the Bridge did not answer in time."), inner: e);
        }
        catch (Exception e) when (e is ConnectionLostException or ObjectDisposedException or IOException)
        {
            throw new MosaicException(ErrorCodes.ConnectionLost, Tr($"{method}: the connection to the Bridge was interrupted ({e.Message})."), inner: e);
        }
    }

    // ---- methods
    public Task<InstanceStatus> StatusAsync(CancellationToken ct = default) => CallAsync<InstanceStatus>("instance.status", new { }, ct);
    public Task<OperationInfo> OperationGetAsync(string operationId, CancellationToken ct = default) => CallAsync<OperationInfo>("operation.get", new { operationId }, ct);
    public Task<JsonElement> OperationCancelAsync(string operationId, CancellationToken ct = default) => CallAsync<JsonElement>("operation.cancel", new { operationId }, ct);
    public Task<JsonElement> BuildGetRawAsync(string buildId, CancellationToken ct = default) => CallAsync<JsonElement>("build.get", new { buildId }, ct);
    public async Task<BuildFacts> BuildGetAsync(string buildId, CancellationToken ct = default) => MosaicJson.Deserialize<BuildFacts>(await BuildGetRawAsync(buildId, ct).ConfigureAwait(false));
    public async Task<List<BuildFacts>> BuildListAsync(int limit, CancellationToken ct = default)
    {
        var e = await CallAsync<JsonElement>("build.list", new { limit }, ct).ConfigureAwait(false);
        return e.EnumerateArray().Select(MosaicJson.Deserialize<BuildFacts>).ToList();
    }

    public Task<MutationAccepted> ProjectOpenAsync(string groupPath, string? projectName, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("project.open", projectName is null ? new { groupPath } : new { groupPath, projectName }, ct);
    public Task<MutationAccepted> ProjectSelectAsync(string projectName, CancellationToken ct = default) => CallAsync<MutationAccepted>("project.select", new { projectName }, ct);
    public Task<MutationAccepted> ProjectCloseAsync(CancellationToken ct = default) => CallAsync<MutationAccepted>("project.close", new { }, ct);
    public Task<MutationAccepted> AppQuitAsync(CancellationToken ct = default) => CallAsync<MutationAccepted>("app.quit", new { }, ct);
    /// <summary>editor.reload (4.4): the editors take over the content on disk; unsaved editor changes of these files are lost.</summary>
    public Task<MutationAccepted> EditorReloadAsync(string groupPath, string projectName, IReadOnlyList<string> files, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("editor.reload", new { expected = new { groupPath, projectName }, files }, ct);
    // ---- simulator (M4)
    public Task<SimulatorStatus> SimulatorStatusAsync(CancellationToken ct = default) => CallAsync<SimulatorStatus>("simulator.status", new { }, ct);
    public Task<MutationAccepted> SimulatorConnectAsync(string groupPath, string projectName, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("simulator.connect", new { expected = new { groupPath, projectName } }, ct);
    public Task<MutationAccepted> SimulatorDeployAsync(string buildId, string groupPath, string projectName, SimulatorArtifact artifact,
                                                       string restart, bool run, string method, string? ifOnlineUnavailable,
                                                       string? ifProgramNameDiffers = null, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("simulator.deploy", ifProgramNameDiffers is null
            ? new
            {
                buildId, expected = new { groupPath, projectName }, artifact = new { path = artifact.Path, size = artifact.Size, mtime = artifact.Mtime },
                restart, run, method, ifOnlineUnavailable,
            }
            : new
            {
                buildId, expected = new { groupPath, projectName }, artifact = new { path = artifact.Path, size = artifact.Size, mtime = artifact.Mtime },
                restart, run, method, ifOnlineUnavailable, ifProgramNameDiffers,
            } as object, ct);
    public Task<MutationAccepted> SimulatorRunAsync(string restart, string groupPath, string projectName, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("simulator.run", new { restart, expected = new { groupPath, projectName } }, ct);
    public Task<MutationAccepted> SimulatorHaltAsync(string groupPath, string projectName, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("simulator.halt", new { expected = new { groupPath, projectName } }, ct);
    // ---- physical PLC (Bridge 0.7.0, capability plc.deploy)
    public Task<PlcStatus> PlcStatusAsync(CancellationToken ct = default) => CallAsync<PlcStatus>("plc.status", new { }, ct);
    /// <summary>plc.deploy: always method "standard"; target = the target the client checked (allow-list, .PLC, IDENT).</summary>
    public Task<MutationAccepted> PlcDeployAsync(string buildId, string groupPath, string projectName, SimulatorArtifact artifact, PlcTarget target,
                                                 string restart, bool run, string ifProgramNameDiffers, CancellationToken ct = default) =>
        CallAsync<MutationAccepted>("plc.deploy", new
        {
            buildId, expected = new { groupPath, projectName }, artifact = new { path = artifact.Path, size = artifact.Size, mtime = artifact.Mtime },
            target = new { address = target.Address, port = target.Port }, restart, run, method = "standard", ifProgramNameDiffers,
        }, ct);

    /// <summary>Capability of a Bridge that knows build.start mode "full" ("Přeložit vše", Bridge 0.6.7); an older one ignores mode.</summary>
    public const string FullBuildCapability = "build.full";
    /// <summary>A failed editor refresh aborts build.start before compilation.</summary>
    public const string CheckedReloadCapability = "build.checkedReload";

    public Task<MutationAccepted> BuildStartAsync(string groupPath, string projectName, IReadOnlyList<string>? changedFiles, CancellationToken ct = default) =>
        BuildStartAsync(groupPath, projectName, changedFiles, full: false, ct);

    /// <param name="full">"Přeložit vše" instead of the standard build; send it only to a Bridge with <see cref="FullBuildCapability"/></param>
    public Task<MutationAccepted> BuildStartAsync(string groupPath, string projectName, IReadOnlyList<string>? changedFiles, bool full, CancellationToken ct = default)
    {
        var p = new System.Text.Json.Nodes.JsonObject { ["expected"] = new System.Text.Json.Nodes.JsonObject { ["groupPath"] = groupPath, ["projectName"] = projectName } };
        if (changedFiles is { Count: > 0 }) p["changedFiles"] = new System.Text.Json.Nodes.JsonArray(changedFiles.Select(f => (System.Text.Json.Nodes.JsonNode?)f).ToArray());
        if (full) p["mode"] = "full";
        return CallAsync<MutationAccepted>("build.start", p, ct);
    }

    public void Dispose()
    {
        rpc.Dispose();
        stream.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
