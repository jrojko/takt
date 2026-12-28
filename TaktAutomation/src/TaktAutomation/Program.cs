using System.Text;
using Mosaic.Client;
using TaktAutomation;
using TaktAutomation.Bridge;
using TaktAutomation.Config;
using TaktAutomation.Hooks;

// TaktAutomation.exe - CLI, action host and Bridge installer of Takt Automation.
Console.OutputEncoding = new UTF8Encoding(false);
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
return Cli.Run(args);

internal static class Cli
{
    private const string UsageEnglish = """
        TaktAutomation 0.9.0

        Usage: TaktAutomation <command> [options]

          instances
          info
          start --mosaic <directory> [--group <group.mpr> [--project <name>]] [--dismiss-startup-dialogs] [--monitor <primary|secondary|number|DISPLAYn>]
          project open <group.mpr> [--project <name>]
          editor current | editor restore --editor-window <hwnd> --editor-pid <pid> --instance <id>
          project select <name> | project info | project close
          build [for <group.mpr> <name>] [--all] [--changed <file>…] [--no-wait]
          build status <buildId> | build list [--limit n]
          diagnostics [<buildId>]
          editor reload <file>…            (the editors of changed files take over the content from disk; UNSAVED CHANGES in them are lost)
          cancel <operationId>
          quit
          simulator status [--operation <operationId>]
          simulator connect [--no-wait]    (turns on communication only with a verified simulator; it cannot be turned off here)
          simulator deploy <buildId> --restart cold|warm|none --method standard|online
                                           [--if-online-unavailable fail|standard] [--if-program-name-differs fail|replace]
                                           [--no-run] [--no-wait]
                                           --method is required: standard uploads the whole program (a running PLC stops),
                                           online so far only finds out that an online change cannot be made; the required
                                           --if-online-unavailable then ends (fail, PLC unchanged) or uploads the whole program.
                                           An online change cannot be forced. --no-run only with --method standard.
                                           If the PLC runs a program with another name, nothing is uploaded (ProgramNameMismatch);
                                           --if-program-name-differs replace replaces it.
          simulator run --restart cold|warm|none [--no-wait] | simulator halt [--no-wait]
          simulator read <name>…
                                           --restart is required: cold clears all variables, warm keeps RETAIN,
                                           none clears nothing even for a new program - the registers KEEP THE VALUES
                                           OF THE OLD PROGRAM (even if the layout of the variables has changed);
                                           run, and deploy of the loaded build, with cold or warm
                                           first stop a running program
          plc status [--operation <operationId>]
          plc deploy <buildId> --target-address <IPv4[:port]> --restart cold|warm|none --method standard
                                           [--if-program-name-differs fail|replace] [--no-run] [--no-wait]
                                           Uploads the last successful build to a physical PLC (Ethernet, UDP); Mosaic also
                                           transfers the SendRoot files. The target must be in plc.allowedTargets
                                           in settings.json and match the .PLC of the project, the IDENT of the PLC must match the project CPU.
                                           The project must have online changes disabled (onlinechngs=0 in the .PLC).
                                           A running PLC stops during the upload. Not available through MCP.
          plc run --target-address <IPv4[:port]> --restart cold|warm|none | plc halt --target-address <IPv4[:port]>
                                           Starts or stops the program in a physical PLC, with the same checks of the target
                                           as plc deploy. The program itself is not checked. Not available through MCP.
          mcp                              (MCP server over stdio for agents)
          bridge install --mosaic <directory> [--accept-unknown-mosaic] [--dll <TaktBridge.dll>]
          bridge uninstall --mosaic <directory>
          bridge status [--mosaic <directory>]
          allow-root <directory>           (hooks of configurations below the folder run without asking; hooks.allowedRoots)
          deny-root <directory> | roots
          doctor [--group <group.mpr>] [--mosaic <directory>]
          hook --request <file>            (internal mode for TaktBridge.dll)
          version

        Global options: --json (one JSON document on stdout), --verbose,
          choice of the instance: --instance <id> | --pid <pid> | --group <group.mpr> (a single instance is chosen automatically),
          --timeout <duration> (e.g. 300s, 5m; default cli.buildTimeout from settings.json, otherwise 300 s;
          for simulator and plc cli.simulatorTimeout, otherwise 900 s; a timeout neither stops nor repeats an upload)
        Language of the texts: TAKT_AUTOMATION_LANGUAGE=en|cs, "language" in settings.json, otherwise the language of Windows.
        """;

