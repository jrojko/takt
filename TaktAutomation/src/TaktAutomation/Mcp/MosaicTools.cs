using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mosaic.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TaktAutomation.Config;

namespace TaktAutomation.Mcp;

/// <summary>
/// MCP tools, including the simulator. Every tool calls <see cref="ClientOperations"/> –
/// the same implementation as the CLI – and returns the CLI <c>result</c> object:
/// <list type="bullet">
/// <item>success (also a build with outcome compileFailed/rejected/…): <c>isError = false</c>, text and structuredContent =
/// <c>result</c> of <c>TaktAutomation … --json</c>;</item>
/// <item>error: <c>isError = true</c>, <c>{"error": {code, name, message}, "result": partial | null}</c> with the code and name of
/// the CLI (ch. 10), e.g. 11 <c>PermissionDenied</c>, 7 <c>Timeout</c> with <c>buildId</c> and the operation state.</item>
/// </list>
/// Mutations are sent once and never retried. Cancelling an MCP request does not cancel the operation in Mosaic (like a
/// disconnected IPC client, 4.6); the state can be read with mosaic_build_result.
/// </summary>
/// <param name="log">one line per tool call (stderr)</param>
/// <param name="verbose">also the progress lines of the operations</param>
internal sealed class MosaicTools(AppPaths paths, McpPolicy policy, Action<string> log, bool verbose = false)
{
    public static readonly string[] Names =
    [
        "mosaic_list_instances", "mosaic_project_info", "mosaic_open_project", "mosaic_build",
        "mosaic_build_result", "mosaic_build_diagnostics", "mosaic_close_project",
        "mosaic_simulator_status", "mosaic_simulator_connect", "mosaic_simulator_deploy", "mosaic_simulator_run",
        "mosaic_simulator_halt", "mosaic_simulator_operation", "mosaic_simulator_read",
    ];

    private const string SelectorHelp = "Without instanceId and groupPath the only running instance is selected (with several instances, the error InstanceAmbiguous with a list).";

