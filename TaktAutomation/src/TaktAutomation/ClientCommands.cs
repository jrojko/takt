using Mosaic.Client;
using TaktAutomation.Config;

namespace TaktAutomation;

/// <summary>
/// M2 commands over the Bridge IPC: instances, info, start, project, build, diagnostics, cancel, quit.
/// Parses the command line and calls <see cref="ClientOperations"/>, the implementation shared with the MCP server (ch. 11).
/// </summary>
internal sealed class ClientCommands
{
    private readonly AppPaths paths;
    private readonly Args a;
    private readonly ClientOperations ops;
    private readonly CancellationTokenSource ctrlC = new();
    private bool ctrlCHooked;

    public ClientCommands(AppPaths paths, Output output, Args a)
    {
        this.paths = paths;
        this.a = a;
        ops = new ClientOperations(paths, output.Result, output.Info, a.Flag("--verbose") ? Console.Error.WriteLine : null, ArmCtrlC);
    }

    // kept here for the existing callers and tests
    public static int ExitForError(int code) => ClientOperations.ExitForError(code);
    public static int ExitForOutcome(string outcome) => ClientOperations.ExitForOutcome(outcome);
    public static TimeSpan ParseDuration(string s) => ClientOperations.ParseDuration(s);

    /// <summary>Ctrl+C during a long operation sends operation.cancel instead of killing the CLI (ch. 10).</summary>
    private CancellationToken ArmCtrlC()
    {
        if (!ctrlCHooked)
        {
            ctrlCHooked = true;
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; ctrlC.Cancel(); };
        }
        return ctrlC.Token;
    }

    private InstanceSelector Selector()
    {
        int? pid = null;
        if (a.Option("--pid") is { } p)
            pid = int.TryParse(p, out var v) && v > 0 ? v : throw new UserException(Tr("--pid must be a positive integer."));
        var group = a.Option("--group");
        return new InstanceSelector(a.Option("--instance"), group is null ? null : Path.GetFullPath(group), pid);
    }

    /// <summary>The operations, after a check that the command line has no other option. Call it as the last thing,
    /// once the command has read all its options: C# evaluates it before the arguments of the call.</summary>
    private ClientOperations Checked()
    {
        a.EnsureAllUsed();
        return ops;
    }

    private TimeSpan Timeout()
    {
        var s = a.Option("--timeout");
        if (s is null)
        {
            try { s = UserSettings.Load(paths.SettingsFile).CliBuildTimeout; } catch (ConfigException) { }
        }
        return s is null ? TimeSpan.FromSeconds(300) : ParseDuration(s);
    }

    /// <summary>Wait for simulator operations: --timeout, else cli.simulatorTimeout, else 900 s (12.3.6).</summary>
    private TimeSpan SimulatorTimeout()
    {
        var s = a.Option("--timeout");
        if (s is null)
        {
            try { s = UserSettings.Load(paths.SettingsFile).CliSimulatorTimeout; } catch (ConfigException) { }
        }
        return s is null ? TimeSpan.FromSeconds(900) : ParseDuration(s);
    }

    /// <summary>plc status | plc deploy | plc run | plc halt: a physical PLC of plc.allowedTargets (not offered through MCP).</summary>
    public int Plc(string? sub)
    {
        const string deployUsage = "deploy <buildId> --target-address <IPv4[:port]> --restart cold|warm|none --method standard " +
                                   "[--if-program-name-differs fail|replace] [--no-run] [--no-wait]";
        string usage = Tr($"Usage: plc status [--operation <id>] | plc {deployUsage} | plc run --target-address <IPv4[:port]> --restart cold|warm|none | plc halt --target-address <IPv4[:port]>");
        var extra = a.Positional.Skip(2).ToList();
        switch (sub)
        {
            case "status":
            {
                if (extra.Count > 0) throw new UserException(usage);
                var operation = a.Option("--operation");
                var sel = Selector();
                return operation is null ? Checked().PlcStatusInfo(sel) : Checked().PlcOperationState(sel, operation);
            }
            case "deploy":
            {
                if (extra.Count != 1) throw new UserException(Tr($"Usage: plc {deployUsage}"));
                var targetAddress = a.Option("--target-address");
                var restart = Restart();
                var method = a.Option("--method");
                var ifProgramNameDiffers = a.Option("--if-program-name-differs");
                bool run = !a.Flag("--no-run");
                bool noWait = a.Flag("--no-wait");
                var timeout = SimulatorTimeout();
                var sel = Selector();
                return Checked().PlcDeployOp(sel, extra[0], targetAddress, restart, run, method, ifProgramNameDiffers, noWait, timeout);
            }
            case "run":
            case "halt":
            {
                if (extra.Count > 0) throw new UserException(usage);
                var targetAddress = a.Option("--target-address");
                var restart = sub == "run" ? Restart() : null;
                var sel = Selector();
                return Checked().PlcControlOp(sel, targetAddress, restart);
            }
            default:
                throw new UserException(usage);
        }
    }

    public int Simulator(string? sub)
    {
        const string deployUsage = "deploy <buildId> --restart cold|warm|none --method standard|online [--if-online-unavailable fail|standard] [--if-program-name-differs fail|replace] [--no-run] [--no-wait]";
        string usage = Tr($"Usage: simulator status [--operation <id>] | connect [--no-wait] | {deployUsage} | run --restart cold|warm|none [--no-wait] | halt [--no-wait] | read <name>…");
        var extra = a.Positional.Skip(2).ToList();
        void NoExtra(int n) { if (extra.Count > n) throw new UserException(usage); }
        switch (sub)
        {
            case "status":
            {
                NoExtra(0);
                var operation = a.Option("--operation");
                var sel = Selector();
                return operation is null ? Checked().SimulatorStatusInfo(sel) : Checked().SimulatorOperationState(sel, operation);
            }
            case "connect":
            {
                NoExtra(0);
                bool noWait = a.Flag("--no-wait");
                var timeout = SimulatorTimeout();
                var sel = Selector();
                return Checked().SimulatorConnectOp(sel, noWait, timeout);
            }
            case "deploy":
            {
                NoExtra(1);
                var buildId = extra.Count == 1 ? extra[0] : throw new UserException(Tr($"Usage: simulator {deployUsage}"));
                var restart = Restart();
                var method = a.Option("--method");
                var ifOnlineUnavailable = a.Option("--if-online-unavailable");
                var ifProgramNameDiffers = a.Option("--if-program-name-differs");
                bool run = !a.Flag("--no-run");
                bool noWait = a.Flag("--no-wait");
                var timeout = SimulatorTimeout();
                var sel = Selector();
                return Checked().SimulatorDeployOp(sel, buildId, restart, run, method, ifOnlineUnavailable, noWait, timeout,
                                                   ifProgramNameDiffers: ifProgramNameDiffers);
            }
            case "run":
            {
                NoExtra(0);
                var restart = Restart();
                bool noWait = a.Flag("--no-wait");
                var timeout = SimulatorTimeout();
                var sel = Selector();
                return Checked().SimulatorRunOp(sel, restart, noWait, timeout);
            }
            case "halt":
            {
                NoExtra(0);
                bool noWait = a.Flag("--no-wait");
                var timeout = SimulatorTimeout();
                var sel = Selector();
                return Checked().SimulatorHaltOp(sel, noWait, timeout);
            }
            case "read":
            {
                var sel = Selector();
                return Checked().SimulatorRead(sel, extra);
            }
            default:
                throw new UserException(usage);
        }
    }

    private string Restart() =>
        a.Option("--restart") is { } r && Mosaic.Client.SimulatorConstants.RestartTypes.Contains(r)
            ? r
            : throw new UserException(Tr("--restart cold|warm|none is required (it has no default). WARNING: none clears nothing, not even for a new program - the registers keep the values of the old program."));

    public int Instances() => Checked().Instances();

    public int Info()
    {
        var sel = Selector();
        return Checked().Info(sel);
    }

    public int Start()
    {
        var dir = a.Option("--mosaic") ?? throw new UserException(Tr("start: --mosaic <directory with Mosaic.exe> is missing."));
        var group = a.Option("--group");
        var project = a.Option("--project");
        if (project is not null && group is null) throw new UserException(Tr("start: --project requires --group."));
        var timeout = Timeout();
        bool dismiss = a.Flag("--dismiss-startup-dialogs");
        var monitor = a.Option("--monitor");
        return Checked().Start(dir, group, project, timeout, dismiss, monitor);
    }

    public int Project(string? sub)
    {
        switch (sub)
        {
            case "open":
            {
                var group = a.Positional.ElementAtOrDefault(2) ?? throw new UserException(Tr("Usage: project open <groupPath> [--project <name>]"));
                var sel = Selector();
                var project = a.Option("--project");
                var timeout = Timeout();
                return Checked().ProjectOpen(sel, group, project, timeout);
            }
            case "select":
            {
                var name = a.Positional.ElementAtOrDefault(2) ?? throw new UserException(Tr("Usage: project select <name>"));
                var sel = Selector();
                var timeout = Timeout();
                return Checked().ProjectSelect(sel, name, timeout);
            }
            case "close":
            {
                var sel = Selector();
                var timeout = Timeout();
                return Checked().ProjectClose(sel, timeout);
            }
            case "info":
            {
                var sel = Selector();
                return Checked().ProjectInfo(sel);
            }
            default:
                throw new UserException(Tr("Usage: project open <groupPath> [--project <name>] | select <name> | info | close"));
        }
    }

    public int Editor(string? sub)
    {
        if (sub == "current") return Checked().CurrentEditorWindow();
        if (sub == "restore")
        {
            if (!nint.TryParse(a.Option("--editor-window"), out var window) || !uint.TryParse(a.Option("--editor-pid"), out var pid))
                throw new UserException(Tr("Usage: editor restore --editor-window <hwnd> --editor-pid <pid> --instance <id>"));
            var editorSel = Selector();
            return Checked().ReturnToEditor(editorSel, window, pid);
        }
        string usage = Tr("Usage: editor reload <file>…   (the editors of files changed on disk take over their content; UNSAVED CHANGES in them are lost)");
        if (sub != "reload") throw new UserException(usage);
        var files = a.Positional.Skip(2).Select(Path.GetFullPath).ToList();
        if (files.Count == 0) throw new UserException(usage);
        var timeout = Timeout();
        var sel = Selector();
        return Checked().EditorReload(sel, files, timeout);
    }

    public int Build(string? sub) => sub switch
    {
        null => BuildRun(),
        "for" => BuildRun(checkTarget: true),
        "status" => BuildStatus(),
        "list" => BuildList(),
        _ => throw new UserException(Tr("Usage: build [for <group.mpr> <name>] [--all] [--changed <file>…] [--no-wait] | build status <buildId> | build list [--limit n]")),
    };

    // A subcommand rather than new options: older CLIs check unused options only AFTER running the command.
    private int BuildRun(bool checkTarget = false)
    {
        Action<ProjectInfo>? guard = null;
        if (checkTarget)
        {
            if (a.Positional.Count != 4 || string.IsNullOrWhiteSpace(a.Positional[2]) || string.IsNullOrWhiteSpace(a.Positional[3]))
                throw new UserException(Tr("Usage: build for <group.mpr> <name> [--all] [--changed <file>…] [--no-wait]"));
            var group = Path.GetFullPath(a.Positional[2]);
            var name = a.Positional[3];
            guard = p =>
            {
                if (!string.Equals(Path.GetFullPath(p.GroupPath), group, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(p.ProjectName, name, StringComparison.OrdinalIgnoreCase))
                    throw new MosaicException(ErrorCodes.StaleProject,
                        Tr($"A build of {group} / {name} was requested, Mosaic has {p.GroupPath} / {p.ProjectName} open. Nothing was compiled."));
            };
        }
        var changed = a.Options("--changed").Select(Path.GetFullPath).ToList();
        bool noWait = a.Flag("--no-wait");
        bool all = a.Flag("--all");
        var timeout = Timeout();
        var selector = Selector();
        return Checked().Build(selector, changed, noWait, timeout, guard, full: all, requireCheckedReload: checkTarget);
    }

    private int BuildStatus()
    {
        var sel = Selector();
        var id = a.Positional.ElementAtOrDefault(2) ?? throw new UserException(Tr("Usage: build status <buildId>"));
        return Checked().BuildStatus(sel, id);
    }

    private int BuildList()
    {
        int limit = 32;
        if (a.Option("--limit") is { } l && (!int.TryParse(l, out limit) || limit < 1 || limit > 32)) throw new UserException(Tr("--limit must be 1..32."));
        var sel = Selector();
        return Checked().BuildList(sel, limit);
    }

    public int Diagnostics()
    {
        var sel = Selector();
        return Checked().Diagnostics(sel, a.Positional.ElementAtOrDefault(1));
    }

    public int Cancel()
    {
        var id = a.Positional.ElementAtOrDefault(1) ?? throw new UserException(Tr("Usage: cancel <operationId>"));
        var sel = Selector();
        return Checked().Cancel(sel, id);
    }

    public int Quit()
    {
        var timeout = Timeout();
        var sel = Selector();
        return Checked().Quit(sel, timeout);
    }
}
