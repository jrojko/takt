using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Interop.Mosaic;

namespace Takt.Cli;

/// <summary>
/// Generated files of the native Mosaic frontend. TaktBridge hands Mosaic only the xPRO of the .takt files; the PUBLIC
/// mirror (ST), the declarations and the ST adapters of exported types must stand before them and before the ST code which
/// uses them, so they are files of the Mosaic project: listed in its .mak and written inside the beforeCompile hook, which
/// runs before Mosaic reads them.
/// </summary>
internal static partial class MosaicProjectFiles
{
    /// <summary>The generated files in the order in which the project has to include them.</summary>
    private static (string Suffix, string? Text, string Empty)[] Parts(XProBackend.Result result) =>
    [
        (".public.st", result.PublicSt, "(* takt: this build needs no PUBLIC mirror *)\r\n"),
        (".decl.mos", result.Declarations, "; takt: this build needs no declarations\r\n"),
        (".iec.st", result.IecAdapters, "(* takt: this build needs no ST adapters *)\r\n"),
    ];

    [GeneratedRegex(@"^\s*#usefile\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex UseFile();

    /// <summary>Full paths of the files the .mak includes, in its order.</summary>
    private static List<string> IncludedFiles(string makPath)
    {
        var directory = Path.GetDirectoryName(makPath)!;
        return File.ReadAllLines(makPath, MlbReader.FileEncoding)
            .Select(line => UseFile().Match(line))
            .Where(match => match.Success)
            .Select(match => Path.GetFullPath(match.Groups[1].Value, directory))
            .ToList();
    }

    /// <summary>
    /// Writes the generated files the project includes (a file the build no longer needs becomes empty) and checks that
    /// the .mak includes every needed one, in a usable order. Returns only the files whose content changed: Mosaic reloads
    /// them, and reloading an unchanged file would make it consider the program not compiled.
    /// </summary>
    /// <param name="stSources">ST files of the Takt project ("iecSources"), full paths.</param>
    /// <param name="taktSources">.takt files of the build, full paths.</param>
    /// <exception cref="InvalidDataException">The Mosaic project does not include the files as needed.</exception>
    public static List<string> Write(XProBackend.Result result, string name, string outputDir, string? projectDir,
        string? projectName, IReadOnlyList<string> stSources, IReadOnlyList<string> taktSources)
    {
        var parts = Parts(result).Select(p => (Path: Path.GetFullPath(Path.Combine(outputDir, name + p.Suffix)), p.Text, p.Empty))
            .ToList();
        var needed = parts.Any(p => p.Text is not null);
        var makPath = projectDir is null || projectName is null ? null : Path.Combine(projectDir, projectName + ".mak");
        if (makPath is null || !File.Exists(makPath))
        {
            if (!needed) return [];
            throw new InvalidDataException("this program needs generated ST files, but the Mosaic project file (.mak) " +
                $"was not found{(makPath is null ? " (no MOSAIC_HOOK_REQUEST)" : $": {makPath}")}");
        }

        var included = IncludedFiles(makPath);
        int IndexOf(string path) => included.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        var listed = parts.Where(p => IndexOf(p.Path) >= 0).ToList();
        if (!needed && listed.Count == 0 && stSources.Count == 0) return [];

        string Line(string path) => $"#usefile \"{Path.GetRelativePath(projectDir!, path)}\"";
        InvalidDataException Wrong(string what) => new($"{Path.GetFileName(makPath)}: {what}");

        if ((needed || listed.Count > 0) && !IsUnder(outputDir, projectDir!))
            throw Wrong($"\"output\" of the .taktproj ({outputDir}) has to lie in the folder of the Mosaic project, " +
                "which includes the generated files from there");
        var missing = parts.Where(p => p.Text is not null && IndexOf(p.Path) < 0).Select(p => Line(p.Path))
            .Concat(stSources.Where(s => IndexOf(s) < 0).Select(Line)).ToList();
        if (missing.Count > 0)
            throw Wrong("add to the project, before the .takt files and in this order: " + string.Join("  ", missing));

        // generated files in their order, then the ST sources of the Takt project, then the .takt files
        var previous = -1;
        var last = "";
        foreach (var path in listed.Select(p => p.Path))
        {
            if (IndexOf(path) < previous) throw Wrong($"{Line(path)} has to follow {Line(last)}");
            (previous, last) = (IndexOf(path), path);
        }
        foreach (var source in stSources)
            if (IndexOf(source) < previous) throw Wrong($"{Line(source)} has to follow {Line(last)}");
        var lastSt = listed.Select(p => p.Path).Concat(stSources).Select(IndexOf).DefaultIfEmpty(-1).Max();
        foreach (var source in taktSources)
            if (IndexOf(source) is var index && index >= 0 && index < lastSt)
                throw Wrong($"{Line(source)} has to follow {Line(included[lastSt])}");

        return parts.Where(p => IndexOf(p.Path) >= 0 && WriteIfChanged(p.Path, p.Text ?? p.Empty))
            .Select(p => p.Path).ToList();
    }

    /// <summary>An unchanged file keeps its time stamp.</summary>
    private static bool WriteIfChanged(string path, string text)
    {
        var bytes = MlbReader.FileEncoding.GetBytes(text);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return true;
    }

    private static bool IsUnder(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }
}