    // ------------------------------------------------------------------------------------------------
    // tools (ch. 11)
    // ------------------------------------------------------------------------------------------------
    [McpServerTool(Name = "mosaic_list_instances", Title = "Mosaic instances", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("List of running Mosaic instances with an active TaktBridge (InstanceInfo, state and open project). Same result as `TaktAutomation instances --json`.")]
    public Task<CallToolResult> ListInstances() =>
        Run("mosaic_list_instances", ops => ops.Instances());

    [McpServerTool(Name = "mosaic_project_info", Title = "Open project", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("The open project group and project of the selected instance (ProjectInfo or null). Same result as `TaktAutomation project info --json`. " + SelectorHelp)]
    public Task<CallToolResult> ProjectInfo(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null) =>
        Run("mosaic_project_info", ops => ops.ProjectInfo(Selector(instanceId, groupPath)));

    [McpServerTool(Name = "mosaic_open_project", Title = "Open a project", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Opens a project group (.mpr) and optionally selects a project (project.open). Allowed only for groups below mcp.allowedRoots in settings.json, otherwise PermissionDenied. " +
                 "If another group is open, returns GroupOpen (use mosaic_close_project first). A modal window of Mosaic gives InteractionRequired; windows are not confirmed. The mutation is not repeated automatically.")]
    public Task<CallToolResult> OpenProject(
        [Description("absolute path to the project group file (.mpr)")] string groupPath,
        [Description("name of the project in the group; without it the active project of the group stays")] string? projectName = null,
        [Description("instance ID from mosaic_list_instances; without it the only running instance")] string? instanceId = null) =>
        Run("mosaic_open_project", ops =>
        {
            var group = AbsolutePath(groupPath, nameof(groupPath));
            policy.RequireAllowed(group, "mosaic_open_project");
            return ops.ProjectOpen(new InstanceSelector(instanceId), group, Optional(projectName), DefaultTimeout());
        });

    [McpServerTool(Name = "mosaic_build", Title = "Build the project", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Standard (incremental) compilation of the open project, identical to Compile in the Mosaic window (build.start), and waiting for the result. Allowed only for a project whose group is below mcp.allowedRoots. " +
                 "Result: outcome (succeeded, compileFailed, rejected, integrationFailed, cancelled, unknown), diagnostics with file and line, artifact and manifest. Mosaic saves unsaved editors before the compilation. " +
                 "When timeoutSeconds expires, returns the error Timeout with buildId and the state of the operation; the build continues – get the result with mosaic_build_result, DO NOT REPEAT the build. " + SelectorHelp)]
    public Task<CallToolResult> Build(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance (selects the instance)")] string? groupPath = null,
        [Description("absolute paths of files changed outside Mosaic; Mosaic reloads their editors from disk before the compilation")] string[]? changedFiles = null,
        [Description("how long to wait for the result (1–86400 s); default cli.buildTimeout from settings.json, otherwise 300 s")] int? timeoutSeconds = null,
        [Description("true = full build of the current project (Build all) instead of the standard one (Compile); requires TaktBridge 0.6.7")] bool all = false) =>
        Run("mosaic_build", ops =>
        {
            var sel = Selector(instanceId, groupPath);
            var changed = (changedFiles ?? []).Select(f => AbsolutePath(f, nameof(changedFiles))).ToList();
            var timeout = timeoutSeconds is null ? DefaultTimeout()
                : timeoutSeconds is >= 1 and <= 86400 ? TimeSpan.FromSeconds(timeoutSeconds.Value)
                : throw new UserException(Tr("timeoutSeconds must be 1..86400."));
            policy.Roots();  // empty allowedRoots: denied before any IPC
            return ops.Build(sel, changed, noWait: false, timeout, guard: p => policy.RequireAllowed(p.GroupPath, "mosaic_build"), full: all);
        });

    [McpServerTool(Name = "mosaic_build_result", Title = "Build result", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Classified result of a build by buildId (also of an unfinished one: outcome running, phase). Same result as `TaktAutomation build status <buildId> --json`.")]
    public Task<CallToolResult> BuildResult(
        [Description("buildId from mosaic_build")] string buildId,
        [Description("instance ID from mosaic_list_instances; without it the only running instance")] string? instanceId = null) =>
        Run("mosaic_build_result", ops => ops.BuildStatus(new InstanceSelector(instanceId), Required(buildId, nameof(buildId))));

    [McpServerTool(Name = "mosaic_build_diagnostics", Title = "Build diagnostics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Diagnostics of a build (hooks, compiler, Bridge) with file, line and severity. Same result as `TaktAutomation diagnostics <buildId> --json`; " +
                 "maxItems limits only the list items, the counts errors and warnings stay complete.")]
    public Task<CallToolResult> BuildDiagnostics(
        [Description("buildId from mosaic_build")] string buildId,
        [Description("instance ID from mosaic_list_instances; without it the only running instance")] string? instanceId = null,
        [Description("at most this many entries of diagnostics.items (0–10000); without it all of them")] int? maxItems = null) =>
        Run("mosaic_build_diagnostics", ops =>
        {
            int max = maxItems is null ? int.MaxValue : maxItems is >= 0 and <= 10000 ? maxItems.Value : throw new UserException(Tr("maxItems must be 0..10000."));
            return ops.Diagnostics(new InstanceSelector(instanceId), Required(buildId, nameof(buildId)), max);
        });

    [McpServerTool(Name = "mosaic_close_project", Title = "Close the project", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Closes the open project group (project.close). Allowed only for a group below mcp.allowedRoots. Mosaic's question about unsaved changes is not confirmed (InteractionRequired). " + SelectorHelp)]
    public Task<CallToolResult> CloseProject(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null) =>
        Run("mosaic_close_project", ops =>
        {
            var sel = Selector(instanceId, groupPath);
            policy.Roots();
            return ops.ProjectClose(sel, DefaultTimeout(), guard: p => policy.RequireAllowed(p?.GroupPath, "mosaic_close_project"));
        });

    // ------------------------------------------------------------------------------------------------
    // M4: simulator tools (ch. 11, 12.3). All of them require the open project below mcp.allowedRoots and work with the
    // simulator inside Mosaic only (127.0.0.1); no physical PLC is ever addressed.
    // ------------------------------------------------------------------------------------------------
    private const string SimulatorHelp = "Only the PLC simulator inside Mosaic (127.0.0.1), never a physical PLC. Allowed only for a project below mcp.allowedRoots. ";
    private const string RestartHelp = "Restart type (required, no default): cold = clears all variables; warm = keeps RETAIN, clears the others; " +
                                       "none = clears NOTHING, not even for a new program - the registers keep the values of the old program (even if the layout of the variables has changed).";
    private const string WaitHelp = " When timeoutSeconds expires, returns the error Timeout with operationId; the operation continues, DO NOT REPEAT it - mosaic_simulator_operation gives the result.";

    [McpServerTool(Name = "mosaic_simulator_status", Title = "Simulator state", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(SimulatorHelp + "State of the communication, RUN/HALT, settings in the .PLC, whether the simulator is verified, and the loaded build. " + SelectorHelp)]
    public Task<CallToolResult> SimulatorStatus(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null) =>
        Simulate("mosaic_simulator_status", instanceId, groupPath, (ops, sel, guard) => ops.SimulatorStatusInfo(sel, guard));

    [McpServerTool(Name = "mosaic_simulator_connect", Title = "Turn on communication with the simulator", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description(SimulatorHelp + "Turns on communication with the simulator (only when the .PLC of the project is the simulator and the settings in the memory of Mosaic provably match it). " +
                 "Mosaic saves all files while doing so (like File → Save all). Leaves communication that is already on; there is no way to turn it off. " +
                 "Neither deploy nor run turns communication on by itself." + WaitHelp + " " + SelectorHelp)]
    public Task<CallToolResult> SimulatorConnect(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null,
        [Description("how long to wait (1–86400 s); default cli.simulatorTimeout, otherwise 900 s")] int? timeoutSeconds = null) =>
        Simulate("mosaic_simulator_connect", instanceId, groupPath,
            (ops, sel, guard) => ops.SimulatorConnectOp(sel, noWait: false, SimulatorTimeout(timeoutSeconds), guard));

    [McpServerTool(Name = "mosaic_simulator_deploy", Title = "Upload a build to the simulator", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description(SimulatorHelp + "Uploads the last successful build (buildId from mosaic_build) to the simulator; no other build may have run since then. " +
                 "A build that is already loaded is not sent again: method=standard with restart=cold or warm stops the running program and restarts it. " +
                 "Confirms only known Mosaic dialogs (send the program, program names verification, online change dialog, HALT warning, restart type); leaves any other window to the user (interaction). " +
                 "If the PLC runs a program with another name, by default nothing is uploaded and the error is ProgramNameMismatch; ifProgramNameDiffers=replace replaces it. " +
                 "A successful online change is not supported yet: method=online only finds out that the online change cannot be made and, depending on ifOnlineUnavailable, " +
                 "either ends with the error OnlineChangeUnavailable without touching the PLC, or uploads the whole program. In any other state of the dialog it clicks nothing and waits for a person. " +
                 "An online change cannot be forced." + WaitHelp + " " + SelectorHelp)]
    public Task<CallToolResult> SimulatorDeploy(
        [Description("buildId of the last successful build")] string buildId,
        [Description(RestartHelp + " Used only with a standard upload.")] string restart,
        [Description("upload method (required, no default): standard = the whole program, a running PLC stops during the upload; online = online change")] string method,
        [Description("required with method=online and only there: fail = if online is not possible, upload nothing; standard = upload the whole program (stops the control)")] string? ifOnlineUnavailable = null,
        [Description("true (default) = RUN after the upload; false = HALT after the upload (the program runs briefly), only with method=standard")] bool run = true,
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null,
        [Description("how long to wait (1–86400 s); default cli.simulatorTimeout, otherwise 900 s")] int? timeoutSeconds = null,
        [Description("if the PLC runs a program with another name: fail (default) = upload nothing, error ProgramNameMismatch; replace = replace the program")] string? ifProgramNameDiffers = null) =>
        Simulate("mosaic_simulator_deploy", instanceId, groupPath, (ops, sel, guard) =>
            ops.SimulatorDeployOp(sel, Required(buildId, nameof(buildId)), restart, run, method, Optional(ifOnlineUnavailable), noWait: false,
                                  SimulatorTimeout(timeoutSeconds), guard, Optional(ifProgramNameDiffers)));

    [McpServerTool(Name = "mosaic_simulator_run", Title = "RUN of the simulator", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description(SimulatorHelp + "Starts the loaded program (only when no build has run since the last deploy). restart=cold or warm first stops a running program; none lets it run on." + WaitHelp + " " + SelectorHelp)]
    public Task<CallToolResult> SimulatorRun(
        [Description(RestartHelp)] string restart,
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null,
        [Description("how long to wait (1–86400 s); default cli.simulatorTimeout, otherwise 900 s")] int? timeoutSeconds = null) =>
        Simulate("mosaic_simulator_run", instanceId, groupPath,
            (ops, sel, guard) => ops.SimulatorRunOp(sel, restart, noWait: false, SimulatorTimeout(timeoutSeconds), guard));

    [McpServerTool(Name = "mosaic_simulator_halt", Title = "HALT of the simulator", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description(SimulatorHelp + "Stops the program in the simulator. " + SelectorHelp)]
    public Task<CallToolResult> SimulatorHalt(
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null,
        [Description("how long to wait (1–86400 s); default cli.simulatorTimeout, otherwise 900 s")] int? timeoutSeconds = null) =>
        Simulate("mosaic_simulator_halt", instanceId, groupPath,
            (ops, sel, guard) => ops.SimulatorHaltOp(sel, noWait: false, SimulatorTimeout(timeoutSeconds), guard));

    [McpServerTool(Name = "mosaic_simulator_operation", Title = "State of a simulator operation", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(SimulatorHelp + "State and result of a simulator operation (after waiting timed out). A running operation is neither repeated nor stopped. " +
                 "If it waits for a dialog, returns interaction; the user must close the dialog. " + SelectorHelp)]
    public Task<CallToolResult> SimulatorOperation(
        [Description("operationId of the simulator operation")] string operationId,
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null) =>
        Simulate("mosaic_simulator_operation", instanceId, groupPath,
            (ops, sel, guard) => ops.SimulatorOperationState(sel, Required(operationId, nameof(operationId)), guard));

    [McpServerTool(Name = "mosaic_simulator_read", Title = "Read variables from the simulator", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(SimulatorHelp + "Values of variables of the loaded build by name (case-insensitive, variables of instances as INSTANCE~NAME). " +
                 "Types SINT, USINT, INT, UINT, DINT, UDINT, REAL, LREAL; V1 does not read bits and arrays. " + SelectorHelp)]
    public Task<CallToolResult> SimulatorRead(
        [Description("names of the variables")] string[] names,
        [Description("instance ID from mosaic_list_instances")] string? instanceId = null,
        [Description("absolute path to the project group file (.mpr) open in the wanted instance")] string? groupPath = null) =>
        Simulate("mosaic_simulator_read", instanceId, groupPath,
            (ops, sel, guard) => ops.SimulatorRead(sel, (names ?? []).Select(n => Required(n, nameof(names))).ToList(), guard));

    private Task<CallToolResult> Simulate(string tool, string? instanceId, string? groupPath,
                                          Func<ClientOperations, InstanceSelector, ClientOperations.ProjectGuard, int> op) =>
        Run(tool, ops =>
        {
            var sel = Selector(instanceId, groupPath);
            policy.Roots();   // empty allowedRoots: denied before any IPC
            return op(ops, sel, g => policy.RequireAllowed(g, tool));
        });

    private TimeSpan SimulatorTimeout(int? timeoutSeconds)
    {
        if (timeoutSeconds is { } t)
            return t is >= 1 and <= 86400 ? TimeSpan.FromSeconds(t) : throw new UserException(Tr("timeoutSeconds must be 1..86400."));
        string? s = null;
        try { s = UserSettings.Load(paths.SettingsFile).CliSimulatorTimeout; } catch (ConfigException) { }
        return s is null ? TimeSpan.FromSeconds(900) : ClientOperations.ParseDuration(s);
    }

    // ------------------------------------------------------------------------------------------------
    // common
    // ------------------------------------------------------------------------------------------------
    private static string? Optional(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string Required(string? s, string name) =>
        string.IsNullOrWhiteSpace(s) ? throw new UserException(Tr($"The parameter {name} is missing.")) : s;

    private static string AbsolutePath(string? s, string name) =>
        McpPolicy.IsPlainAbsolutePath(s) ? Util.NormalizePath(s!) : throw new UserException(Tr($"{name}: an absolute path is required (e.g. W:\\Projects\\K_group.mpr), got '{s}'."));

    private static InstanceSelector Selector(string? instanceId, string? groupPath) =>
        new(Optional(instanceId), Optional(groupPath) is { } g ? AbsolutePath(g, nameof(groupPath)) : null);

    private TimeSpan DefaultTimeout()
    {
        string? s = null;
        try { s = UserSettings.Load(paths.SettingsFile).CliBuildTimeout; } catch (ConfigException) { }
        return s is null ? TimeSpan.FromSeconds(300) : ClientOperations.ParseDuration(s);
    }

    /// <summary>Runs one operation off the MCP message loop and converts its result or error into a tool result.</summary>
    private Task<CallToolResult> Run(string tool, Func<ClientOperations, int> op) => Task.Run(() =>
    {
        var result = new JsonObject();
        // cancelling the MCP request never sends operation.cancel (see the class remarks)
        var ops = new ClientOperations(paths, result, line => { if (verbose) log($"{tool}: {line}"); }, verbose ? line => log($"{tool}: {line}") : null,
            () => CancellationToken.None);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            int code = op(ops);
            log(Tr($"{tool}: finished in {sw.ElapsedMilliseconds} ms (CLI code {code})"));
            return Success(result);
        }
        catch (Exception e)
        {
            var (code, name, message) = ErrorReport.Describe(e, verbose: false);
            log(Tr($"{tool}: error {code} {name}: {message}"));
            return Error(code, name, message, result);
        }
    });

    internal static CallToolResult Success(JsonObject result) => Make(result, isError: false);

    internal static CallToolResult Error(int code, string name, string message, JsonObject partial)
    {
        var doc = new JsonObject
        {
            ["error"] = new JsonObject { ["code"] = code, ["name"] = name, ["message"] = message },
            ["result"] = partial.Count > 0 ? partial : null,
        };
        return Make(doc, isError: true);
    }

    private static CallToolResult Make(JsonObject doc, bool isError)
    {
        var text = Util.ToJson(doc);
        return new CallToolResult
        {
            IsError = isError,
            Content = [new TextContentBlock { Text = text }],
            StructuredContent = JsonSerializer.Deserialize<JsonElement>(text),
        };
    }
}
