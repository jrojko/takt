using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Takt.Compiler.Exports;

/// <summary>
/// Web files of the shared export (block 5, D-092), derived from the resolved catalog; they go to <c>//WWW</c> of the PLC with the page.
/// <list type="bullet">
/// <item><c>TKD&lt;n&gt;.XML</c>: one template per segment (n = position in the catalog), its <c>DATA</c> element and <c>TaktRevision</c>;</item>
/// <item><c>TKDATA.XML</c>: all segments in one GET, only with more than one segment and within the limits of a page;</item>
/// <item><c>TKCMD.XML</c>: claim fields, request fields (<c>epoch … seq</c>) and receipts for the web mailbox pool;</item>
/// <item><c>TKBIND.JS</c>: the web slice of the catalog (devices for the web, properties with segment and offset, and command ids, field names), as
/// <c>window.TaktExport</c> so that a static page loads it with a script element; by default compact (<see cref="WebBindings"/>);</item>
/// <item><c>TKREV.JS</c>: only the revision (<c>window.TaktRevision</c>) and the hash of the bindings (<c>window.TaktBindings</c>). The page
/// reads it without cache and then loads <c>TKBIND.JS?v=&lt;hash&gt;</c> from its cache, so the large file crosses the slow PLC server once
/// per build. The addresses come from Mosaic, so two compiles of one revision can have different bindings (D-107).</item>
/// <item><c>TKRUN.XML</c>: what a page checks before it writes to an address (D-107): RUN, the identity of the upload, the revision.
/// Every other template has these fields too.</item>
/// <item><c>TKBIND.GZ</c>: <c>TKBIND.JS</c> compressed with gzip. The PLC server does not compress; the page unpacks it with
/// <c>DecompressionStream</c> and falls back to <c>TKBIND.JS</c> without it (D-102).</item>
/// </list>
/// The name of a field is its address (<c>__R&lt;byte&gt;_&lt;TYPE&gt;_&lt;format&gt;</c>, X18, X20). A page compares <c>TaktRevision</c>
/// of every template with <c>revision</c> of the bindings and sends no command when they differ. A direct command (D-107) is one POST
/// of the fields the command assigns; the PLC web server writes a whole POST between two cycles (X20).
/// </summary>
public enum WebBindings
{
    /// <summary>Only what a page needs: no Home Assistant fields, no sources, no nulls, only entities for the web, no indentation.</summary>
    Compact,
    /// <summary>The whole web slice and contract catalog, indented (for debugging).</summary>
    Full,
}

public static class WebExport
{
    static WebExport() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    public const string CombinedTemplate = "TKDATA.XML", CommandTemplate = "TKCMD.XML", Bindings = "TKBIND.JS",
        Revision = "TKREV.JS", CompressedBindings = "TKBIND.GZ", ProgramTemplate = "TKRUN.XML";

