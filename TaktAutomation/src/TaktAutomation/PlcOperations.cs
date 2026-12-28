using System.Diagnostics;
using System.Text.Json.Nodes;
using Mosaic.Client;
using TaktAutomation.Config;

namespace TaktAutomation;

/// <summary>
/// Deploy, HALT and RUN of a physical PLC (docs/developers/takt-automation.md), CLI only. Order of the checks, each of them
/// before anything is sent:
///   1. --target-address is in plc.allowedTargets of settings.json (before connecting to Mosaic, so a target outside the
///      list is never contacted);
///   2. the .PLC of the open project names the same target (Bridge plc.status) and has online changes off (onlinechngs=0);
///   3. the build is the last succeeded build of the project with an unchanged artifact (as for the simulator);
///   4. IDENT of the target equals the CPU type of the project (IOConfigurator CPU + CPM of the .mak);
///   then plc.deploy is sent once; the Bridge checks the .PLC and Mosaic's memory against the target again. After ok:
///   IDENT, the state (plc.exe info) and the files of SendRoot on the PLC.
/// </summary>
internal sealed partial class ClientOperations
{
    /// <summary>plc.exe for a physical target (replaceable in tests). Only called with a target of the allow-list.</summary>
    internal static Func<InstanceInfo, PlcTarget, IPlcRunner> PhysicalPlcFactory = (i, t) => new PlcExe(i.MosaicPath, t);

    private static MosaicException PlcDenied(string reason, string message) => new(ErrorCodes.PermissionDenied, message, reason);

    /// <summary>The user's allow-list. An invalid settings.json or plc section allows nothing.</summary>
    private IReadOnlyList<PlcTarget> AllowedPlcTargets()
    {
        UserSettings s;
        try { s = UserSettings.Load(paths.SettingsFile); }
        catch (ConfigException e) { throw PlcDenied("targetNotAllowed", Tr($"{e.Message}: no PLC is allowed.")); }
        if (s.PlcError is not null) throw PlcDenied("targetNotAllowed", Tr($"{s.PlcError}: no PLC is allowed."));
        return s.PlcAllowedTargets;
    }

