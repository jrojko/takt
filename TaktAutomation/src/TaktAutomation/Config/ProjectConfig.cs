using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaktAutomation.Config;

internal enum OnFailure { Fail, Warn }
internal enum HookProtocol { Json, ExitCode, TaktFrontend }

/// <summary>One hook of a phase. String fields are raw (unexpanded).</summary>
internal sealed class HookSpec
{
    public required string Id { get; init; }
    public required string Run { get; init; }
    public required string FieldPath { get; init; }   // e.g. hooks.beforeCompile[0]
    public IReadOnlyList<string> Args { get; init; } = [];
    public string? Cwd { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>> Env { get; init; } = [];
    public int? TimeoutMs { get; init; }
    public OnFailure OnFailure { get; init; } = OnFailure.Fail;
    public HookProtocol Protocol { get; init; } = HookProtocol.Json;
    public IReadOnlyList<string> Reload { get; init; } = [];
    public IReadOnlyList<string>? Projects { get; init; }
}

/// <summary>Configuration takt.automation.json of a group or of one project.</summary>
internal sealed class ProjectConfig
{
    public required byte[] Bytes { get; init; }
    public required string Sha256 { get; init; }
    public IReadOnlyList<HookSpec> BeforeCompile { get; init; } = [];
    public IReadOnlyList<HookSpec> AfterSuccessfulBuild { get; init; } = [];
    public int? PhaseTimeoutBeforeCompile { get; init; }
    public int? PhaseTimeoutAfterSuccessfulBuild { get; init; }

    public static ProjectConfig Load(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) { throw new ConfigException(Tr($"{Path.GetFileName(path)}: the file cannot be read ({e.Message})")); }
        return Parse(bytes);
    }

    /// <param name="projectLevel">the file lies in a project folder: it applies to that project only</param>
    public static ProjectConfig Parse(byte[] bytes, bool projectLevel)
    {
        var config = Parse(bytes);
        if (projectLevel && config.BeforeCompile.Concat(config.AfterSuccessfulBuild).FirstOrDefault(h => h.Projects is not null)
            is { } hook)
            throw new ConfigException(Tr($"field {hook.FieldPath}.projects: a configuration in the project directory applies only to this project"));
        return config;
    }

