using System.Text.Json;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;

namespace Takt.Cli;

/// <summary>
/// <c>takt mosaic-verify &lt;project.taktproj&gt; [--map file.map] [--listing file.lst] [-o dir] [--name N] [--web-bindings compact|full]</c> (block 5, D-092): the
/// step after the Mosaic compile. TaktAutomation runs it in the afterBuild phase when the <c>mosaic-frontend</c> of the same build asked for
/// it; the integration scripts run it after MosaicL. Without <c>--map</c> the map is the one of the Mosaic project of the hook request
/// (<c>Sysgen\&lt;PROJECT&gt;.map</c>). Exit code 0 = verified (addresses written), 1 = the build must not be loaded, 2 = invalid usage.
/// With <c>"web"</c> and <c>"export": { "webDirectory" }</c> it also packs the web of the project (<see cref="WebPackage"/>, D-111).
/// Problems are printed as diagnostics (TK5021) so that the hook host shows them in Mosaic.
/// </summary>
internal static class MosaicVerify
{
    public const string Code = "TK5021";

    public static int Run(string[] args)
    {
        string? project = null, map = null, listing = null, output = null, name = null;
        var requireCatalog = false;
        var requireLayout = false;
        string? webBindings = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--require-catalog": requireCatalog = true; break;
                case "--require-layout": requireLayout = true; break;
                case "--map" when i + 1 < args.Length: map = args[++i]; break;
                case "--listing" when i + 1 < args.Length: listing = args[++i]; break;
                case "-o" or "--output" when i + 1 < args.Length: output = args[++i]; break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                case "--web-bindings" when i + 1 < args.Length:
                    webBindings = args[++i];
                    if (TaktProject.ParseWebBindings(webBindings) is null) return Usage($"--web-bindings must be compact or full, not '{webBindings}'");
                    break;
                case var a when a.StartsWith('-'): return Usage($"unknown option '{a}'");
                default:
                    if (project is not null) return Usage("expected one .taktproj file");
                    project = args[i];
                    break;
            }
        }

        if (project is null || !project.EndsWith(".taktproj", StringComparison.OrdinalIgnoreCase)) return Usage("expected one .taktproj file");
        TaktProject loaded;
        try
        {
            loaded = TaktProject.Load(Path.GetFullPath(project));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            Console.Error.WriteLine($"{Path.GetFullPath(project)}(1,1): error {Code}: {ex.Message}");
            return 1;
        }

        // The web is read before the check: when it cannot be packed, nothing of this build is ready for the PLC (D-111).
        WebPackage? web;
        try
        {
            web = WebPackage.Create(loaded);
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine($"{Path.Combine(loaded.WebPath!, "site.json")}(1,1): error {Code}: {ex.Message}");
            Console.Error.WriteLine("mosaic-verify: FAIL the web cannot be packed; the program must not be loaded");
            return 1;
        }

        name ??= loaded.Name;
        var outputDir = Path.GetFullPath(output ?? Path.Combine(loaded.Directory, loaded.Output));
        map ??= HookMap();
        var result = ExportVerification.Run(outputDir, name, map is null ? null : Path.GetFullPath(map), listing is null ? null : Path.GetFullPath(listing),
            loaded.ExportWebDirectoryPath, loaded.ExportHaDirectoryPath, requireCatalog, requireLayout,
            webBindings is null ? loaded.ExportWebBindings : TaktProject.ParseWebBindings(webBindings)!.Value);
        var file = File.Exists(ExportVerification.CatalogPath(outputDir, name))
            ? ExportVerification.CatalogPath(outputDir, name)
            : ExportVerification.LayoutPath(outputDir, name);
        if (!result.Ok)
        {
            foreach (var problem in result.Problems.Take(30)) Console.Error.WriteLine($"{file}(1,1): error {Code}: {problem}");
            if (result.Problems.Count > 30) Console.Error.WriteLine($"{file}(1,1): error {Code}: … {result.Problems.Count - 30} more");
            Console.Error.WriteLine($"mosaic-verify: FAIL {result.Problems.Count} problem(s) in {result.Checks} check(s); the program must not be loaded");
            return 1;
        }

        if (result.Note is not null && result.Checks > 0) Console.Out.WriteLine($"mosaic-verify: {result.Note}");
        Console.Out.WriteLine(result.Note is not null && result.Checks == 0
            ? $"mosaic-verify: {result.Note}"
            : $"mosaic-verify: PASS {result.Checks} check(s) agree with the map{(result.Written.Count > 0 ? " -> " + string.Join(", ", result.Written) : "")}");
        if (web is not null) Console.Out.WriteLine($"mosaic-verify: web -> {string.Join(", ", web.Write(loaded.ExportWebDirectoryPath!))}");
        return 0;
    }

    /// <summary>The map of the Mosaic project named by the hook request (MOSAIC_HOOK_REQUEST), or null.</summary>
    private static string? HookMap()
    {
        var request = Environment.GetEnvironmentVariable("MOSAIC_HOOK_REQUEST");
        if (request is null || !File.Exists(request)) return null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(request));
            var root = json.RootElement;
            var dir = root.TryGetProperty("projectDir", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var project = root.TryGetProperty("projectName", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            return dir is null ? null : MosaicMap.Locate(dir, project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine($"takt: mosaic-verify: {message}");
        Console.Error.WriteLine("usage: takt mosaic-verify <project.taktproj> [--map file.map] [--listing file.lst] [-o dir] [--name N] [--web-bindings compact|full]");
        return 2;
    }
}
