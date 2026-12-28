using Takt.Compiler;
using Takt.Compiler.Iec;
using Takt.Compiler.Project;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Interop.Mosaic;

/// <summary>Loads a <see cref="TaktProject"/>: sources, IEC libraries (.mlb) and symbol catalogs.</summary>
public static class ProjectLoader
{
    public static readonly DiagnosticDescriptor ProjectError =
        new("TK0100", DiagnosticSeverity.Error, "{0}");

    /// <summary>A setting of the Mosaic project that Takt needs is off or missing (D-058).</summary>
    public static readonly DiagnosticDescriptor MosaicSettingWarning =
        new("TK0101", DiagnosticSeverity.Warning, "{0}");

    /// <summary>Native process numbers assigned to bound IEC programs in this project's ST/.mcf configuration.</summary>
    public static IReadOnlySet<int> OccupiedIecProcesses(TaktProject project, string? mosaicProject = null) =>
        IecProcessOccupancy.Read(project, mosaicProject);

    /// <summary>Mosaic task configuration used to allocate native Takt processes, if present.</summary>
    public static string? FindIecProcessConfiguration(TaktProject project) =>
        IecProcessOccupancy.FindMosaicConfiguration(project, null);

    /// <summary>Default search directories for libraries: installed Mosaic versions, newest first.</summary>
    public static IEnumerable<string> DefaultLibraryDirectories()
    {
        foreach (var root in new[] { @"C:\Program Files (x86)\Teco", @"C:\Program Files\Teco" })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root, "Mosaic*").OrderByDescending(d => d, StringComparer.Ordinal))
            {
                var lib = Path.Combine(dir, "LIB");
                if (Directory.Exists(lib)) yield return lib;
            }
        }
    }

    /// <summary>Search order for libraries: libraryPaths, the project folder, its LocalLib, installed Mosaic versions.</summary>
    public static IReadOnlyList<string> LibrarySearchDirectories(TaktProject project) =>
        [.. project.LibraryPaths.Select(p => Path.GetFullPath(Path.Combine(project.Directory, p)))
            .Append(project.Directory)
            .Append(Path.Combine(project.Directory, "LocalLib"))
            .Concat(DefaultLibraryDirectories())];

    /// <summary>Full path of a library of the project (absolute or found in the search directories), or null.</summary>
    public static string? ResolveLibrary(TaktProject project, string library)
    {
        var path = Path.IsPathRooted(library)
            ? library
            : LibrarySearchDirectories(project).Select(d => Path.Combine(d, library)).FirstOrDefault(File.Exists);
        return path is not null && File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public static (IReadOnlyList<SourceText> Sources, IecCatalog Catalog, IReadOnlyList<Diagnostic> Diagnostics) Load(TaktProject project)
    {
        var diagnostics = new List<Diagnostic>();
        var at = new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0);

        var sources = new List<SourceText>();
        var files = project.ResolveSources();
        // A source named explicitly must exist; a pattern may match nothing as long as the project has some source.
        var missing = project.MissingSources();
        foreach (var name in missing)
        {
            diagnostics.Add(ProjectError.Create(at, $"source file '{name}' not found"));
        }

        if (files.Count == 0 && missing.Count == 0)
        {
            diagnostics.Add(ProjectError.Create(at, $"no source files match {string.Join(", ", project.Sources)}"));
        }

        foreach (var file in files)
        {
            // Paths in diagnostics are relative to the project directory (stable output).
            var display = Path.GetRelativePath(project.Directory, file);
            try
            {
                sources.Add(new SourceText(display, File.ReadAllText(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(SyntaxErrors.CannotReadFile.Create(new SourceSpan(display, 1, 1, 1, 1, 0, 0), ex.Message));
            }
        }

        // ST sources of a mixed project are copied next to the build output (TKT-12: a missing file is TK0100, not an exception).
        var stTexts = new List<string>();
        foreach (var st in project.IecSources)
        {
            var path = Path.GetFullPath(Path.Combine(project.Directory, st));
            if (!File.Exists(path))
            {
                diagnostics.Add(ProjectError.Create(at, $"ST source file '{st}' (iecSources) not found"));
                continue;
            }

            try
            {
                stTexts.Add(File.ReadAllText(path, MlbReader.FileEncoding));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(ProjectError.Create(at, $"ST source file '{st}' (iecSources) cannot be read: {ex.Message}"));
            }
        }

        // ST programs called from the cyclic process must be declared in the project's ST sources (TKT-14): their declarations
        // decide whether P 58 calls <prg>__InstanceInit__, and the generated #reg needs the program declared before it.
        if (project.IecPrograms.Count > 0 && stTexts.Count == project.IecSources.Count)
        {
            var programs = StDeclarations.Parse(stTexts).Where(p => p.Kind == "PROGRAM").Select(p => p.Name)
                .ToHashSet(Takt.Compiler.Symbols.IecNameComparer.Instance);
            foreach (var prg in project.IecPrograms.Where(p => !programs.Contains(p)))
            {
                diagnostics.Add(ProjectError.Create(at, $"ST program '{prg}' (iecPrograms) is not declared in iecSources"));
            }
        }

        var catalogs = new List<IecCatalog>();
        var searchDirs = LibrarySearchDirectories(project);
        foreach (var lib in project.Libraries)
        {
            var path = ResolveLibrary(project, lib);
            if (path is null)
            {
                diagnostics.Add(ProjectError.Create(at, $"library '{lib}' not found (searched: {string.Join("; ", searchDirs)})"));
                continue;
            }

            catalogs.Add(MlbReader.ReadFile(path));
        }

        foreach (var sym in project.Symbols)
        {
            var path = Path.GetFullPath(Path.Combine(project.Directory, sym));
            try
            {
                catalogs.Add(SymbolCatalogFile.ReadFile(path));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                diagnostics.Add(ProjectError.Create(at, $"symbol catalog '{sym}': {ex.Message}"));
            }
        }

        if (project.IoConfig is { } ioConfig)
        {
            var io = IoConfiguratorReader.Read(Path.GetFullPath(Path.Combine(project.Directory, ioConfig)));
            foreach (var error in io.Errors) diagnostics.Add(ProjectError.Create(at, $"I/O configuration: {error}"));
            var catalog = io.ToCatalog();
            // A name from the IOConfigurator and from a hand-written catalog would be ambiguous.
            var known = new HashSet<string>(catalogs.SelectMany(c => c.Io).Select(v => v.Name), Takt.Compiler.Symbols.IecNameComparer.Instance);
            foreach (var dup in catalog.Io.Where(v => known.Contains(v.Name)))
            {
                diagnostics.Add(ProjectError.Create(at, $"I/O symbol '{dup.Name}' comes both from the IOConfigurator and from a symbol catalog"));
            }

            catalogs.Add(catalog);
        }

        // STRUCT types and VAR_GLOBAL variables of the project's ST sources (D-049); last, so that a symbol catalog wins.
        if (stTexts.Count > 0) catalogs.Add(StDeclarations.Catalog(stTexts));

        return (sources, IecCatalog.Merge(catalogs), diagnostics);
    }

    /// <summary>Loads and analyses a project.</summary>
    public static (Compilation? Compilation, IReadOnlyList<Diagnostic> Diagnostics) Check(TaktProject project,
        string? mosaicProject = null)
    {
        var (sources, catalog, loadDiagnostics) = Load(project);
        if (loadDiagnostics.Any(d => d.IsError))
        {
            return (null, loadDiagnostics);
        }

        var occupancyDiagnostics = new List<Diagnostic>();
        IReadOnlySet<int> occupiedIecProcesses;
        try
        {
            occupiedIecProcesses = OccupiedIecProcesses(project, mosaicProject);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            occupancyDiagnostics.Add(ProjectError.Create(new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0),
                $"Mosaic process configuration cannot be read: {ex.Message}"));
            occupiedIecProcesses = new HashSet<int>();
        }

        Takt.Compiler.Exports.EntityContracts contracts;
        try
        {
            contracts = Takt.Compiler.Exports.EntityContracts.Load(project.ResolveContracts());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            var at = new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0);
            return (null, [.. loadDiagnostics, ProjectError.Create(at, ex.Message)]);
        }

        var (compilation, diagnostics) = Compilation.FromSources(sources, catalog,
            new CompilationOptions(project.Target)
            {
                Defines = project.Defines,
                RealComparisons = project.RealComparisons,
                Optimizations = project.Optimizations,
                Export = project.Export,
                Contracts = contracts,
                StringLiteralEncoding = project.StringLiteralEncoding,
                OccupiedIecProcesses = occupiedIecProcesses,
            });
        if (compilation?.IsLibrary == true && project.IecPrograms.Count > 0)
        {
            // D-057: without a Takt program there is no cyclic process to call ST programs from; the task configuration of
            // the Mosaic project runs them.
            var at = new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0);
            diagnostics = [.. diagnostics, ProjectError.Create(at,
                "\"iecPrograms\" needs a Takt 'program'; in a library project (D-057) the task configuration of the Mosaic project runs the ST programs")];
        }

        if (compilation is not null && !compilation.HasErrors)
        {
            diagnostics = [.. diagnostics, .. CheckMosaicSettings(project, compilation)];
        }

        return (compilation, [.. loadDiagnostics, .. occupancyDiagnostics, .. diagnostics]);
    }

    /// <summary>
    /// D-058: when the program publishes variables (PUBLIC/PUBLIC_API, Home Assistant, web views), the Mosaic project must
    /// generate .pub (and should generate .pux V3 UTF-8 and .exp and send them to the PLC). The project comes from
    /// "mosaicProject" (a missing .PLC is TK0100) or from the folder above "ioConfig" (silently skipped without a .PLC).
    /// </summary>
    private static IEnumerable<Diagnostic> CheckMosaicSettings(TaktProject project, Compilation compilation)
    {
        var at = new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0);
        string? plc;
        if (project.MosaicProject is { } given)
        {
            var path = Path.GetFullPath(Path.Combine(project.Directory, given));
            plc = MosaicSettings.FindPlc(path);
            if (plc is null)
            {
                return [ProjectError.Create(at, $"Mosaic project '{given}' (mosaicProject): no single .PLC file found")];
            }
        }
        else if (project.IoConfig is { } io)
        {
            var path = Path.GetFullPath(Path.Combine(project.Directory, io));
            var ioFolder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
            var folder = ioFolder is null ? null : Path.GetDirectoryName(ioFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            plc = folder is null ? null : MosaicSettings.FindPlc(folder);
            if (plc is null) return [];
        }
        else
        {
            return [];
        }

        var publishes = project.WebViews.Count > 0 || Takt.Compiler.Exports.PublicExports.Compute(compilation).Cells.Count > 0;
        if (!publishes) return [];

        MosaicSettings settings;
        try
        {
            settings = MosaicSettings.Read(plc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [ProjectError.Create(at, $"Mosaic project file '{plc}' cannot be read: {ex.Message}")];
        }

        return settings.Problems().Select(p => MosaicSettingWarning.Create(at, p));
    }
}
