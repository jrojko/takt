using System.Text.Json.Nodes;
using TaktAutomation.Bridge;
using TaktAutomation.Config;

namespace TaktAutomation;

/// <summary>allow-root / deny-root / roots (allowed folders of hooks, D-093) and doctor (ch. 10).</summary>
internal sealed class Commands(AppPaths paths, Output output)
{
    public static string ResolveGroup(string? group)
    {
        if (group is not null)
        {
            var g = Util.NormalizePath(group);
            if (!g.EndsWith(".mpr", StringComparison.OrdinalIgnoreCase)) throw new UserException(Tr("--group must be a project group file (.mpr)."));
            if (!File.Exists(g)) throw new UserException(Tr($"The project group does not exist: {g}"));
            return g;
        }
        var found = Directory.GetFiles(Environment.CurrentDirectory, "*.mpr");
        if (found.Length == 1) return Util.NormalizePath(found[0]);
        throw new UserException(found.Length == 0
            ? Tr("There is no .mpr file in the current directory; pass --group <path>.")
            : Tr("There are several .mpr files in the current directory; pass --group <path>."));
    }

    /// <summary>Adds a folder to hooks.allowedRoots: configurations below it run at every build without asking.</summary>
    public int AllowRoot(string? folder)
    {
        if (folder is null) throw new UserException(Tr("Usage: allow-root <directory>"));
        var full = Util.NormalizePath(folder);
        if (!Mcp.McpPolicy.IsPlainAbsolutePath(full) || !Directory.Exists(full)) throw new UserException(Tr($"The directory {full} does not exist."));
        var list = HookRoots.Edit(paths.SettingsFile, full, add: true);
        output.Info(Tr($"Allowed: {full}. Hooks of configurations below this folder run in every build (also through the CLI and MCP)."));
        return Roots(list);
    }

    /// <summary>Removes a folder from hooks.allowedRoots.</summary>
    public int DenyRoot(string? folder)
    {
        if (folder is null) throw new UserException(Tr("Usage: deny-root <directory>"));
        var full = Util.NormalizePath(folder);
        var before = UserSettings.Load(paths.SettingsFile).HookAllowedRoots.Count;
        var list = HookRoots.Edit(paths.SettingsFile, full, add: false);
        bool removed = list.Count < before;
        output.Result["removed"] = removed;
        output.Info(removed ? Tr($"No longer allowed: {full}") : Tr($"The folder was not allowed: {full}"));
        return Roots(list);
    }

    /// <summary>Lists hooks.allowedRoots.</summary>
    public int Roots(IReadOnlyList<string>? list = null)
    {
        list ??= UserSettings.Load(paths.SettingsFile).HookAllowedRoots;
        output.Result["settingsFile"] = paths.SettingsFile;
        output.Result["allowedRoots"] = new JsonArray(list.Select(x => (JsonNode)x).ToArray());
        output.Info(list.Count == 0
            ? Tr($"No allowed folder ({HookRoots.SettingsKey} in {paths.SettingsFile}): hooks do not run.")
            : Tr($"Folders allowed for hooks ({HookRoots.SettingsKey} in {paths.SettingsFile}):"));
        foreach (var r in list) output.Info($"  {r}{(HookRoots.TryFinalPath(r) is null ? Tr("  (does not exist)") : "")}");
        return 0;
    }

