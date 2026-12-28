using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileSystemGlobbing;
using Mosaic.Client;
using TaktAutomation.Config;

namespace TaktAutomation.Hooks;

/// <summary>Request of the Bridge for one phase.</summary>
internal sealed class HostRequest
{
    public required string Phase { get; init; }
    public required string BuildId { get; init; }
    public string Origin { get; init; } = "gui";
    public string InstanceId { get; init; } = "";
    public string MosaicSha256 { get; init; } = "";
    public int CodePage { get; init; } = 1250;
    public required string GroupPath { get; init; }
    public required string GroupDir { get; init; }
    public string ProjectName { get; init; } = "";
    public string ProjectDir { get; init; } = "";
    public int DeadlineMs { get; init; } = Known.DefaultGateHardTimeoutMs;
    public required string ResultFile { get; init; }
    /// <summary>BuildFacts (6.1) as raw JSON, phase afterBuild only.</summary>
    public string? FactsJson { get; init; }

    public static HostRequest Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var r = doc.RootElement;
        string S(string n, bool req = true)
        {
            if (r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString()!;
            if (req) throw new UserException(Tr($"request: the field {n} is missing"), 3);
            return "";
        }
        int I(string n, int def) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var x) ? x : def;
        if (I("schemaVersion", 0) != 1) throw new UserException(Tr("request: schemaVersion must be 1"), 3);
        var buildId = S("buildId");
        if (!Regex.IsMatch(buildId, "^[A-Za-z0-9-]{1,64}$")) throw new UserException(Tr("request: invalid buildId"), 3);
        return new HostRequest
        {
            Phase = S("phase"),
            BuildId = buildId,
            Origin = S("origin", false) is { Length: > 0 } o ? o : "gui",
            InstanceId = S("instanceId", false),
            MosaicSha256 = S("mosaicSha256", false),
            CodePage = I("codePage", 1250),
            GroupPath = S("groupPath"),
            GroupDir = S("groupDir"),
            ProjectName = S("projectName", false),
            ProjectDir = S("projectDir", false),
            DeadlineMs = I("deadlineMs", Known.DefaultGateHardTimeoutMs),
            ResultFile = S("resultFile"),
            FactsJson = r.TryGetProperty("facts", out var fa) && fa.ValueKind == JsonValueKind.Object ? fa.GetRawText() : null,
        };
    }
}

internal sealed record HostMessage(string Severity, string Text, string? File = null, int? Line = null, int? Column = null);

internal sealed record HookOutcome(string Id, int? ExitCode, long DurationMs, bool TimedOut, string Outcome);

/// <summary>Output of the taktFrontend protocol: the .takt sources, the xPRO handed over to Mosaic, and files of the
/// project which the frontend wrote (ST adapters and the like) and Mosaic has to reload.</summary>
internal sealed record FrontendOutput(IReadOnlyList<string> Sources, string Xpro, IReadOnlyList<string> Generated);

internal sealed class HostResult
{
    public string Phase { get; set; } = "beforeCompile";
    /// <summary>afterBuild: ok | failed | skipped (classification rule 12 reads "failed").</summary>
    public string? PhaseOutcome { get; set; }
    public string? CompilerOutcome { get; set; }
    public string? ManifestFile { get; set; }
    public string? ArtifactState { get; set; }
    public string Decision { get; set; } = "allow";
    public string Reason { get; set; } = "ok";
    public List<HostMessage> Messages { get; } = [];
    public List<string> Reload { get; } = [];
    public List<HookOutcome> Hooks { get; } = [];
    public FrontendOutput? Frontend { get; set; }

    public JsonObject ToJson()
    {
        var msgs = new JsonArray();
        foreach (var m in Messages)
        {
            var mo = new JsonObject { ["severity"] = m.Severity, ["text"] = m.Text };
            if (m.File is not null) mo["file"] = m.File;
            if (m.Line is int l) mo["line"] = l;
            if (m.Column is int c) mo["column"] = c;
            msgs.Add(mo);
        }
        var hooks = new JsonArray();
        foreach (var h in Hooks)
            hooks.Add(new JsonObject { ["id"] = h.Id, ["exitCode"] = h.ExitCode, ["durationMs"] = h.DurationMs, ["timedOut"] = h.TimedOut, ["outcome"] = h.Outcome });
        var o = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["decision"] = Decision,
            ["reason"] = Reason,
            ["messages"] = msgs,
            ["reload"] = new JsonArray(Reload.Select(x => (JsonNode)x).ToArray()),
            ["hooks"] = hooks,
            ["manifestFile"] = ManifestFile,
        };
        if (Decision == "allow" && Frontend is { } frontend)
        {
            o["frontend"] = new JsonObject
            {
                ["sources"] = new JsonArray(frontend.Sources.Select(source => (JsonNode)source).ToArray()),
                ["xpro"] = frontend.Xpro,
            };
        }
        if (Phase != "beforeCompile")
        {
            o["phase"] = Phase;
            o["phaseOutcome"] = PhaseOutcome;
            o["compilerOutcome"] = CompilerOutcome;
            o["artifactState"] = ArtifactState;
        }
        return o;
    }
}

