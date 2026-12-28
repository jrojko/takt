using System.Text;
using Microsoft.Win32;

namespace TaktAutomation;

/// <summary>
/// The project <c>start --group</c> opens through the startup dialog "Otevřít - Projekt/Skupinu projektů" instead of COM:
/// only the GUI open switches the IO configuration mode of the process. Mosaic opens
/// <c>&lt;dir of .mpr&gt;\&lt;name of .mpr&gt;\&lt;project&gt;\&lt;project&gt;.plc</c> and lists it in "Předchozí projekty"
/// from <c>HKCU\Software\Teco\Mosaic\1.0\MRUProjects</c> (Item0 first, selected when the dialog opens).
/// </summary>
internal sealed record PickerTarget(string GroupPath, string GroupName, string Location, string Project, string PlcPath)
{
    internal const string MruKey = @"Software\Teco\Mosaic\1.0\MRUProjects";

    /// <summary>Project of the group: the given one, else the active project of the .mpr (line starting with '*'), else the first.</summary>
    public static PickerTarget Resolve(string groupPath, string? project)
    {
        groupPath = Path.GetFullPath(groupPath);
        if (!File.Exists(groupPath)) throw new UserException(Tr($"The project group does not exist: {groupPath}"));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var name = project ?? ActiveProject(File.ReadAllText(groupPath, Encoding.GetEncoding(1250)))
            ?? throw new UserException(Tr($"The group {groupPath} has no project."));
        var location = Path.GetDirectoryName(groupPath)!;
        var groupName = Path.GetFileNameWithoutExtension(groupPath);
        var plc = Path.Combine(location, groupName, name, name + ".plc");
        if (!File.Exists(plc)) throw new UserException(Tr($"The project {name} of the group {groupPath} has no file {plc}."));
        return new PickerTarget(groupPath, groupName, location, name, plc);
    }

    /// <summary>Active project of a .mpr: "*dir\name.plc" marks it; without a mark the first project.</summary>
    internal static string? ActiveProject(string mpr)
    {
        string? first = null;
        foreach (var raw in mpr.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('[') || line.StartsWith(';')) continue;
            bool active = line.StartsWith('*');
            var name = Path.GetFileNameWithoutExtension(line.TrimStart('*').Replace('/', '\\'));
            if (name.Length == 0) continue;
            if (active) return name;
            first ??= name;
        }
        return first;
    }

    /// <summary>MRU list with the target first: an equal entry moves to the top, the length stays (at least one).</summary>
    internal static List<string> WithFirst(IReadOnlyList<string> mru, string plc)
    {
        var list = mru.Where(m => !string.Equals(m, plc, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Insert(0, plc);
        int keep = Math.Max(1, mru.Count);
        return list.Take(keep).ToList();
    }

    /// <summary>Puts the target first in HKCU MRUProjects, as Mosaic itself does after every open. False = already first.</summary>
    public bool WriteMru()
    {
        using var key = Registry.CurrentUser.CreateSubKey(MruKey, writable: true);
        var mru = new List<string>();
        for (int i = 0; key.GetValue($"Item{i}") is string s; i++) mru.Add(s);
        if (mru.Count > 0 && string.Equals(mru[0], PlcPath, StringComparison.OrdinalIgnoreCase)) return false;
        var updated = WithFirst(mru, PlcPath);
        for (int i = 0; i < updated.Count; i++) key.SetValue($"Item{i}", updated[i], RegistryValueKind.String);
        return true;
    }

    /// <summary>Does a row of "Předchozí projekty" (Skupina, Projekt, Umístění) name this target?</summary>
    public bool Matches(string group, string project, string location) =>
        string.Equals(group, GroupName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(project, Project, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(location.TrimEnd('\\'), Location.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
