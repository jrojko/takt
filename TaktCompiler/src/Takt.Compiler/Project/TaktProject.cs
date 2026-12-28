using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Takt.Syntax;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.Project;

/// <summary>
/// Minimal project file <c>*.taktproj</c> (JSON, design decision D-015):
/// <code>
/// {
///   "name": "House",
///   "target": "F2",                        // F2 (Foxtrot 2, CP-2000) | K (CP-1000) | L (CP-1001)
///   "sources": ["src/**/*.takt"],          // files or patterns (*, **), relative to the project file
///   "libraries": ["StdLib_V23_20261021.mlb"],
///   "libraryPaths": ["LocalLib"],          // optional extra search directories
///   "contracts": ["contracts", "water-tank.contract.json"],
///   "symbols": ["house.symbols.json"],     // interim I/O + IEC globals catalog
///   "defines": ["SIMULATION"],            // preprocessor symbols initially enabled in each file
///   "realComparisons": "ieee",             // ieee (default) | platform: > and >= of reals with NaN (D-062)
///   "output": "out",
///   "iecSources": ["user.st"],             // ST code of the Mosaic project using exported Takt types
///   "iecPrograms": ["prgUser"],            // ST programs called after program.Takt() in the cyclic process
///   "ioConfig": "../House/IOConfigurator",  // I/O symbols from the IOConfigurator (config.xml), D-037
///   "web": "web",                          // Web Designer project (site.json): mosaic-verify packs it into webDirectory, D-111
///   "webShared": "../widgets",             // optional: folder of the shared widget libraries (default web/shared)
///   "webViews": ["web/floor1.webview.json"], // web pages: packed states + command channel, D-041
///   "mosaicProject": "../House",          // Mosaic project folder (or its .PLC): settings check, D-058
///   "homeAssistant": {                     // optional: entities.json header (default: project name)
///     "controllerId": "house", "name": "House" },
///   "export": {                            // shared web / Home Assistant export of [Device] types (D-089)
///     "strategy": "split",                 // full (default) | split: storage of device types without Strategy
///     "segments": [ { "name": "fast", "period": 100 }, { "name": "slow", "period": 1000 } ],
///     "webDirectory": "SendRoot/WWW",      // optional: mosaic-verify copies the generated web files here (Mosaic sends them to the PLC)
///     "webBindings": "full",               // optional: TKBIND.JS indented and whole for debugging; default "compact"
///     "haDirectory": "SendRoot/TAKT" }     // optional: ... and entities.json (+ the .pub) for Home Assistant, read from //TAKT by TaktHA
/// }
/// </code>
/// It deliberately contains nothing that can be read reliably from the Mosaic configuration
/// (CPU type details, memory sizes, I/O hardware).
/// </summary>
public sealed record TaktProject
{
    public required string ProjectFile { get; init; }

    public string Directory => Path.GetDirectoryName(Path.GetFullPath(ProjectFile))!;

    public required string Name { get; init; }

    public TargetPlatform Target { get; init; } = TargetPlatform.F2;

    public IReadOnlyList<string> Sources { get; init; } = [];

    public IReadOnlyList<string> Libraries { get; init; } = [];

    public IReadOnlyList<string> LibraryPaths { get; init; } = [];

    public IReadOnlyList<string> Symbols { get; init; } = [];

    public IReadOnlyList<string> Contracts { get; init; } = [];

    public IReadOnlyList<string> Defines { get; init; } = [];

    public string Output { get; init; } = "out";

    /// <summary>Optional report path relative to the project file unless absolute.</summary>
    public string? OptimizationReport { get; init; }

    /// <summary>Behaviour of <c>&gt;</c> and <c>&gt;=</c> of reals with NaN (D-062).</summary>
    public RealComparisonMode RealComparisons { get; init; } = RealComparisonMode.Ieee;

    /// <summary>
    /// D-075: member offsets through <c>ref</c> are constants of the layout rule (smaller code); needs the layout check after the
    /// Mosaic compile (<c>takt mosaic-verify</c>, D-092). Default false.
    /// </summary>
    public bool ConstantOffsets { get; init; }
    public OptimizationPasses Optimizations { get; init; }

    public string? StringLiteralEncoding { get; init; }

    /// <summary>ST sources of the Mosaic project that use exported Takt types (copied next to the build output).</summary>
    public IReadOnlyList<string> IecSources { get; init; } = [];