    /// <summary>Project folders of a group which have a configuration of their own.</summary>
    private static List<string> ProjectsWithConfig(string group)
    {
        var groupDir = Util.GroupDirForGroupFile(group);
        if (!File.Exists(group)) return [];
        return File.ReadAllLines(group)
            .Select(line => line.Trim().TrimStart('*'))
            .Where(line => line.EndsWith(".plc", StringComparison.OrdinalIgnoreCase))
            .Select(line => Path.GetDirectoryName(Path.GetFullPath(line, groupDir))!)
            .Where(dir => File.Exists(ConfigLocation.Project(dir).ConfigPath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public int Doctor(string? groupArg, string? mosaicArg)
    {
        int problems = 0;
        void Problem(string s) { problems++; output.Info("  ! " + s); }

        output.Info($"TaktAutomation {Known.Version} ({Environment.ProcessPath})");
        output.Result["version"] = Known.Version;
        output.Result["hostPath"] = Environment.ProcessPath;
        output.Info(Texts.Czech ? "Jazyk textů: čeština" : "Language of the texts: English");
        output.Result["language"] = Texts.Czech ? "cs" : "en";
        foreach (var (source, value) in Texts.InvalidChoices(paths.SettingsFile))
            Problem(Tr($"{source}: unknown language '{value}' (en or cs is allowed), ignored."));

        // Mosaic processes
        var procs = Native.MosaicProcesses();
        var pa = new JsonArray();
        output.Info(Tr($"Running Mosaic in this session: {procs.Count}"));
        foreach (var p in procs)
        {
            string? sha = null;
            try { if (p.Path is not null) sha = Util.Sha256File(p.Path); } catch (Exception) { }
            bool known = sha is not null && Known.MosaicSha256.ContainsKey(sha);
            output.Info(Tr($"  PID {p.Pid}: {p.Path}, elevated: {(p.Elevated is null ? "?" : p.Elevated.Value ? Tr("YES") : Tr("no"))}, hash {(known ? Tr("qualified") : Tr("unknown"))}"));
            if (p.Elevated == true) Problem(Tr($"Mosaic PID {p.Pid} runs elevated: the Bridge in it is inactive."));
            pa.Add(new JsonObject { ["pid"] = p.Pid, ["path"] = p.Path, ["elevated"] = p.Elevated, ["sha256"] = sha, ["known"] = known });
        }
        output.Result["mosaicProcesses"] = pa;

        // M2: instances with a Bridge pipe, Mosaic processes without one
        try
        {
            var found = Mosaic.Client.InstanceDiscovery.DiscoverAsync("TaktAutomation", Known.Version).GetAwaiter().GetResult();
            var ins = new JsonArray();
            output.Info(Tr($"Instances with a Bridge pipe: {found.Count}"));
            foreach (var i in found)
            {
                output.Info(Tr($"  PID {i.Info.Pid} [{i.Info.InstanceId}] Bridge {i.Info.BridgeVersion}, state {(i.Status?.State ?? "?")}"));
                ins.Add(new JsonObject { ["instanceId"] = i.Info.InstanceId, ["pid"] = i.Info.Pid, ["pipe"] = i.PipeName, ["state"] = i.Status?.State });
            }
            output.Result["instances"] = ins;
            var without = procs.Where(p => !found.Any(i => i.Info.Pid == p.Pid)).ToList();
            output.Result["processesWithoutPipe"] = new JsonArray(without.Select(p => (JsonNode)p.Pid).ToArray());
            foreach (var p in without)
                Problem(Tr($"Mosaic PID {p.Pid} has no Bridge pipe (the Bridge is not installed in {(Path.GetDirectoryName(p.Path ?? "?"))}, is inactive, or Mosaic is still starting)."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Mosaic.Client.MosaicException)
        {
            Problem(Tr($"Listing the instances failed: {e.Message}"));
        }

        // Installations
        var dirs = new List<string>();
        if (mosaicArg is not null) dirs.Add(BridgeInstaller.ResolveMosaicDir(mosaicArg));
        foreach (var p in procs)
            if (p.Path is not null && !dirs.Contains(Path.GetDirectoryName(p.Path)!, StringComparer.OrdinalIgnoreCase)) dirs.Add(Path.GetDirectoryName(p.Path)!);
        var ia = new JsonArray();
        foreach (var d in dirs)
        {
            var st = BridgeInstaller.Inspect(d);
            foreach (var l in st.Lines) output.Info(l);
            if (!st.Ok) Problem(Tr($"The installation in {d} is not in order."));
            else if (st.Json["installed"]?.GetValue<bool>() == true && !string.Equals(st.Json["hostPath"]?.GetValue<string>(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                output.Info(Tr("  (hostPath points to another TaktAutomation.exe than this one)"));
            ia.Add(st.Json);
        }
        if (dirs.Count == 0) output.Info(Tr("Installation: pass --mosaic <directory> to check the installation of the Bridge."));
        output.Result["installations"] = ia;

        // Settings
        IReadOnlyList<string> roots = [];
        try
        {
            roots = UserSettings.Load(paths.SettingsFile).HookAllowedRoots;
            output.Info(Tr($"Settings: {(File.Exists(paths.SettingsFile) ? paths.SettingsFile : Tr("default (settings.json does not exist)"))}"));
            output.Info(roots.Count == 0 ? Tr($"  {HookRoots.SettingsKey}: no folder (hooks do not run)") : $"  {HookRoots.SettingsKey}: {string.Join("; ", roots)}");
        }
        catch (ConfigException e) { Problem(e.Message); }
        output.Result["hookAllowedRoots"] = new JsonArray(roots.Select(x => (JsonNode)x).ToArray());
        bool Allowed(ConfigLocation l) => roots.Count > 0 && HookRoots.FirstOutside([l.ConfigPath], roots) is null;

        // Group configuration and allowed folders
        if (groupArg is not null)
        {
            var group = ResolveGroup(groupArg);
            var cfgPath = Util.ConfigPathForGroup(group);
            var g = new JsonObject { ["groupPath"] = group, ["configFile"] = cfgPath };
            output.Info(Tr($"Project group {group}"));
            if (!File.Exists(cfgPath))
            {
                output.Info(ProjectsWithConfig(group).Count > 0
                    ? Tr("  no configuration next to the group (projects with their own configuration are listed below)")
                    : Tr("  no takt.automation.json configuration (the gate allows every build)"));
                g["config"] = "none";
            }
            else
            {
                var bytes = File.ReadAllBytes(cfgPath);
                bool allowed = Allowed(ConfigLocation.Group(group, Util.GroupDirForGroupFile(group)));
                g["allowed"] = allowed;
                try
                {
                    var cfg = ProjectConfig.Parse(bytes);
                    g["config"] = "valid";
                    output.Info(Tr($"  configuration valid: beforeCompile {cfg.BeforeCompile.Count}, afterSuccessfulBuild {cfg.AfterSuccessfulBuild.Count}"));
                }
                catch (ConfigException e) { g["config"] = "invalid"; Problem(Tr($"The configuration is invalid: {e.Message}")); }
                if (!allowed) Problem(Tr($"The configuration is not in an allowed folder: \"{Environment.ProcessPath}\" allow-root \"{Path.GetDirectoryName(cfgPath)}\""));
                else output.Info(Tr("  the configuration is in an allowed folder"));
            }
            output.Result["group"] = g;
            var projects = new JsonArray();
            foreach (var dir in ProjectsWithConfig(group))
            {
                var location = ConfigLocation.Project(dir);
                var p = new JsonObject { ["projectDir"] = dir, ["configFile"] = location.ConfigPath };
                output.Info(Tr($"Project with its own configuration {dir}"));
                var bytes = File.ReadAllBytes(location.ConfigPath);
                bool allowed = Allowed(location);
                p["allowed"] = allowed;
                try { ProjectConfig.Parse(bytes, projectLevel: true); p["config"] = "valid"; }
                catch (ConfigException e) { p["config"] = "invalid"; Problem(Tr($"The configuration is invalid: {e.Message}")); }
                if (!allowed) Problem(Tr($"The configuration is not in an allowed folder: \"{Environment.ProcessPath}\" allow-root \"{dir}\""));
                else output.Info(Tr("  the configuration is in an allowed folder"));
                projects.Add(p);
            }
            output.Result["projects"] = projects;
        }

        // Logs
        var logs = new JsonArray();
        if (Directory.Exists(paths.LogDir))
        {
            var bridgeLogs = new DirectoryInfo(paths.LogDir).GetFiles("bridge-*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(3).ToList();
            output.Info(Tr($"Logs: {paths.LogDir}"));
            foreach (var f in bridgeLogs)
            {
                string? state = null;
                try
                {
                    using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    string? line;
                    while ((line = sr.ReadLine()) is not null)
                    {
                        int k = line.IndexOf(" state=", StringComparison.Ordinal);
                        if (k >= 0) state = line[(k + 1)..];
                    }
                }
                catch (IOException) { }
                output.Info($"  {f.Name} ({f.LastWriteTime:yyyy-MM-dd HH:mm:ss}): {state ?? Tr("no record of the state")}");
                logs.Add(new JsonObject { ["file"] = f.FullName, ["state"] = state });
            }
            var errLog = Path.Combine(paths.LogDir, "host-errors.log");
            if (File.Exists(errLog)) output.Info(Tr($"  host errors: {errLog}"));
        }
        else output.Info(Tr($"Logs: {paths.LogDir} does not exist yet"));
        output.Result["bridgeLogs"] = logs;
        output.Result["problems"] = problems;
        output.Info(problems == 0 ? Tr("No problems.") : Tr($"Problems found: {problems}"));
        return problems == 0 ? 0 : 1;
    }
}
