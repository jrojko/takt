using System.Reflection;
using System.Text;
using System.Text.Json;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.Iec;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Cli;

/// <summary>
/// takt – command line interface of the Takt compiler.
/// Exit codes: 0 success, 1 compilation errors, 2 invalid usage.
/// </summary>
public static class Program
{
    private const string Usage = """
        Usage:
          takt check    <input>               syntax + semantic check
          takt build    <input> [-o dir]      generate xPRO (<dir>/<name>.mos, default <project>/out)
          takt mosaic-frontend <file.taktproj>  compile Takt sources inside a Mosaic beforeCompile hook
          takt mosaic-verify <file.taktproj> [--map file.map] [-o dir]
                                              after the Mosaic compile: verify the layout and the export catalog against the
                                              map, write the addresses into the catalog, the web templates and entities.json
          takt dump-ir  <input>               print the intermediate representation
          takt io       <project|IOConfigurator folder>   list the I/O symbols of the IOConfigurator
          takt dump-ast <file.takt> [--no-spans]
          takt editor-inactive                read editor text as JSON from stdin and return inactive ranges
          takt editor-members                 read editor text as JSON from stdin and return IntelliSense data
          takt editor-projects                read a source path and candidate projects as JSON and return its owners
          takt builtin-members                print the catalog of built-in members as JSON
          takt --version

        <input> is a project file (*.taktproj) or one or more *.takt files forming one program,
        optionally with  --lib x.mlb  --symbols s.json  --target F2|K|L  --name N  --define SYMBOL
        With a project file, --target replaces "target". --lib, --symbols and --define extend the corresponding lists.
        Diagnostics are printed as  file(line,col): error TKnnnn: message
        Use --absolute-diagnostics with check, build or dump-ir to print absolute diagnostic paths.
        Use --dependency-graph FILE with check or build to write a versioned dependency analysis.
        Use --optimization-report FILE with build to write what the optional passes did (JSON) and print a summary.
        """;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.Out.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        return args[0] switch
        {
            "check" => Check(args[1..]),
            "build" => Build(args[1..]),
            "mosaic-frontend" => MosaicFrontend(args[1..]),
            "mosaic-verify" => MosaicVerify.Run(args[1..]),
            "dump-ir" => DumpIr(args[1..]),
            "io" => Io(args[1..]),
            "dump-ast" => DumpAst(args[1..]),
            "editor-inactive" => args.Length == 1 ? EditorInactive() : Fail("editor-inactive: expected JSON on stdin"),
            "editor-members" => args.Length == 1 ? EditorMemberQuery() : Fail("editor-members: expected JSON on stdin"),
            "editor-projects" => args.Length == 1 ? EditorProjectQuery() : Fail("editor-projects: expected JSON on stdin"),
            "builtin-members" => args.Length == 1 ? BuiltinCatalog() : Fail("builtin-members: no arguments expected"),
            "--version" => Version(),
            _ => Fail($"unknown command '{args[0]}'"),
        };
    }

    private sealed record EditorInput(string? FilePath, string Text, string[] Projects, int? Offset = null,
        string? Mode = null, EditorMembers.Overlay[]? Overlays = null);

    private sealed record EditorProjectInput(string FilePath, string[] Projects);

    private static int EditorProjectQuery()
    {
        try
        {
            if (Console.InputEncoding.CodePage != Encoding.UTF8.CodePage) Console.InputEncoding = Encoding.UTF8;
            var input = JsonSerializer.Deserialize<EditorProjectInput>(Console.In.ReadToEnd(), JsonSerializerOptions.Web);
            if (input?.FilePath is not { Length: > 0 } file || input.Projects is null)
                return Fail("editor-projects: expected filePath and projects");
            Console.WriteLine(JsonSerializer.Serialize(MatchingEditorProjects(file, input.Projects)
                .Select(project => project.ProjectFile), JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return Fail($"editor-projects: {ex.Message}");
        }
    }

    private static int EditorInactive()
    {
        var json = JsonSerializerOptions.Web;
        try
        {
            if (Console.InputEncoding.CodePage != Encoding.UTF8.CodePage)
                Console.InputEncoding = Encoding.UTF8;
            var input = JsonSerializer.Deserialize<EditorInput>(Console.In.ReadToEnd(), json);
            if (input is null || input.Text is null || input.Projects is null)
                return Fail("editor-inactive: expected text and projects");

            if (!FindEditorProject(input, out var project))
            {
                Console.WriteLine("[]");
                return 0;
            }

            var options = project is null ? new CompilationOptions() : new CompilationOptions(project.Target) { Defines = project.Defines };
            var source = new SourceText(input.FilePath ?? "<editor>", input.Text);
            Console.WriteLine(JsonSerializer.Serialize(SyntaxParser.GetInactiveRanges(source, options.GetPreprocessorDefines()), json));
            return 0;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return Fail($"editor-inactive: {ex.Message}");
        }
    }

    /// <summary>The saved project which includes the edited file; false when several do.</summary>
    private static bool FindEditorProject(EditorInput input, out TaktProject? project)
    {
        var matches = input.FilePath is { } file ? MatchingEditorProjects(file, input.Projects).Take(2).ToArray() : [];
        project = matches.Length == 1 ? matches[0] : null;
        return matches.Length <= 1;
    }

    private static IEnumerable<TaktProject> MatchingEditorProjects(string filePath, IEnumerable<string> projects)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var source = Path.GetFullPath(filePath);
        var visited = new HashSet<string>(comparer);
        foreach (var path in projects)
        {
            TaktProject candidate;
            try
            {
                var projectFile = Path.GetFullPath(path);
                if (!visited.Add(projectFile)) continue;
                candidate = TaktProject.Load(projectFile);
                if (!candidate.ResolveSources().Any(file => string.Equals(file, source, comparison))) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
            {
                continue;
            }

            yield return candidate;
        }
    }

    private static int EditorMemberQuery()
    {
        var json = JsonSerializerOptions.Web;
        try
        {
            if (Console.InputEncoding.CodePage != Encoding.UTF8.CodePage)
                Console.InputEncoding = Encoding.UTF8;
            var input = JsonSerializer.Deserialize<EditorInput>(Console.In.ReadToEnd(), json);
            if (input is null || input.Text is null || input.Projects is null)
                return Fail("editor-members: expected text and projects");

            var result = FindEditorProject(input, out var project)
                ? EditorMembers.Analyze(input.FilePath, input.Text, project, input.Offset, input.Mode, input.Overlays)
                : new EditorMembers.Result(false, null, [], []);
            Console.WriteLine(JsonSerializer.Serialize(result, json));
            return 0;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return Fail($"editor-members: {ex.Message}");
        }
    }

    private static int BuiltinCatalog()
    {
        Console.WriteLine(JsonSerializer.Serialize(EditorMembers.Catalog(), new JsonSerializerOptions(JsonSerializerOptions.Web) { WriteIndented = true }));
        return 0;
    }

    private sealed record Input(Compilation? Compilation, IReadOnlyList<Diagnostic> Diagnostics, string Name, string OutputDir, string SourceRoot,
        TaktProject? Project = null)
    {
        /// <summary>Library files the program is built against (part of the build number, O-06).</summary>
        public IReadOnlyList<string> LibraryFiles { get; init; } = [];
        public string? DiagnosticRoot { get; init; }
        public string? DependencyFile { get; init; }
        public string? OptimizationReportFile { get; init; }
        public IReadOnlyList<string> InputFiles { get; init; } = [];
    }

    /// <summary>Parses the common input arguments and runs syntax + semantic analysis.</summary>
    private static Input? Analyze(string command, string[] args, out int usageError, string? mosaicProject = null)
    {
        usageError = 0;
        var files = new List<string>();
        var libs = new List<string>();
        var symbols = new List<string>();
        var defines = new List<string>();
        var target = TargetPlatform.F2;
        var targetGiven = false;
        var absoluteDiagnostics = false;
        string? output = null;
        string? name = null;
        string? dependencyFile = null;
        string? optimizationReport = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--lib" when i + 1 < args.Length: libs.Add(args[++i]); break;
                case "--symbols" when i + 1 < args.Length: symbols.Add(args[++i]); break;
                case "--define" when i + 1 < args.Length:
                    var symbol = args[++i];
                    if (!SyntaxParser.IsUserDefine(symbol))
                    {
                        usageError = Fail($"{command}: invalid or reserved symbol '{symbol}' for --define");
                        return null;
                    }
                    defines.Add(symbol);
                    break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                case "-o" or "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--absolute-diagnostics": absoluteDiagnostics = true; break;
                case "--dependency-graph" when (command is "check" or "build") && i + 1 < args.Length:
                    dependencyFile = args[++i];
                    break;
                case "--optimization-report" when command == "build" && i + 1 < args.Length:
                    optimizationReport = args[++i];
                    break;
                case "--target" when i + 1 < args.Length:
                    if (!Enum.TryParse(args[++i], ignoreCase: true, out target))
                    {
                        usageError = Fail($"{command}: unknown target '{args[i]}'");
                        return null;
                    }

                    targetGiven = true;
                    break;
                case var a when a.StartsWith('-'):
                    usageError = Fail($"{command}: unknown option '{a}'");
                    return null;
                default: files.Add(args[i]); break;
            }
        }

        if (files.Count == 0)
        {
            usageError = Fail($"{command}: no input files");
            return null;
        }

        var projects = files.Count(f => f.EndsWith(".taktproj", StringComparison.OrdinalIgnoreCase));
        if (projects > 0 && files.Count > 1)
        {
            usageError = Fail($"{command}: a project file cannot be combined with other input files");
            return null;
        }

        var diagnosticRoot = absoluteDiagnostics ? Directory.GetCurrentDirectory() : null;
        if (projects == 1)
        {
            TaktProject project;
            try
            {
                var projectFile = absoluteDiagnostics ? Path.GetFullPath(files[0]) : files[0];
                project = TaktProject.Load(projectFile).WithCommandLine(targetGiven ? target : null,
                    libs.Select(Path.GetFullPath), symbols.Select(Path.GetFullPath), defines);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                return new Input(null, [ProjectLoader.ProjectError.Create(new SourceSpan(files[0], 1, 1, 1, 1, 0, 0), ex.Message)], "", "", "")
                { DiagnosticRoot = diagnosticRoot, DependencyFile = dependencyFile, InputFiles = [Path.GetFullPath(files[0])] };
            }

            var (compilation, diagnostics) = ProjectLoader.Check(project, mosaicProject);
            return new Input(compilation, diagnostics, name ?? project.Name,
                output ?? Path.Combine(project.Directory, project.Output), project.Directory, project)
            {
                LibraryFiles = [.. project.Libraries.Select(l => ProjectLoader.ResolveLibrary(project, l)).OfType<string>()],
                DiagnosticRoot = absoluteDiagnostics ? project.Directory : null,
                DependencyFile = dependencyFile,
                OptimizationReportFile = optimizationReport ?? ((command is "build" or "mosaic-frontend") &&
                    project.OptimizationReport is { } path ? Path.Combine(project.Directory, path) : null),
                InputFiles = [Path.GetFullPath(project.ProjectFile)],
            };
        }

        var catalogs = new List<IecCatalog>();
        try
        {
            catalogs.AddRange(libs.Select(MlbReader.ReadFile));
            catalogs.AddRange(symbols.Select(SymbolCatalogFile.ReadFile));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            return new Input(null, [ProjectLoader.ProjectError.Create(new SourceSpan(files[0], 1, 1, 1, 1, 0, 0), ex.Message)], "", "", "")
            { DiagnosticRoot = diagnosticRoot, DependencyFile = dependencyFile, InputFiles = [.. files.Select(Path.GetFullPath)] };
        }

        var sources = new List<SourceText>();
        var read = new List<Diagnostic>();
        foreach (var f in files)
        {
            try
            {
                sources.Add(SourceText.FromFile(f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                read.Add(SyntaxErrors.CannotReadFile.Create(new SourceSpan(f, 1, 1, 1, 1, 0, 0), ex.Message));
            }
        }

        var defaultName = name ?? Path.GetFileNameWithoutExtension(files[0]);
        var dir = Path.GetDirectoryName(Path.GetFullPath(files[0]))!;
        if (read.Count > 0)
        {
            return new Input(null, read, defaultName, "", dir)
                { DiagnosticRoot = diagnosticRoot, DependencyFile = dependencyFile, InputFiles = [.. files.Select(Path.GetFullPath)] };
        }

        var (c, d) = Compilation.FromSources(sources, IecCatalog.Merge(catalogs), new CompilationOptions(target) { Defines = defines });
        return new Input(c, d, defaultName, output ?? Path.Combine(dir, "out"), dir)
        {
            LibraryFiles = [.. libs.Select(Path.GetFullPath)],
            DiagnosticRoot = diagnosticRoot,
            DependencyFile = dependencyFile,
            OptimizationReportFile = optimizationReport,
            InputFiles = [.. files.Select(Path.GetFullPath)],
        };
    }

    private static int Check(string[] args)
    {
        var input = Analyze("check", args, out var usage);
        if (input is null) return usage;
        if (!WriteDependencies(input, out var generatedDiagnostics)) return 1;
        var errors = Report(input.Diagnostics.Concat(generatedDiagnostics), input.DiagnosticRoot);
        if (errors == 0 && input.Compilation is { } compilation) ReportTasks(compilation);
        Console.Error.WriteLine(errors == 0 ? "check: OK" : $"check: {errors} error(s)");
        return errors == 0 ? 0 : 1;
    }

    private static int Build(string[] args)
    {
        var input = Analyze("build", args, out var usage);
        if (input is null) return usage;
        return WriteDependencies(input, out _) ? Build(input) : 1;
    }

    private static void ReportTasks(Compilation compilation)
    {
        foreach (var task in compilation.ProcessMethods.Where(entry => entry.IsTask))
            Console.Error.WriteLine($"task {task.Method.Name}: P{task.Process} ({task.ActivationBit})");
    }

    private static bool WriteDependencies(Input input, out IReadOnlyList<Diagnostic> generatedDiagnostics)
    {
        generatedDiagnostics = [];
        if (input.DependencyFile is null) return true;

        var graph = input.Compilation?.Dependencies;
        if (input.Compilation is { HasErrors: false } compilation && graph is not null &&
            LoadWebViews(input, out var views, reportErrors: false) &&
            LoadIecSources(input, out var iecSources, reportErrors: false))
        {
            graph = IrLowering.CompleteDependencies(compilation, input.Name, views, input.Project?.IecPrograms ?? [],
                iecSources.Select(source => source.Text).ToArray());
            var semantic = input.Diagnostics.ToHashSet();
            generatedDiagnostics = graph.Diagnostics.Select(d => d.Diagnostic).Where(d => !semantic.Contains(d)).Distinct().ToArray();
        }

        try
        {
            var project = input.Project;
            var configurationFiles = input.LibraryFiles.Concat(project is null ? [] :
                project.IecSources.Concat(project.Symbols).Concat(project.WebViews).Select(file => Path.GetFullPath(file, project.Directory)));
            if (project is not null && input.Compilation is not null)
                configurationFiles = configurationFiles.Concat(project.ResolveContracts());
            if (project is not null && ProjectLoader.FindIecProcessConfiguration(project) is { } mosaicConfiguration)
                configurationFiles = configurationFiles.Append(mosaicConfiguration);
            DependencyExport.Write(input.DependencyFile, input.InputFiles, configurationFiles, input.Compilation, graph,
                project?.Directory ?? Directory.GetCurrentDirectory());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"Cannot write dependency graph: {ex.Message}");
            return false;
        }
    }

    private static int MosaicFrontend(string[] args)
    {
        var response = Environment.GetEnvironmentVariable("MOSAIC_HOOK_RESULT");
        if (response is null || !Path.IsPathFullyQualified(response) ||
            args.Length != 1 || !args[0].EndsWith(".taktproj", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("mosaic-frontend: expected one .taktproj file and MOSAIC_HOOK_RESULT from TaktAutomation");
        }

        var (projectDir, projectName) = MosaicHookProject();
        var mosaicProject = projectDir is not null && projectName is not null
            ? Path.Combine(projectDir, Path.ChangeExtension(projectName, ".PLC"))
            : projectDir;
        var input = Analyze("mosaic-frontend", [args[0], "--absolute-diagnostics"], out var usage, mosaicProject);
        if (input is null) return usage;
        if (input.Compilation is null || input.Diagnostics.Any(d => d.IsError)) return Build(input);
        // runtime sources which the compiler adds itself are part of the xPRO, but no files of the Mosaic project
        var sources = input.Compilation.SourceTexts.Keys.Where(source => !input.Compilation.IsBuiltInSource(source)).ToList();
        if (sources.Count == 0 || sources.Any(source => !source.EndsWith(".takt", StringComparison.OrdinalIgnoreCase)))
        {
            var projectFile = input.Project!.ProjectFile;
            Report([ProjectLoader.ProjectError.Create(new SourceSpan(projectFile, 1, 1, 1, 1, 0, 0),
                "the native Mosaic frontend requires .takt sources")]);
            return 1;
        }

        var paths = sources.Select(source => Path.GetFullPath(source, input.SourceRoot)).Order(StringComparer.Ordinal).ToList();
        var frontend = new Frontend(Path.ChangeExtension(response, ".xpro"), projectDir, projectName, paths);
        var exitCode = Build(input, frontend);
        if (exitCode != 0) return exitCode;
        // block 5 (D-092): with an export catalog or constant offsets TaktAutomation runs "mosaic-verify" after the compile; a failure
        // makes the build fail, so it is not deployed
        var hasCatalog = File.Exists(ExportVerification.CatalogPath(input.OutputDir, input.Name));
        var verify = hasCatalog ||
            (input.Project!.ConstantOffsets && File.Exists(ExportVerification.LayoutPath(input.OutputDir, input.Name)));
        File.WriteAllText(response, verify
            ? JsonSerializer.Serialize(new { schemaVersion = 1, sources = paths, generated = frontend.Generated, afterBuild = new[] { "mosaic-verify", args[0], hasCatalog ? "--require-catalog" : "--require-layout" } })
            : JsonSerializer.Serialize(new { schemaVersion = 1, sources = paths, generated = frontend.Generated }));
        return 0;
    }

    /// <summary>The Mosaic project which is being compiled, from the request of the hook; nulls without one.</summary>
    private static (string? Directory, string? Name) MosaicHookProject()
    {
        var request = Environment.GetEnvironmentVariable("MOSAIC_HOOK_REQUEST");
        if (request is null || !File.Exists(request)) return (null, null);
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(request));
            string? Text(string property) => json.RootElement.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
            return (Text("projectDir"), Text("projectName"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    /// <summary>A build inside the Mosaic compilation: the xPRO goes to the hook's result, other files into the project.</summary>
    private sealed record Frontend(string XproPath, string? ProjectDir, string? ProjectName, IReadOnlyList<string> Sources)
    {
        /// <summary>Files of the Mosaic project whose content this build changed; Mosaic has to reload them.</summary>
        public List<string> Generated { get; } = [];
    }

    private static int Build(Input input, Frontend? frontend = null)
    {
        if (Report(input.Diagnostics, input.DiagnosticRoot) > 0 || input.Compilation is null)
        {
            Console.Error.WriteLine("build: failed (no xPRO generated)");
            return 1;
        }

        if (!LoadIecSources(input, out var iecSources))
        {
            Console.Error.WriteLine("build: failed (no xPRO generated)");
            return 1;
        }

        if (!LoadWebViews(input, out var webViews)) return 1;

        // With Home Assistant metadata or web views the program publishes its build number (D-039): generate with 0, hash
        // the result, generate again with that number. entities.json and <view>.web.json carry the same number as revision.
        var exports = PublicExports.Compute(input.Compilation);
        var withHa = exports.Entities.Count > 0;
        // D-089: an export carries the build number too (catalog identity, start of the change markers)
        var contractCatalog = ContractCatalog.Create(input.Compilation);
        var withRevision = withHa || webViews.Count > 0 || !input.Compilation.DeviceExports.IsEmpty || contractCatalog is not null;
        var options = new XProOptions(input.SourceRoot, $"takt {typeof(Program).Assembly.GetName().Version}", input.Project?.IecPrograms,
            withRevision ? 0u : null, webViews) { IecSourceTexts = [.. iecSources.Select(s => s.Text)], ConstantOffsets = input.Project?.ConstantOffsets ?? false };
        var result = XProBackend.Build(input.Compilation, input.Name, options);
        if (Report(result.Diagnostics, input.DiagnosticRoot) > 0 || !result.Success)
        {
            Console.Error.WriteLine("build: failed (no xPRO generated)");
            return 1;
        }

        uint? revision = null;
        if (withRevision)
        {
            var buildIdentity = Generated(result, iecSources.Select(s => s.Text)).Concat(LibraryIdentity(input.LibraryFiles));
            if (contractCatalog is not null) buildIdentity = buildIdentity.Append(JsonSerializer.Serialize(contractCatalog));
            revision = HaCatalog.BuildNumber(buildIdentity);
            result = XProBackend.Build(input.Compilation, input.Name, options with { Revision = revision });
            if (Report(result.Diagnostics, input.DiagnosticRoot) > 0 || !result.Success)
            {
                Console.Error.WriteLine("build: failed (no xPRO generated)");
                return 1;
            }
        }

        if (frontend is not null)
        {
            try
            {
                var stSources = input.Project!.IecSources.Select(f => Path.GetFullPath(f, input.Project.Directory)).ToList();
                frontend.Generated.AddRange(MosaicProjectFiles.Write(result, input.Name, input.OutputDir, frontend.ProjectDir,
                    frontend.ProjectName, stSources, frontend.Sources));
                File.WriteAllText(frontend.XproPath, result.Text!, MlbReader.FileEncoding);
                WriteLayout(input, result);
                WriteDescriptions(input, result, exports, revision, withHa, contractCatalog);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Report([ProjectLoader.ProjectError.Create(new SourceSpan(input.Project!.ProjectFile, 1, 1, 1, 1, 0, 0), ex.Message)]);
                return 1;
            }
            if (!WriteOptimizationReport(input, result)) return 1;
            ReportTasks(input.Compilation);
            return 0;
        }

        // Flattening IEC sources must never replace another source or an output of this build.
        if (input.Project is { } project && iecSources.Count != 0)
        {
            var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Reserve(string name) => owners[name] = $"generated '{name}'";
            if (result.PublicSt is not null) Reserve(input.Name + ".public.st");
            if (result.Declarations is not null) Reserve(input.Name + ".decl.mos");
            if (result.IecAdapters is not null) Reserve(input.Name + ".iec.st");
            foreach (var suffix in new[] { ".mos", ".files", ".layout.json", ".export.json", ".export.txt" }) Reserve(input.Name + suffix);
            Reserve(HaExport.FileName);
            foreach (var view in result.Module!.WebViews) Reserve(view.Spec.Name + ".web.json");
            foreach (var (source, original) in iecSources.Zip(project.IecSources))
            {
                if (owners.TryAdd(source.Name, original)) continue;
                Report([ProjectLoader.ProjectError.Create(new SourceSpan(project.ProjectFile, 1, 1, 1, 1, 0, 0),
                    $"output name collision: '{original}' (iecSources) and {owners[source.Name]} both write '{source.Name}'")], input.DiagnosticRoot);
                return 1;
            }
        }

        Directory.CreateDirectory(input.OutputDir);
        // Order of inclusion in the Mosaic project (.mak): PUBLIC mirror (ST), declarations, ST adapters, ST sources of
        // the project, generated xPRO. The assembler resolves no forward references across files (D-033, D-034).
        var files = new List<string>();
        void Write(string name, string text)
        {
            File.WriteAllText(Path.Combine(input.OutputDir, name), text, MlbReader.FileEncoding);
            files.Add(name);
        }

        if (result.PublicSt is not null) Write(input.Name + ".public.st", result.PublicSt);
        WriteLayout(input, result);
        if (result.Declarations is not null) Write(input.Name + ".decl.mos", result.Declarations);
        if (result.IecAdapters is not null) Write(input.Name + ".iec.st", result.IecAdapters);
        foreach (var (name, text) in iecSources) Write(name, text);
        // Mosaic reads sources in the ANSI code page; generated code is ASCII apart from comments.
        Write(input.Name + ".mos", result.Text!);
        File.WriteAllLines(Path.Combine(input.OutputDir, input.Name + ".files"), files);

        var written = files.Select(f => Path.Combine(input.OutputDir, f)).ToList();
        written.AddRange(WriteDescriptions(input, result, exports, revision, withHa, contractCatalog));
        if (!WriteOptimizationReport(input, result)) return 1;
        if (input.OptimizationReportFile is { } reportFile) written.Add(reportFile);

        ReportTasks(input.Compilation);
        Console.Error.WriteLine($"build: OK -> {string.Join(", ", written)}");
        return 0;
    }

    private static bool WriteOptimizationReport(Input input, XProBackend.Result result)
    {
        if (input.OptimizationReportFile is not { } reportFile || result.Optimization is not { } optimization)
            return true;
        try
        {
            OptimizationReportFile.Write(reportFile, input.Name, input.Compilation!.Options.Target, optimization);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"Cannot write optimization report: {ex.Message}");
            return false;
        }
        Console.Error.WriteLine(optimization.ToText());
        return true;
    }

    /// <summary>Not a Mosaic source: the layout manifest for the gate after the Mosaic compile (D-075, <c>mosaic-verify</c>).</summary>
    private static void WriteLayout(Input input, XProBackend.Result result)
    {
        var layoutPath = ExportVerification.LayoutPath(input.OutputDir, input.Name);
        if (result.Layout is not null)
        {
            Directory.CreateDirectory(input.OutputDir);
            File.WriteAllText(layoutPath, result.Layout, new UTF8Encoding(false));
        }
        else if (File.Exists(layoutPath)) File.Delete(layoutPath);
    }

    /// <summary>
    /// Block 5 (D-092): the export catalog without addresses and the export report. The web files and a version 2 entities.json of
    /// an earlier build are removed: they belong to another revision and only <c>mosaic-verify</c> writes them again, with addresses.
    /// </summary>
    private static List<string> WriteExport(Input input, XProBackend.Result result, uint? revision, ContractCatalog? contracts, string? symbolic)
    {
        var written = new List<string>();
        var catalogPath = ExportVerification.CatalogPath(input.OutputDir, input.Name);
        var reportPath = Path.ChangeExtension(catalogPath, ".txt");
        ExportVerification.RemoveWeb(input.OutputDir);
        // A build into another folder (-o) does not touch the files Mosaic sends to the PLC.
        if (input.Project is { } project && Path.GetFullPath(Path.Combine(project.Directory, project.Output)) == Path.GetFullPath(input.OutputDir))
        {
            if (project.ExportWebDirectoryPath is { } webCopy) ExportVerification.RemoveGenerated(webCopy);
            if (project.ExportHaDirectoryPath is { } haCopy) ExportVerification.RemoveHa(haCopy);
        }

        var compilation = input.Compilation!;
        var controller = new CatalogController(input.Project?.HaControllerId ?? HaCatalog.DefaultControllerId(input.Name), input.Project?.HaName ?? input.Name)
        { PlcTimeZone = input.Project?.PlcTimeZone };
        ExportVerification.RemoveHaSlice(input.OutputDir, controller.ControllerId);
        var target = compilation.Options.Target.ToString();
        if (result.Export is not { } layout || revision is not { } number || result.Layout is null)
        {
            if (File.Exists(reportPath)) File.Delete(reportPath);
            if (contracts is not null)
            {
                var logical = new ExportCatalog(ExportCatalog.SchemaName, ExportCatalog.CurrentVersion, input.Name, target, "", "", false,
                    ExportCatalog.Name(compilation.Options.Export.Strategy), controller,
                    new CatalogPlc(new CatalogSymbol(ExportCatalog.RevisionSymbol, "UDINT", 4, null),
                        new CatalogSymbol(ExportLayout.Root, "BYTE", 0, null), null),
                    [], [], [], new CatalogLayout([], []), null) { ContractCatalog = contracts };
                Directory.CreateDirectory(input.OutputDir);
                File.WriteAllText(catalogPath, logical.Write(), new UTF8Encoding(false));
                written.Add(catalogPath);
            }
            else if (File.Exists(catalogPath)) File.Delete(catalogPath);
            return written;
        }

        var catalog = ExportCatalog.Create(compilation.DeviceExports, layout, compilation.Options.Export, input.Name,
            target, number, ExportCatalog.Hash(result.Layout), controller).WithContracts(contracts);
        if (HaExport.LegacyEntities(symbolic) is { } entries) catalog = catalog with { SymbolicEntities = entries };
        File.WriteAllText(catalogPath, catalog.Write(), new UTF8Encoding(false));
        File.WriteAllText(reportPath, ExportReport.Write(catalog), new UTF8Encoding(false));
        written.Add(catalogPath);
        written.Add(reportPath);
        var selection = catalog.ContractCatalog is { } model
            ? $"{model.Instances.Sum(i => i.Entities.Count)} contract entit(ies), {catalog.Devices.Count} profile device(s)"
            : $"{catalog.Devices.Count} device(s)";
        Console.Error.WriteLine($"export: {selection}, {catalog.Segments.Count} segment(s), " +
            $"{catalog.Plc.Export.Size} B read range, {catalog.Commands?.Table.Count ?? 0} command(s), revision {catalog.Revision} " +
            $"(addresses after the Mosaic compile: takt mosaic-verify)");
        return written;
    }

    /// <summary>The files which describe the program to Home Assistant and web pages; not sources of the Mosaic project.</summary>
    private static List<string> WriteDescriptions(Input input, XProBackend.Result result, PublicExports exports, uint? revision,
        bool withHa, ContractCatalog? contracts)
    {
        // Home Assistant metadata: symbols of .pub (made by Mosaic from the same build), never addresses (D-034).
        var written = new List<string>();
        if ((revision is not null && withHa) || result.Module!.WebViews.Any() || result.Export is not null) Directory.CreateDirectory(input.OutputDir);
        var symbolic = revision is { } number && withHa
            ? HaCatalog.Write(exports.Entities, input.Project?.HaControllerId ?? HaCatalog.DefaultControllerId(input.Name),
                input.Project?.HaName ?? input.Name, HaCatalog.Revision(number))
            : null;
        written.AddRange(WriteExport(input, result, revision, contracts, symbolic));
        if (symbolic is not null)
        {
            var entities = Path.Combine(input.OutputDir, HaExport.FileName);
            File.WriteAllText(entities, symbolic, new UTF8Encoding(false));
            written.Add(entities);
        }

        // Web views (D-041): fields, bits and command codes for the page; symbols of .pub, never addresses.
        foreach (var view in result.Module!.WebViews)
        {
            var path = Path.Combine(input.OutputDir, view.Spec.Name + ".web.json");
            File.WriteAllText(path, view.Write(HaCatalog.Revision(revision!.Value)), new UTF8Encoding(false));
            written.Add(path);
        }

        return written;
    }

    /// <summary>Reads the web view descriptions of the project (<c>"webViews"</c>, D-041).</summary>
    // MosaicL requires CRLF with a final line break in the ST files passed to the backend.
    private static bool LoadIecSources(Input input, out List<(string Name, string Text)> sources, bool reportErrors = true)
    {
        sources = [];
        foreach (var file in input.Project?.IecSources ?? [])
        {
            var path = Path.GetFullPath(file, input.Project!.Directory);
            try
            {
                var text = File.ReadAllText(path, MlbReader.FileEncoding).ReplaceLineEndings("\r\n");
                if (!text.EndsWith("\r\n", StringComparison.Ordinal)) text += "\r\n";
                sources.Add((Path.GetFileName(path), text));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (reportErrors)
                    Report([ProjectLoader.ProjectError.Create(new SourceSpan(input.Project.ProjectFile, 1, 1, 1, 1, 0, 0),
                        $"ST source file '{file}' (iecSources) cannot be read: {ex.Message}")], input.DiagnosticRoot);
                return false;
            }
        }
        return true;
    }

    private static bool LoadWebViews(Input input, out List<WebViewSpec> views, bool reportErrors = true)
    {
        views = [];
        foreach (var file in input.Project?.WebViews ?? [])
        {
            var path = Path.GetFullPath(Path.Combine(input.Project!.Directory, file));
            try
            {
                views.Add(WebViewSpec.Load(path));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (reportErrors)
                    Report([ProjectLoader.ProjectError.Create(new SourceSpan(path, 1, 1, 1, 1, 0, 0), ex.Message)]);
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Libraries the Mosaic project links (O-06): file name and SHA-256 of the content, so another build of a library changes
    /// the build number. Linker settings of the Mosaic project are not known to Takt and stay outside.
    /// </summary>
    private static IEnumerable<string> LibraryIdentity(IEnumerable<string> files) =>
        files.Select(f => (Name: Path.GetFileName(f), Hash: Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .Select(l => $"library {l.Name} {l.Hash}");

    /// <summary>Generated sources in inclusion order (the input of the build number, D-039).</summary>
    private static IEnumerable<string> Generated(XProBackend.Result result, IEnumerable<string> iecSources)
    {
        if (result.PublicSt is not null) yield return result.PublicSt;
        if (result.Declarations is not null) yield return result.Declarations;
        if (result.IecAdapters is not null) yield return result.IecAdapters;
        foreach (var text in iecSources) yield return text;
        yield return result.Text!;
    }

    /// <summary>Lists the I/O symbols read from the IOConfigurator (config.xml + descriptors), D-037.</summary>
    private static int Io(string[] args)
    {
        if (args.Length != 1) return Fail("io: expected a project file or an IOConfigurator folder");
        var target = args[0];
        if (target.EndsWith(".taktproj", StringComparison.OrdinalIgnoreCase))
        {
            var project = TaktProject.Load(target);
            if (project.IoConfig is null) return Fail($"io: {target} has no \"ioConfig\"");
            target = Path.GetFullPath(Path.Combine(project.Directory, project.IoConfig));
        }

        var io = IoConfiguratorReader.Read(target);
        foreach (var s in io.Symbols.OrderBy(s => s.Alias, StringComparer.OrdinalIgnoreCase))
        {
            var flags = (s.Public ? " PUBLIC" : "") + (s.PublicApi ? " PUBLIC_API" : "");
            Console.Out.WriteLine($"IO.{s.Alias,-24} {s.Type,-24} {(s.Access == IecAccess.ReadOnly ? "in " : "out")} {s.Path}{flags}  ({s.Device})");
        }

        foreach (var e in io.Errors) Console.Error.WriteLine($"error: {e}");
        Console.Error.WriteLine($"io: {io.Symbols.Count} symbol(s), {io.Errors.Count} error(s) from {io.Source}");
        return io.Errors.Count == 0 ? 0 : 1;
    }

    private static int DumpIr(string[] args)
    {
        var input = Analyze("dump-ir", args, out var usage);
        if (input is null) return usage;
        if (Report(input.Diagnostics, input.DiagnosticRoot) > 0 || input.Compilation is null) return 1;
        if (!LoadWebViews(input, out var webViews)) return 1;
        var (module, diagnostics) = IrLowering.Lower(input.Compilation, input.Name, webViews);
        if (Report(diagnostics, input.DiagnosticRoot) > 0 || module is null) return 1;
        Console.Out.Write(IrPrinter.Print(module));
        return 0;
    }

    private static int DumpAst(string[] args)
    {
        var files = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var withSpans = !args.Contains("--no-spans");
        if (files.Count != 1)
        {
            return Fail("dump-ast: expected exactly one file");
        }

        var result = SyntaxParser.ParseFile(files[0]);
        if (Report(result.Diagnostics) > 0 || result.Root is null)
        {
            return 1;
        }

        Console.Out.Write(AstPrinter.Print(result.Root, withSpans));
        return 0;
    }

    private static int Report(IEnumerable<Diagnostic> diagnostics, string? diagnosticRoot = null)
    {
        var errors = 0;
        foreach (var d in diagnostics)
        {
            var diagnostic = d;
            if (diagnosticRoot is not null && !string.IsNullOrEmpty(d.Span.FilePath))
            {
                diagnostic = d with { Span = d.Span with { FilePath = Path.GetFullPath(d.Span.FilePath, diagnosticRoot) } };
            }
            Console.Error.WriteLine(diagnostic.ToString());
            if (d.IsError)
            {
                errors++;
            }
        }

        return errors;
    }

    private static int Version()
    {
        var assembly = typeof(Program).Assembly;
        var version = assembly.GetName().Version;
        var identity = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Console.Out.WriteLine($"takt {version} (Takt language 0.3-draft)" + (identity is null ? "" : $" build {identity}"));
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"takt: {message}");
        Console.Error.WriteLine(Usage);
        return 2;
    }
}