/// <summary>Action host, phase beforeCompile: configuration, allowed folders (D-093), hooks, globs,
/// result for the Bridge.</summary>
internal sealed class HookHost(AppPaths paths)
{
    /// <summary>Gate reason of a configuration outside hooks.allowedRoots (D-093; replaces "untrusted" of D-085).</summary>
    public const string RootNotAllowed = "rootNotAllowed";
    public const int MaxToolResultBytes = 256 * 1024;
    public const int MaxDiagnosticsPerTool = 500;

    /// <summary>Runs the phase from a request file. Exit code: 0 allow, 1 deny, 3 host error (no result written).</summary>
    public int RunFromFile(string requestFile)
    {
        HostRequest req;
        try { req = HostRequest.Load(requestFile); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or UserException)
        {
            HostErrorLog($"invalid request {requestFile}: {e.Message}");
            return 3;
        }
        if (req.Phase is not ("beforeCompile" or "afterBuild"))
        {
            HostErrorLog($"phase {req.Phase} is not supported");
            return 3;
        }
        HostResult result;
        try { result = req.Phase == "afterBuild" ? AfterBuild(req) : BeforeCompile(req); }
        catch (Exception e)
        {
            HostErrorLog($"buildId={req.BuildId} phase={req.Phase}: {e}");
            result = req.Phase == "afterBuild"
                ? new HostResult { Phase = "afterBuild", PhaseOutcome = "failed" }
                : new HostResult { Decision = "deny", Reason = "hostProtocolError" };
            result.Messages.Add(new("error", Tr($"Internal error of the action host: {e.Message}")));
        }
        try
        {
            Util.WriteAtomic(req.ResultFile, Util.ToJson(result.ToJson()));
        }
        catch (Exception e)
        {
            HostErrorLog($"cannot write result {req.ResultFile}: {e.Message}");
            return 3;
        }
        PruneHookLogs();
        return result.Decision == "allow" ? 0 : 1;   // afterBuild is always "allow": exit 0 = the phase ran (8.4)
    }

