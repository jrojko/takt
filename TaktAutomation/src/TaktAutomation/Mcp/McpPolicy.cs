using Mosaic.Client;
using TaktAutomation.Config;

namespace TaktAutomation.Mcp;

/// <summary>
/// Mutation policy of the MCP server: a mutation is allowed only for a group file below one of
/// <c>mcp.allowedRoots</c>. An empty list (or a missing / invalid settings.json) denies every mutation with
/// <c>PermissionDenied</c> and instructions. settings.json is read again for every mutation, so a change applies without
/// restarting the server.
/// </summary>
internal sealed class McpPolicy(string settingsFile)
{
    public string SettingsFile { get; } = settingsFile;

    /// <summary>Fully qualified local or UNC path without the device prefixes \\?\ and \\.\ (they bypass normalization).</summary>
    public static bool IsPlainAbsolutePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal) &&
        !path.StartsWith("//", StringComparison.Ordinal) && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    /// <summary>Is <paramref name="groupPath"/> (normalized: .., trailing separators) below one of <paramref name="roots"/>?
    /// A root itself is a directory, so the group file must be strictly inside it ("W:\P" does not allow "W:\P2\x.mpr").</summary>
    public static bool IsUnderAnyRoot(string groupPath, IEnumerable<string> roots)
    {
        if (!IsPlainAbsolutePath(groupPath)) return false;
        var p = Util.NormalizePath(groupPath);
        foreach (var r in roots)
        {
            var d = Util.NormalizePath(r);
            var prefix = d.EndsWith('\\') ? d : d + "\\";
            if (p.Length > prefix.Length && p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>The configured roots; throws PermissionDenied when mutations are not possible at all.</summary>
    public IReadOnlyList<string> Roots()
    {
        UserSettings s;
        try { s = UserSettings.Load(SettingsFile); }
        catch (ConfigException e) { throw Denied(Tr($"{e.Message}. Mutations through MCP are forbidden until the file is fixed.")); }
        if (s.McpError is not null) throw Denied(Tr($"{s.McpError}. Mutations through MCP are forbidden until the file is fixed."));
        if (s.McpAllowedRoots.Count == 0)
            throw Denied(Tr($"Mutations through MCP are forbidden: the settings contain no allowed root (mcp.allowedRoots). {Guide}"));
        return s.McpAllowedRoots;
    }

    /// <summary>Allows a mutation of <paramref name="groupPath"/> or throws PermissionDenied.</summary>
    /// <param name="what">operation and the origin of the path, for the message</param>
    public void RequireAllowed(string? groupPath, string what)
    {
        var roots = Roots();
        if (groupPath is null)
            throw Denied(Tr($"{what}: no project group is open in the instance, mcp.allowedRoots cannot be verified."));
        if (!IsUnderAnyRoot(groupPath, roots))
            throw Denied(Tr($"{what}: the group {groupPath} is not below any allowed root (mcp.allowedRoots: {string.Join("; ", roots)}). {Guide}"));
    }

    private string Guide =>
        Tr($"The user can allow a directory with projects in {SettingsFile}, e.g. {{\"schemaVersion\":1,\"mcp\":{{\"allowedRoots\":[\"W:\\\\Projects\"]}}}}. The agent does not change this file; the reading tools work without it.");

    private static MosaicException Denied(string message) => new(ErrorCodes.PermissionDenied, message);
}
