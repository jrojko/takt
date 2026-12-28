using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TaktAutomation;

/// <summary>Well-known locations. The base directory can be redirected for tests.</summary>
internal sealed class AppPaths
{
    public AppPaths(string? baseDir = null)
    {
        BaseDir = baseDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaktAutomation");
    }

    public string BaseDir { get; }
    public string SettingsFile => Path.Combine(BaseDir, "settings.json");
    public string LogDir => Path.Combine(BaseDir, "logs");
    public string HookLogDir => Path.Combine(LogDir, "hooks");
    public string BuildsDir => Path.Combine(BaseDir, "builds");
}

internal static class Known
{
    public const string Version = "0.9.0";

    /// <summary>Qualified Mosaic.exe images (same list as built into TaktBridge.dll).</summary>
    public static readonly IReadOnlyDictionary<string, string> MosaicSha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966"] = "2026.1(3)",
    };

    public const string ConfigFileName = "takt.automation.json";
    public const string BridgeDll = "TaktBridge.dll";
    public const string BridgeJson = "TaktBridge.json";
    public const int DefaultGateHardTimeoutMs = 300000;
}

internal static class Util
{
    public static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sha256File(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    /// <summary>Writes through a temporary file and a rename (no partially written file is ever visible).</summary>
    public static void WriteAtomic(string path, string text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, text, Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string ToJson(JsonNode node, bool indented = false) => node.ToJsonString(indented ? Indented : Compact);

    /// <summary>Full path, trailing separators removed (except for a root).</summary>
    public static string NormalizePath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        while (full.Length > root.Length && (full.EndsWith('\\') || full.EndsWith('/'))) full = full[..^1];
        return full;
    }

    /// <summary>Canonical form of a group path for comparison (conflict mutex): full path, invariant upper case.</summary>
    public static string CanonicalGroupKey(string groupPath) => NormalizePath(groupPath).ToUpperInvariant();

    /// <summary>Is <paramref name="path"/> equal to or below <paramref name="dir"/> (case-insensitive, after normalization)?</summary>
    public static bool IsUnder(string path, string dir)
    {
        var p = NormalizePath(path);
        var d = NormalizePath(dir);
        return p.Equals(d, StringComparison.OrdinalIgnoreCase) ||
               p.StartsWith(d.EndsWith('\\') ? d : d + "\\", StringComparison.OrdinalIgnoreCase);
    }

    public static string NowIso() => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    /// <summary>Mosaic convention: group K.mpr has its group directory K\ next to it (IXproProjectManager.GetGroupDir).</summary>
    public static string GroupDirForGroupFile(string groupPath)
    {
        var full = NormalizePath(groupPath);
        return Path.Combine(Path.GetDirectoryName(full)!, Path.GetFileNameWithoutExtension(full));
    }

    public static string ConfigPathForGroup(string groupPath) =>
        Path.Combine(Path.GetDirectoryName(NormalizePath(groupPath))!, Known.ConfigFileName);
}

/// <summary>Error with a user-facing message (exit code 2 = invalid input unless specified).</summary>
internal sealed class UserException(string message, int exitCode = 2) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>Maps an exception to the error of ch. 10 (exit code, name, message); shared by the CLI and the MCP server.</summary>
internal static class ErrorReport
{
    public static (int Code, string Name, string Message) Describe(Exception e, bool verbose) => e switch
    {
        UserException u => (u.ExitCode, u.ExitCode switch { 2 => "InvalidInput", 10 => "Busy", 11 => "PermissionDenied", _ => "Error" }, u.Message),
        Config.ConfigException c => (2, "ConfigError", c.Message),
        Mosaic.Client.MosaicException m => (ClientOperations.ExitForError(m.Code), m.Name, m.Message + (m.Reason is null ? "" : $" ({m.Reason})")),
        ClientOperations.ExitException x => (x.ExitCode, x.Name, x.Message),
        _ => (1, "InternalError", verbose ? e.ToString() : e.Message),
    };
}
