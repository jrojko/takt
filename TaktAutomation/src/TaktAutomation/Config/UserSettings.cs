using System.Text.Json;

namespace TaktAutomation.Config;

/// <summary>User settings %LOCALAPPDATA%\TaktAutomation\settings.json. Missing file = defaults.</summary>
internal sealed class UserSettings
{
    public int DefaultHookTimeoutMs { get; init; } = 30000;
    public int PhaseTimeoutBeforeCompileMs { get; init; } = 60000;
    public int PhaseTimeoutAfterSuccessfulBuildMs { get; init; } = 120000;
    /// <summary>cli.buildTimeout ("300s", "5m", …), null = default 300 s.</summary>
    public string? CliBuildTimeout { get; init; }
    /// <summary>cli.simulatorTimeout: client wait for simulator operations, null = default 900 s (M4).</summary>
    public string? CliSimulatorTimeout { get; init; }
    /// <summary>mcp.allowedRoots: absolute directories; MCP mutations only for groups below them.</summary>
    public IReadOnlyList<string> McpAllowedRoots { get; init; } = [];
    /// <summary>hooks.allowedRoots: absolute directories; hook configurations run only below them (D-093). Empty = no hooks.</summary>
    public IReadOnlyList<string> HookAllowedRoots { get; init; } = [];
    /// <summary>Error in the mcp section (null = valid or missing). Only the MCP server evaluates it.</summary>
    public string? McpError { get; init; }
    /// <summary>plc.allowedTargets: the only physical PLCs plc deploy may address ("IPv4:port"); empty = none. Not changeable
    /// through MCP or any command: the user edits settings.json.</summary>
    public IReadOnlyList<Mosaic.Client.PlcTarget> PlcAllowedTargets { get; init; } = [];
    /// <summary>Error in the plc section (null = valid or missing). plc status/deploy then refuse every target.</summary>
    public string? PlcError { get; init; }

    public static UserSettings Load(string path)
    {
        if (!File.Exists(path)) return new UserSettings();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) throw new ConfigException(Tr("settings.json: the root must be an object"));
            int def = 30000, pb = 60000, pa = 120000;
            var hookRoots = new List<string>();
            if (r.TryGetProperty("hooks", out var h) && h.ValueKind == JsonValueKind.Object)
            {
                def = Int(h, "defaultTimeoutMs", def, "hooks.defaultTimeoutMs");
                if (h.TryGetProperty("phaseTimeoutMs", out var p) && p.ValueKind == JsonValueKind.Object)
                {
                    pb = Int(p, "beforeCompile", pb, "hooks.phaseTimeoutMs.beforeCompile");
                    pa = Int(p, "afterSuccessfulBuild", pa, "hooks.phaseTimeoutMs.afterSuccessfulBuild");
                }
                if (h.TryGetProperty("allowedRoots", out var hr) && hr.ValueKind != JsonValueKind.Null)
                    ParseRoots(hr, "hooks.allowedRoots", hookRoots);
            }
            string? cliTimeout = null, simTimeout = null;
            if (r.TryGetProperty("cli", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                if (c.TryGetProperty("buildTimeout", out var bt))
                    cliTimeout = bt.ValueKind == JsonValueKind.String ? bt.GetString()
                        : throw new ConfigException(Tr("settings.json: the field cli.buildTimeout must be a string (e.g. 300s)"));
                if (c.TryGetProperty("simulatorTimeout", out var st))
                    simTimeout = st.ValueKind == JsonValueKind.String ? st.GetString()
                        : throw new ConfigException(Tr("settings.json: the field cli.simulatorTimeout must be a string (e.g. 900s)"));
            }
            // an invalid mcp section must not break hooks or the CLI: it is reported only to the MCP server (which then denies mutations)
            var roots = new List<string>();
            string? mcpError = null;
            try { ParseMcp(r, roots); }
            catch (ConfigException e) { mcpError = e.Message; roots.Clear(); }
            // the same for the plc section: an error there refuses physical targets only
            var targets = new List<Mosaic.Client.PlcTarget>();
            string? plcError = null;
            try { ParsePlc(r, targets); }
            catch (ConfigException e) { plcError = e.Message; targets.Clear(); }
            return new UserSettings { DefaultHookTimeoutMs = def, PhaseTimeoutBeforeCompileMs = pb, PhaseTimeoutAfterSuccessfulBuildMs = pa, CliBuildTimeout = cliTimeout, CliSimulatorTimeout = simTimeout, HookAllowedRoots = hookRoots, McpAllowedRoots = roots, McpError = mcpError, PlcAllowedTargets = targets, PlcError = plcError };
        }
        catch (JsonException e)
        {
            throw new ConfigException(Tr($"settings.json: invalid JSON ({e.Message})"));
        }
    }

    private static void ParseMcp(JsonElement r, List<string> roots)
    {
        if (!r.TryGetProperty("mcp", out var m) || m.ValueKind == JsonValueKind.Null) return;
        if (m.ValueKind != JsonValueKind.Object) throw new ConfigException(Tr("settings.json: the field mcp must be an object"));
        if (!m.TryGetProperty("allowedRoots", out var ar) || ar.ValueKind == JsonValueKind.Null) return;
        ParseRoots(ar, "mcp.allowedRoots", roots);
    }

    private static void ParsePlc(JsonElement r, List<Mosaic.Client.PlcTarget> targets)
    {
        if (!r.TryGetProperty("plc", out var p) || p.ValueKind == JsonValueKind.Null) return;
        if (p.ValueKind != JsonValueKind.Object) throw new ConfigException(Tr("settings.json: the field plc must be an object"));
        if (!p.TryGetProperty("allowedTargets", out var at) || at.ValueKind == JsonValueKind.Null) return;
        if (at.ValueKind != JsonValueKind.Array) throw new ConfigException(Tr("settings.json: the field plc.allowedTargets must be an array of addresses"));
        foreach (var x in at.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.String || !Mosaic.Client.PlcTarget.TryParse(x.GetString(), out var t))
                throw new ConfigException(Tr($"settings.json: plc.allowedTargets contains an invalid item {x.GetRawText()} (an address IPv4 or IPv4:port is required, e.g. \"192.0.2.22:61682\")"));
            if (!targets.Contains(t)) targets.Add(t);
        }
    }

    private static void ParseRoots(JsonElement ar, string field, List<string> roots)
    {
        if (ar.ValueKind != JsonValueKind.Array) throw new ConfigException(Tr($"settings.json: the field {field} must be an array of paths"));
        foreach (var x in ar.EnumerateArray())
        {
            var path = x.ValueKind == JsonValueKind.String ? x.GetString() : null;
            if (!Mcp.McpPolicy.IsPlainAbsolutePath(path))
                throw new ConfigException(Tr($"settings.json: {field} contains an invalid item {x.GetRawText()} (an absolute path to a directory is required, e.g. \"W:\\Projects\")"));
            roots.Add(Util.NormalizePath(path!));
        }
    }

    private static int Int(JsonElement o, string name, int def, string field)
    {
        if (!o.TryGetProperty(name, out var v)) return def;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var n) || n < 1 || n > 3_600_000)
            throw new ConfigException(Tr($"settings.json: the field {field} must be an integer 1..3600000"));
        return n;
    }
}