    public static ProjectConfig Parse(byte[] bytes)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false });
        }
        catch (JsonException e)
        {
            throw new ConfigException(Tr($"takt.automation.json: invalid JSON (line {e.LineNumber + 1}, position {e.BytePositionInLine + 1})"));
        }
        using (doc)
        {
            var root = doc.RootElement;
            Expect(root, JsonValueKind.Object, Tr("(root)"));
            CheckKeys(root, "", ["schemaVersion", "hooks", "phaseTimeoutMs"]);
            if (!root.TryGetProperty("schemaVersion", out var sv) || sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out var v) || v != 1)
                throw new ConfigException(Tr("field schemaVersion: required, must be 1"));

            IReadOnlyList<HookSpec> before = [], after = [];
            if (root.TryGetProperty("hooks", out var hooks))
            {
                Expect(hooks, JsonValueKind.Object, "hooks");
                CheckKeys(hooks, "hooks.", ["beforeCompile", "afterSuccessfulBuild"]);
                if (hooks.TryGetProperty("beforeCompile", out var bc)) before = ParseHooks(bc, "hooks.beforeCompile", allowFrontend: true);
                if (hooks.TryGetProperty("afterSuccessfulBuild", out var asb)) after = ParseHooks(asb, "hooks.afterSuccessfulBuild");
            }
            int? ptBefore = null, ptAfter = null;
            if (root.TryGetProperty("phaseTimeoutMs", out var pt))
            {
                Expect(pt, JsonValueKind.Object, "phaseTimeoutMs");
                CheckKeys(pt, "phaseTimeoutMs.", ["beforeCompile", "afterSuccessfulBuild"]);
                if (pt.TryGetProperty("beforeCompile", out var x)) ptBefore = Int(x, "phaseTimeoutMs.beforeCompile", 1, 3_600_000);
                if (pt.TryGetProperty("afterSuccessfulBuild", out var y)) ptAfter = Int(y, "phaseTimeoutMs.afterSuccessfulBuild", 1, 3_600_000);
            }
            return new ProjectConfig
            {
                Bytes = bytes,
                Sha256 = Util.Sha256Hex(bytes),
                BeforeCompile = before,
                AfterSuccessfulBuild = after,
                PhaseTimeoutBeforeCompile = ptBefore,
                PhaseTimeoutAfterSuccessfulBuild = ptAfter,
            };
        }
    }

    private static readonly Regex IdRx = new("^[A-Za-z0-9_.-]{1,40}$", RegexOptions.CultureInvariant);

    private static List<HookSpec> ParseHooks(JsonElement arr, string path, bool allowFrontend = false)
    {
        Expect(arr, JsonValueKind.Array, path);
        var list = new List<HookSpec>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int i = 0;
        foreach (var h in arr.EnumerateArray())
        {
            var p = $"{path}[{i++}]";
            Expect(h, JsonValueKind.Object, p);
            CheckKeys(h, p + ".", ["id", "run", "args", "cwd", "env", "timeoutMs", "onFailure", "protocol", "reload", "projects"]);
            var id = Str(h, "id", p, required: true)!;
            if (!IdRx.IsMatch(id)) throw new ConfigException(Tr($"field {p}.id: '{id}' does not match [A-Za-z0-9_.-]{{1,40}}"));
            if (!ids.Add(id)) throw new ConfigException(Tr($"field {p}.id: '{id}' is not unique within the phase"));
            var run = Str(h, "run", p, required: true)!;
            if (run.Length == 0) throw new ConfigException(Tr($"field {p}.run: must not be empty"));
            var env = new List<KeyValuePair<string, string>>();
            if (h.TryGetProperty("env", out var e))
            {
                Expect(e, JsonValueKind.Object, p + ".env");
                foreach (var kv in e.EnumerateObject())
                {
                    if (kv.Value.ValueKind != JsonValueKind.String) throw new ConfigException(Tr($"field {p}.env.{kv.Name}: must be a string"));
                    if (kv.Name.Length == 0 || kv.Name.Contains('=')) throw new ConfigException(Tr($"field {p}.env: invalid variable name '{kv.Name}'"));
                    env.Add(new(kv.Name, kv.Value.GetString()!));
                }
            }
            var onFailure = Str(h, "onFailure", p) switch
            {
                null or "fail" => OnFailure.Fail,
                "warn" => OnFailure.Warn,
                var o => throw new ConfigException(Tr($"field {p}.onFailure: '{o}' (fail or warn is allowed)")),
            };
            var protocol = Str(h, "protocol", p) switch
            {
                null or "json" => HookProtocol.Json,
                "exitCode" => HookProtocol.ExitCode,
                "taktFrontend" when allowFrontend && onFailure == OnFailure.Fail => HookProtocol.TaktFrontend,
                "taktFrontend" => throw new ConfigException(Tr($"field {p}.protocol: taktFrontend requires beforeCompile and onFailure: fail")),
                var o => throw new ConfigException(Tr($"field {p}.protocol: unknown protocol '{o}'")),
            };
            int? timeout = h.TryGetProperty("timeoutMs", out var t) ? Int(t, p + ".timeoutMs", 1, 3_600_000) : null;
            list.Add(new HookSpec
            {
                Id = id,
                Run = run,
                FieldPath = p,
                Args = StrArray(h, "args", p) ?? [],
                Cwd = Str(h, "cwd", p),
                Env = env,
                TimeoutMs = timeout,
                OnFailure = onFailure,
                Protocol = protocol,
                Reload = StrArray(h, "reload", p) ?? [],
                Projects = StrArray(h, "projects", p),
            });
        }
        return list;
    }

    private static void Expect(JsonElement e, JsonValueKind kind, string path)
    {
        if (e.ValueKind != kind)
        {
            var what = kind switch { JsonValueKind.Object => "objekt", JsonValueKind.Array => "pole", _ => kind.ToString() };
            throw new ConfigException(Tr($"field {path}: must be {what}"));
        }
    }

    private static void CheckKeys(JsonElement obj, string prefix, string[] allowed)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.StartsWith('$')) continue;  // e.g. "$schema"
            if (Array.IndexOf(allowed, p.Name) < 0) throw new ConfigException(Tr($"field {prefix}{p.Name}: unknown field"));
        }
    }

    private static string? Str(JsonElement obj, string name, string path, bool required = false)
    {
        if (!obj.TryGetProperty(name, out var v))
        {
            if (required) throw new ConfigException(Tr($"field {path}.{name}: required"));
            return null;
        }
        if (v.ValueKind != JsonValueKind.String) throw new ConfigException(Tr($"field {path}.{name}: must be a string"));
        return v.GetString();
    }

    private static List<string>? StrArray(JsonElement obj, string name, string path)
    {
        if (!obj.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind != JsonValueKind.Array) throw new ConfigException(Tr($"field {path}.{name}: must be an array of strings"));
        var r = new List<string>();
        int i = 0;
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.String) throw new ConfigException(Tr($"field {path}.{name}[{i}]: must be a string"));
            r.Add(x.GetString()!);
            i++;
        }
        return r;
    }

    private static int Int(JsonElement v, string path, int min, int max)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var n) || n < min || n > max)
            throw new ConfigException(Tr($"field {path}: must be an integer {min}..{max}"));
        return n;
    }
}

internal sealed class ConfigException(string message) : Exception(message);

/// <summary>Variable expansion in string fields: ${name}, ${env:NAME}, $$ = literal $. Not recursive.</summary>
internal sealed class VariableExpander(IReadOnlyDictionary<string, string?> vars, Func<string, string?>? env = null)
{
    private readonly Func<string, string?> env = env ?? Environment.GetEnvironmentVariable;

    /// <summary>Expands <paramref name="value"/>; <paramref name="field"/> names the field in error messages.
    /// A variable whose value is null is known but unavailable in this context (left as-is when <paramref name="keepUnavailable"/>).</summary>
    public string Expand(string value, string field, bool keepUnavailable = false)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c != '$') { sb.Append(c); continue; }
            if (i + 1 < value.Length && value[i + 1] == '$') { sb.Append('$'); i++; continue; }
            if (i + 1 >= value.Length || value[i + 1] != '{')
                throw new ConfigException(Tr($"field {field}: a single '$' character (the literal is written as $$)"));
            int end = value.IndexOf('}', i + 2);
            if (end < 0) throw new ConfigException(Tr($"field {field}: unclosed variable '{value[i..]}'"));
            var name = value[(i + 2)..end];
            string? repl;
            if (name.StartsWith("env:", StringComparison.Ordinal))
            {
                var n = name[4..];
                if (n.Length == 0) throw new ConfigException(Tr($"field {field}: empty name in ${{env:}}"));
                repl = env(n) ?? "";
            }
            else if (vars.TryGetValue(name, out var v))
            {
                if (v is null)
                {
                    if (!keepUnavailable) throw new ConfigException(Tr($"field {field}: the variable ${{{name}}} is not available in this phase"));
                    repl = "${" + name + "}";
                }
                else repl = v;
            }
            else throw new ConfigException(Tr($"field {field}: unknown variable ${{{name}}}"));
            sb.Append(repl);
            i = end;
        }
        return sb.ToString();
    }
}