    private const string UsageCzech = """
        TaktAutomation 0.9.0

        Použití: TaktAutomation <příkaz> [volby]

          instances
          info
          start --mosaic <adresář> [--group <skupina.mpr> [--project <název>]] [--dismiss-startup-dialogs] [--monitor <primary|secondary|číslo|DISPLAYn>]
          project open <skupina.mpr> [--project <název>]
          editor current | editor restore --editor-window <hwnd> --editor-pid <pid> --instance <id>
          project select <název> | project info | project close
          build [for <skupina.mpr> <název>] [--all] [--changed <soubor>…] [--no-wait]
          build status <buildId> | build list [--limit n]
          diagnostics [<buildId>]
          editor reload <soubor>…          (editory změněných souborů převezmou obsah z disku; NEULOŽENÉ ÚPRAVY v nich se ztratí)
          cancel <operationId>
          quit
          simulator status [--operation <operationId>]
          simulator connect [--no-wait]    (zapne komunikaci jen s ověřeným simulátorem; vypnutí nenabízí)
          simulator deploy <buildId> --restart cold|warm|none --method standard|online
                                           [--if-online-unavailable fail|standard] [--if-program-name-differs fail|replace]
                                           [--no-run] [--no-wait]
                                           --method je povinný: standard nahraje celý program (běžící PLC se zastaví),
                                           online zatím jen zjistí, že online změnu nelze provést, a pak podle povinného
                                           --if-online-unavailable skončí (fail, PLC beze změny) nebo nahraje celý program.
                                           Online změnu nelze vynutit. --no-run jen s --method standard.
                                           Běží-li v PLC program jiného jména, nic se nenahraje (ProgramNameMismatch);
                                           --if-program-name-differs replace ho nahradí.
          simulator run --restart cold|warm|none [--no-wait] | simulator halt [--no-wait]
          simulator read <název>…
                                           --restart je povinný: cold vynuluje všechny proměnné, warm zachová RETAIN,
                                           none nic nevynuluje ani u nového programu - v registrech ZŮSTANOU HODNOTY
                                           STARÉHO PROGRAMU (i když se změnilo rozložení proměnných);
                                           run a deploy už nahraného buildu s cold nebo warm
                                           běžící program nejdřív zastaví
          plc status [--operation <operationId>]
          plc deploy <buildId> --target-address <IPv4[:port]> --restart cold|warm|none --method standard
                                           [--if-program-name-differs fail|replace] [--no-run] [--no-wait]
                                           Nahraje poslední úspěšný build do fyzického PLC (Ethernet, UDP) a Mosaic
                                           s ním přenese soubory SendRoot. Cíl musí být v plc.allowedTargets
                                           v settings.json a shodovat se s .PLC projektu, IDENT PLC s CPU projektu.
                                           Projekt musí mít vypnuté online změny (onlinechngs=0 v .PLC).
                                           Běžící PLC se po dobu nahrávání zastaví. Přes MCP nedostupné.
          plc run --target-address <IPv4[:port]> --restart cold|warm|none | plc halt --target-address <IPv4[:port]>
                                           Spustí nebo zastaví program ve fyzickém PLC se stejnými kontrolami cíle
                                           jako plc deploy. Samotný program se nekontroluje. Přes MCP nedostupné.
          mcp                              (MCP server přes stdio pro agenty)
          bridge install --mosaic <adresář> [--accept-unknown-mosaic] [--dll <TaktBridge.dll>]
          bridge uninstall --mosaic <adresář>
          bridge status [--mosaic <adresář>]
          allow-root <adresář>             (hooky z konfigurací pod složkou se spustí bez dotazu; hooks.allowedRoots)
          deny-root <adresář> | roots
          doctor [--group <skupina.mpr>] [--mosaic <adresář>]
          hook --request <soubor>          (interní režim pro TaktBridge.dll)
          version

        Globální volby: --json (jeden JSON dokument na stdout), --verbose,
          výběr instance: --instance <id> | --pid <pid> | --group <skupina.mpr> (jediná instance se vybere sama),
          --timeout <doba> (např. 300s, 5m; výchozí cli.buildTimeout ze settings.json, jinak 300 s;
          u simulator a plc cli.simulatorTimeout, jinak 900 s; vypršení nahrávání nezastaví ani nezopakuje)
        Jazyk textů: TAKT_AUTOMATION_LANGUAGE=en|cs, "language" v settings.json, jinak jazyk Windows.
        """;