    private void RequireAllowedTarget(PlcTarget target)
    {
        var allowed = AllowedPlcTargets();
        result["allowedTargets"] = new JsonArray(allowed.Select(t => (JsonNode)t.ToString()).ToArray());
        if (!allowed.Contains(target))
            throw PlcDenied("targetNotAllowed",
                Tr($"The PLC {target} is not in the list plc.allowedTargets in {paths.SettingsFile} (allowed: {(allowed.Count == 0 ? Tr("none##n") : string.Join(", ", allowed))}). Only the user changes the list by editing the file. Nothing was sent."));
    }

    private (DiscoveredInstance Inst, MosaicConnection Conn, InstanceStatus Status) ConnectPlc(InstanceSelector sel)
    {
        var (inst, conn) = Connect(sel);
        try
        {
            var info = conn.Instance!;
            if (!info.Capabilities.Contains(PlcConstants.DeployCapability) || !MosaicProfile.For(info.MosaicSha256).SimulatorDeploy)
                throw new MosaicException(ErrorCodes.Unsupported,
                    Tr($"TaktBridge {info.BridgeVersion} in this instance does not know the upload to a PLC (capability {PlcConstants.DeployCapability}, Bridge 0.7.0 on a verified Mosaic): update TaktBridge.dll (bridge install). Nothing was sent."));
            return (inst, conn, Sync(conn.StatusAsync()));
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    /// <summary>The .PLC must name exactly the requested target (connection=2, local channel, UDP, fixed IPv4).</summary>
    private static PlcStatusTarget RequirePlcTarget(PlcStatus s, PlcTarget target)
    {
        if (s.Target is not { } t)
            throw PlcDenied("targetNotVerified", Tr($"The project has no verifiable target in its .PLC: {(s.TargetProblem ?? Tr("unknown reason"))}. Nothing was sent."));
        if (!string.Equals(t.Address, target.Address, StringComparison.Ordinal) || t.Port != target.Port)
            throw PlcDenied("targetMismatch", Tr($"The project has the target {t.Address}:{t.Port} in its .PLC, --target-address is {target}. Nothing was sent."));
        return t;
    }

    /// <summary>
    /// With online changes on, Mosaic offers an online change instead of the whole program, and with the same program in the
    /// PLC a standard send with a restart cannot be reached at all (CP-1001, 2026-12-22). The setting is never changed here.
    /// </summary>
    private static void RequireOnlineChangesOff(PlcStatus s)
    {
        if (s.PlcFile?.Onlinechngs is not { } v)
            throw PlcDenied("targetNotVerified", Tr("onlinechngs is missing or invalid in the .PLC of the project. Nothing was sent."));
        if (v != 0)
            throw PlcDenied("onlineChangesEnabled",
                Tr($"The project has online changes enabled in its .PLC (onlinechngs={v}), plc deploy requires onlinechngs=0: turn off the option \"Enable 'Online changes'\" in Mosaic and build the project again. Nothing was sent."));
    }

    // ------------------------------------------------------------------------------------------------
    // plc status
    // ------------------------------------------------------------------------------------------------
    public int PlcStatusInfo(InstanceSelector sel)
    {
        var (_, conn, st) = ConnectPlc(sel);
        using (conn)
        {
            var s = Sync(conn.PlcStatusAsync());
            SetResult((JsonObject)MosaicJson.ToNode(s)!);
            var allowed = AllowedPlcTargets();
            result["allowedTargets"] = new JsonArray(allowed.Select(t => (JsonNode)t.ToString()).ToArray());
            if (s.PlcFile is { } f)
                info($".PLC: connection={f.Connection?.ToString() ?? "?"} mosaicplc={f.Mosaicplc?.ToString() ?? "?"} ipaddr={f.Ipaddr ?? "?"} " +
                     $"askrst={f.Askrst?.ToString() ?? "?"} genrst={f.Genrst?.ToString() ?? "?"} onlinechngs={f.Onlinechngs?.ToString() ?? "?"} " +
                     $"autofiletransfer={f.Autofiletransfer?.ToString() ?? "?"}");
            if (s.Target is not { } t)
            {
                info(Tr($"Target: none ({s.TargetProblem})."));
                return 0;
            }
            var target = new PlcTarget(t.Address, t.Port);
            bool isAllowed = allowed.Contains(target);
            result["targetAllowed"] = isAllowed;
            info(Tr($"Target from the .PLC: {target}, in plc.allowedTargets: {(isAllowed ? Tr("yes") : Tr("no"))}."));
            if (!isAllowed) return 0;   // a target outside the list is never contacted, not even for a read
            var p = RequireProject(st);
            try
            {
                var expect = PlcProject.Expectation(p.ProjectDir, p.ProjectName);
                result["expectedIdent"] = expect.Ident;
                info(Tr($"Project CPU: {expect.Product}, CPM = {expect.Cpm}, expected IDENT '{expect.Ident}'."));
            }
            catch (MosaicException e) { info(Tr($"Expected IDENT: {e.Message}")); }
            var plc = PhysicalPlcFactory(conn.Instance!, target);
            var ident = PlcProbeRead(plc);
            var state = PlcProbe.State(plc);
            result["ident"] = ident;
            result["state"] = state;
            info(Tr($"IDENT '{(ident ?? Tr("unreadable##m"))}', state {(state ?? Tr("unreadable##m"))}."));
        }
        return 0;
    }

    private static string? PlcProbeRead(IPlcRunner plc)
    {
        var r = plc.Run(["ident"], TimeSpan.FromSeconds(15));
        if (r.ExitCode != 0) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(r.Stdout);
            return doc.RootElement.TryGetProperty("id_string", out var x) ? x.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>plc status --operation: the state of a plc.deploy, e.g. after a client timeout.</summary>
    public int PlcOperationState(InstanceSelector sel, string operationId)
    {
        var (_, conn, _) = ConnectPlc(sel);
        using (conn)
        {
            var op = Sync(conn.OperationGetAsync(operationId));
            if (!op.Kind.StartsWith("plc.", StringComparison.Ordinal))
                throw new MosaicException(ErrorCodes.NotFound, Tr($"The operation {operationId} is not an upload to a PLC ({op.Kind})."));
            result["operationId"] = operationId;
            PutOperation(op);
            PrintOperation(op);
            if (!op.Completed) return 0;
            ThrowIfSimulatorFailed(op);
            return 0;
        }
    }

    // ------------------------------------------------------------------------------------------------
    // plc run, plc halt
    // ------------------------------------------------------------------------------------------------
    /// <summary>
    /// HALT (<paramref name="restart"/> null) or RUN of the program in the PLC by plc.exe. The checks of the target
    /// are those of plc deploy: the allow-list, the .PLC of the open project and IDENT. The program itself is not checked.
    /// </summary>
    public int PlcControlOp(InstanceSelector sel, string? targetAddress, string? restart) => WithReason(() =>
    {
        if (restart is not null) RequireRestart(restart);
        var target = RequireTargetAddress(targetAddress);
        result["target"] = target.ToString();
        RequireAllowedTarget(target);
        var (_, conn, st) = ConnectPlc(sel);
        using (conn)
        {
            var project = RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            RequirePlcTarget(Sync(conn.PlcStatusAsync()), target);
            var expect = PlcProject.Expectation(project.ProjectDir, project.ProjectName);
            var plc = PhysicalPlcFactory(conn.Instance!, target);
            result["ident"] = PlcProbe.Ident(plc, target, expect.Ident);
            var before = PlcProbe.Mode(plc);
            result["stateBefore"] = before;
            info(restart is null ? Tr($"HALT of the PLC {target}…") : Tr($"RUN of the PLC {target} (restart {restart})…"));
            // A restart sent in RUN ends with success but restarts nothing (measured on a CP-1001 and F2), so HALT goes first.
            bool stopFirst = restart is "warm" or "cold" && before != "halt";
            if (stopFirst) SendPlcControl(plc, target, ["halt"], "halt", stopped: false);
            string[] command = restart switch { null => ["halt"], "none" => ["run"], "warm" => ["restart", "hot"], _ => ["restart", "cold"] };
            var state = SendPlcControl(plc, target, command, restart is null ? "halt" : "run", stopFirst);
            info(Tr($"PLC {target}: state {state}."));
        }
        return 0;
    });

    /// <summary>Sends one command and waits for the mode; <paramref name="stopped"/> = this operation has already stopped the program.</summary>
    private string SendPlcControl(IPlcRunner plc, PlcTarget target, string[] command, string want, bool stopped)
    {
        // The PLC serves one programming connection. It keeps it for 5 s after plc status or the previous command, and Mosaic
        // holds it while its communication is on (measured on a CP-1001; the simulator does not refuse). A refused command
        // was certainly not executed, so only this failure may be repeated.
        PlcCall call;
        bool held;
        for (var sw = Stopwatch.StartNew(); ; Thread.Sleep(250))
        {
            call = plc.Run(command, TimeSpan.FromSeconds(30));
            held = call.ExitCode != 0 && call.Stderr.Contains("holds its programming channel", StringComparison.OrdinalIgnoreCase);
            if (!held || sw.Elapsed > ChannelRelease) break;
        }
        if (held && !stopped)
            throw new MosaicException(ErrorCodes.PermissionDenied,
                Tr($"The PLC {target} refused the command, because another connection holds its programming channel. Usually it is Mosaic: turn its communication with the PLC off and try again. Nothing has changed in the PLC."), "plcChannelHeld");
        // Even a failed call may have reached the PLC, so its state decides what to report.
        string? state;
        for (var sw = Stopwatch.StartNew(); ; Thread.Sleep(500))
        {
            state = PlcProbe.Mode(plc);
            if (state == want || sw.Elapsed > ControlSettle) break;
        }
        bool verified = state == want && call.ExitCode == 0;
        result["verification"] = new JsonObject { ["state"] = state, ["expectedState"] = want, ["modeVerified"] = verified };
        if (call.ExitCode != 0)
            throw new ExitException(9, "Unknown", Tr($"plc.exe {string.Join(' ', command)} failed (exit {call.ExitCode}): {call.Stderr} The PLC {target} is in the state {(state ?? Tr("unreadable##loc"))}."));
        if (!verified)
            throw new ExitException(9, "Unknown", Tr($"The PLC {target} is in the state {(state ?? Tr("unreadable##loc"))}, expected {want}."));
        return state!;
    }

    /// <summary>How long to wait for the PLC to release the programming channel of an earlier command (replaceable in tests).</summary>
    internal static TimeSpan ChannelRelease = TimeSpan.FromSeconds(7);

    /// <summary>How long the PLC may take to report the new mode (replaceable in tests).</summary>
    internal static TimeSpan ControlSettle = TimeSpan.FromSeconds(10);

    private static PlcTarget RequireTargetAddress(string? targetAddress)
    {
        if (targetAddress is null)
            throw new UserException(Tr("--target-address is required: the address of the PLC (IPv4 or IPv4:port), which must match both the .PLC of the project and plc.allowedTargets."));
        if (!PlcTarget.TryParse(targetAddress, out var target))
            throw new UserException(Tr($"--target-address '{targetAddress}' is not an address IPv4 or IPv4:port."));
        return target;
    }

    // ------------------------------------------------------------------------------------------------
    // plc deploy
    // ------------------------------------------------------------------------------------------------
    public int PlcDeployOp(InstanceSelector sel, string buildId, string? targetAddress, string restart, bool run, string? method,
                           string? ifProgramNameDiffers, bool noWait, TimeSpan timeout) => WithReason(() =>
    {
        RequireRestart(restart);
        if (method != "standard")
            throw new UserException(Tr("--method is required and the only option for a physical PLC is standard: the whole program is uploaded and a running PLC stops during the upload (the tool does not support an online change of a physical PLC)."));
        ifProgramNameDiffers ??= "fail";
        if (!SimulatorConstants.IfProgramNameDiffers.Contains(ifProgramNameDiffers))
            throw new UserException(Tr("ifProgramNameDiffers must be fail (default: upload nothing) or replace (replace a program with another name)."));
        var target = RequireTargetAddress(targetAddress);
        result["buildId"] = buildId;
        result["target"] = target.ToString();
        RequireAllowedTarget(target);           // 1. before anything is contacted
        ArmCancel();
        var (inst, conn, st) = ConnectPlc(sel);
        try
        {
            var project = RequireProject(st);
            RefuseWhileSimulatorBusy(conn, st);
            var ps = Sync(conn.PlcStatusAsync());
            RequirePlcTarget(ps, target);       // 2.
            RequireOnlineChangesOff(ps);
            int? autoTransfer = ps.PlcFile?.Autofiletransfer;
            var (facts, artifact) = CheckBuildForDeploy(conn, project, buildId);   // 3.
            var expect = PlcProject.Expectation(project.ProjectDir, project.ProjectName);
            result["expectedIdent"] = expect.Ident;
            var plc = PhysicalPlcFactory(conn.Instance!, target);
            var ident = PlcProbe.Ident(plc, target, expect.Ident);                // 4. immediately before the send
            info(Tr($"IDENT {target}: '{ident}' matches the project CPU ({expect.Product}, CPM = {expect.Cpm})."));
            info(autoTransfer == 1
                ? Tr("Mosaic also transfers the SendRoot files with the program (autofiletransfer=1).")
                : Tr("Mosaic does not transfer the SendRoot files with the program (autofiletransfer is not 1)."));
            return RunSimulator(ref conn, inst,
                c => c.PlcDeployAsync(buildId, facts.Project.GroupPath, facts.Project.ProjectName, artifact, target, restart, run, ifProgramNameDiffers),
                Tr($"Uploading the build {buildId} to the PLC {target} (method standard{(ifProgramNameDiffers == "replace" ? Tr(", replace a program with another name") : "")}, restart {restart}{(run ? "" : Tr(", then HALT"))})"), noWait, timeout, expectedSw: null,
                afterOk: _ => VerifyAfterPlcDeploy(plc, target, expect, run, project, autoTransfer == 1), statusCommand: "plc status");
        }
        finally { conn.Dispose(); }
    });

    /// <summary>After ok: the same PLC, in the requested state, with the files of SendRoot.</summary>
    private void VerifyAfterPlcDeploy(IPlcRunner plc, PlcTarget target, PlcExpectation expect, bool run, ProjectInfo project, bool filesSent)
    {
        string ident;
        try { ident = PlcProbe.Ident(plc, target, expect.Ident); }
        catch (MosaicException e) { throw new ExitException(9, "Unknown", Tr($"The PLC cannot be verified after the upload: {e.Message}")); }
        var want = run ? "run" : "halt";
        var state = PlcProbe.State(plc);
        bool verified = state == want;
        var verification = new JsonObject { ["ident"] = ident, ["state"] = state, ["expectedState"] = want, ["modeVerified"] = verified };
        result["verification"] = verification;
        if (!verified)
            throw new ExitException(9, "Unknown", Tr($"The PLC {target} is in the state {(state ?? Tr("unreadable##loc"))} after the upload, expected {want}; the result is not verified."));
        info(Tr($"PLC {target}: IDENT '{ident}', state {state}."));
        var sendRoot = Path.Combine(project.ProjectDir, "SendRoot");
        if (!filesSent || !Directory.Exists(sendRoot))
        {
            result["sendRoot"] = new JsonObject { ["transferred"] = false };
            return;
        }
        var files = SendRootCheck.Verify(plc, sendRoot, Path.Combine(Path.GetTempPath(), "TaktAutomation", "plc-verify"));
        var missing = files.Where(f => !f.Present).Select(f => f.Path).ToList();
        var different = files.Where(f => f.ContentEqual == false).Select(f => f.Path).ToList();
        int compared = files.Count(f => f.ContentEqual == true);
        result["sendRoot"] = new JsonObject
        {
            ["transferred"] = true, ["files"] = files.Count, ["present"] = files.Count - missing.Count, ["contentVerified"] = compared,
            ["missing"] = new JsonArray(missing.Select(x => (JsonNode)x).ToArray()),
            ["different"] = new JsonArray(different.Select(x => (JsonNode)x).ToArray()),
        };
        info(Tr($"SendRoot: {files.Count - missing.Count}/{files.Count} files in the PLC, content compared for {compared} small files (up to {PlcConstants.SingleBlockBytes} B; larger files cannot be downloaded from CP-1001 through plc.exe, only their presence is verified)."));
        if (missing.Count > 0 || different.Count > 0)
            throw new ExitException(9, "Unknown",
                Tr($"The program is uploaded, but the SendRoot files do not match: missing [{string.Join(", ", missing)}], different [{string.Join(", ", different)}]."));
    }
}
