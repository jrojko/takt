using System.Diagnostics;
using System.Text.Json.Nodes;
using Mosaic.Client;

namespace TaktAutomation;

/// <summary>
/// Operations over the Bridge IPC shared by the CLI and the MCP server: one implementation,
/// both front ends get the same <c>result</c> object. Every operation fills <see cref="Result"/> (also partially before an
/// error, e.g. <c>operationId</c> on a timeout) and returns the exit code of ch. 10, or throws
/// <see cref="MosaicException"/>, <see cref="UserException"/> or <see cref="ExitException"/>.
/// Mutations are never retried; after a lost connection only operation.get / build.get are polled (4.6).
/// </summary>
/// <param name="info">human readable progress (CLI: stdout or stderr with --json; MCP: stderr)</param>
/// <param name="log">verbose diagnostics (stderr) or null</param>
/// <param name="armCancel">called where a long operation starts; returns the token that requests operation.cancel
/// (CLI: Ctrl+C, MCP: cancellation of the request)</param>
internal sealed partial class ClientOperations(AppPaths paths, JsonObject result, Action<string> info, Action<string>? log, Func<CancellationToken> armCancel)
{
    public const string ClientName = "TaktAutomation";
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);
    private CancellationToken cancel;

    public JsonObject Result => result;

    /// <summary>Raised for a terminal state that is not an error of the Bridge (timeout 7, user abort 8, unknown 9).</summary>
    public sealed class ExitException(int exitCode, string name, string message) : Exception(message)
    {
        public int ExitCode { get; } = exitCode;
        public string Name { get; } = name;
    }

    private bool CancelRequested => cancel.IsCancellationRequested;
    private void Log(string s) => log?.Invoke(s);
    private void ArmCancel() => cancel = armCancel();
    private static T Sync<T>(Task<T> t) => t.GetAwaiter().GetResult();

    // ------------------------------------------------------------------------------------------------
    // exit codes (ch. 10)
    // ------------------------------------------------------------------------------------------------
    public static int ExitForError(int code) => code switch
    {
        ErrorCodes.InstanceAmbiguous or ErrorCodes.InvalidParams or ErrorCodes.InvalidRequest or ErrorCodes.ParseError or ErrorCodes.NotFound => 2,
        ErrorCodes.InstanceNotFound or ErrorCodes.Unsupported or ErrorCodes.ConnectionFailed or ErrorCodes.ProtocolMismatch
            or ErrorCodes.MethodNotFound or ErrorCodes.Timeout or ErrorCodes.ConnectionLost => 3,
        ErrorCodes.Busy or ErrorCodes.InteractionRequired or ErrorCodes.GroupOpen or ErrorCodes.StaleProject or ErrorCodes.NoProject
            or ErrorCodes.Closing or ErrorCodes.OnlineChangeUnavailable or ErrorCodes.ProgramNameMismatch => 10,
        ErrorCodes.PermissionDenied => 11,
        _ => 1,
    };

    public static int ExitForOutcome(string outcome) => outcome switch
    {
        Outcomes.Succeeded => 0,
        Outcomes.CompileFailed => 4,
        Outcomes.Rejected => 5,
        Outcomes.IntegrationFailed => 6,
        Outcomes.Cancelled => 8,
        Outcomes.Running => 0,
        _ => 9,
    };

    public static TimeSpan ParseDuration(string s)
    {
        s = s.Trim();
        double Num(string x) => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0
            ? v : throw new UserException(Tr($"Invalid duration '{s}' (e.g. 300s, 5m, 1500ms)."));
        if (s.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) return TimeSpan.FromMilliseconds(Num(s[..^2]));
        if (s.EndsWith('s')) return TimeSpan.FromSeconds(Num(s[..^1]));
        if (s.EndsWith('m')) return TimeSpan.FromMinutes(Num(s[..^1]));
        if (s.EndsWith('h')) return TimeSpan.FromHours(Num(s[..^1]));
        return TimeSpan.FromSeconds(Num(s));
    }

    // ------------------------------------------------------------------------------------------------
    // connection helpers
    // ------------------------------------------------------------------------------------------------
    private (DiscoveredInstance Inst, MosaicConnection Conn) Connect(InstanceSelector sel)
    {
        try { return Sync(InstanceDiscovery.ConnectAsync(sel, ClientName, Known.Version, Log)); }
        catch (MosaicException e) when (e.Code == ErrorCodes.InstanceAmbiguous && e.Data2 is List<DiscoveredInstance> list)
        {
            result["candidates"] = new JsonArray(list.Select(InstanceJson).ToArray());
            throw;
        }
    }

    private static JsonNode InstanceJson(DiscoveredInstance i)
    {
        var o = (JsonObject)MosaicJson.ToNode(i.Info)!;
        o["pipe"] = i.PipeName;
        o["state"] = i.Status?.State;
        o["project"] = i.Status?.Project is { } p ? MosaicJson.ToNode(p) : null;
        return o;
    }

    private void SetResult(JsonObject o)
    {
        foreach (var kv in o) result[kv.Key] = kv.Value?.DeepClone();
    }

    /// <summary>
    /// Polls operation.get every 200 ms until the operation completes. After a lost connection it reconnects to the same
    /// instance and continues polling; the mutation itself is never sent again. Returns null when Mosaic exited.
    /// </summary>
    private OperationInfo? WaitOperation(ref MosaicConnection conn, DiscoveredInstance inst, string opId, DateTime deadline, out bool timedOut, StartupDialogs? startup = null)
    {
        timedOut = false;
        bool cancelSent = false;
        DateTime cancelDeadline = DateTime.MaxValue;
        OperationInfo? last = null;
        string? shownDialog = null;
        while (true)
        {
            if (CancelRequested && !cancelSent)
            {
                cancelSent = true;
                cancelDeadline = DateTime.UtcNow.AddSeconds(5);
                try
                {
                    var r = Sync(conn.OperationCancelAsync(opId));
                    info(Tr($"Interrupted: operation.cancel → {r.GetProperty("effect").GetString()}"));
                }
                catch (MosaicException e) { info(Tr($"operation.cancel failed: {e.Message}")); }
            }
            try
            {
                last = Sync(conn.OperationGetAsync(opId));
            }
            catch (MosaicException e) when (e.Code is ErrorCodes.ConnectionLost or ErrorCodes.Timeout or ErrorCodes.ConnectionFailed)
            {
                Log(Tr($"connection interrupted ({e.Message}), connecting again"));
                if (!InstanceDiscovery.IsAlive(inst.Info)) return null;
                conn.Dispose();
                try { conn = Sync(MosaicConnection.OpenAsync(inst.PipeName, ClientName, Known.Version)); }
                catch (MosaicException) { Thread.Sleep(Poll); if (!InstanceDiscovery.IsAlive(inst.Info)) return null; }
                continue;
            }
            if (last.Completed) return last;
            var dialog = last.Interaction?.Describe();
            if (dialog is not null && dialog != shownDialog)
                info(Tr($"Mosaic is waiting for the dialog {dialog}; it is not confirmed, close it in Mosaic."));
            shownDialog = dialog;
            if (last.State == "queued" && startup?.CloseKnownDialog() is { } closed)
                info(Tr($"Closing the verified startup window of Mosaic: {closed}."));
            if (cancelSent && DateTime.UtcNow > cancelDeadline) return last;
            if (DateTime.UtcNow > deadline) { timedOut = true; return last; }
            Thread.Sleep(Poll);
        }
    }

    private void PutOperation(OperationInfo? op)
    {
        if (op is not null) result["operation"] = MosaicJson.ToNode(op);
    }

    /// <summary>Completed operation with result failed → the Bridge error of the operation.</summary>
    private static void ThrowIfFailed(OperationInfo op)
    {
        if (op.Result == "failed" && op.Error is { } e) throw new MosaicException(e.Code, e.Message, e.Reason);
        if (op.Result == "cancelled") throw new ExitException(8, "Cancelled", Tr("The operation was cancelled."));
    }

    /// <summary>Sends a mutation once. A lost connection or timeout after sending means uncertain delivery (exit 9).</summary>
    private static MutationAccepted StartMutation(MosaicConnection conn, Func<MosaicConnection, Task<MutationAccepted>> start)
    {
        try { return Sync(start(conn)); }
        catch (MosaicException e) when (e.Code is ErrorCodes.ConnectionLost or ErrorCodes.Timeout)
        {
            throw new ExitException(9, "Unknown", Tr($"Uncertain delivery of the mutation ({e.Message}). The mutation is not repeated automatically; check the state with info / build list."));
        }
    }

    // ------------------------------------------------------------------------------------------------
    // instances, info, start
    // ------------------------------------------------------------------------------------------------
    public int Instances()
    {
        var found = Sync(InstanceDiscovery.DiscoverAsync(ClientName, Known.Version, Log));
        result["instances"] = new JsonArray(found.Select(InstanceJson).ToArray());
        info(Tr($"Mosaic instances with the Bridge: {found.Count}"));
        foreach (var i in found)
            info($"  PID {i.Info.Pid}  {i.Info.MosaicVersion}  {i.Status?.State,-7} {i.Status?.Project?.GroupPath ?? Tr("(no project)")}" +
                 $"{(i.Status?.Project is { } p ? " : " + p.ProjectName : "")}  [{i.Info.InstanceId}]");
        return 0;
    }

    public int Info(InstanceSelector sel)
    {
        var (inst, conn) = Connect(sel);
        using (conn)
        {
            var st = Sync(conn.StatusAsync());
            result["instance"] = MosaicJson.ToNode(conn.Instance);
            SetResult((JsonObject)MosaicJson.ToNode(st)!);
            info($"Instance PID {inst.Info.Pid} [{inst.Info.InstanceId}] Mosaic {inst.Info.MosaicVersion}, Bridge {inst.Info.BridgeVersion}");
            info(Tr($"State: {st.State}{(st.Modal ? Tr($", MODAL window {(st.Interaction?.Describe())}") : "")}"));
            info(st.Project is { } p ? Tr($"Project: {p.GroupPath} : {p.ProjectName} (epoch {p.ProjectEpoch}{(p.Conflict ? Tr(", CONFLICT") : "")})") : Tr("Project: none"));
            if (st.IoConfigMode is { } mode) info(Tr($"IO configuration mode: {(mode == "ioConfigurator" ? "IOConfigurator" : "SelectPlc")}"));
            if (st.ActiveOperationId is not null) info(Tr($"Active operation: {st.ActiveOperationId}"));
            if (st.ActiveBuildId is not null) info(Tr($"Active build: {st.ActiveBuildId}"));
        }
        return 0;
    }

    public int Start(string mosaicDir, string? group, string? project, TimeSpan timeout, bool dismissStartupDialogs, string? monitor = null)
    {
        var exe = Path.Combine(Bridge.BridgeInstaller.ResolveMosaicDir(mosaicDir), "Mosaic.exe");
        if (!File.Exists(exe)) throw new UserException(Tr($"Mosaic.exe not found: {exe}"));
        if (dismissStartupDialogs && !Known.MosaicSha256.ContainsKey(Util.Sha256File(exe)))
            throw new MosaicException(ErrorCodes.Unsupported, Tr("Closing startup windows automatically requires a verified version of Mosaic.exe."));
        // --group on a qualified Mosaic: open through the startup dialog, the only path that switches the IO configuration
        // mode. The target goes first into the MRU list the dialog shows, as Mosaic does after an open.
        PickerTarget? target = null;
        if (group is not null && Known.MosaicSha256.ContainsKey(Util.Sha256File(exe)))
        {
            target = PickerTarget.Resolve(group, project);
            if (target.WriteMru()) Log($"MRUProjects: Item0 = {target.PlcPath}");
        }
        // ShellExecute: Mosaic must not inherit the console handles of the CLI (a caller reading our stdout would wait for Mosaic)
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        using var p = Process.Start(psi)
            ?? throw new UserException(Tr("Mosaic.exe cannot be started."), 1);
        info(Tr($"Started Mosaic PID {p.Id}, waiting for the Bridge (at most 60 s)…"));
        var sw = Stopwatch.StartNew();
        DiscoveredInstance? inst = null;
        while (sw.Elapsed < TimeSpan.FromSeconds(60) && !p.HasExited)
        {
            inst = Sync(InstanceDiscovery.DiscoverAsync(ClientName, Known.Version, Log)).FirstOrDefault(i => i.Info.Pid == p.Id);
            if (inst is not null) break;
            Thread.Sleep(500);
        }
        if (inst is null)
            throw new MosaicException(ErrorCodes.InstanceNotFound, p.HasExited ? Tr("Mosaic ended before the Bridge pipe appeared.") :
                Tr("The Bridge pipe did not appear within 60 s (the Bridge is not installed or is inactive, see doctor)."));
        result["instance"] = MosaicJson.ToNode(inst.Info);
        info(Tr($"Bridge ready in {sw.ElapsedMilliseconds} ms [{inst.Info.InstanceId}]"));
        if (group is null && !dismissStartupDialogs && monitor is null) return 0;
        if (dismissStartupDialogs && (!inst.Info.Qualified || !Known.MosaicSha256.ContainsKey(inst.Info.MosaicSha256)))
            throw new MosaicException(ErrorCodes.Unsupported, Tr("Closing startup windows automatically requires a verified version of Mosaic.exe."));
        if (target is not null && (!inst.Info.Qualified || !Known.MosaicSha256.ContainsKey(inst.Info.MosaicSha256))) target = null;
        var startup = dismissStartupDialogs || target is not null ? new StartupDialogs(p.Id, dismissStartupDialogs, target) : null;
        var c = Sync(MosaicConnection.OpenAsync(inst.PipeName, ClientName, Known.Version));
        try
        {
            var deadline = DateTime.UtcNow + timeout;
            WaitForStartup(c, p, startup, deadline, 15);
            int exit = 0;
            if (startup?.ProjectPicked == true && WaitForPickedProject(c, p, target!, deadline) is { } opened)
            {
                result["project"] = MosaicJson.ToNode(opened);
                result["openedBy"] = "startupDialog";
                PrintProject(opened);
            }
            else if (group is not null)
            {
                if (startup?.PickFailure is { } why) info(Tr($"The project was not opened from the startup window ({why}), opening it through COM."));
                exit = OpenProject(ref c, inst, Path.GetFullPath(group), project, timeout, startup);
            }
            if (exit == 0 && group is not null && startup is not null)
                WaitForStartup(c, p, startup, DateTime.UtcNow.AddSeconds(20), 6);
            if (exit == 0 && monitor is not null)
            {
                bool monitorPlaced = MosaicStartupPlacement.TryPlace(p.Id, monitor, out var reason);
                result["monitorPlaced"] = monitorPlaced;
                if (!monitorPlaced)
                    info(Tr($"The Mosaic window could not be placed on the monitor '{monitor}': {reason}."));
            }
            return exit;
        }
        finally { c.Dispose(); }
    }

    /// <summary>After OK in the startup dialog: the opened project once it is the target, null when another or none opened.</summary>
    private ProjectInfo? WaitForPickedProject(MosaicConnection conn, Process mosaic, PickerTarget target, DateTime deadline)
    {
        while (true)
        {
            if (mosaic.HasExited) throw new MosaicException(ErrorCodes.InstanceNotFound, Tr("Mosaic ended while the project was being opened."));
            var st = Sync(conn.StatusAsync());
            // the group opens first (OnGroupChanged) and the project a moment later: an empty project name is not a result yet
            if (st.Project is { } pr && pr.ProjectName.Length > 0)
            {
                if (string.Equals(Path.GetFullPath(pr.GroupPath), target.GroupPath, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(pr.ProjectName, target.Project, StringComparison.OrdinalIgnoreCase)) return pr;
                info(Tr($"Another project was opened from the startup window: {pr.GroupPath} : {pr.ProjectName}."));
                return null;
            }
            if (DateTime.UtcNow > deadline)
            {
                info(Tr("The project selected in the startup window was not opened in time."));
                return null;
            }
            Thread.Sleep(500);
        }
    }

    private void WaitForStartup(MosaicConnection conn, Process mosaic, StartupDialogs? startup, DateTime deadline,
                                int stableSeconds)
    {
        DateTime? readySince = null;
        string? shown = null;
        while (true)
        {
            if (mosaic.HasExited) throw new MosaicException(ErrorCodes.InstanceNotFound, Tr("Mosaic ended during the start."));
            var closed = startup?.CloseKnownDialog();
            if (closed is not null)
                info(startup!.LastWasPick ? Tr($"Startup window of Mosaic {closed}.") : Tr($"Closing the verified startup window of Mosaic: {closed}."));
            var st = Sync(conn.StatusAsync());
            var now = DateTime.UtcNow;
            if (st.Modal || closed is not null) readySince = null;
            else
            {
                readySince ??= now;
                // The project picker can appear well after the Bridge pipe becomes available (15 s and more on a cold start);
                // with a project to pick it is waited for longer, without it the project is opened over COM.
                int stability = startup?.ProjectPickerDismissed == true || startup?.ProjectPicked == true ? 2 :
                    startup?.AwaitsPicker == true ? Math.Max(stableSeconds, 45) : stableSeconds;
                if (startup is null || now - readySince >= TimeSpan.FromSeconds(stability)) return;
            }
            var w = st.Interaction?.Describe() ?? "";
            if (st.Modal && w != shown && w.Length > 0)
            {
                info(Tr($"Mosaic shows the modal window {w}."));
                shown = w;
            }
            if (!st.Modal) shown = null;
            if (now > deadline)
            {
                if (!st.Modal) throw new MosaicException(ErrorCodes.Timeout, Tr("Mosaic did not settle in time after the start."));
                result["interaction"] = MosaicJson.ToNode(st.Interaction);
                throw new MosaicException(ErrorCodes.InteractionRequired, Tr($"Mosaic is waiting for the user (modal window {w})."));
            }
            Thread.Sleep(500);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // project open/select/info/close
    // ------------------------------------------------------------------------------------------------
    public int ProjectOpen(InstanceSelector sel, string groupPath, string? project, TimeSpan timeout)
    {
        var (inst, conn) = Connect(sel);
        try { return OpenProject(ref conn, inst, Path.GetFullPath(groupPath), project, timeout); }
        finally { conn.Dispose(); }
    }

    public int CurrentEditorWindow()
    {
        var current = EditorWindow.Foreground();
        if (EditorWindow.IsEditorWindow(current.Window, current.Pid))
        {
            result["window"] = current.Window.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
            result["pid"] = current.Pid;
        }
        return 0;
    }

    public int ReturnToEditor(InstanceSelector sel, nint window, uint pid)
    {
        var (inst, conn) = Connect(sel);
        using (conn)
        {
            var st = Sync(conn.StatusAsync());
            if (st.Modal || st.State != "idle") return 0;
            result["restored"] = EditorWindow.ReturnToEditor(window, pid, inst.Info.Pid);
            return 0;
        }
    }

    public int ProjectSelect(InstanceSelector sel, string name, TimeSpan timeout)
    {
        var (inst, conn) = Connect(sel);
        try { return RunMutation(ref conn, inst, c => c.ProjectSelectAsync(name), Tr($"Selecting the project {name}"), timeout); }
        finally { conn.Dispose(); }
    }

    /// <param name="guard">checked against the open project before the mutation is sent (MCP allowedRoots); null = no check</param>
    public int ProjectClose(InstanceSelector sel, TimeSpan timeout, Action<ProjectInfo?>? guard = null)
    {
        var (inst, conn) = Connect(sel);
        try
        {
            if (guard is not null) guard(Sync(conn.StatusAsync()).Project);
            return RunMutation(ref conn, inst, c => c.ProjectCloseAsync(), Tr("Closing the project group"), timeout);
        }
        finally { conn.Dispose(); }
    }

    public int ProjectInfo(InstanceSelector sel)
    {
        var (_, conn) = Connect(sel);
        using (conn)
        {
            var st = Sync(conn.StatusAsync());
            result["instanceId"] = conn.Instance!.InstanceId;
            result["project"] = st.Project is null ? null : MosaicJson.ToNode(st.Project);
            PrintProject(st.Project);
        }
        return 0;
    }

    private void PrintProject(ProjectInfo? p) =>
        info(p is null ? Tr("Project: none") : Tr($"Project: {p.GroupPath} : {p.ProjectName}  ({p.ProjectDir}, epoch {p.ProjectEpoch}{(p.Conflict ? Tr(", CONFLICT") : "")})"));

    public int EditorReload(InstanceSelector sel, IReadOnlyList<string> files, TimeSpan timeout)
    {
        var (inst, conn) = Connect(sel);
        try
        {
            var st = Sync(conn.StatusAsync());
            if (st.Project is not { } p) throw new MosaicException(ErrorCodes.NoProject, Tr("No project is open in the instance."));
            result["files"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray());
            return RunMutation(ref conn, inst, c => c.EditorReloadAsync(p.GroupPath, p.ProjectName, files), Tr($"Reloading files in the editors: {files.Count}"), timeout);
        }
        finally { conn.Dispose(); }
    }

    private int OpenProject(ref MosaicConnection conn, DiscoveredInstance inst, string group, string? project, TimeSpan timeout, StartupDialogs? startup = null) =>
        RunMutation(ref conn, inst, c => c.ProjectOpenAsync(group, project),
            Tr($"Opening {group}{(project is null ? "" : " : " + project)}"), timeout, startup);

    private int RunMutation(ref MosaicConnection conn, DiscoveredInstance inst, Func<MosaicConnection, Task<MutationAccepted>> start, string what, TimeSpan timeout, StartupDialogs? startup = null)
    {
        ArmCancel();
        info(what + "…");
        var acc = StartMutation(conn, start);
        result["operationId"] = acc.OperationId;
        var op = WaitOperation(ref conn, inst, acc.OperationId, DateTime.UtcNow + timeout, out bool timedOut, startup);
        PutOperation(op);
        if (op is null) throw new ExitException(9, "Unknown", Tr("Mosaic ended (mosaicExited), the result of the operation is not known."));
        if (CancelRequested) throw new ExitException(8, "Cancelled", Tr($"Interrupted by the user, the state of the operation is {op.State}."));
        if (timedOut) throw new ExitException(7, "Timeout", Tr($"Waiting timed out; the operation {acc.OperationId} continues in the state {op.State}."));
        ThrowIfFailed(op);
        var st = Sync(conn.StatusAsync());
        result["project"] = st.Project is null ? null : MosaicJson.ToNode(st.Project);
        PrintProject(st.Project);
        return 0;
    }

    // ------------------------------------------------------------------------------------------------
    // build, build status, build list, diagnostics, cancel
    // ------------------------------------------------------------------------------------------------

    /// <param name="guard">checked against the open project before build.start is sent (MCP allowedRoots); null = no check</param>
    /// <param name="full">"Přeložit vše" (úplný překlad aktuálního projektu) místo standardního překladu</param>
    /// <param name="requireCheckedReload">Refuse changed files on a Bridge that may silently skip a failed reload.</param>
    public int Build(InstanceSelector sel, IReadOnlyList<string> changed, bool noWait, TimeSpan timeout, Action<ProjectInfo>? guard = null,
        bool full = false, bool requireCheckedReload = false)
    {
        ArmCancel();
        var (inst, conn) = Connect(sel);
        try
        {
            var st = Sync(conn.StatusAsync());
            if (st.Project is not { } p) throw new MosaicException(ErrorCodes.NoProject, Tr("No project is open in the instance."));
            guard?.Invoke(p);
            if (requireCheckedReload && changed.Count > 0 && !conn.Instance!.Capabilities.Contains(MosaicConnection.CheckedReloadCapability))
                throw new MosaicException(ErrorCodes.Unsupported,
                    Tr($"TaktBridge {conn.Instance.BridgeVersion} cannot verify that changed files were loaded. Update TaktBridge.dll (bridge install). Nothing was compiled."));
            // an older Bridge ignores mode: "full" must not end as a standard build without anybody noticing
            if (full && !conn.Instance!.Capabilities.Contains(MosaicConnection.FullBuildCapability))
                throw new MosaicException(ErrorCodes.Unsupported,
                    Tr($"TaktBridge {conn.Instance.BridgeVersion} in this instance does not support a full build (Build all): update TaktBridge.dll (bridge install). Nothing was compiled."));
            info($"Build {p.GroupPath} : {p.ProjectName} ({(full ? Tr("full build, Build all") : Tr("standard build"))}){(changed.Count > 0 ? Tr($", changed files: {changed.Count}") : "")}");
            var sw = Stopwatch.StartNew();
            // expected = the project just checked: the Bridge refuses with StaleProject if it changed meanwhile (3.6)
            var acc = StartMutation(conn, c => c.BuildStartAsync(p.GroupPath, p.ProjectName, changed, full));
            result["operationId"] = acc.OperationId;
            result["buildId"] = acc.BuildId;
            info(Tr($"Accepted: operation {acc.OperationId}, build {acc.BuildId}"));
            if (noWait) return 0;
            var op = WaitOperation(ref conn, inst, acc.OperationId, DateTime.UtcNow + timeout, out bool timedOut);
            PutOperation(op);
            if (op is null)
            {
                result["outcome"] = Outcomes.Unknown;
                result["reason"] = "mosaicExited";
                throw new ExitException(9, "Unknown", Tr("Mosaic ended during the build (mosaicExited)."));
            }
            if (CancelRequested)
            {
                TryReport(conn, acc.BuildId!);
                throw new ExitException(8, "Cancelled", Tr($"Interrupted by the user, the state of the operation is {op.State}."));
            }
            if (timedOut) throw new ExitException(7, "Timeout", Tr($"Waiting timed out ({timeout.TotalSeconds:0} s); the build {acc.BuildId} continues, state: build status {acc.BuildId}."));
            ThrowIfFailed(op);
            var facts = Sync(conn.BuildGetAsync(acc.BuildId!));
            var (report, cls) = BuildReport.Create(facts, conn.Instance, mosaicRunning: true, paths.BuildsDir);
            result.Remove("operation");
            SetResult(report);
            PrintReport(report, sw.ElapsedMilliseconds);
            return ExitForOutcome(cls.Outcome);
        }
        finally { conn.Dispose(); }
    }

    private void TryReport(MosaicConnection conn, string buildId)
    {
        try
        {
            var (report, _) = BuildReport.Create(Sync(conn.BuildGetAsync(buildId)), conn.Instance, true, paths.BuildsDir, writeManifest: false);
            result["build"] = report;
        }
        catch (MosaicException) { }
    }

    private void PrintReport(JsonObject r, long? clientMs = null)
    {
        info(Tr($"Result: {r["outcome"]}{(r["reason"] is { } re ? " / " + re : "")} (compilerOutcome {(r["compilerOutcome"]?.ToString() ?? "-")}, origin {r["origin"]}, {r["durationMs"]} ms{(clientMs is null ? "" : Tr($", client {clientMs} ms"))})"));
        var d = r["diagnostics"]!.AsObject();
        info(Tr($"Diagnostics: errors {d["errors"]}, warnings {d["warnings"]}"));
        foreach (var i in d["items"]!.AsArray())
        {
            // file(line[,column]): severity code: message – the line format of the VS Code problemMatcher in examplesscode
            var loc = i!["file"] is { } f ? $"{f}{(i["line"] is { } l ? $"({l}{(i["column"] is { } col ? $",{col}" : "")})" : "")}: " : "";
            info($"  [{i["source"]}] {loc}{i["severity"]}{(i["code"] is { } c ? " " + c : "")}: {i["message"]}");
        }
        if (r["artifact"] is JsonObject art) info(Tr($"Artifact: {art["path"]} ({art["size"]} B, SHA-256 {art["sha256"]})"));
        if (r["codeBytes"] is { } code) info(Tr($"Program code: {code} B"));
        if (r["manifestFile"] is { } m) info($"Manifest: {m}");
    }

    public int BuildStatus(InstanceSelector sel, string buildId)
    {
        var (_, conn) = Connect(sel);
        using (conn)
        {
            BuildFacts facts;
            try { facts = Sync(conn.BuildGetAsync(buildId)); }
            catch (MosaicException e) when (e.Code == ErrorCodes.NotFound)
            {
                // An accepted API build gets its facts only at OnStartCompiling; until then build.get answers NotFound. The
                // build is still known – as activeBuildId (from the gate on) or as the pending build operation (queued, before
                // the gate) – so it is reported as running (6.2 rule 1), not as unknown: a caller must not mistake the queued
                // build for a lost one and start another (4.6).
                var st = Sync(conn.StatusAsync());
                bool known = string.Equals(st.ActiveBuildId, buildId, StringComparison.OrdinalIgnoreCase);
                if (!known && st.ActiveOperationId is not null)
                {
                    OperationInfo? op = null;
                    try { op = Sync(conn.OperationGetAsync(st.ActiveOperationId)); }
                    catch (Exception oe) when (oe is not OperationCanceledException) { } // unknown operation: report the original NotFound
                    known = op is { Kind: "build", Completed: false } && string.Equals(op.BuildId, buildId, StringComparison.OrdinalIgnoreCase);
                }
                if (!known) throw;
                result["buildId"] = buildId;
                result["operationId"] = st.ActiveOperationId;
                result["outcome"] = Outcomes.Running;
                result["reason"] = null;
                result["compilerOutcome"] = null;
                result["phase"] = "queued";
                info(Tr($"The build {buildId} is accepted and waits in the queue of the Bridge (operation {st.ActiveOperationId})."));
                return ExitForOutcome(Outcomes.Running);
            }
            var (report, cls) = BuildReport.Create(facts, conn.Instance, mosaicRunning: true, paths.BuildsDir);
            report["phase"] = facts.Phase;
            SetResult(report);
            info(Tr($"Build {buildId} (phase {facts.Phase})"));
            PrintReport(report);
            return ExitForOutcome(cls.Outcome);
        }
    }

    public int BuildList(InstanceSelector sel, int limit)
    {
        var (_, conn) = Connect(sel);
        using (conn)
        {
            var list = Sync(conn.BuildListAsync(limit));
            var arr = new JsonArray();
            info(Tr($"The last builds (newest first): {list.Count}"));
            foreach (var f in list)
            {
                var (r, _) = BuildReport.Create(f, conn.Instance, mosaicRunning: true, paths.BuildsDir, writeManifest: false);
                var o = new JsonObject
                {
                    ["buildId"] = f.BuildId, ["operationId"] = f.OperationId, ["origin"] = f.Origin, ["mode"] = f.Mode, ["phase"] = f.Phase,
                    ["startedAt"] = f.StartedAt, ["endedAt"] = f.EndedAt, ["outcome"] = r["outcome"]?.DeepClone(), ["reason"] = r["reason"]?.DeepClone(),
                    ["compilerOutcome"] = r["compilerOutcome"]?.DeepClone(), ["gate"] = new JsonObject { ["decision"] = f.Gate.Decision, ["reason"] = f.Gate.Reason },
                    ["manifestFile"] = r["manifestFile"]?.DeepClone(),
                };
                arr.Add(o);
                info($"  {f.StartedAt}  {f.Origin,-3}  {f.BuildId}  {r["outcome"]}{(r["reason"] is { } re ? "/" + re : "")}  ({f.Project.ProjectName})");
            }
            result["builds"] = arr;
        }
        return 0;
    }

    /// <param name="maxItems">limits diagnostics.items (MCP); errors and warnings keep counting all diagnostics</param>
    public int Diagnostics(InstanceSelector sel, string? buildId, int maxItems = int.MaxValue)
    {
        var (_, conn) = Connect(sel);
        using (conn)
        {
            BuildFacts f;
            if (buildId is null)
            {
                f = Sync(conn.BuildListAsync(1)).FirstOrDefault() ?? throw new MosaicException(ErrorCodes.NotFound, Tr("The instance has no build yet."));
            }
            else f = Sync(conn.BuildGetAsync(buildId));
            var (r, _) = BuildReport.Create(f, conn.Instance, mosaicRunning: true, paths.BuildsDir, writeManifest: false, maxItems: maxItems);
            result["buildId"] = f.BuildId;
            result["outcome"] = r["outcome"]?.DeepClone();
            result["reason"] = r["reason"]?.DeepClone();
            result["diagnostics"] = r["diagnostics"]?.DeepClone();
            info($"Build {f.BuildId}");
            PrintReport(r);
        }
        return 0;
    }

    public int Cancel(InstanceSelector sel, string operationId)
    {
        var (_, conn) = Connect(sel);
        using (conn)
        {
            var r = Sync(conn.OperationCancelAsync(operationId));
            var effect = r.GetProperty("effect").GetString();
            result["operationId"] = operationId;
            result["effect"] = effect;
            info($"operation.cancel {operationId}: {effect}");
        }
        return 0;
    }

    // ------------------------------------------------------------------------------------------------
    // quit
    // ------------------------------------------------------------------------------------------------
    public int Quit(InstanceSelector sel, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        ArmCancel();
        var (inst, conn) = Connect(sel);
        Process? proc = null;
        try { proc = Process.GetProcessById(inst.Info.Pid); } catch (ArgumentException) { }
        var sw = Stopwatch.StartNew();
        try
        {
            var acc = StartMutation(conn, c => c.AppQuitAsync());
            result["operationId"] = acc.OperationId;
            var op = WaitOperation(ref conn, inst, acc.OperationId, deadline, out bool timedOut);
            PutOperation(op);
            if (op is not null)
            {
                if (timedOut) throw new ExitException(7, "Timeout", Tr("Waiting for app.quit timed out."));
                ThrowIfFailed(op);
            }
        }
        finally { conn.Dispose(); }
        // the client verifies the end of the process (4.4)
        int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
        bool exited = proc is null || proc.WaitForExit(left);
        result["pid"] = inst.Info.Pid;
        result["exited"] = exited;
        result["exitMs"] = sw.ElapsedMilliseconds;
        if (exited && proc is not null) { try { result["exitCode"] = proc.ExitCode; } catch (InvalidOperationException) { } }
        proc?.Dispose();
        if (!exited) throw new ExitException(7, "Timeout", Tr($"Mosaic PID {inst.Info.Pid} did not end within {timeout.TotalSeconds:0} s (a dialog? see info)."));
        info(Tr($"Mosaic PID {inst.Info.Pid} ended in {sw.ElapsedMilliseconds} ms."));
        return 0;
    }
}