    public static int Run(string[] argv)
    {
        var paths = new AppPaths();
        Texts.Choose(paths.SettingsFile);
        Args a;
        try { a = new Args(argv); }
        catch (UserException e)
        {
            // invalid command line: still exactly one JSON document with --json (2.13)
            var o = new Output(argv.FirstOrDefault(x => !x.StartsWith("--", StringComparison.Ordinal)) ?? "help", argv.Contains("--json"));
            o.Finish(e.ExitCode, "InvalidInput", e.Message);
            return e.ExitCode;
        }
        var first = a.Positional.FirstOrDefault();
        bool twoWords = first is "bridge" or "project" or "simulator" or "plc" or "editor" || first == "build" && a.Positional.ElementAtOrDefault(1) is "status" or "list";
        var command = string.Join(' ', a.Positional.Take(twoWords ? 2 : 1));
        var output = new Output(command.Length == 0 ? "help" : command, a.Flag("--json"));
        // MCP: stdout carries only MCP frames (ch. 11). The transport writes to the raw stdout stream; anything written
        // through Console.Out (including an error document of this method) goes to stderr.
        if (a.Positional.FirstOrDefault() == "mcp") Console.SetOut(Console.Error);
        try
        {
            int code = Dispatch(a, paths, output);
            if (a.Positional.FirstOrDefault() is not ("hook" or "mcp")) output.Finish(code);
            return code;
        }
        catch (Exception e)
        {
            var (code, name, message) = ErrorReport.Describe(e, a.Flag("--verbose"));
            output.Finish(code, name, message);
            return code;
        }
    }

    /// <summary>Every command reads its options and calls <see cref="Args.EnsureAllUsed"/> before it does anything:
    /// an upload or an installation must not run with a mistyped option (CommandOptionsTests goes through all of them).</summary>
    internal static int Dispatch(Args a, AppPaths paths, Output output)
    {
        var sub = a.Positional.ElementAtOrDefault(1);
        return a.Positional.FirstOrDefault() switch
        {
            "hook" => Hook(a, paths),
            "allow-root" => new Commands(paths, output).AllowRoot(Single(a, "allow-root")),
            "deny-root" => new Commands(paths, output).DenyRoot(Single(a, "deny-root")),
            "roots" => Roots(a, paths, output),
            "doctor" => Doctor(a, paths, output),
            "bridge" => Bridge(a, output),
            "version" or "--version" => Version(a, output),
            "instances" => new ClientCommands(paths, output, a).Instances(),
            "info" => new ClientCommands(paths, output, a).Info(),
            "start" => new ClientCommands(paths, output, a).Start(),
            "project" => new ClientCommands(paths, output, a).Project(sub),
            "build" => new ClientCommands(paths, output, a).Build(sub),
            "editor" => new ClientCommands(paths, output, a).Editor(sub),
            "diagnostics" => new ClientCommands(paths, output, a).Diagnostics(),
            "cancel" => new ClientCommands(paths, output, a).Cancel(),
            "quit" => new ClientCommands(paths, output, a).Quit(),
            "simulator" => new ClientCommands(paths, output, a).Simulator(sub),
            "plc" => new ClientCommands(paths, output, a).Plc(sub),
            "mcp" => Mcp(a, paths),
            null or "help" or "--help" or "-h" => Help(a),
            var c => throw new UserException(Tr($"Unknown command '{c}'. Help: TaktAutomation help")),
        };
    }

    private static string? Single(Args a, string command)
    {
        a.EnsureAllUsed();
        return a.Positional.Count <= 2 ? a.Positional.ElementAtOrDefault(1) : throw new UserException(Tr($"Usage: {command} <directory>"));
    }

    private static int Roots(Args a, AppPaths paths, Output output)
    {
        a.EnsureAllUsed();
        return new Commands(paths, output).Roots();
    }

    private static int Doctor(Args a, AppPaths paths, Output output)
    {
        var (group, mosaic) = (a.Option("--group"), a.Option("--mosaic"));
        a.EnsureAllUsed();
        return new Commands(paths, output).Doctor(group, mosaic);
    }

    private static int Hook(Args a, AppPaths paths)
    {
        var req = a.Option("--request") ?? throw new UserException(Tr("hook: --request <file> is missing"));
        a.EnsureAllUsed();
        return new HookHost(paths).RunFromFile(req);
    }

    private static int Mcp(Args a, AppPaths paths)
    {
        bool verbose = a.Flag("--verbose");
        if (a.Positional.Count > 1) throw new UserException(Tr("Usage: mcp [--verbose]"));
        a.EnsureAllUsed();
        return new TaktAutomation.Mcp.McpServerHost(paths, verbose).Run();
    }