    /// <summary>Every file name this generator can write, so that a build can remove the files of an older one.</summary>
    public static bool IsGenerated(string fileName) =>
        fileName.Equals(CombinedTemplate, StringComparison.OrdinalIgnoreCase) || fileName.Equals(CommandTemplate, StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals(Bindings, StringComparison.OrdinalIgnoreCase) || fileName.Equals(Revision, StringComparison.OrdinalIgnoreCase) ||
        fileName.Equals(CompressedBindings, StringComparison.OrdinalIgnoreCase) || fileName.Equals(ProgramTemplate, StringComparison.OrdinalIgnoreCase) ||
        (fileName.StartsWith("TKD", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".XML", StringComparison.OrdinalIgnoreCase) &&
         int.TryParse(fileName[3..^4], NumberStyles.None, CultureInfo.InvariantCulture, out _));

    public static string SegmentTemplate(int index) => $"TKD{index + 1}.XML";

    /// <summary>
    /// Field name of a value (format u for unsigned integers, f for REAL and LREAL, d for signed integers, i for a bit; X20). A time is
    /// the number that stores it, so that a page writes milliseconds.
    /// </summary>
    public static string Field(int address, string type, string register = "R", int? bit = null) => type switch
    {
        "BOOL" => $"__{register}{address}.{bit}_BOOL_i",
        "REAL" or "LREAL" => $"__{register}{address}_{type}_f",
        "SINT" or "INT" or "DINT" => $"__{register}{address}_{type}_d",
        "TIME" => $"__{register}{address}_DINT_d",
        "TIME_OF_DAY" or "TOD" => $"__{register}{address}_UDINT_u",
        "DATE" or "DATE_AND_TIME" or "DT" => $"__{register}{address}_LREAL_f",
        "BYTE" => $"__{register}{address}_USINT_u",
        "WORD" => $"__{register}{address}_UINT_u",
        "DWORD" => $"__{register}{address}_UDINT_u",
        _ => $"__{register}{address}_{type}_u",
    };

    /// <summary>D-107: system registers of the PLC: S2.2 is RUN, S70 to S73 change with every upload, S4 counts the cycles.</summary>
    public static readonly WebProgram Program = new(ProgramTemplate, Field(2, "USINT", "S"), 4, Field(70, "UDINT", "S"), Field(4, "USINT", "S"));

    /// <summary>The DATA element of a segment: named by the address of its header (X18), ML = header + data.</summary>
    public static string DataField(CatalogSegment segment) => $"__R{segment.Address}_UDINT_u";

    /// <summary>Files to write into the web folder: name → content (templates in windows-1250 with CRLF, the bindings in UTF-8).</summary>
    public static IReadOnlyList<(string Name, byte[] Content)> Files(ExportCatalog catalog, WebBindings bindings = WebBindings.Compact)
    {
        if (!catalog.Resolved) throw new InvalidOperationException("the web templates need the addresses of the Mosaic compile");
        if (!catalog.Devices.Any(d => d.Web is not null) && catalog.ContractCatalog?.Instances.Count is not > 0) return [];
        var files = new List<(string, byte[])>();
        var revisionField = Field(catalog.Plc.Revision.Address!.Value, "UDINT");
        var templates = new List<WebTemplate>();
        for (var i = 0; i < catalog.Segments.Count; i++)
        {
            var segment = catalog.Segments[i];
            files.Add((SegmentTemplate(i), Template(catalog, [segment], revisionField)));
            templates.Add(new WebTemplate(SegmentTemplate(i), [segment.Name]));
        }

        if (catalog.Segments.Count > 1 && catalog.Segments.Sum(s => s.Size) <= ExportReport.WebBytes)
        {
            files.Add((CombinedTemplate, Template(catalog, catalog.Segments, revisionField)));
            templates.Add(new WebTemplate(CombinedTemplate, [.. catalog.Segments.Select(s => s.Name)]));
        }

        files.Add((ProgramTemplate, Page(catalog, [Input(revisionField)])));

        WebCommands? commands = null;
        if (catalog.Commands?.Mailbox(CommandMailbox.Web) is not null)
        {
            var fields = new List<string>();
            var boxes = new List<Dictionary<string, object>>();
            foreach (var box in catalog.Commands.Mailboxes.Where(m => m.Client != CommandMailbox.HomeAssistant))
            {
                string F(string member)
                {
                    var field = Field(box.Member(member).Address!.Value, box.Member(member).Type);
                    fields.Add(field);
                    return field;
                }
                var map = box.Members.Where(m => m.Name != CommandMailbox.Since && !m.Name.StartsWith("arg", StringComparison.Ordinal))
                    .ToDictionary(m => m.Name, m => (object)F(m.Name));
                map["args"] = Enumerable.Range(0, catalog.Commands.Arguments).Select(i => F(CommandMailbox.Argument(i))).ToList();
                boxes.Add(map);
            }
            commands = new WebCommands(CommandTemplate, CommandMailbox.Protocol, CommandMailbox.LeaseMilliseconds, boxes, catalog.Commands.Results);
            files.Add((CommandTemplate, Page(catalog, fields.Select(f => $"<INPUT NAME=\"{f}\" VALUE=\"0\" />").Append(Input(revisionField)))));
        }

        var devices = catalog.Devices.Where(d => d.Web is not null).Select(d => new WebDevice(d.Path, d.Web!.Id, d.Web.Name, d.Type, d.Profile,
            [.. d.Members.Select(r =>
            {
                var p = catalog.Placement(d.Path, r.Name);
                var command = catalog.Command(d.Path, r.Name);
                return new WebMember(r.Name, r.Kind, r.Type, r.Value, r.Unit, r.Min, r.Max, r.Read, r.Write, p?.Segment, p?.Offset, p?.Bit,
                    command is not null && command.Clients.Contains("web") ? command.Id : null, r.Parameters);
            })])).ToList();
        var direct = catalog.Commands?.Table.Where(c => c.Direct is not null).ToDictionary(c => c.Id, c => WebWrites(c.Direct!)) ?? [];
        var slice = new WebSlice("takt-web", 1, catalog.Project, catalog.Revision, revisionField, templates,
            [.. catalog.Segments.Select(s => new WebSegment(s.Name, s.Period, DataField(s), s.HeaderSize, s.DataLength, s.Size))], devices, commands)
        {
            Program = Program,
            ContractCatalog = catalog.ContractCatalog is not { } contracts ? null : contracts with
            {
                // D-105: only Home Assistant writes the input blocks
                Instances = [.. contracts.Instances.Select(i => i with { Input = null, Entities = [.. i.Entities.Select(e => WithDirect(e, direct))] })],
            },
        };
        string json;
        if (bindings == WebBindings.Full) json = JsonSerializer.Serialize(slice, Json);
        else
        {
            var node = JsonSerializer.SerializeToNode(slice, Json)!.AsObject();
            Compact(node);
            json = node.ToJsonString(CompactJson);
        }
        var hash = ExportCatalog.Hash(json)[..16];
        json = $"{{\"contentHash\":\"{hash}\"," + json[1..];
        var bindingsFile = Encoding.UTF8.GetBytes(
            $"// Takt web bindings of {catalog.Project}, revision {catalog.Revision} (generated by takt mosaic-verify, do not edit)\n" +
            $"window.TaktExport = {json};\n");
        files.Add((Bindings, bindingsFile));
        files.Add((CompressedBindings, Gzip(bindingsFile)));
        files.Add((Revision, Encoding.UTF8.GetBytes(
            $"// Takt web revision of {catalog.Project}: the page loads {Bindings}?v=<hash> (generated by takt mosaic-verify, do not edit)\n" +
            $"window.TaktRevision = \"{catalog.Revision}\";\nwindow.TaktBindings = \"{hash}\";\n")));
        return files;
    }

    /// <summary>D-107: the form fields of a direct command, in memory order.</summary>
    private static IReadOnlyList<CatalogWebWrite> WebWrites(CatalogDirectWrite direct)
    {
        var writes = new List<CatalogWebWrite>();
        var address = direct.Address ?? throw new InvalidOperationException("a direct command has no address");
        foreach (var value in direct.Values)
        {
            writes.Add(new CatalogWebWrite(Field(address, value.Type, direct.Register!, direct.Bit), value.Parameter, value.Constant));
            address += ExportCatalog.SizeOf(value.Type);
        }

        return writes;
    }

    /// <summary>An entity whose direct commands name their fields instead of an id the dispatcher does not know.</summary>
    private static CatalogContractEntity WithDirect(CatalogContractEntity entity, Dictionary<int, IReadOnlyList<CatalogWebWrite>> direct) => entity with
    {
        Properties = entity.Properties.ToDictionary(p => p.Key, p => p.Value.WriteCommand is { } id && direct.TryGetValue(id, out var writes)
            ? p.Value with { WriteCommand = null, Direct = writes } : p.Value),
        Commands = entity.Commands.ToDictionary(c => c.Key, c => c.Value.CommandId is { } id && direct.TryGetValue(id, out var writes)
            ? c.Value with { CommandId = null, Direct = writes } : c.Value),
    };

    /// <summary>gzip without a file name or time in the header, so the same input gives the same bytes.</summary>
    public static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(data);
        return output.ToArray();
    }

