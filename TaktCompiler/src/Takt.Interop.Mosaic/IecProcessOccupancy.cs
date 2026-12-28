using System.Text.RegularExpressions;
using Takt.Compiler.Project;

namespace Takt.Interop.Mosaic;

/// <summary>Finds native process numbers used by ST programs configured in a Mosaic project.</summary>
internal static partial class IecProcessOccupancy
{
    private sealed record TaskDeclaration(string Name, int Number);

    public static IReadOnlySet<int> Read(TaktProject project, string? mosaicProject = null)
    {
        var texts = new List<string>();
        foreach (var source in project.IecSources)
        {
            var path = Path.GetFullPath(Path.Combine(project.Directory, source));
            if (!File.Exists(path)) continue; // ProjectLoader reports the missing source separately.
            try
            {
                texts.Add(StripComments(File.ReadAllText(path, MlbReader.FileEncoding)));
            }
            catch (IOException)
            {
                // ProjectLoader reports source read errors separately.
            }
            catch (UnauthorizedAccessException)
            {
                // ProjectLoader reports source read errors separately.
            }
        }

        var occupied = new HashSet<int>();
        AddBoundTasks(texts, occupied);

        if (FindMosaicConfiguration(project, mosaicProject) is { } configuration)
        {
            AddBoundTasks([StripComments(File.ReadAllText(configuration, MlbReader.FileEncoding), mosaicConfiguration: true)], occupied);
        }

        return occupied;
    }

    private static void AddBoundTasks(IEnumerable<string> texts, HashSet<int> occupied)
    {
        var source = string.Join("\n", texts);
        var tasks = TaskDeclarationRegex().Matches(source)
            .Select(match =>
            {
                var name = match.Groups["name"].Value;
                return int.TryParse(match.Groups["number"].Value,
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var number)
                    ? new TaskDeclaration(name, number)
                    : null;
            })
            .Where(task => task is not null)
            .Select(task => task!)
            .ToArray();
        if (tasks.Length == 0) return;

        var boundNames = ProgramTaskRegex().Matches(source)
            .Select(match => match.Groups["task"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            // An unused TASK declaration creates no executable IEC process. A task is occupied only when an IEC
            // PROGRAM is actually assigned to it.
            if (boundNames.Contains(task.Name)) occupied.Add(task.Number);
        }
    }

    internal static string? FindMosaicConfiguration(TaktProject project, string? mosaicProject)
    {
        var mosaicScope = mosaicProject ?? project.MosaicProject;
        if (mosaicScope is null && project.IoConfig is { } ioConfig)
        {
            var ioPath = Path.GetFullPath(Path.Combine(project.Directory, ioConfig));
            var ioFolder = File.Exists(ioPath) ? Path.GetDirectoryName(ioPath) : ioPath;
            mosaicScope = ioFolder is null ? null : Path.GetDirectoryName(ioFolder.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar));
        }
        if (mosaicScope is null) return null;

        var path = Path.GetFullPath(Path.Combine(project.Directory, mosaicScope));
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (folder is null || !Directory.Exists(folder)) return null;

        var plc = Directory.Exists(path) ? MosaicSettings.FindPlc(path) : path;
        if (plc is not null && string.Equals(Path.GetExtension(plc), ".plc", StringComparison.OrdinalIgnoreCase))
        {
            var expected = Path.ChangeExtension(plc, ".mcf");
            if (File.Exists(expected)) return expected;
        }

        // A Mosaic project directory is an explicit scope. Accept a lone .mcf there when the .PLC file
        // uses a different basename; with multiple configurations there is no safe automatic choice.
        var configurations = Directory.GetFiles(folder)
            .Where(file => string.Equals(Path.GetExtension(file), ".mcf", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return configurations.Length == 1 ? configurations[0] : null;
    }

    private static string StripComments(string text, bool mosaicConfiguration = false)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var blockDepth = 0;
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (blockDepth > 0)
            {
                if (c == '(' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    blockDepth++;
                    result.Append("  ");
                    i++;
                }
                else if (c == '*' && i + 1 < text.Length && text[i + 1] == ')')
                {
                    blockDepth--;
                    result.Append("  ");
                    i++;
                }
                else result.Append(c is '\r' or '\n' ? c : ' ');
                continue;
            }

            if (quote != '\0')
            {
                result.Append(c is '\r' or '\n' ? c : ' ');
                if ((c == '$' || c == quote && i + 1 < text.Length && text[i + 1] == quote)
                    && i + 1 < text.Length)
                {
                    result.Append(' ');
                    i++;
                }
                else if (c == quote) quote = '\0';
                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                result.Append(' ');
            }
            else if (c == '(' && i + 1 < text.Length && text[i + 1] == '*')
            {
                blockDepth = 1;
                result.Append("  ");
                i++;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                result.Append("  ");
                i++;
                while (i + 1 < text.Length && text[i + 1] is not '\r' and not '\n')
                {
                    result.Append(' ');
                    i++;
                }
            }
            else if (mosaicConfiguration && c == ';' && IsLinePrefixWhitespace(text, i)
                && !EndsWithTaskHeader(result))
            {
                result.Append(' ');
                while (i + 1 < text.Length && text[i + 1] is not '\r' and not '\n')
                {
                    result.Append(' ');
                    i++;
                }
            }
            else result.Append(c);
        }

        return result.ToString();
    }

    // Native MCF allows semicolon-prefixed comment lines. After a TASK header, however,
    // Mosaic also accepts a semicolon on its own line as the declaration terminator.
    private static bool EndsWithTaskHeader(System.Text.StringBuilder source)
    {
        var i = source.Length - 1;
        while (i >= 0 && char.IsWhiteSpace(source[i])) i--;
        return i >= 0 && source[i] == ')' && TaskHeaderAtEndRegex().IsMatch(source.ToString(0, i + 1));
    }

    private static bool IsLinePrefixWhitespace(string text, int index)
    {
        while (index > 0 && text[index - 1] is not '\r' and not '\n')
        {
            if (!char.IsWhiteSpace(text[index - 1])) return false;
            index--;
        }
        return true;
    }

    private const string TaskHeader = @"\bTASK\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(\s*Number\s*:=\s*(?<number>[0-9]+)\s*\)";

    [GeneratedRegex(TaskHeader + @"\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TaskHeaderAtEndRegex();

    [GeneratedRegex(TaskHeader + @"\s*;", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TaskDeclarationRegex();

    [GeneratedRegex(@"\bPROGRAM\s+[A-Za-z_][A-Za-z0-9_]*\s+WITH\s+(?<task>[A-Za-z_][A-Za-z0-9_]*)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProgramTaskRegex();
}