    private static int Bridge(Args a, Output output)
    {
        var inst = new BridgeInstaller(output);
        var sub = a.Positional.ElementAtOrDefault(1);
        string Mosaic() => a.Option("--mosaic") ?? throw new UserException(Tr($"bridge {sub}: --mosaic <directory> is missing"));
        int Install()
        {
            var (dir, acceptUnknown, dll) = (Mosaic(), a.Flag("--accept-unknown-mosaic"), a.Option("--dll"));
            a.EnsureAllUsed();
            return inst.Install(dir, acceptUnknown, dll);
        }
        int Uninstall()
        {
            var dir = Mosaic();
            a.EnsureAllUsed();
            return inst.Uninstall(dir);
        }
        int Status()
        {
            var dir = a.Option("--mosaic");
            a.EnsureAllUsed();
            return inst.Status(dir);
        }
        return sub switch
        {
            "install" => Install(),
            "uninstall" => Uninstall(),
            "status" => Status(),
            "_apply" => Apply(a),
            _ => throw new UserException(Tr("Usage: bridge install|uninstall|status")),
        };
    }

    private static int Apply(Args a)
    {
        var staging = a.Option("--staging") ?? throw new UserException(Tr("--staging is missing"));
        var dir = a.Option("--mosaic") ?? throw new UserException(Tr("--mosaic is missing"));
        a.EnsureAllUsed();
        if (!Path.GetFileName(Util.NormalizePath(staging)).StartsWith("install-", StringComparison.Ordinal))
            throw new UserException(Tr("invalid staging directory"), 11);  // ApplyStaged also checks the content
        BridgeInstaller.ApplyStaged(staging, BridgeInstaller.ResolveMosaicDir(dir));
        return 0;
    }

    private static int Version(Args a, Output output)
    {
        a.EnsureAllUsed();
        output.Result["version"] = Known.Version;
        output.Info($"TaktAutomation {Known.Version}");
        return 0;
    }

    private static int Help(Args a)
    {
        a.EnsureAllUsed();
        Console.Out.WriteLine(Texts.Czech ? UsageCzech : UsageEnglish);
        return 0;
    }
}

/// <summary>Minimal argument parser: positional words, flags (--x) and options (--x value).</summary>
internal sealed class Args
{
    private static readonly HashSet<string> Flags = ["--json", "--yes", "--verbose", "--accept-unknown-mosaic", "--help", "--version", "-h", "--no-wait", "--no-run", "--dismiss-startup-dialogs", "--all"];
    /// <summary>Options that may be given repeatedly and consume all following values up to the next --option.</summary>
    private static readonly HashSet<string> Multi = ["--changed"];
    private readonly Dictionary<string, string> options = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> multi = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);
    private readonly HashSet<string> used = new(StringComparer.Ordinal);
    public List<string> Positional { get; } = [];

    public Args(string[] argv)
    {
        for (int i = 0; i < argv.Length; i++)
        {
            var s = argv[i];
            if (Multi.Contains(s))
            {
                if (i + 1 >= argv.Length || argv[i + 1].StartsWith("--", StringComparison.Ordinal)) throw new UserException(Tr($"The option {s} requires a value."));
                if (!multi.TryGetValue(s, out var list)) multi[s] = list = [];
                while (i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal)) list.Add(argv[++i]);
            }
            else if (s.StartsWith("--", StringComparison.Ordinal) && !Flags.Contains(s))
            {
                if (i + 1 >= argv.Length) throw new UserException(Tr($"The option {s} requires a value."));
                options[s] = argv[++i];
            }
            else if (Flags.Contains(s) && (s != "--help" && s != "--version" && s != "-h" || Positional.Count > 0)) flags.Add(s);
            else Positional.Add(s);
        }
    }

    public bool Flag(string name) { used.Add(name); return flags.Contains(name); }
    public string? Option(string name) { used.Add(name); return options.TryGetValue(name, out var v) ? v : null; }
    public IReadOnlyList<string> Options(string name) { used.Add(name); return multi.TryGetValue(name, out var v) ? v : []; }

    public void EnsureAllUsed()
    {
        var unknown = options.Keys.Concat(flags).Concat(multi.Keys).Where(k => !used.Contains(k) && k != "--json" && k != "--verbose").ToList();
        if (unknown.Count > 0) throw new UserException(Tr($"Unknown option: {string.Join(", ", unknown)}"));
    }
}