    // Fields of the catalog entities that no page reads: Home Assistant metadata, the Takt sources and the transport names of the placement.
    private static readonly string[] HaOnly = ["haDomain", "stateClass", "clients"], PlacementOnly = ["device", "property", "storage", "strategy"];

    /// <summary>
    /// <see cref="WebBindings.Compact"/>: entities limited to other clients go (D-100) and instances left without one, with them the fields
    /// above; nulls and empty
    /// <c>options</c> and <c>features</c> are left out (a page reads a missing one as null or empty).
    /// </summary>
    private static void Compact(JsonObject slice)
    {
        if (slice["contractCatalog"] is JsonObject catalog && catalog["instances"] is JsonArray instances)
            foreach (var instance in instances.OfType<JsonObject>().ToList())
            {
                instance.Remove("strategy");
                if (instance["entities"] is not JsonArray entities) continue;
                foreach (var entity in entities.OfType<JsonObject>().ToList())
                {
                    if (entity["clients"] is JsonArray clients && !clients.Any(c => c?.GetValue<string>() == "web"))
                    {
                        entities.Remove(entity);
                        continue;
                    }
                    foreach (var key in HaOnly) entity.Remove(key);
                    foreach (var member in Members(entity["properties"]).Concat(Members(entity["commands"])))
                    {
                        member.Remove("source");
                        if (member["placement"] is JsonObject placement)
                            foreach (var key in PlacementOnly) placement.Remove(key);
                    }
                }
                if (entities.Count == 0) instances.Remove(instance);
            }
        // A page reads from a contract definition only its title and how a command writes a property (catalog-provider.js).
        if (slice["contractCatalog"] is JsonObject used && used["contracts"] is JsonObject contracts)
        {
            var needed = (used["instances"] as JsonArray ?? []).OfType<JsonObject>()
                .SelectMany(i => (i["entities"] as JsonArray ?? []).OfType<JsonObject>())
                .Select(e => e["contractId"]?.GetValue<string>()).ToHashSet();
            foreach (var (id, value) in contracts.ToList())
            {
                if (!needed.Contains(id) || value is not JsonObject definition)
                {
                    contracts.Remove(id);
                    continue;
                }
                var writes = new JsonObject();
                foreach (var (name, command) in Members(definition["commands"]).Select(c => (c.GetPropertyName(), c)))
                    if (command["write"] is { } write) writes[name] = new JsonObject { ["write"] = write.DeepClone() };
                contracts[id] = new JsonObject
                {
                    ["attribute"] = definition["attribute"]?.DeepClone(),
                    ["name"] = definition["name"]?.DeepClone(),
                    ["commands"] = writes.Count > 0 ? writes : null,
                };
            }
        }
        Prune(slice);

        static IEnumerable<JsonObject> Members(JsonNode? map) => map is JsonObject o ? o.Select(p => p.Value).OfType<JsonObject>() : [];
    }

