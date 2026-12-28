namespace TaktAutomation.Config;

/// <summary>
/// One configuration file which applies to a build. A group may have one next to its .mpr file and every project one in
/// its own folder. Each runs only below an allowed folder (hooks.allowedRoots, D-093), and its relative paths start at its
/// own base folder.
/// </summary>
/// <param name="IsProject">the configuration of one project (in the project folder)</param>
/// <param name="ConfigPath">the configuration file</param>
/// <param name="BaseDir">base of relative paths and the folder under which reloaded files have to lie</param>
internal sealed record ConfigLocation(bool IsProject, string ConfigPath, string BaseDir)
{
    public static ConfigLocation Group(string groupPath, string groupDir) =>
        new(false, Util.ConfigPathForGroup(groupPath), groupDir);

    public static ConfigLocation Project(string projectDir)
    {
        var dir = Util.NormalizePath(projectDir);
        return new(true, Path.Combine(dir, Known.ConfigFileName), dir);
    }

    /// <summary>The configurations of a build which exist, the group's first. A project lying in the folder of the group
    /// file has no file of its own: that one is the group's.</summary>
    public static List<ConfigLocation> Existing(string groupPath, string groupDir, string projectDir)
    {
        var group = Group(groupPath, groupDir);
        var list = new List<ConfigLocation>();
        if (File.Exists(group.ConfigPath)) list.Add(group);
        if (projectDir.Length > 0)
        {
            var project = Project(projectDir);
            if (File.Exists(project.ConfigPath) &&
                !project.ConfigPath.Equals(group.ConfigPath, StringComparison.OrdinalIgnoreCase)) list.Add(project);
        }
        return list;
    }
}
