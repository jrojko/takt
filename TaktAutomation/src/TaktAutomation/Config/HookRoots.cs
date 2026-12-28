using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace TaktAutomation.Config;

/// <summary>
/// Folders whose hook configurations may run (D-093, replaces the approval of D-085): <c>hooks.allowedRoots</c> in
/// settings.json. A configuration runs without asking only when the configuration file, the folder its relative paths start
/// at and the project folder all lie below one of the roots. The comparison uses the final paths of the file system (junctions,
/// symbolic links, subst drives and 8.3 names resolved), case-insensitive. An empty list allows no hooks.
/// </summary>
internal static class HookRoots
{
    public const string SettingsKey = "hooks.allowedRoots";

    /// <summary>The first path of <paramref name="paths"/> that lies below none of <paramref name="roots"/>, or null.</summary>
    public static string? FirstOutside(IEnumerable<string> paths, IReadOnlyList<string> roots)
    {
        var finalRoots = roots.Select(TryFinalPath).OfType<string>().ToList();
        foreach (var p in paths)
        {
            var f = TryFinalPath(p);
            if (f is null || !finalRoots.Any(r => IsWithin(f, r))) return p;
        }
        return null;
    }

    /// <summary>Equal to the root or inside it, both already final paths.</summary>
    public static bool IsWithin(string path, string root)
    {
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = root.EndsWith('\\') ? root : root + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The path as the file system resolves it (an existing file or folder), without the \\?\ prefix; null when
    /// it does not exist or cannot be opened.</summary>
    public static string? TryFinalPath(string path)
    {
        if (!Mcp.McpPolicy.IsPlainAbsolutePath(path)) return null;
        using var h = CreateFileW(Util.NormalizePath(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
            FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buf = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Capacity, 0);
        if (n >= buf.Capacity) { buf = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Capacity, 0); }
        if (n == 0 || n >= buf.Capacity) return null;
        var s = buf.ToString();
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) s = @"\\" + s[8..];
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s[4..];
        var root = Path.GetPathRoot(s) ?? "";
        while (s.Length > root.Length && s.EndsWith('\\')) s = s[..^1];
        return s;
    }

    /// <summary>Short instruction for a configuration outside the roots: where and how to allow its folder.</summary>
    public static string Guide(AppPaths paths, string folder) =>
        Tr($"Allow the folder with: TaktAutomation allow-root \"{folder}\" (or add it to {SettingsKey} in {paths.SettingsFile}).");

    /// <summary>Adds or removes a root in settings.json, keeping the rest of the file. Returns the resulting list.</summary>
    public static List<string> Edit(string settingsFile, string root, bool add)
    {
        JsonObject doc;
        if (File.Exists(settingsFile))
        {
            UserSettings.Load(settingsFile);   // refuse to rewrite a file that is invalid now
            doc = JsonNode.Parse(File.ReadAllBytes(settingsFile)) as JsonObject ?? throw new ConfigException(Tr("settings.json: the root must be an object"));
        }
        else doc = new JsonObject { ["schemaVersion"] = 1 };
        if (doc["hooks"] is not JsonObject hooks) doc["hooks"] = hooks = new JsonObject();
        var list = (hooks["allowedRoots"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToList() ?? [];
        var key = Util.NormalizePath(root);
        bool Same(string x) => Util.NormalizePath(x).Equals(key, StringComparison.OrdinalIgnoreCase);
        if (add)
        {
            if (list.Any(Same)) return list;
            list.Add(key);
        }
        else if (list.RemoveAll(Same) == 0) return list;
        hooks["allowedRoots"] = new JsonArray(list.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
        Util.WriteAtomic(settingsFile, Util.ToJson(doc, indented: true));
        return list;
    }

    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, uint size, uint flags);
}