    private static void Prune(JsonNode? node)
    {
        if (node is JsonArray array) foreach (var item in array) Prune(item);
        if (node is not JsonObject o) return;
        foreach (var (key, value) in o.ToList())
        {
            if (value is null || (key is "options" or "features" && value is JsonArray { Count: 0 })) o.Remove(key);
            else Prune(value);
        }
    }

    private static byte[] Template(ExportCatalog catalog, IEnumerable<CatalogSegment> segments, string revisionField) =>
        Page(catalog, segments.Select(s => $"<DATA NAME=\"{DataField(s)}\" VALUE=\"0\" ML=\"{s.Size}\" />").Append(Input(revisionField)));

    private static string Input(string field) => $"<INPUT NAME=\"{field}\" VALUE=\"0\" />";

    /// <summary>A template as the experiments loaded it (X18–X20): windows-1250, CRLF, ACCESS for every user.</summary>
    private static byte[] Page(ExportCatalog catalog, IEnumerable<string> elements)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"windows-1250\" ?>\r\n");
        sb.Append($"<PAGE TITLE=\"Takt {catalog.Revision}\">\r\n");
        sb.Append("<ACCESS PAGE_LEVEL=\"0\" USER_LEVEL=\"0\" UCID=\"0\" />\r\n");
        foreach (var e in elements.Concat([Input(Program.Run), Input(Program.Identity), Input(Program.Cycle)])) sb.Append(e).Append("\r\n");
        sb.Append("</PAGE>\r\n");
        return Encoding.GetEncoding(1250).GetBytes(sb.ToString());
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Default,   // safe inside a script: '<', '&' and non-ASCII escaped
        Converters =
        {
            new JsonStringEnumConverter<ContractValueType>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ContractAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
        },
    };

    private static readonly JsonSerializerOptions CompactJson = new() { Encoder = JavaScriptEncoder.Default };

    public sealed record WebSlice(string Schema, int SchemaVersion, string Project, string Revision, string RevisionField,
        IReadOnlyList<WebTemplate> Templates, IReadOnlyList<WebSegment> Segments, IReadOnlyList<WebDevice> Devices, WebCommands? Commands)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ContractCatalog? ContractCatalog { get; init; }

        public required WebProgram Program { get; init; }
    }

    /// <summary>D-107: fields of every template that say which program runs. <paramref name="RunMask"/> is the RUN bit of <paramref name="Run"/>.</summary>
    public sealed record WebProgram(string Template, string Run, int RunMask, string Identity, string Cycle);

    public sealed record WebTemplate(string File, IReadOnlyList<string> Segments);

    public sealed record WebSegment(string Name, int Period, string Field, int HeaderSize, int DataLength, int Size);

    public sealed record WebDevice(string Path, string Id, string? Name, string Type, string Profile, IReadOnlyList<WebMember> Members);

    public sealed record WebMember(string Name, string Kind, string? Type, string? Value, string? Unit, double? Min, double? Max, bool Read, bool Write,
        string? Segment, int? Offset, int? Bit, int? Command, IReadOnlyList<CatalogParameter>? Parameters);

    public sealed record WebCommands(string Template, int Protocol, int LeaseMilliseconds,
        IReadOnlyList<Dictionary<string, object>> Mailboxes, IReadOnlyDictionary<string, int> Results);


}
