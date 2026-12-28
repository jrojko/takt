using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;

namespace TaktAutomation;

/// <summary>
/// Simulator operations shared by the CLI and the MCP server. The Bridge verifies the simulator on the
/// UI thread (12.3.2 points 1-3); here are the checks of .NET: IDENT before every mutation, the manifest and artifact of a
/// deployed build, the status word after the operation and reading values. Mutations are sent once and never repeated;
/// a client timeout (exit 7) does not stop a long download.
/// </summary>
internal sealed partial class ClientOperations
{
    /// <summary>plc.exe of the instance (replaceable in tests).</summary>
    internal static Func<InstanceInfo, IPlcRunner> PlcFactory = i => new PlcExe(i.MosaicPath);
    internal static Func<List<int>> SimulatorPortOwners = () => UdpPorts.Owners(SimulatorConstants.Port);

    /// <summary>Guard of the open project before anything is sent or read (MCP allowedRoots); null = no check.</summary>
    internal delegate void ProjectGuard(string? groupPath);

    private (DiscoveredInstance Inst, MosaicConnection Conn, InstanceStatus Status) ConnectSimulator(InstanceSelector sel, ProjectGuard? guard)
    {
        var (inst, conn) = Connect(sel);
        try
        {
            var info = conn.Instance!;
            if (!info.Capabilities.Contains("simulator") || !MosaicProfile.For(info.MosaicSha256).SimulatorDeploy)
                throw new MosaicException(ErrorCodes.Unsupported, Tr("This Mosaic instance does not support the simulator (capability simulator, profile simulatorDeploy)."));
            var st = Sync(conn.StatusAsync());
            guard?.Invoke(st.Project?.GroupPath);
            return (inst, conn, st);
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    private static ProjectInfo RequireProject(InstanceStatus st) =>
        st.Project ?? throw new MosaicException(ErrorCodes.NoProject, Tr("No project is open in the instance."));

    private static void RequireSimulatorPlc(SimulatorStatus s)
    {
        if (s.PlcFile is not { IsSimulator: true })
            throw new MosaicException(ErrorCodes.PermissionDenied,
                Tr($"The active project has no simulated connection in its .PLC (connection={(s.PlcFile?.Connection?.ToString() ?? "?")}, mosaicplc={(s.PlcFile?.Mosaicplc?.ToString() ?? "?")})."),
                "simulatorNotVerified");
    }

    /// <summary>12.3.2 point 4 immediately before a mutation is sent.</summary>
    private string RequireIdent(MosaicConnection conn)
    {
        var id = SimulatorProbe.Ident(PlcFactory(conn.Instance!));
        info($"IDENT {SimulatorConstants.Target}: '{id}'");
        return id;
    }

    private T WithReason<T>(Func<T> action)
    {
        try { return action(); }
        catch (MosaicException e) when (e.Reason is not null)
        {
            result["reason"] = e.Reason;
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // status, operation
    // ------------------------------------------------------------------------------------------------
    public int SimulatorStatusInfo(InstanceSelector sel, ProjectGuard? guard = null)
    {
        var (_, conn, _) = ConnectSimulator(sel, guard);
        using (conn)
        {
            var s = Sync(conn.SimulatorStatusAsync());
            SetResult((JsonObject)MosaicJson.ToNode(s)!);
            info(Tr($"Communication: {s.Communication}, GetConnectionStatus {(s.ConnectionStatus?.ToString() ?? "-")}, RUN {(s.Run?.ToString() ?? "-")}, verified simulator: {(s.SimulatorVerified ? Tr("yes") : Tr("no"))}, port 61682: [{string.Join(",", s.PortOwners)}]"));
            info(s.PlcFile is { } p ? $".PLC: connection={p.Connection} mosaicplc={p.Mosaicplc} askrst={p.Askrst} genrst={p.Genrst} onlinechngs={p.Onlinechngs}" : Tr(".PLC: not available"));
            info(s.LastDeploy is { } d ? Tr($"Loaded build: {d.BuildId} (restart {d.Restart}), builds since then: {s.BuildsSinceDeploy}")
                                       : Tr($"Loaded build: none, builds since then: {s.BuildsSinceDeploy}"));
        }
        return 0;
    }

    /// <summary>simulator status --operation: the state of a simulator operation, e.g. after a client timeout (12.3.6).</summary>
    public int SimulatorOperationState(InstanceSelector sel, string operationId, ProjectGuard? guard = null)
    {
        var (_, conn, _) = ConnectSimulator(sel, guard);
        using (conn)
        {
            var op = Sync(conn.OperationGetAsync(operationId));
            if (!op.Kind.StartsWith("simulator.", StringComparison.Ordinal))
                throw new MosaicException(ErrorCodes.NotFound, Tr($"The operation {operationId} is not a simulator operation ({op.Kind})."));
            result["operationId"] = operationId;
            PutOperation(op);
            PrintOperation(op);
            if (!op.Completed) return 0;
            ThrowIfSimulatorFailed(op);
            return 0;
        }
    }

    private void PrintOperation(OperationInfo op)
    {
        var s = op.Simulator;
        string phase = s is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("phase", out var ph) ? ph.GetString() ?? "" : "";
        info($"{op.Kind} {op.OperationId}: {op.State}{(phase.Length > 0 ? $" ({phase})" : "")}{(op.Result is null ? "" : ", " + op.Result)}" +
             (op.Interaction is { } i ? Tr($", waiting for the dialog {i.Describe()} (it is not confirmed)") : ""));
        PrintNameCheck(op);
        PrintOnlineChange(op);
    }

    /// <summary>X-6: Mosaic's program names verification (Operation.simulator.nameCheck) and the Bridge's answer.</summary>
    private void PrintNameCheck(OperationInfo op)
    {
        if (op.Simulator is not { ValueKind: JsonValueKind.Object } s || !s.TryGetProperty("nameCheck", out var n) ||
            n.ValueKind != JsonValueKind.Object) return;
        var reason = n.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        var answer = n.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        var what = reason == "actionNameMismatch" ? Tr("action name") : Tr("program name");
        info(Tr($"The PLC has another {what} than the uploaded program ({reason}); {(answer == "yes" ? Tr("the Bridge replaces the program (ifProgramNameDiffers=replace).") :
              answer == "no" ? Tr("the Bridge answered No, nothing will be uploaded.") : Tr("nobody has answered the dialog yet."))}"));
    }

    /// <summary>What the Bridge found out about the online change (Operation.simulator.onlineChange), if anything.</summary>
    private void PrintOnlineChange(OperationInfo op)
    {
        if (op.Simulator is not { ValueKind: JsonValueKind.Object } s || !s.TryGetProperty("onlineChange", out var o) ||
            o.ValueKind != JsonValueKind.Object) return;
        var verdict = o.TryGetProperty("verdict", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (verdict is null) return;
        if (verdict == "unrecognized")
        {
            info(Tr("Online change: the dialog is not in the verified state (the change may be possible online). The Bridge clicks nothing in it, a person must decide."));
        }
        else
        {
            var reasons = o.TryGetProperty("reasons", out var r) && r.ValueKind == JsonValueKind.Array ? string.Join(", ", r.EnumerateArray().Select(x => x.GetString())) : "";
            info(Tr($"The online change cannot be made (reasons: {reasons})."));
        }
        if (o.TryGetProperty("messages", out var m) && m.ValueKind == JsonValueKind.Array)
            foreach (var line in m.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrEmpty(x)))
                info("  " + line);
    }

    /// <summary>12.3.3 (Z-68): neither "loaded" nor "cancelled" may be claimed when the Bridge does not know the program.</summary>
    private static string ProgramUnknown =>
        Tr("The state of the program in the PLC is unknown, load the build again (if the question about sending does not appear, build and deploy a new build).");

    private void ThrowIfSimulatorFailed(OperationInfo op)
    {
        var state = op.Simulator is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("programState", out var ps) ? ps.GetString() : null;
        bool programUnknown = op.Kind is "simulator.deploy" or "plc.deploy" && state == "unknown";
        if (op.Result == "failed" && op.Error is { } e)
        {
            if (e.Reason is not null) result["reason"] = e.Reason;
            if (e.Reasons is not null) result["reasons"] = new JsonArray(e.Reasons.Select(x => (JsonNode)x).ToArray());
            // the state after SetRun could not be confirmed, or the simulator is gone: unknown, not simply an error
            if (e.Reason is "unverified" or "communicationLost")
                throw new ExitException(9, "Unknown", programUnknown ? $"{e.Message} {ProgramUnknown}" : e.Message);
            if (e.Code == ErrorCodes.OnlineChangeUnavailable)
                throw new MosaicException(e.Code,
                    Tr($"{e.Message} The whole program can be uploaded with the method standard (or online with ifOnlineUnavailable=standard); a running PLC stops controlling during the upload."));
            if (e.Code == ErrorCodes.ProgramNameMismatch)
                throw new MosaicException(e.Code,
                    Tr($"{e.Message} A program with another name can be replaced with ifProgramNameDiffers=replace (CLI --if-program-name-differs replace)."));
            throw new MosaicException(e.Code, e.Message, e.Reason);
        }
        if (op.Result == "cancelled")
            throw new ExitException(8, "Cancelled",
                programUnknown ? Tr($"The operation ended after a person intervened in the dialog (cancelled), programState unknown. {ProgramUnknown}")
                               : Tr($"The operation was cancelled (a person closed the dialog){(state is null ? "" : $", programState {state}")}."));
    }

    // ------------------------------------------------------------------------------------------------
    // mutations: connect, deploy, run, halt
    // ------------------------------------------------------------------------------------------------
    public int SimulatorConnectOp(InstanceSelector sel, bool noWait, TimeSpan timeout, ProjectGuard? guard = null) => WithReason(() =>
    {
        ArmCancel();
        var (inst, conn, st) = ConnectSimulator(sel, guard);
        try
        {
            var p = RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            // the Bridge checks the .PLC, the state of communication and the settings in memory itself (12.3.2)
            return RunSimulator(ref conn, inst, c => c.SimulatorConnectAsync(p.GroupPath, p.ProjectName),
                Tr($"Turning on communication with the simulator ({p.ProjectName})"), noWait, timeout, expectedSw: null, afterOk: c =>
                {
                    // 12.3.2 point 4 after switching on; IDENT is a read and may be tried for a few seconds
                    var plc = PlcFactory(c.Instance!);
                    var sw = Stopwatch.StartNew();
                    while (true)
                    {
                        try
                        {
                            var id = SimulatorProbe.Ident(plc);
                            result["verification"] = new JsonObject { ["ident"] = id, ["statusWord"] = SimulatorProbe.StatusWord(plc) };
                            info(Tr($"IDENT '{id}': communication with the simulator is on and verified."));
                            return;
                        }
                        catch (MosaicException) when (sw.Elapsed < TimeSpan.FromSeconds(8)) { Thread.Sleep(500); }
                        catch (MosaicException e)
                        {
                            result["reason"] = "simulatorNotVerified";
                            throw new MosaicException(ErrorCodes.PermissionDenied,
                                Tr($"The simulator cannot be verified after communication was turned on: {e.Message} Mutations of the simulator will not be allowed."), "simulatorNotVerified");
                        }
                    }
                });
        }
        finally { conn.Dispose(); }
    });

    public int SimulatorDeployOp(InstanceSelector sel, string buildId, string restart, bool run, string? method,
                                 string? ifOnlineUnavailable, bool noWait, TimeSpan timeout, ProjectGuard? guard = null,
                                 string? ifProgramNameDiffers = null) => WithReason(() =>
    {
        RequireRestart(restart);
        RequireMethod(method, ifOnlineUnavailable, run);
        if (ifProgramNameDiffers is not null && !SimulatorConstants.IfProgramNameDiffers.Contains(ifProgramNameDiffers))
            throw new UserException(Tr("ifProgramNameDiffers must be fail (default: upload nothing) or replace (replace a program with another name)."));
        ArmCancel();
        var (inst, conn, st) = ConnectSimulator(sel, guard);
        try
        {
            // an older Bridge ignores "method": it must get nothing, or "online" could end as a standard send
            if (!conn.Instance!.Capabilities.Contains(SimulatorConstants.DeployMethodCapability))
                throw new MosaicException(ErrorCodes.Unsupported,
                    Tr($"TaktBridge {conn.Instance.BridgeVersion} in this instance does not know the parameter method: update TaktBridge.dll (bridge install). Nothing was sent."));
            // X-6: an older Bridge does not answer the program names verification; "replace" would wait for a person
            if (ifProgramNameDiffers == "replace" && !conn.Instance.Capabilities.Contains(SimulatorConstants.ProgramNameCheckCapability))
                throw new MosaicException(ErrorCodes.Unsupported,
                    Tr($"TaktBridge {conn.Instance.BridgeVersion} in this instance does not know the parameter ifProgramNameDiffers: update TaktBridge.dll (bridge install). Nothing was sent."));
            var project = RequireProject(st);
            result["buildId"] = buildId;
            RefuseWhileSimulatorBusy(conn, st);   // during a running operation the simulator does not answer IDENT
            var status = Sync(conn.SimulatorStatusAsync());
            RequireSimulatorPlc(status);
            var (facts, artifact) = CheckBuildForDeploy(conn, project, buildId);
            RequireIdent(conn);
            Task<MutationAccepted> Start(MosaicConnection c) =>
                c.SimulatorDeployAsync(buildId, facts.Project.GroupPath, facts.Project.ProjectName, artifact, restart, run,
                                       method!, ifOnlineUnavailable, ifProgramNameDiffers);
            var what = Tr($"Uploading the build {buildId} to the simulator (method {method}{(ifOnlineUnavailable is null ? "" : Tr($", if online is not possible: {ifOnlineUnavailable}"))}{(ifProgramNameDiffers == "replace" ? Tr(", replace a program with another name") : "")}, restart {restart}{(run ? "" : Tr(", then HALT"))})");
            int expectedSw = run ? SimulatorConstants.SwRun : SimulatorConstants.SwHalt;
            // The Bridge does not send a build that is already loaded, it only calls RUN. The method online never stops the program.
            bool loaded = status.LastDeploy?.BuildId == buildId && status.BuildsSinceDeploy == 0;
            return method == "standard" && loaded
                ? RestartSimulator(ref conn, inst, project, status, restart, Start, what, noWait, timeout, expectedSw)
                : RunSimulator(ref conn, inst, Start, what, noWait, timeout, expectedSw, expectedRestart: method == "standard" ? restart : null);
        }
        finally { conn.Dispose(); }
    });

    /// <summary>12.3.3: the last build of the open project, classified succeeded, with an unchanged artifact.</summary>
    private (BuildFacts Facts, SimulatorArtifact Artifact) CheckBuildForDeploy(MosaicConnection conn, ProjectInfo project, string buildId)
    {
        var facts = Sync(conn.BuildGetAsync(buildId));
        var last = Sync(conn.BuildListAsync(1)).FirstOrDefault();
        if (last is null || !string.Equals(last.BuildId, buildId, StringComparison.OrdinalIgnoreCase))
            throw new MosaicException(ErrorCodes.StaleProject, Tr($"The build {buildId} is not the last build of this instance (last: {(last?.BuildId ?? Tr("none"))}). Only the last build can be deployed."));
        if (!string.Equals(Util.CanonicalGroupKey(facts.Project.GroupPath), Util.CanonicalGroupKey(project.GroupPath), StringComparison.Ordinal) ||
            !string.Equals(facts.Project.ProjectName, project.ProjectName, StringComparison.OrdinalIgnoreCase) ||
            facts.Project.EpochAtEnd != project.ProjectEpoch)
            throw new MosaicException(ErrorCodes.StaleProject, Tr("The build does not belong to the project that is open now (another project or projectEpoch)."));
        var cls = BuildClassifier.Classify(facts, MosaicProfile.For(conn.Instance!.MosaicSha256), mosaicRunning: true);
        if (cls.Outcome != Outcomes.Succeeded)
            throw new MosaicException(ErrorCodes.StaleProject, Tr($"The build {buildId} does not have the result succeeded ({cls.Outcome}{(cls.Reason is null ? "" : "/" + cls.Reason)})."));
        var manifest = ManifestWriter.TryRead(paths.BuildsDir, buildId);
        if (manifest is null)
        {
            var written = ManifestWriter.Write(paths.BuildsDir, facts, conn.Instance.InstanceId, conn.Instance.MosaicSha256, conn.Instance.MosaicVersion);
            manifest = written.ManifestFile is null ? null : ManifestWriter.TryRead(paths.BuildsDir, buildId);
            if (manifest is null)
                throw ArtifactMismatch(Tr($"The manifest of the build cannot be written ({written.ArtifactState}): the artifact has changed since the build."));
        }
        var program = ManifestWriter.Artifact(manifest, "program") ?? throw ArtifactMismatch(Tr("The manifest of the build has no program artifact."));
        var path = program["path"]!.GetValue<string>();
        if (!string.Equals(Util.NormalizePath(path), Util.NormalizePath(facts.Artifact.Path), StringComparison.OrdinalIgnoreCase))
            throw ArtifactMismatch(Tr("The manifest points to another artifact than the build."));
        var after = facts.Artifact.After ?? throw ArtifactMismatch(Tr("The build has no artifact state."));
        string sha;
        try { sha = Util.Sha256File(path); }
        catch (IOException e) { throw ArtifactMismatch(Tr($"The artifact cannot be read: {e.Message}")); }
        if (!string.Equals(sha, program["sha256"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase))
            throw ArtifactMismatch(Tr($"The SHA-256 of the file {path} does not match the manifest of the build {buildId} (the artifact has changed since the build)."));
        result["manifestFile"] = ManifestWriter.PathFor(paths.BuildsDir, buildId);
        return (facts, new SimulatorArtifact(path, program["size"]!.GetValue<long>(), after.Mtime));
    }

    private static MosaicException ArtifactMismatch(string message) => new(ErrorCodes.PermissionDenied, message, "artifactMismatch");

    public int SimulatorRunOp(InstanceSelector sel, string restart, bool noWait, TimeSpan timeout, ProjectGuard? guard = null) => WithReason(() =>
    {
        RequireRestart(restart);
        ArmCancel();
        var (inst, conn, st) = ConnectSimulator(sel, guard);
        try
        {
            var p = RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            var status = Sync(conn.SimulatorStatusAsync());
            RequireSimulatorPlc(status);
            RequireIdent(conn);
            return RestartSimulator(ref conn, inst, p, status, restart, c => c.SimulatorRunAsync(restart, p.GroupPath, p.ProjectName),
                Tr($"RUN of the simulator (restart {restart})"), noWait, timeout, SimulatorConstants.SwRun);
        }
        finally { conn.Dispose(); }
    });

    /// <summary>RUN of the program that is already loaded: a cold or warm restart first stops a running program.</summary>
    private int RestartSimulator(ref MosaicConnection conn, DiscoveredInstance inst, ProjectInfo p, SimulatorStatus status, string restart,
                                 Func<MosaicConnection, Task<MutationAccepted>> start, string what, bool noWait, TimeSpan timeout, int expectedSw)
    {
        var deadline = DateTime.UtcNow + timeout;
        bool stopped = restart != "none" && StopBeforeRestart(ref conn, inst, p, status, restart, timeout);
        try
        {
            var left = stopped ? TimeSpan.FromTicks(Math.Max((deadline - DateTime.UtcNow).Ticks, TimeSpan.TicksPerSecond)) : timeout;
            return RunSimulator(ref conn, inst, start, what, noWait, left, expectedSw, expectedRestart: restart);
        }
        catch (MosaicException e) when (stopped) { throw new MosaicException(e.Code, $"{e.Message} {StoppedBeforeRestart}", e.Reason, e.Data2, e); }
        catch (ExitException e) when (stopped) { throw new ExitException(e.ExitCode, e.Name, $"{e.Message} {StoppedBeforeRestart}"); }
    }

    private static string StoppedBeforeRestart =>
        Tr("The program was stopped before the restart. If the simulator stays in HALT, simulator run starts it.");

    /// <summary>
    /// Mosaic takes a cold or warm restart in RUN as done but restarts nothing (measured on the K simulator), so a running
    /// program is stopped first. What the Bridge would refuse is checked before that: a refusal must not leave a stopped program.
    /// </summary>
    /// <returns>true = this call has stopped the program</returns>
    private bool StopBeforeRestart(ref MosaicConnection conn, DiscoveredInstance inst, ProjectInfo p, SimulatorStatus status, string restart, TimeSpan timeout)
    {
        var word = SimulatorProbe.StatusWord(PlcFactory(conn.Instance!));
        if (SimulatorProbe.MatchesStatusWord(word, SimulatorConstants.SwHalt) || SimulatorProbe.MatchesStatusWord(word, SimulatorConstants.SwEmpty)) return false;
        RequireLoadedBuild(status);
        if (status.PlcFile is { Askrst: 0, Genrst: int fixedType } && fixedType != Array.IndexOf(SimulatorConstants.RestartTypes, restart))
            throw new MosaicException(ErrorCodes.PermissionDenied,
                Tr($"The project suppresses the question about the restart (askrst=0), so the restart type {restart} cannot be chosen. The program was not stopped."), "restartFixedByProject");
        RunSimulator(ref conn, inst, c => c.SimulatorHaltAsync(p.GroupPath, p.ProjectName), Tr("HALT of the simulator before the restart"),
            noWait: false, timeout, SimulatorConstants.SwHalt);
        return true;
    }

    public int SimulatorHaltOp(InstanceSelector sel, bool noWait, TimeSpan timeout, ProjectGuard? guard = null) => WithReason(() =>
    {
        ArmCancel();
        var (inst, conn, st) = ConnectSimulator(sel, guard);
        try
        {
            var p = RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            RequireSimulatorPlc(Sync(conn.SimulatorStatusAsync()));
            RequireIdent(conn);
            return RunSimulator(ref conn, inst, c => c.SimulatorHaltAsync(p.GroupPath, p.ProjectName), Tr("HALT of the simulator"), noWait, timeout,
                SimulatorConstants.SwHalt);
        }
        finally { conn.Dispose(); }
    });

    private static void RequireRestart(string? restart)
    {
        if (restart is null || !SimulatorConstants.RestartTypes.Contains(restart))
            throw new UserException(Tr("The restart type is required: cold, warm or none (it has no default)."));
    }

    /// <summary>Neither has a default: a standard send stops the control of a running PLC, so it is never assumed.</summary>
    private static void RequireMethod(string? method, string? ifOnlineUnavailable, bool run)
    {
        if (method is null || !SimulatorConstants.DeployMethods.Contains(method))
            throw new UserException(Tr("The upload method (method) is required: standard or online (it has no default). A standard upload stops a running PLC during the transfer."));
        if (method == "standard")
        {
            if (ifOnlineUnavailable is not null) throw new UserException(Tr("ifOnlineUnavailable can be used only with method=online."));
            return;
        }
        if (ifOnlineUnavailable is null || !SimulatorConstants.IfOnlineUnavailable.Contains(ifOnlineUnavailable))
            throw new UserException(Tr("With method=online, ifOnlineUnavailable is required: fail (upload nothing) or standard (upload the whole program and stop the control)."));
        if (!run) throw new UserException(Tr("run=false (--no-run) can be used only with method=standard."));
    }

    private int RunSimulator(ref MosaicConnection conn, DiscoveredInstance inst, Func<MosaicConnection, Task<MutationAccepted>> start, string what,
                             bool noWait, TimeSpan timeout, int? expectedSw, Action<MosaicConnection>? afterOk = null,
                             string statusCommand = "simulator status", string? expectedRestart = null)
    {
        info(what + "…");
        var acc = StartMutation(conn, start);   // sent once, never repeated
        result["operationId"] = acc.OperationId;
        if (noWait)
        {
            info(Tr($"Accepted: operation {acc.OperationId}; state: {statusCommand} --operation {acc.OperationId}"));
            return 0;
        }
        var sw = Stopwatch.StartNew();
        var op = WaitOperation(ref conn, inst, acc.OperationId, DateTime.UtcNow + timeout, out bool timedOut);
        PutOperation(op);
        if (op is null)
        {
            result["outcome"] = Outcomes.Unknown;
            result["reason"] = "mosaicExited";
            throw new ExitException(9, "Unknown", Tr("Mosaic ended during the operation (mosaicExited), the result is not known."));
        }
        PrintOperation(op);
        if (CancelRequested)
            throw new ExitException(8, "Cancelled",
                Tr($"Interrupted by the user, the operation {acc.OperationId} is in the state {op.State}. A running upload does not stop; result: {statusCommand} --operation {acc.OperationId}"));
        if (timedOut)
            throw new ExitException(7, "Timeout",
                Tr($"Waiting timed out ({timeout.TotalSeconds:0} s); the operation {acc.OperationId} continues, DO NOT REPEAT it. Result: {statusCommand} --operation {acc.OperationId}"));
        ThrowIfSimulatorFailed(op);
        info(Tr($"Finished in {sw.ElapsedMilliseconds} ms."));
        if (expectedSw is { } want)
        {
            // 12.3.5: after ok .NET verifies the status word of the identified simulator.
            var plc = PlcFactory(conn.Instance!);
            var got = SimulatorProbe.StatusWord(plc);
            bool verified = SimulatorProbe.MatchesStatusWord(got, want);
            result["verification"] = new JsonObject { ["statusWord"] = got, ["expected"] = want, ["modeVerified"] = verified };
            if (!verified)
                throw new ExitException(9, "Unknown", Tr($"The status word of the simulator is {(got?.ToString() ?? Tr("unreadable"))}, expected {want}; the result is not verified."));
        }
        // RUN alone does not prove a restart; the Bridge says which one was made (null = none)
        if (expectedRestart is "cold" or "warm" && op.Simulator is { ValueKind: JsonValueKind.Object } s &&
            s.TryGetProperty("restartApplied", out var applied) && applied.GetString() != expectedRestart)
        {
            result["reason"] = "restartNotApplied";
            throw new ExitException(9, "Unknown", Tr($"Mosaic finished the operation, but did not make the restart {expectedRestart}."));
        }
        afterOk?.Invoke(conn);
        return 0;
    }

    // ------------------------------------------------------------------------------------------------
    // read (12.3.7)
    // ------------------------------------------------------------------------------------------------
    public int SimulatorRead(InstanceSelector sel, IReadOnlyList<string> names, ProjectGuard? guard = null) => WithReason(() =>
    {
        if (names.Count == 0) throw new UserException(Tr("simulator read: pass at least one variable name."));
        if (names.Count > 200) throw new UserException(Tr("simulator read: at most 200 variables at once."));
        var (inst, conn, st) = ConnectSimulator(sel, guard);
        using (conn)
        {
            RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            var status = Sync(conn.SimulatorStatusAsync());
            RequireSimulatorPlc(status);
            var deploy = RequireLoadedBuild(status);
            // 12.3.2 points 2 and 4
            SimulatorProbe.RequirePortOwner(SimulatorPortOwners(), inst.Info.Pid);
            var plc = PlcFactory(conn.Instance!);
            SimulatorProbe.Ident(plc);
            var map = LoadSymbols(deploy.BuildId);
            var wanted = names.Select(n => (Name: n, Resolved: SymbolMap.Resolve(map, n))).ToList();
            var values = new JsonObject();
            foreach (var (name, (symbol, size)) in wanted)
            {
                var bytes = SimulatorProbe.ReadRegisters(plc, symbol.Offset, size);
                values[name] = SymbolMap.Decode(symbol.Type, bytes);
            }
            // nothing may have changed while reading: the same build is loaded and no operation or build started
            var again = Sync(conn.SimulatorStatusAsync());
            RefuseWhileSimulatorBusy(conn, Sync(conn.StatusAsync()));
            if (RequireLoadedBuild(again).OperationId != deploy.OperationId)
                throw new MosaicException(ErrorCodes.StaleProject, Tr("The loaded build changed during the reading."));
            result["values"] = values;
            result["buildId"] = deploy.BuildId;
            foreach (var kv in values) info($"{kv.Key} = {kv.Value?.ToJsonString()}");
        }
        return 0;
    });

    /// <summary>During a running deploy/run/halt (and connect) the simulator may be inconsistent or silent: Busy.</summary>
    private void RefuseWhileSimulatorBusy(MosaicConnection conn, InstanceStatus st)
    {
        if (st.ActiveOperationId is null) return;
        OperationInfo op;
        try { op = Sync(conn.OperationGetAsync(st.ActiveOperationId)); }
        catch (MosaicException e) when (e.Code == ErrorCodes.NotFound) { return; }
        if (!op.Completed && op.Kind.StartsWith("simulator.", StringComparison.Ordinal))
            throw new MosaicException(ErrorCodes.Busy, Tr($"The simulator operation {op.Kind} ({op.OperationId}) is running; wait for its end (simulator status --operation {op.OperationId})."), "simulatorOperation");
        if (!op.Completed && op.Kind.StartsWith("plc.", StringComparison.Ordinal))
            throw new MosaicException(ErrorCodes.Busy, Tr($"The upload to the PLC {op.Kind} ({op.OperationId}) is running; wait for its end (plc status --operation {op.OperationId})."), "plcOperation");
    }

    private static SimulatorLastDeploy RequireLoadedBuild(SimulatorStatus s)
    {
        if (s.LastDeploy is not { } d)
            throw new MosaicException(ErrorCodes.StaleProject, Tr("No build of this instance is loaded in the simulator (simulator deploy)."));
        if (s.BuildsSinceDeploy > 0)
            throw new MosaicException(ErrorCodes.StaleProject, Tr($"Another build has run since the build {d.BuildId} was loaded; the symbols may not match the program in the simulator."));
        return d;
    }

    /// <summary>The .map of the loaded build, verified against the hash in its manifest (read once, hashed and parsed).</summary>
    private Dictionary<string, MapSymbol> LoadSymbols(string buildId)
    {
        var manifest = ManifestWriter.TryRead(paths.BuildsDir, buildId)
                       ?? throw new MosaicException(ErrorCodes.StaleProject, Tr($"The manifest of the loaded build {buildId} is missing."));
        var symbols = ManifestWriter.Artifact(manifest, "symbols")
                      ?? throw new MosaicException(ErrorCodes.StaleProject, Tr($"The manifest of the build {buildId} has no symbols (.map)."));
        var path = symbols["path"]!.GetValue<string>();
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MosaicException(ErrorCodes.StaleProject, Tr($"The symbol file {path} cannot be read: {e.Message}"));
        }
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), symbols["sha256"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase))
            throw new MosaicException(ErrorCodes.StaleProject, Tr($"The symbol file {path} does not match the loaded build {buildId}."));
        return SymbolMap.Parse(bytes);
    }
}
