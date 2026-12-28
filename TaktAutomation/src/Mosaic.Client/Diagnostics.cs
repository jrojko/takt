using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mosaic.Client;

/// <summary>Diagnostic. Line and column are 1-based.</summary>
public sealed record Diagnostic
{
    public string Source { get; init; } = "compiler";   // hook | compiler | bridge
    public string Severity { get; init; } = "error";    // error | warning | info
    public string Message { get; init; } = "";
    public string? File { get; init; }
    public int? Line { get; init; }
    public int? Column { get; init; }
    public string? Code { get; init; }
    public string? HookId { get; init; }
}

/// <summary>Builds diagnostics from the facts of one build. Informative only: the outcome comes from BuildClassifier.</summary>
public static partial class DiagnosticsParser
{
    [GeneratedRegex(@"^(?<sev>[EW])(?<line>\d+) (?<path>[^|]*)\|(?<text>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CompilerLineRx();

    // "<intro> <SOUBOR> (<řádek>): <zpráva>"; the file name may be empty ("<intro>  (0): …")
    [GeneratedRegex(@"^(?<intro>\S+) (?<file>.*?) \((?<line>-?\d+)\): (?<msg>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex IntroFileLineRx();

    // "[<intro>] <zpráva>", also without the opening bracket: "<intro>] <zpráva>" (e.g. "Xpro:Hlášení] …", X-2)
    [GeneratedRegex(@"^(?:\[(?<intro>[^\]]+)|(?<intro>[^\[\]]+))\] (?<msg>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BracketIntroRx();

    // host message text "<hookId>[ <code>]: <message>" (TaktAutomation host, HookHost.FormatText)
    [GeneratedRegex(@"^(?<hook>[A-Za-z0-9_.-]{1,40})(?: (?<code>[^\s:]+))?: (?<msg>.+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex HookTextRx();

    /// <summary>All diagnostics of a build: hook messages (gate, post-build), Bridge veto reason, compiler messages without echoes.</summary>
    public static List<Diagnostic> FromFacts(BuildFacts f, Func<string, string?>? realPath = null)
    {
        realPath ??= RealPath;
        var list = new List<Diagnostic>();
        var gate = HostMessages(f.Gate.Result);
        list.AddRange(gate.Select(x => x.D));
        if (f.Gate.Decision == "deny" && f.Gate.Reason != "hostVeto" && !gate.Any(x => x.D.Severity == "error"))
            list.Add(new Diagnostic { Source = "bridge", Severity = "error", Message = BridgeReasonText(f.Gate.Reason), Code = f.Gate.Reason });
        list.AddRange(HostMessages(f.PostBuild.Result).Select(x => x.D));
        if (f.PostBuild.Ran && !string.IsNullOrEmpty(f.PostBuild.Error))
            list.Add(new Diagnostic { Source = "bridge", Severity = "error", Message = Tr($"The phase after the build (afterBuild) failed: {f.PostBuild.Error}"), Code = f.PostBuild.Error });
        // echoes of the gate's own SendError messages: same severity (info compared as warning) and message text
        var echoes = new HashSet<(string, string)>(gate.Select(x => (x.D.Severity == "error" ? "error" : "warning", x.Text)));
        if (f.CompilerMessages.Available)
            list.AddRange(ParseCompilerMessages(f.CompilerMessages.Raw, echoes, realPath));
        return list;
    }

    /// <summary>gate.result / postBuild.result messages {severity, text, file, line, column} with their original text.</summary>
    public static List<(Diagnostic D, string Text)> HostMessages(JsonElement? result)
    {
        var list = new List<(Diagnostic, string)>();
        if (result is not { ValueKind: JsonValueKind.Object } r || !r.TryGetProperty("messages", out var ms) || ms.ValueKind != JsonValueKind.Array) return list;
        foreach (var m in ms.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object) continue;
            string sev = m.TryGetProperty("severity", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "error";
            if (sev is not ("error" or "warning" or "info")) sev = "error";
            string text = m.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            string? file = m.TryGetProperty("file", out var fl) && fl.ValueKind == JsonValueKind.String && fl.GetString()!.Length > 0 ? fl.GetString() : null;
            int? line = m.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var li) && li > 0 ? li : null;
            int? col = m.TryGetProperty("column", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) && ci > 0 ? ci : null;
            var hm = HookTextRx().Match(text);
            list.Add((new Diagnostic
            {
                Source = "hook",
                Severity = sev,
                Message = hm.Success ? hm.Groups["msg"].Value : text,
                HookId = hm.Success ? hm.Groups["hook"].Value : null,
                Code = hm.Success && hm.Groups["code"].Success ? hm.Groups["code"].Value : null,
                File = file,
                Line = line,
                Column = col,
            }, text));
        }
        return list;
    }

    /// <summary>Lines of compilerMessages.raw (X-1, X-1c). Lines matching an echo (severity, message) are skipped.</summary>
    public static List<Diagnostic> ParseCompilerMessages(string raw, IReadOnlySet<(string Severity, string Message)>? echoes = null, Func<string, string?>? realPath = null)
    {
        var list = new List<Diagnostic>();
        foreach (var line in raw.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Length == 0) continue;
            var d = ParseCompilerLine(line, realPath);
            if (echoes is not null && echoes.Contains((d.Severity == "error" ? "error" : "warning", d.Message))) continue;
            list.Add(d);
        }
        return list;
    }

    public static Diagnostic ParseCompilerLine(string line, Func<string, string?>? realPath = null)
    {
        var m = CompilerLineRx().Match(line);
        if (!m.Success) return new Diagnostic { Source = "compiler", Severity = "info", Message = line };
        string sev = m.Groups["sev"].Value == "E" ? "error" : "warning";
        int ln = int.TryParse(m.Groups["line"].Value, out var x) ? x : 0;
        string path = m.Groups["path"].Value.Trim();
        string text = m.Groups["text"].Value;
        string message = text;
        string? code = null;
        var a = IntroFileLineRx().Match(text);
        if (a.Success)
        {
            message = a.Groups["msg"].Value;
            code = StripBrackets(a.Groups["intro"].Value);
        }
        else
        {
            var b = BracketIntroRx().Match(text);
            if (b.Success) { message = b.Groups["msg"].Value; code = b.Groups["intro"].Value; }
        }
        string? file = null;
        if (path.Length > 0) file = (realPath ?? RealPath)(path) ?? path;
        return new Diagnostic { Source = "compiler", Severity = sev, Message = message, File = file, Line = ln > 0 ? ln : null, Code = code };
    }

    private static string StripBrackets(string s) => s.Length >= 2 && s[0] == '[' && s[^1] == ']' ? s[1..^1] : s;

    /// <summary>Actual on-disk spelling of a path reported in upper case by Mosaic; null when it does not exist.</summary>
    public static string? RealPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full)) return null;
            var root = Path.GetPathRoot(full)!;
            var cur = root.ToUpperInvariant();
            foreach (var part in full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                var e = new DirectoryInfo(cur).EnumerateFileSystemInfos(part).FirstOrDefault();
                cur = Path.Combine(cur, e?.Name ?? part);
            }
            return cur;
        }
        catch (Exception) { return null; }
    }

    public static string BridgeReasonText(string reason) => reason switch
    {
        "timeout" => Tr("The gate before the compilation did not finish in time (timeout). The build was stopped."),
        "hostStartFailed" => Tr("The TaktAutomation action host cannot be started. The build was stopped."),
        "hostProtocolError" => Tr("The action host ended without a valid result. The build was stopped."),
        "cancelled" => Tr("The gate before the compilation was cancelled. The build was stopped."),
        "nestedBuild" => Tr("Build refused: the previous build is still running."),
        "projectConflict" => Tr("Build refused: another Mosaic instance has the project group open."),
        "postBuildRunning" => Tr("Build refused: the phase after the previous build is still running."),
        _ => Tr($"The build was stopped by the gate before the compilation ({reason})."),
    };
}