    /// <summary>ST programs called from the cyclic process after program.Takt() (mixed projects, D-033).</summary>
    public IReadOnlyList<string> IecPrograms { get; init; } = [];

    /// <summary>IOConfigurator folder (or its config.xml) providing the I/O symbols <c>IO.&lt;alias&gt;</c> (D-037).</summary>
    public string? IoConfig { get; init; }

    /// <summary>Web view descriptions (<c>*.webview.json</c>, D-041), relative to the project file.</summary>
    public IReadOnlyList<string> WebViews { get; init; } = [];

    /// <summary>
    /// Folder of the Mosaic project (or its <c>.PLC</c> file) whose settings <c>check</c> compares with what Takt needs
    /// (D-058); null = derived from <see cref="IoConfig"/> (the folder above IOConfigurator) when that has a <c>.PLC</c>.
    /// </summary>
    public string? MosaicProject { get; init; }

    /// <summary>Home Assistant controller id (entities.json, stable entity ids); null = derived from <see cref="Name"/>.</summary>
    public string? HaControllerId { get; init; }

    /// <summary>Home Assistant device name; null = <see cref="Name"/>.</summary>
    public string? HaName { get; init; }
    public string? PlcTimeZone { get; init; }

    /// <summary>D-089: default strategy of device types and the segments of the export root.</summary>
    public ExportOptions Export { get; init; } = ExportOptions.Default;

    /// <summary>
    /// Block 6: <c>"export": { "webDirectory" }</c>, relative to the project file, or null. <c>takt mosaic-verify</c> copies the generated web
    /// files (<c>TK*.XML</c>, <c>TKBIND.JS</c>) there after a successful check, e.g. into <c>SendRoot/WWW</c> of the Mosaic project, from where
    /// Mosaic sends them to the PLC with the program. A new build or a failed check removes them there as in <c>www</c>. Not part of the
    /// compilation (the revision does not depend on it).
    /// </summary>
    public string? ExportWebDirectory { get; init; }

    /// <summary>
    /// <c>"export": { "webBindings": "compact" | "full" }</c>: form of <c>TKBIND.JS</c> written by <c>takt mosaic-verify</c>. <c>compact</c>
    /// (default) keeps only what a page reads, <c>full</c> the whole indented web slice for debugging. Not part of the compilation.
    /// </summary>
    public WebBindings ExportWebBindings { get; init; } = WebBindings.Compact;

    /// <summary>Full path of <see cref="ExportWebDirectory"/>, or null.</summary>
    public string? ExportWebDirectoryPath => ExportWebDirectory is null ? null : Path.GetFullPath(Path.Combine(Directory, ExportWebDirectory));

    /// <summary>
    /// <c>"export": { "haDirectory" }</c>, relative to the project file, or null. After a successful check <c>takt mosaic-verify</c> writes
    /// there <c>ENTITIES.JSN</c> (the version 2 <c>entities.json</c>) and, when it has version-1 entities, the <c>.pub</c> of the same
    /// compile as <c>VAR.PUB</c>. With <c>SendRoot/TAKT</c> Mosaic sends both to <c>//TAKT</c> of the PLC with the program, where the
    /// Home Assistant integration reads them (D-095). A new build or a failed check removes them there.
    /// </summary>
    public string? ExportHaDirectory { get; init; }

    /// <summary>Full path of <see cref="ExportHaDirectory"/>, or null.</summary>
    public string? ExportHaDirectoryPath => ExportHaDirectory is null ? null : Path.GetFullPath(Path.Combine(Directory, ExportHaDirectory));

    /// <summary>
    /// D-111: <c>"web"</c>, folder of the Web Designer project (<c>site.json</c>) relative to the project file, or null. With
    /// <see cref="ExportWebDirectory"/> <c>takt mosaic-verify</c> packs it there after every successful check. Not part of the compilation.
    /// </summary>
    public string? Web { get; init; }

    /// <summary>D-111: <c>"webShared"</c>, folder with the widget libraries <c>shared:&lt;name&gt;</c>; null = <c>shared</c> in <see cref="Web"/>.</summary>
    public string? WebShared { get; init; }

    public string? WebPath => Web is null ? null : Path.GetFullPath(Path.Combine(Directory, Web));

    public string? WebSharedPath => WebShared is null ? null : Path.GetFullPath(Path.Combine(Directory, WebShared));

