using System.Text.Json;
using System.Text.Json.Serialization;
using Takt.Compiler.Iec;

namespace Takt.Interop.Mosaic;

/// <summary>
/// Interim JSON catalog of IEC global variables and I/O symbols (<c>*.symbols.json</c>).
/// I/O symbols normally come from the IOConfigurator (<see cref="IoConfiguratorReader"/>, project key "ioConfig");
/// this file serves IEC globals and projects without an IOConfigurator configuration.
/// <code>
/// {
///   "globals": [ { "name": "EXISTINGALARMSTATE", "type": "BOOL", "access": "readwrite" } ],
///   "io": [ { "path": "Pracovna.TlacitkoHlavni", "symbol": "r1_p3_DI1", "type": "BOOL", "access": "read" } ]
/// }
/// </code>
/// No physical addresses are stored – they come from the Mosaic map / .pub of the built program.
/// </summary>
public static class SymbolCatalogFile
{
    private sealed record Entry(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("path")] string? Path,
        [property: JsonPropertyName("symbol")] string? Symbol,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("access")] string? Access);

    private sealed record FileModel(
        [property: JsonPropertyName("globals")] List<Entry>? Globals,
        [property: JsonPropertyName("io")] List<Entry>? Io);

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static IecCatalog ReadFile(string path) => Parse(File.ReadAllText(path), path);

    public static IecCatalog Parse(string json, string source = "<json>")
    {
        var model = JsonSerializer.Deserialize<FileModel>(json, Options)
                    ?? throw new InvalidDataException($"{source}: empty symbol catalog");

        var globals = (model.Globals ?? []).Select((e, index) =>
        {
            if (e is null || string.IsNullOrWhiteSpace(e.Type))
                throw new InvalidDataException($"{source}: globals[{index}] requires a symbol with 'type'");
            var name = e.Name ?? throw new InvalidDataException($"{source}: global without 'name'");
            return new IecVariable(name, e.Type, ParseAccess(e.Access, source), e.Symbol ?? name);
        }).ToList();

        var io = (model.Io ?? []).Select((e, index) =>
        {
            if (e is null || string.IsNullOrWhiteSpace(e.Type))
                throw new InvalidDataException($"{source}: io[{index}] requires a symbol with 'type'");
            var path = e.Path ?? throw new InvalidDataException($"{source}: io entry without 'path'");
            return new IecVariable(path, e.Type, ParseAccess(e.Access ?? "read", source), e.Symbol ?? path.Split('.')[^1]);
        }).ToList();

        return new IecCatalog([], globals, io, []);
    }

    private static IecAccess ParseAccess(string? access, string source) => access?.ToLowerInvariant() switch
    {
        null or "readwrite" or "write" or "output" => IecAccess.ReadWrite,
        "read" or "readonly" or "input" => IecAccess.ReadOnly,
        _ => throw new InvalidDataException($"{source}: unknown access '{access}' (use read or readwrite)"),
    };
}