    public HostResult BeforeCompile(HostRequest req)
    {
        var res = new HostResult();
        var files = ReadConfigs(req);
        if (files.Count == 0) return res;  // nothing to do (the Bridge normally does not start the host then)

        List<string> outside;
        try { outside = OutsideRoots(req, files); }
        catch (ConfigException e) { return Deny(res, "configError", e.Message); }
        foreach (var message in outside) Deny(res, RootNotAllowed, Tr($"{message} The build was stopped."));
        if (res.Decision == "deny") return res;

        List<(HookSpec spec, ResolvedHook? hook)> hooks;
        int phaseTimeout;
        try
        {
            (hooks, phaseTimeout) = Plan(req, files, manifestFile: null, c => c.BeforeCompile, c => c.PhaseTimeoutBeforeCompile,
                s => s.PhaseTimeoutBeforeCompileMs);
        }
        catch (ConfigException e)
        {
            return Deny(res, "configError", e.Message);
        }

        var phaseSw = Stopwatch.StartNew();
        var workDir = Path.GetDirectoryName(Path.GetFullPath(req.ResultFile))!;
        var reload = new List<string>();
        foreach (var (spec, hook) in hooks)
        {
            if (hook is null) { res.Hooks.Add(new(spec.Id, null, 0, false, "skipped")); continue; }
            int remaining = phaseTimeout - (int)phaseSw.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                Deny(res, "timeout", Tr($"The phase beforeCompile exceeded the limit of {phaseTimeout} ms before starting the hook '{hook.Id}'."));
                break;  // reloads of the hooks that already succeeded are still applied below
            }
            bool phaseLimited = remaining < hook.TimeoutMs;
            var outcome = RunHook(req, hook, Math.Min(remaining, hook.TimeoutMs), workDir, "beforeCompile", null);
            res.Hooks.Add(new(hook.Id, outcome.Run.ExitCode, outcome.Run.DurationMs, outcome.Run.TimedOut, outcome.Kind));
            if (outcome.Success)
            {
                res.Messages.AddRange(outcome.Messages);
                reload.AddRange(outcome.Reload);
                if (outcome.Frontend is not null)
                {
                    if (res.Frontend is not null)
                    {
                        Deny(res, "configError", Tr("One build can use only one hook with the taktFrontend protocol."));
                        break;
                    }
                    res.Frontend = outcome.Frontend;
                }
                continue;
            }
            if (hook.OnFailure == OnFailure.Warn)
            {
                res.Messages.AddRange(outcome.Messages.Select(m => m.Severity == "error" ? m with { Severity = "warning" } : m));
                res.Messages.Add(new("warning", Tr($"{hook.Id}: the hook failed ({outcome.Summary}), continuing (onFailure: warn).")));
                continue;
            }
            res.Messages.AddRange(outcome.Messages);
            if (!res.Messages.Any(m => m.Severity == "error"))
                res.Messages.Add(new("error", Tr($"{hook.Id}: {outcome.Summary}. The build was stopped.")));
            res.Decision = "deny";
            res.Reason = outcome.Run.TimedOut && phaseLimited ? "timeout" : "toolFailed";
            break;
        }
        // Files written by successful hooks are reloaded even when a later hook vetoes the build: they are on disk and an
        // editor showing the old content would block the next build with "Zavést z disku?".
        foreach (var f in reload)
            if (!res.Reload.Contains(f, StringComparer.OrdinalIgnoreCase)) res.Reload.Add(f);
        return res;
    }

    /// <summary>
    /// Phase afterBuild: classifies the facts (compiler outcome, rules 3–11), writes the manifest
    /// for succeeded and runs afterSuccessfulBuild (API builds; GUI builds only with guiBoundaryQualified, M5).
    /// </summary>
    public HostResult AfterBuild(HostRequest req)
    {
        var res = new HostResult { Phase = "afterBuild", PhaseOutcome = "skipped" };
        if (req.FactsJson is null)
        {
            res.PhaseOutcome = "failed";
            res.Messages.Add(new("error", Tr("The request of the afterBuild phase contains no facts.")));
            return res;
        }
        var facts = BuildFacts.Parse(req.FactsJson);
        var profile = MosaicProfile.For(req.MosaicSha256);
        var cls = BuildClassifier.ClassifyCompiler(facts, profile);
        res.CompilerOutcome = cls.CompilerOutcome;
        if (cls.CompilerOutcome != Outcomes.Succeeded) return res;   // no manifest, no hooks

        var version = Known.MosaicSha256.TryGetValue(req.MosaicSha256, out var v) ? v : "";
        var m = ManifestWriter.Write(paths.BuildsDir, facts, req.InstanceId, req.MosaicSha256, version);
        res.ManifestFile = m.ManifestFile;
        res.ArtifactState = m.ArtifactState;
        if (facts.Origin == "gui" && !profile.GuiBoundaryQualified) return res;

        var files = ReadConfigs(req);
        if (files.Count == 0) return res;
        List<string> outside;
        try { outside = OutsideRoots(req, files); }
        catch (ConfigException e) { outside = [e.Message]; }
        if (outside.Count > 0)
        {
            res.PhaseOutcome = "failed";
            foreach (var message in outside) res.Messages.Add(new("error", Tr($"{message} The actions after the build did not run.")));
            return res;
        }
        List<(HookSpec spec, ResolvedHook? hook)> hooks;
        List<ResolvedHook> verifications;
        int phaseTimeout;
        var workDir = Path.GetDirectoryName(Path.GetFullPath(req.ResultFile))!;
        try
        {
            (hooks, phaseTimeout) = Plan(req, files, m.ManifestFile, c => c.AfterSuccessfulBuild,
                c => c.PhaseTimeoutAfterSuccessfulBuild, s => s.PhaseTimeoutAfterSuccessfulBuildMs);
            (verifications, var verifyTimeout) = FrontendVerifications(req, files, workDir);
            if (verifications.Count > 0) phaseTimeout = hooks.Count == 0 ? verifyTimeout : Math.Max(phaseTimeout, verifyTimeout);
            if (hooks.Count == 0 && verifications.Count == 0) { res.PhaseOutcome = "ok"; return res; }
            if (m.ManifestFile is null)
            {
                res.PhaseOutcome = "failed";
                res.Messages.Add(new("error", Tr($"The artifact {facts.Artifact.Path} changed while its hash was computed ({m.ArtifactState}); no manifest was written and the afterSuccessfulBuild hooks do not run.")));
                return res;
            }
        }
        catch (ConfigException e)
        {
            res.PhaseOutcome = "failed";
            res.Messages.Add(new("error", e.Message));
            return res;
        }

        var phaseSw = Stopwatch.StartNew();
        bool failed = false;
        // the verification the taktFrontend asked for runs first: hooks of the configuration may publish what it checks
        foreach (var hook in verifications)
        {
            int remaining = phaseTimeout - (int)phaseSw.ElapsedMilliseconds;
            var outcome = RunHook(req, hook, Math.Max(1, Math.Min(remaining, hook.TimeoutMs)), workDir, "afterSuccessfulBuild", m.ManifestFile);
            res.Hooks.Add(new(hook.Id, outcome.Run.ExitCode, outcome.Run.DurationMs, outcome.Run.TimedOut, outcome.Kind));
            res.Messages.AddRange(outcome.Messages);
            if (outcome.Success) continue;
            if (!res.Messages.Any(x => x.Severity == "error"))
                res.Messages.Add(new("error", $"{hook.Id}: {outcome.Summary}."));
            res.Messages.Add(new("error", Tr($"{hook.Id}: the check after the build failed, the build must not be uploaded to the PLC.")));
            failed = true;
        }
        foreach (var (spec, hook) in failed ? [] : hooks)
        {
            if (hook is null) { res.Hooks.Add(new(spec.Id, null, 0, false, "skipped")); continue; }
            int remaining = phaseTimeout - (int)phaseSw.ElapsedMilliseconds;
            if (remaining <= 0)
            {
                res.Messages.Add(new("error", Tr($"The phase afterSuccessfulBuild exceeded the limit of {phaseTimeout} ms before starting the hook '{hook.Id}'.")));
                failed = true;
                break;
            }
            var outcome = RunHook(req, hook, Math.Min(remaining, hook.TimeoutMs), workDir, "afterSuccessfulBuild", m.ManifestFile);
            res.Hooks.Add(new(hook.Id, outcome.Run.ExitCode, outcome.Run.DurationMs, outcome.Run.TimedOut, outcome.Kind));
            if (outcome.Success) { res.Messages.AddRange(outcome.Messages); continue; }
            if (hook.OnFailure == OnFailure.Warn)
            {
                res.Messages.AddRange(outcome.Messages.Select(x => x.Severity == "error" ? x with { Severity = "warning" } : x));
                res.Messages.Add(new("warning", Tr($"{hook.Id}: the hook failed ({outcome.Summary}), continuing (onFailure: warn).")));
                continue;
            }
            res.Messages.AddRange(outcome.Messages);
            if (!res.Messages.Any(x => x.Severity == "error"))
                res.Messages.Add(new("error", $"{hook.Id}: {outcome.Summary}."));
            failed = true;
            break;
        }
        res.PhaseOutcome = failed ? "failed" : "ok";
        return res;
    }

    /// <summary>Most arguments a taktFrontend may ask for in <c>afterBuild</c>.</summary>
    private const int MaxVerifyArguments = 16;

    /// <summary>
    /// Takt block 5 (D-092): a taktFrontend hook of this build whose result names <c>afterBuild</c> arguments (<c>["mosaic-verify",
    /// "X.taktproj"]</c>) gets a step after the compile: the same tool, working directory and environment with those arguments, protocol
    /// exitCode, onFailure fail. The configuration approved the tool; the step cannot be forgotten in it. Its failure fails the phase
    /// (classification integrationFailed/postBuildFailed), so the simulator deploy refuses the build. A frontend that names no
    /// <c>afterBuild</c> (older takt, a program without export) adds nothing. Returns the steps and the limit of the beforeCompile phase.
    /// </summary>
    private (List<ResolvedHook> Steps, int PhaseTimeout) FrontendVerifications(HostRequest req, List<ConfigFile> files, string workDir)
    {
        var (before, timeout) = Plan(req, files, manifestFile: null, c => c.BeforeCompile, c => c.PhaseTimeoutBeforeCompile,
            s => s.PhaseTimeoutBeforeCompileMs);
        var steps = new List<ResolvedHook>();
        foreach (var hook in before.Select(h => h.hook).OfType<ResolvedHook>().Where(h => h.Protocol == HookProtocol.TaktFrontend))
        {
            var resultFile = Path.Combine(workDir, $"hook-{hook.FileId}-result.json");
            if (!File.Exists(resultFile)) continue;
            List<string>? args;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(resultFile));
                args = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("afterBuild", out var a) &&
                       a.ValueKind == JsonValueKind.Array && a.GetArrayLength() is > 0 and <= MaxVerifyArguments &&
                       a.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String)
                    ? [.. a.EnumerateArray().Select(x => x.GetString()!)]
                    : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                args = null;
            }
            if (args is null) continue;
            steps.Add(new ResolvedHook
            {
                Id = hook.Id + ".verify",
                FieldPath = hook.FieldPath + ".afterBuild",
                Run = hook.Run,
                Args = args,
                Cwd = hook.Cwd,
                Env = hook.Env,
                TimeoutMs = hook.TimeoutMs,
                OnFailure = OnFailure.Fail,
                Protocol = HookProtocol.ExitCode,
                Reload = [],
                BaseDir = hook.BaseDir,
                FileId = hook.FileId + ".verify",
            });
        }
        return (steps, timeout);
    }

    private sealed record ConfigFile(ConfigLocation Location, byte[] Bytes);

    /// <summary>The configurations of the group and of the project which exist, read once.</summary>
    private static List<ConfigFile> ReadConfigs(HostRequest req) =>
        ConfigLocation.Existing(req.GroupPath, req.GroupDir, req.ProjectDir)
            .Select(location => new ConfigFile(location, File.ReadAllBytes(location.ConfigPath))).ToList();

    /// <summary>
    /// D-093: a configuration runs only when its file, its base folder (when it exists) and the project folder lie below one
    /// of hooks.allowedRoots, compared as final paths. Returns one message per configuration that may not run; an invalid
    /// settings.json throws ConfigException (the build stops, nothing runs).
    /// </summary>
    private List<string> OutsideRoots(HostRequest req, List<ConfigFile> files)
    {
        var roots = UserSettings.Load(paths.SettingsFile).HookAllowedRoots;
        var messages = new List<string>();
        foreach (var file in files)
        {
            var location = file.Location;
            var checkedPaths = new List<string> { location.ConfigPath };
            if (Directory.Exists(location.BaseDir)) checkedPaths.Add(location.BaseDir);
            if (req.ProjectDir.Length > 0) checkedPaths.Add(req.ProjectDir);
            var bad = roots.Count == 0 ? location.ConfigPath : HookRoots.FirstOutside(checkedPaths, roots);
            if (bad is null) continue;
            var folder = File.Exists(bad) ? Path.GetDirectoryName(Util.NormalizePath(bad))! : Util.NormalizePath(bad);
            var where = roots.Count == 0
                ? Tr($"no folder is allowed in the settings ({HookRoots.SettingsKey})")
                : bad == location.ConfigPath
                    ? Tr($"it is not in an allowed folder ({HookRoots.SettingsKey}: {string.Join("; ", roots)})")
                    : Tr($"{bad} is not in an allowed folder ({HookRoots.SettingsKey}: {string.Join("; ", roots)})");
            messages.Add(Tr($"Hooks of {location.ConfigPath} did not run: {where}. {HookRoots.Guide(paths, folder)}"));
        }
        return messages;
    }

    /// <summary>Hooks of one phase from all configurations, the group's first, resolved against the folder of each; the
    /// phase limit is the longest of theirs.</summary>
    private (List<(HookSpec spec, ResolvedHook? hook)> Hooks, int PhaseTimeout) Plan(HostRequest req, List<ConfigFile> files,
        string? manifestFile, Func<ProjectConfig, IReadOnlyList<HookSpec>> phase, Func<ProjectConfig, int?> limit,
        Func<UserSettings, int> defaultLimit)
    {
        var hooks = new List<(HookSpec spec, ResolvedHook? hook)>();
        var limits = new List<int>();
        var vars = Variables(req, manifestFile);
        foreach (var file in files)
        {
            try
            {
                var cfg = ProjectConfig.Parse(file.Bytes, file.Location.IsProject);
                var settings = UserSettings.Load(paths.SettingsFile);
                if (phase(cfg).Count == 0) continue;
                limits.Add(limit(cfg) ?? defaultLimit(settings));
                hooks.AddRange(phase(cfg).Select(h => (h, Applies(h, req.ProjectName)
                    ? Resolve(h, vars, file.Location.BaseDir, settings, projectLevel: file.Location.IsProject) : null)));
            }
            catch (ConfigException e)
            {
                throw new ConfigException(Tr($"Configuration error {file.Location.ConfigPath}: {e.Message}"));
            }
        }
        var timeout = limits.Count == 0 ? 1000 : limits.Max();
        return (hooks, Math.Max(1000, Math.Min(timeout, req.DeadlineMs - 2000)));
    }

    private static HostResult Deny(HostResult res, string reason, string message)
    {
        res.Decision = "deny";
        res.Reason = reason;
        res.Messages.Add(new("error", message));
        return res;
    }

    private static bool Applies(HookSpec h, string projectName) =>
        h.Projects is null || h.Projects.Contains(projectName, StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string?> Variables(HostRequest req, string? manifestFile) => new()
    {
        ["groupDir"] = req.GroupDir,
        ["groupPath"] = req.GroupPath,
        ["projectDir"] = req.ProjectDir,
        ["projectName"] = req.ProjectName,
        ["buildId"] = req.BuildId,
        ["manifestFile"] = manifestFile,  // null = not available in beforeCompile
    };

    /// <summary>Expands variables and resolves paths of one hook. Throws ConfigException.</summary>
    /// <param name="baseDir">folder of the configuration: the group directory, or the project folder</param>
    public static ResolvedHook Resolve(HookSpec h, IReadOnlyDictionary<string, string?> vars, string baseDir, UserSettings settings,
                                       Func<string, string?>? env = null, bool projectLevel = false)
    {
        var x = new VariableExpander(vars, env);
        var run = x.Expand(h.Run, h.FieldPath + ".run");
        if (!Path.IsPathFullyQualified(run))
        {
            if (Path.IsPathRooted(run)) throw new ConfigException(Tr($"field {h.FieldPath}.run: the path '{run}' must be absolute or relative to the directory of the configuration"));
            run = Path.GetFullPath(Path.Combine(baseDir, run));
        }
        var cwd = h.Cwd is null ? baseDir : x.Expand(h.Cwd, h.FieldPath + ".cwd");
        if (!Path.IsPathFullyQualified(cwd)) cwd = Path.GetFullPath(Path.Combine(baseDir, cwd));
        return new ResolvedHook
        {
            Id = h.Id,
            FieldPath = h.FieldPath,
            Run = run,
            Args = h.Args.Select((a, i) => x.Expand(a, $"{h.FieldPath}.args[{i}]")).ToList(),
            Cwd = cwd,
            Env = h.Env.Select(kv => new KeyValuePair<string, string>(kv.Key, x.Expand(kv.Value, $"{h.FieldPath}.env.{kv.Key}"))).ToList(),
            TimeoutMs = h.TimeoutMs ?? settings.DefaultHookTimeoutMs,
            OnFailure = h.OnFailure,
            Protocol = h.Protocol,
            Reload = h.Reload.Select((g, i) => x.Expand(g, $"{h.FieldPath}.reload[{i}]")).ToList(),
            BaseDir = baseDir,
            FileId = projectLevel ? $"project@{h.Id}" : h.Id,
        };
    }

    private sealed class Outcome
    {
        public required RunResult Run { get; init; }
        public bool Success { get; set; }
        public string Kind { get; set; } = "ok";
        public string Summary { get; set; } = "";
        public List<HostMessage> Messages { get; } = [];
        public List<string> Reload { get; } = [];
        public FrontendOutput? Frontend { get; set; }
    }

    private Outcome RunHook(HostRequest req, ResolvedHook hook, int timeoutMs, string workDir, string phase, string? manifestFile)
    {
        var reqFile = Path.Combine(workDir, $"hook-{hook.FileId}-request.json");
        var resFile = Path.Combine(workDir, $"hook-{hook.FileId}-result.json");
        if (hook.Protocol == HookProtocol.TaktFrontend)
        {
            File.Delete(resFile);
            File.Delete(Path.ChangeExtension(resFile, ".xpro"));
        }
        else
        {
            try { File.Delete(resFile); } catch (IOException) { }
        }
        Util.WriteAtomic(reqFile, Util.ToJson(new JsonObject
        {
            ["schemaVersion"] = 1,
            ["phase"] = phase,
            ["hookId"] = hook.Id,
            ["buildId"] = req.BuildId,
            ["origin"] = req.Origin,
            ["groupPath"] = req.GroupPath,
            ["groupDir"] = req.GroupDir,
            ["projectName"] = req.ProjectName,
            ["projectDir"] = req.ProjectDir,
            ["manifestFile"] = manifestFile,
        }));

        var before = hook.Reload.Count > 0 ? GlobSnapshot(hook.BaseDir, hook.Reload) : null;
        RunResult run;
        if (!File.Exists(hook.Run))
            run = new RunResult { StartError = Tr($"the file '{hook.Run}' does not exist") };
        else if (!Directory.Exists(hook.Cwd))
            run = new RunResult { StartError = Tr($"the working directory '{hook.Cwd}' does not exist") };
        else
            run = HookRunner.Run(hook, new Dictionary<string, string>
            {
                ["MOSAIC_HOOK_REQUEST"] = reqFile,
                ["MOSAIC_HOOK_RESULT"] = resFile,
                ["MOSAIC_BUILD_ID"] = req.BuildId,
            }, timeoutMs, req.CodePage);

        var o = new Outcome { Run = run };
        string? resultText = null;
        if (run.StartError is not null)
        {
            o.Kind = "startFailed";
            o.Summary = Tr($"the tool cannot be started: {run.StartError}");
        }
        else if (run.TimedOut)
        {
            o.Kind = "timeout";
            o.Summary = Tr($"the time limit of {timeoutMs} ms was exceeded, the process tree was terminated");
        }
        else if (hook.Protocol is HookProtocol.ExitCode or HookProtocol.TaktFrontend)
        {
            o.Messages.AddRange(ParseMsBuildLines(run.Stdout + "\n" + run.Stderr, hook.Id, hook.BaseDir));
            o.Success = run.ExitCode == 0;
            if (o.Success && hook.Protocol == HookProtocol.TaktFrontend)
            {
                try
                {
                    o.Frontend = ReadFrontendOutput(req.ProjectDir, resFile);
                    o.Reload.AddRange(o.Frontend.Generated);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or FormatException)
                {
                    o.Success = false;
                    o.Kind = "protocolError";
                    o.Summary = e.Message;
                    o.Messages.Add(new("error", Tr($"{hook.Id}: invalid output of the frontend: {e.Message}")));
                }
            }
            else if (!o.Success)
            {
                o.Kind = "failed";
                o.Summary = Tr($"ended with code {run.ExitCode}");
                if (!o.Messages.Any(m => m.Severity == "error"))
                    o.Messages.Add(new("error", Tr($"{hook.Id}: ended with code {run.ExitCode}.{StderrTail(run.Stderr)}")));
            }
        }
        else
        {
            bool protocolOk = true;
            if (File.Exists(resFile))
            {
                try
                {
                    var bytes = File.ReadAllBytes(resFile);
                    resultText = Encoding.UTF8.GetString(bytes);
                    if (bytes.Length > MaxToolResultBytes) throw new FormatException(Tr($"the result is larger than {MaxToolResultBytes / 1024} KiB"));
                    ParseToolResult(bytes, hook.Id, hook.BaseDir, o.Messages, o.Reload);
                }
                catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
                {
                    protocolOk = false;
                    o.Messages.Clear();
                    o.Reload.Clear();
                    o.Kind = "protocolError";
                    o.Summary = Tr($"invalid result of the tool ({e.Message})");
                    o.Messages.Add(new("error", Tr($"{hook.Id}: invalid result of the tool: {e.Message}")));
                }
            }
            if (protocolOk)
            {
                bool errors = o.Messages.Any(m => m.Severity == "error");
                o.Success = run.ExitCode == 0 && !errors;
                if (!o.Success)
                {
                    o.Kind = "failed";
                    o.Summary = run.ExitCode == 0 ? Tr("reported errors") : Tr($"ended with code {run.ExitCode}");
                    if (!errors) o.Messages.Add(new("error", Tr($"{hook.Id}: ended with code {run.ExitCode}.{StderrTail(run.Stderr)}")));
                }
            }
        }

        if (o.Success)
        {
            // reload: files matching the globs with a changed mtime, merged with the result's reload (only under groupDir)
            if (before is not null)
            {
                foreach (var kv in GlobSnapshot(hook.BaseDir, hook.Reload))
                    if (!before.TryGetValue(kv.Key, out var t) || t != kv.Value) o.Reload.Add(kv.Key);
            }
            var filtered = new List<string>();
            foreach (var f in o.Reload)
            {
                if (!Util.IsUnder(f, hook.BaseDir))
                {
                    o.Messages.Add(new("warning", Tr($"{hook.Id}: reload '{f}' lies outside the directory of the configuration, ignored.")));
                    continue;
                }
                var n = Util.NormalizePath(f);
                if (!filtered.Contains(n, StringComparer.OrdinalIgnoreCase)) filtered.Add(n);
            }
            o.Reload.Clear();
            o.Reload.AddRange(filtered);
        }
        else
        {
            o.Reload.Clear();  // 8.3: no reload after a failed hook
        }
        WriteHookLog(req, hook, run, o, resultText, timeoutMs, phase);
        return o;
    }

    private static string StderrTail(string stderr)
    {
        var lines = stderr.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).TakeLast(20).ToList();
        return lines.Count == 0 ? "" : " stderr: " + string.Join(" | ", lines);
    }

    private static FrontendOutput ReadFrontendOutput(string projectDir, string resultFile)
    {
        var metadata = new FileInfo(resultFile);
        if (metadata.Length > MaxToolResultBytes) throw new FormatException(Tr("the metadata of the frontend are too large"));
        using var doc = JsonDocument.Parse(File.ReadAllBytes(resultFile));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out var version) || version != 1 ||
            !root.TryGetProperty("sources", out var sourceValues) || sourceValues.ValueKind != JsonValueKind.Array ||
            sourceValues.GetArrayLength() == 0)
        {
            throw new FormatException(Tr("expected schemaVersion 1 and a list of sources"));
        }
        var sources = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in sourceValues.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String)
                throw new FormatException(Tr("the list of sources must contain .takt paths"));
            var source = value.GetString()!;
            if (!Path.IsPathFullyQualified(source) || !Util.IsUnder(source, projectDir) ||
                !string.Equals(Path.GetExtension(source), ".takt", StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new FormatException(Tr("the .takt source must exist in the directory of the Mosaic project"));
            var absolute = Path.GetFullPath(source);
            if (!seen.Add(absolute)) throw new FormatException(Tr($"duplicate source '{source}'"));
            sources.Add(absolute);
        }
        var generated = new List<string>();
        if (root.TryGetProperty("generated", out var generatedValues))
        {
            if (generatedValues.ValueKind != JsonValueKind.Array)
                throw new FormatException(Tr("the list of created files must be an array"));
            foreach (var value in generatedValues.EnumerateArray())
            {
                var file = value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                if (!Path.IsPathFullyQualified(file) || !Util.IsUnder(file, projectDir) ||
                    Path.GetExtension(file).ToLowerInvariant() is not (".st" or ".mos") || !File.Exists(file))
                    throw new FormatException(Tr("a created .st or .mos file must exist in the directory of the Mosaic project"));
                generated.Add(Path.GetFullPath(file));
            }
        }
        var xpro = new FileInfo(Path.ChangeExtension(resultFile, ".xpro"));
        if (xpro.Length is 0 or > 16 * 1024 * 1024)
            throw new FormatException(Tr("the xPRO output must have more than 0 bytes and at most 16 MiB"));
        return new FrontendOutput(sources, xpro.FullName, generated);
    }

    /// <summary>Tool result. Relative paths are relative to the group directory.</summary>
    public static void ParseToolResult(byte[] bytes, string hookId, string groupDir, List<HostMessage> messages, List<string> reload)
    {
        using var doc = JsonDocument.Parse(bytes);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new FormatException(Tr("the root must be an object"));
        if (r.TryGetProperty("diagnostics", out var diags))
        {
            if (diags.ValueKind != JsonValueKind.Array) throw new FormatException(Tr("diagnostics must be an array"));
            int n = 0;
            foreach (var d in diags.EnumerateArray())
            {
                if (++n > MaxDiagnosticsPerTool)
                {
                    messages.Add(new("warning", Tr($"{hookId}: more than {MaxDiagnosticsPerTool} diagnostics, the rest was left out.")));
                    break;
                }
                if (d.ValueKind != JsonValueKind.Object) throw new FormatException(Tr("an item of diagnostics must be an object"));
                var sev = d.TryGetProperty("severity", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "error";
                if (sev is not ("error" or "warning" or "info")) throw new FormatException(Tr($"invalid severity '{sev}'"));
                if (!d.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.String) throw new FormatException(Tr("a diagnostic without message"));
                string? file = d.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String && f.GetString()!.Length > 0
                    ? AbsoluteUnder(f.GetString()!, groupDir) : null;
                int? line = d.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var li) && li > 0 ? li : null;
                int? col = d.TryGetProperty("column", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) && ci > 0 ? ci : null;
                var code = d.TryGetProperty("code", out var cd) && cd.ValueKind == JsonValueKind.String ? cd.GetString() : null;
                messages.Add(new(sev, FormatText(hookId, code, m.GetString()!), file, line, col));
            }
        }
        if (r.TryGetProperty("reload", out var rl))
        {
            if (rl.ValueKind != JsonValueKind.Array) throw new FormatException(Tr("reload must be an array"));
            foreach (var x in rl.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.String) throw new FormatException(Tr("reload must contain strings"));
                reload.Add(AbsoluteUnder(x.GetString()!, groupDir));
            }
        }
    }

    private static string AbsoluteUnder(string p, string groupDir) =>
        Path.IsPathFullyQualified(p) ? Path.GetFullPath(p) : Path.GetFullPath(Path.Combine(groupDir, p));

    public static string FormatText(string hookId, string? code, string message) =>
        string.IsNullOrEmpty(code) ? $"{hookId}: {message}" : $"{hookId} {code}: {message}";

    private static readonly Regex MsBuildRx = new(
        @"^\s*(?<file>[^\r\n]+?)\((?<line>\d+)(?:,(?<col>\d+))?\)\s*:\s*(?<sev>error|warning)(?:\s+(?<code>[^\s:]+))?\s*:\s*(?<text>.*?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>MSBuild format "file(line[,col]): error|warning CODE: text".</summary>
    public static List<HostMessage> ParseMsBuildLines(string text, string hookId, string groupDir)
    {
        var list = new List<HostMessage>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = MsBuildRx.Match(raw);
            if (!m.Success) continue;
            string file;
            try { file = AbsoluteUnder(m.Groups["file"].Value.Trim(), groupDir); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { continue; }
            int? col = m.Groups["col"].Success ? int.Parse(m.Groups["col"].Value) : null;
            list.Add(new(m.Groups["sev"].Value.ToLowerInvariant(),
                FormatText(hookId, m.Groups["code"].Success ? m.Groups["code"].Value : null, m.Groups["text"].Value),
                file, int.Parse(m.Groups["line"].Value), col));
            if (list.Count >= MaxDiagnosticsPerTool) break;
        }
        return list;
    }

    /// <summary>Files under groupDir matching the globs, with their last write time (UTC ticks).</summary>
    public static Dictionary<string, long> GlobSnapshot(string groupDir, IReadOnlyList<string> globs)
    {
        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        foreach (var g in globs) matcher.AddInclude(g.Replace('\\', '/'));
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(groupDir)) return map;
        foreach (var rel in matcher.GetResultsInFullPath(groupDir))
        {
            try { map[Path.GetFullPath(rel)] = File.GetLastWriteTimeUtc(rel).Ticks; }
            catch (IOException) { }
        }
        return map;
    }

    private void WriteHookLog(HostRequest req, ResolvedHook hook, RunResult run, Outcome o, string? resultText, int timeoutMs, string phase)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"time: {Util.NowIso()}");
            sb.AppendLine($"buildId: {req.BuildId}  phase: {phase}  origin: {req.Origin}  project: {req.ProjectName}");
            sb.AppendLine($"hook: {hook.Id} ({hook.FieldPath})  protocol: {hook.Protocol}  onFailure: {hook.OnFailure}  timeoutMs: {timeoutMs}");
            sb.AppendLine($"run: {hook.Run}");
            for (int i = 0; i < hook.Args.Count; i++) sb.AppendLine($"arg[{i}]: {hook.Args[i]}");
            sb.AppendLine($"cwd: {hook.Cwd}");
            if (hook.Env.Count > 0) sb.AppendLine($"env (values not logged): {string.Join(", ", hook.Env.Select(e => e.Key))}");
            sb.AppendLine($"exitCode: {run.ExitCode?.ToString() ?? "-"}  durationMs: {run.DurationMs}  timedOut: {run.TimedOut}  outcome: {o.Kind}");
            if (run.StartError is not null) sb.AppendLine($"startError: {run.StartError}");
            foreach (var m in o.Messages) sb.AppendLine($"message: {m.Severity} {m.File}({m.Line},{m.Column}) {m.Text}");
            foreach (var f in o.Reload) sb.AppendLine($"reload: {f}");
            sb.AppendLine($"--- stdout{(run.StdoutTruncated ? Tr(" (truncated to 1 MiB)") : "")}");
            sb.AppendLine(run.Stdout);
            sb.AppendLine($"--- stderr{(run.StderrTruncated ? Tr(" (truncated to 1 MiB)") : "")}");
            sb.AppendLine(run.Stderr);
            if (resultText is not null) { sb.AppendLine("--- result"); sb.AppendLine(resultText.Length > 65536 ? resultText[..65536] + "…" : resultText); }
            Directory.CreateDirectory(paths.HookLogDir);
            File.WriteAllText(Path.Combine(paths.HookLogDir, $"{req.BuildId}-{hook.FileId}.log"), sb.ToString(), Util.Utf8NoBom);
        }
        catch (Exception) { /* logging must not change the gate result */ }
    }

    private void HostErrorLog(string text)
    {
        try
        {
            Directory.CreateDirectory(paths.LogDir);
            File.AppendAllText(Path.Combine(paths.LogDir, "host-errors.log"), $"{Util.NowIso()} pid={Environment.ProcessId} {text}{Environment.NewLine}", Util.Utf8NoBom);
        }
        catch (Exception) { }
    }

    private void PruneHookLogs()
    {
        try
        {
            var dir = new DirectoryInfo(paths.HookLogDir);
            if (!dir.Exists) return;
            foreach (var f in dir.GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(200)) f.Delete();
        }
        catch (Exception) { }
    }
}