    private sealed record SegmentModel(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("period")] int? Period);

    private sealed record ExportModel(
        [property: JsonPropertyName("strategy")] string? Strategy,
        [property: JsonPropertyName("segments")] List<SegmentModel>? Segments,
        [property: JsonPropertyName("webDirectory")] string? WebDirectory = null,
        [property: JsonPropertyName("haDirectory")] string? HaDirectory = null,
        [property: JsonPropertyName("webBindings")] string? WebBindings = null);

    private sealed record HaModel(
        [property: JsonPropertyName("controllerId")] string? ControllerId,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("plcTimeZone")] string? PlcTimeZone = null);

    private sealed record CommandsModel([property: JsonPropertyName("webMailboxes")] int WebMailboxes = 2);

    private sealed record Model(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("target")] string? Target,
        [property: JsonPropertyName("sources")] List<string>? Sources,
        [property: JsonPropertyName("libraries")] List<string>? Libraries,
        [property: JsonPropertyName("libraryPaths")] List<string>? LibraryPaths,
        [property: JsonPropertyName("symbols")] List<string>? Symbols,
        [property: JsonPropertyName("output")] string? Output,
        [property: JsonPropertyName("iecSources")] List<string>? IecSources = null,
        [property: JsonPropertyName("iecPrograms")] List<string>? IecPrograms = null,
        [property: JsonPropertyName("homeAssistant")] HaModel? HomeAssistant = null,
        [property: JsonPropertyName("ioConfig")] string? IoConfig = null,
        [property: JsonPropertyName("webViews")] List<string>? WebViews = null,
        [property: JsonPropertyName("mosaicProject")] string? MosaicProject = null,
        [property: JsonPropertyName("defines")] List<string>? Defines = null,
        [property: JsonPropertyName("realComparisons")] string? RealComparisons = null,
        [property: JsonPropertyName("constantOffsets")] bool ConstantOffsets = false,
        [property: JsonPropertyName("stringLiteralEncoding")] string? StringLiteralEncoding = null,
        [property: JsonPropertyName("export")] ExportModel? Export = null,
        [property: JsonPropertyName("commands")] CommandsModel? Commands = null,
        [property: JsonPropertyName("contracts")] List<string>? Contracts = null,
        [property: JsonPropertyName("optimizations")] List<string>? Optimizations = null,
        [property: JsonPropertyName("optimizationReport")] string? OptimizationReport = null,
        [property: JsonPropertyName("web")] string? Web = null,
        [property: JsonPropertyName("webShared")] string? WebShared = null);

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static TaktProject Load(string path)
    {
        var model = JsonSerializer.Deserialize<Model>(File.ReadAllText(path), Options)
                    ?? throw new InvalidDataException($"{path}: empty project file");

        if (model.OptimizationReport is { } report && string.IsNullOrWhiteSpace(report))
            throw new InvalidDataException("optimizationReport must be a non-empty path or null");

        var target = model.Target?.ToUpperInvariant() switch
        {
            null or "F2" or "I" => TargetPlatform.F2,
            "K" => TargetPlatform.K,
            "L" => TargetPlatform.L,
            var t => throw new InvalidDataException($"{path}: unknown target '{t}' (use F2, K or L)"),
        };

        var realComparisons = model.RealComparisons?.ToLowerInvariant() switch
        {
            null or "ieee" => RealComparisonMode.Ieee,
            "platform" => RealComparisonMode.Platform,
            var m => throw new InvalidDataException($"{path}: unknown realComparisons '{m}' (use ieee or platform)"),
        };

        if (model.StringLiteralEncoding is { } encoding && LiteralEncoding.Resolve(encoding) is null)
            throw new InvalidDataException($"{path}: unsupported stringLiteralEncoding '{encoding}' (use UTF-8 or an ASCII-compatible single-byte encoding)");

        var defines = model.Defines ?? [];
        foreach (var symbol in defines)
        {
            if (!SyntaxParser.IsUserDefine(symbol))
            {
                throw new InvalidDataException($"{path}: invalid or reserved symbol '{symbol}' in the defines list");
            }
        }

        var optimizations = OptimizationPasses.None;
        foreach (var optimization in model.Optimizations ?? [])
        {
            optimizations |= optimization?.ToUpperInvariant() switch
            {
                "O05" => OptimizationPasses.InlineScalarReturns,
                "O08" => OptimizationPasses.StaticReferences,
                "O09" => OptimizationPasses.InstanceSpecialization,
                "O02" => OptimizationPasses.ConstantPropagation,
                "O06" => OptimizationPasses.LoopUnrolling,
                "O11" => OptimizationPasses.CommonSubexpressions,
                "O07" => OptimizationPasses.Devirtualization,
                "O12" => OptimizationPasses.Peephole,
                "O15" => OptimizationPasses.SharedInitializers,
                "O16" => OptimizationPasses.SharedTimers,
                _ => throw new InvalidDataException($"{path}: unknown optimization '{optimization}' (use O02, O05, O06, O07, O08, O09, O11, O12, O15 or O16)"),
            };
        }

        return new TaktProject
        {
            ProjectFile = path,
            Name = model.Name ?? Path.GetFileNameWithoutExtension(path),
            Target = target,
            Sources = model.Sources ?? ["**/*.takt"],
            Libraries = model.Libraries ?? [],
            LibraryPaths = model.LibraryPaths ?? [],
            Symbols = model.Symbols ?? [],
            Contracts = model.Contracts ?? [],
            Defines = defines,
            RealComparisons = realComparisons,
            StringLiteralEncoding = model.StringLiteralEncoding,
            ConstantOffsets = model.ConstantOffsets,
            Optimizations = optimizations,
            Output = model.Output ?? "out",
            OptimizationReport = model.OptimizationReport,
            IecSources = model.IecSources ?? [],
            IecPrograms = model.IecPrograms ?? [],
            HaControllerId = model.HomeAssistant?.ControllerId,
            HaName = model.HomeAssistant?.Name,
            PlcTimeZone = model.HomeAssistant?.PlcTimeZone,
            IoConfig = model.IoConfig,
            WebViews = model.WebViews ?? [],
            MosaicProject = model.MosaicProject,
            Export = LoadExport(path, model.Export) with
            {
                WebMailboxes = (model.Commands?.WebMailboxes ?? 2) is >= 1 and <= CommandMailbox.MaxWeb
                    ? model.Commands?.WebMailboxes ?? 2
                    : throw new InvalidDataException($"{path}: commands.webMailboxes must be 1..{CommandMailbox.MaxWeb}"),
            },
            Web = LoadDirectory(path, "\"web\"", model.Web),
            WebShared = LoadDirectory(path, "\"webShared\"", model.WebShared),
            ExportWebDirectory = LoadDirectory(path, "\"export\": \"webDirectory\"", model.Export?.WebDirectory),
            ExportHaDirectory = LoadDirectory(path, "\"export\": \"haDirectory\"", model.Export?.HaDirectory),
            ExportWebBindings = ParseWebBindings(model.Export?.WebBindings)
                ?? throw new InvalidDataException($"{path}: \"export\": \"webBindings\" must be \"compact\" or \"full\", not '{model.Export?.WebBindings}'"),
        };
    }

    /// <summary><c>compact</c> or <c>full</c> (null = compact); null for any other value.</summary>
    public static WebBindings? ParseWebBindings(string? value) => value switch
    {
        null or "compact" => WebBindings.Compact,
        "full" => WebBindings.Full,
        _ => null,
    };

    private static string? LoadDirectory(string path, string key, string? value)
    {
        if (value is null) return null;
        if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new InvalidDataException($"{path}: {key} must be a folder path, not '{value}'");
        return value;
    }

    /// <summary>D-089: the "export" section; without it the defaults of <see cref="ExportOptions.Default"/>.</summary>
    private static ExportOptions LoadExport(string path, ExportModel? model)
    {
        if (model is null) return ExportOptions.Default;
        var strategy = model.Strategy switch
        {
            null => ExportOptions.Default.Strategy,
            "full" => ExportStrategy.Full,
            "split" => ExportStrategy.Split,
            var s => throw new InvalidDataException($"{path}: unknown export strategy '{s}' (use full or split)"),
        };
        if (model.Segments is null) return ExportOptions.Default with { Strategy = strategy };
        if (model.Segments.Count == 0) throw new InvalidDataException($"{path}: \"export\": \"segments\" must not be empty");
        var segments = ImmutableArray.CreateBuilder<ExportSegmentOptions>();
        foreach (var segment in model.Segments)
        {
            if (segment?.Name is not { } name || !ExportOptions.IsSegmentName(name))
            {
                throw new InvalidDataException(
                    $"{path}: export segment name '{segment?.Name}' must contain lowercase letters, digits and '_' and start with a letter");
            }

            if (segments.Any(s => s.Name == name)) throw new InvalidDataException($"{path}: export segment '{name}' is defined twice");
            var period = segment.Period ?? ExportOptions.DefaultPeriod;
            if (period is < 0 or > ExportOptions.MaxPeriod)
            {
                throw new InvalidDataException($"{path}: period of export segment '{name}' must be 0 .. {ExportOptions.MaxPeriod} ms, not {period}");
            }

            segments.Add(new ExportSegmentOptions(name, period));
        }

        return new ExportOptions(strategy, segments.ToImmutable());
    }

    /// <summary>
    /// The project with command line options applied: <c>--target</c> replaces <see cref="Target"/>, <c>--lib</c> and
    /// <c>--symbols</c> are added to <see cref="Libraries"/> and <see cref="Symbols"/> (paths as given, relative ones
    /// resolved against the current directory by the caller).
    /// </summary>
    public TaktProject WithCommandLine(TargetPlatform? target, IEnumerable<string> libraries, IEnumerable<string> symbols) =>
        WithCommandLine(target, libraries, symbols, []);

    public TaktProject WithCommandLine(TargetPlatform? target, IEnumerable<string> libraries, IEnumerable<string> symbols,
        IEnumerable<string> defines) => this with
    {
        Target = target ?? Target,
        Libraries = [.. Libraries, .. libraries],
        Symbols = [.. Symbols, .. symbols],
        Defines = [.. Defines, .. defines],
    };

    /// <summary>Explicit contract files or recursively included contract libraries, relative to the project.</summary>
    public IReadOnlyList<string> ResolveContracts()
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var files = new HashSet<string>(comparison);
        foreach (var entry in Contracts)
        {
            if (string.IsNullOrWhiteSpace(entry))
                throw new InvalidDataException("a contracts entry must name a file or directory");
            var path = Path.GetFullPath(Path.Combine(Directory, entry));
            if (System.IO.Directory.Exists(path))
            {
                files.UnionWith(System.IO.Directory.EnumerateFiles(path, "*.contract.json", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = false,
                    MatchCasing = MatchCasing.CaseSensitive,
                }));
            }
            else if (path.EndsWith(".contract.json", StringComparison.Ordinal) && File.Exists(path))
            {
                files.Add(path);
            }
            else
            {
                throw new InvalidDataException($"contract file or library '{entry}' not found");
            }
        }

        return [.. files.Order(StringComparer.Ordinal)];
    }

    /// <summary>Entries of <see cref="Sources"/> naming a file (no wildcard) that does not exist.</summary>
    public IReadOnlyList<string> MissingSources() =>
        [.. Sources.Where(p => !p.Contains('*') && !File.Exists(Path.GetFullPath(Path.Combine(Directory, p.Replace('\\', '/')))))];

    /// <summary>Source files matching <see cref="Sources"/>, ordinal sorted, without duplicates.</summary>
    public IReadOnlyList<string> ResolveSources()
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pattern in Sources)
        {
            foreach (var f in Expand(Directory, pattern))
            {
                files.Add(f);
            }
        }

        // Sort first so that the retained spelling is independent of pattern order.
        return OperatingSystem.IsWindows() ? [.. files.Distinct(StringComparer.OrdinalIgnoreCase)] : [.. files];
    }

    /// <summary>Expands <c>dir/*.takt</c>, <c>dir/**/*.takt</c> or a plain file path.</summary>
    internal static IEnumerable<string> Expand(string baseDir, string pattern)
    {
        var normalized = pattern.Replace('\\', '/');
        if (!normalized.Contains('*'))
        {
            var file = Path.GetFullPath(Path.Combine(baseDir, normalized));
            return File.Exists(file) ? [file] : [];
        }

        var segments = normalized.Split('/');
        var fixedPart = string.Join('/', segments.TakeWhile(s => !s.Contains('*')));
        var rest = segments.SkipWhile(s => !s.Contains('*')).ToArray();
        var root = Path.GetFullPath(Path.Combine(baseDir, fixedPart));
        if (!System.IO.Directory.Exists(root))
        {
            return [];
        }

        var recursive = rest.Length > 1 && rest[0] == "**";
        var filePattern = rest[^1];
        return System.IO.Directory.GetFiles(root, filePattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .Where(f => !IsBuildOutput(root, f));
    }

    private static bool IsBuildOutput(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        return relative.Split('/').Any(s => s is "bin" or "obj" or "out");
    }
}
