using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Takt.Compiler.Exports;

/// <summary>
/// The export catalog <c>&lt;name&gt;.export.json</c> (block 5, D-092): one machine-readable description of the shared web / Home
/// Assistant export of a build. The web templates, the web bindings and the Home Assistant slice are derived from it, and it is the
/// input a future Web Designer reads.
/// <para>
/// <see cref="Devices"/> is the logical part: instances with their identity (path, web id, Home Assistant id), profile and members with
/// types, units, ranges and access. It changes only with the program. <see cref="Layout"/>, <see cref="Segments"/>, <see cref="Plc"/>
/// and <see cref="Commands"/> are the physical part of this build: offsets, addresses and command ids, which change between builds and
/// belong to <see cref="Revision"/> only.
/// </para>
/// <para>
/// <c>takt build</c> writes the catalog with <see cref="Resolved"/> false and every address null; <c>takt mosaic-verify</c> checks the
/// layout against the map of the Mosaic compile and writes it again with the addresses (<see cref="Resolve"/>).
/// </para>
/// </summary>
public sealed record ExportCatalog(
    string Schema,
    int SchemaVersion,
    string Project,
    string Target,
    string Revision,
    string LayoutHash,
    bool Resolved,
    string Strategy,
    CatalogController HomeAssistant,
    CatalogPlc Plc,
    IReadOnlyList<CatalogSegment> Segments,
    IReadOnlyList<CatalogType> Types,
    IReadOnlyList<CatalogDevice> Devices,
    CatalogLayout Layout,
    CatalogCommands? Commands)
{
    public const string SchemaName = "takt-export";
    public const int CurrentVersion = 1;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContractCatalog? ContractCatalog { get; init; }

    /// <summary>Symbolic HA entries of this build, independent of the disposable resolved entities.json.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonArray? SymbolicEntities { get; init; }

    [JsonIgnore]
    public bool IsLogicalOnly => ContractCatalog is not null && LayoutHash.Length == 0;

    /// <summary>The ST global with the build number (D-039); a client compares it with <see cref="Revision"/>.</summary>
    public const string RevisionSymbol = "TaktRevision";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // Czech names stay readable; the file is not HTML
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters =
        {
            new JsonStringEnumConverter<ContractValueType>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ContractAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
        },
    };

    /// <summary>UTF-8 JSON, two-space indentation, LF, final line break: the same text for the same build.</summary>
    public string Write() => JsonSerializer.Serialize(this, Json) + "\n";

    /// <summary>Reads a catalog; <see cref="InvalidDataException"/> for another schema or version.</summary>
    public static ExportCatalog Parse(string text)
    {
        ExportCatalog? catalog;
        try
        {
            catalog = JsonSerializer.Deserialize<ExportCatalog>(text, Json);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"the export catalog is not valid JSON: {e.Message}");
        }

        if (catalog is null || catalog.Schema != SchemaName)
            throw new InvalidDataException($"not an export catalog (schema '{catalog?.Schema}', expected '{SchemaName}')");
        if (catalog.SchemaVersion != CurrentVersion)
            throw new InvalidDataException($"export catalog version {catalog.SchemaVersion} is not supported (expected {CurrentVersion})");
        return catalog;
    }

    public CatalogSegment Segment(string name) => Segments.First(s => s.Name == name);

    public CatalogDevice Device(string path) => Devices.First(d => d.Path == path);

    /// <summary>Placements of the readable properties of one device.</summary>
    public IEnumerable<CatalogPlacement> PlacementsOf(string device) => Layout.Properties.Where(p => p.Device == device);

    public CatalogPlacement? Placement(string device, string property) =>
        Layout.Properties.FirstOrDefault(p => p.Device == device && p.Property == property);

    public CatalogCommand? Command(string device, string name) =>
        Commands?.Table.FirstOrDefault(c => c.Device == device && c.Name == name);

    /// <summary>
    /// The catalog with the addresses of this compile: <paramref name="exportBase"/> of <see cref="ExportLayout.Root"/>,
    /// <paramref name="commandBase"/> of <see cref="CommandMailbox.Root"/> and <paramref name="revisionAddress"/> of
    /// <see cref="RevisionSymbol"/>, all bytes of register R from the map. Every other address follows from the offsets.
    /// </summary>
    public ExportCatalog Resolve(int exportBase, int? commandBase, int revisionAddress)
    {
        int DataAddress(string segment) => exportBase + Segment(segment).Offset + Segment(segment).HeaderSize;
        if (Commands is { Mailboxes.Count: > 0 } && commandBase is null)
            throw new InvalidOperationException("the catalog has a command channel but no address of its root");
        var resolved = this with
        {
            Resolved = true,
            Plc = new CatalogPlc(Plc.Revision with { Address = revisionAddress }, Plc.Export with { Address = exportBase },
                Plc.Commands is null ? null : Plc.Commands with { Address = commandBase }),
            Segments = [.. Segments.Select(s => s with { Address = exportBase + s.Offset, DataAddress = exportBase + s.Offset + s.HeaderSize })],
            Layout = new CatalogLayout(
                [.. Layout.Properties.Select(r => r with { Address = DataAddress(r.Segment) + r.Offset })],
                [.. Layout.Blocks.Select(b => b with { Address = DataAddress(b.Segment) + b.Offset })]),
            Commands = Commands is null ? null : Commands with
            {
                Mailboxes = [.. Commands.Mailboxes.Select(m => m with
                {
                    Address = commandBase + m.Offset,
                    Members = [.. m.Members.Select(x => x with { Address = commandBase + m.Offset + x.Offset })],
                })],
            },
        };
        return resolved with { ContractCatalog = ContractCatalog?.WithTransport(resolved) };
    }

    /// <summary>The catalog without the addresses of a compile, as <c>takt build</c> writes it.</summary>
    public ExportCatalog Unresolve()
    {
        var unresolved = this with
        {
        Resolved = false,
        Plc = new CatalogPlc(Plc.Revision with { Address = null }, Plc.Export with { Address = null }, Plc.Commands is null ? null : Plc.Commands with { Address = null }),
        Segments = [.. Segments.Select(s => s with { Address = null, DataAddress = null })],
        Layout = new CatalogLayout([.. Layout.Properties.Select(r => r with { Address = null })], [.. Layout.Blocks.Select(b => b with { Address = null })]),
        Commands = Commands is null ? null : Commands with
        {
            Table = [.. Commands.Table.Select(c => c.Direct is null ? c : c with
            {
                Direct = c.Direct with { Register = null, Address = null, Bit = null },
            })],
            Mailboxes = [.. Commands.Mailboxes.Select(m => m with { Address = null, Members = [.. m.Members.Select(x => x with { Address = null })] })],
        },
        };
        return unresolved with { ContractCatalog = ContractCatalog?.WithTransport(unresolved) };
    }

    public ExportCatalog WithContracts(ContractCatalog? contracts) => this with { ContractCatalog = contracts?.WithTransport(this) };

    /// <summary>
    /// The catalog of a build: the device model of the analysis (<see cref="DeviceExports"/>), the layout of the backend and the
    /// build number. <paramref name="layoutHash"/> is the SHA-256 of <c>&lt;name&gt;.layout.json</c> written by the same build, so
    /// <c>mosaic-verify</c> knows that the manifest it checks and the catalog belong together.
    /// </summary>
    public static ExportCatalog Create(DeviceExports exports, ExportLayout layout, ExportOptions options, string project, string target,
        uint revision, string layoutHash, CatalogController homeAssistant)
    {
        var strategyOf = new Dictionary<string, ExportStrategy>(StringComparer.Ordinal);
        foreach (var property in layout.Properties) strategyOf.TryAdd(property.Instance, property.Strategy);
        foreach (var block in layout.Instances)
            foreach (var element in block.Elements) strategyOf[element] = ExportStrategy.Full;
        ExportStrategy Effective(DeviceInstance i) => strategyOf.TryGetValue(i.Symbol, out var s) ? s
            : i.Device.Strategy == ExportStrategy.ProjectDefault ? options.Strategy : i.Device.Strategy;

        var commands = layout.Commands?.Commands.ToDictionary(c => (c.Instance, c.Name)) ?? [];
        var devices = exports.Instances.Select(i => new CatalogDevice(
            i.Symbol,
            i.Device.Type.FullName,
            i.Device.Profile.Name,
            Name(Effective(i)),
            Targets(i.Targets),
            i.Web is { } web ? new CatalogWeb(web.Id, web.Name) : null,
            i.Ha is { } ha ? new CatalogHa(ha.Id, ha.Name, HaCatalog.Platform(ha.Platform), ha.DeviceClass) : null,
            [.. i.Device.Members.Select(r =>
            {
                var placement = layout.Properties.FirstOrDefault(p => p.Instance == i.Symbol && p.Property == r.Name);
                var type = r.Kind == DeviceExportMemberKind.Command ? null : placement?.Type;
                IReadOnlyList<CatalogParameter>? parameters = commands.TryGetValue((i.Symbol, r.Name), out var command)
                    ? [.. command.Parameters.Select(p => new CatalogParameter(p.Name, p.Type, ValueName(p.Kind), p.Min, p.Max))]
                    : null;
                return new CatalogDeviceMember(r.Name, KindName(r.Kind), r.Member, type, type is null ? null : ValueOf(type), r.Unit, r.Min, r.Max,
                    r.CanRead, r.CanWrite, parameters);
            })])).ToList();

        var types = exports.Instances.GroupBy(i => i.Device.Type.FullName, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var device = g.First().Device;
                var size = layout.Types.FirstOrDefault(t => t.Type == g.Key);
                return new CatalogType(g.Key, device.Profile.Name, Name(Effective(g.First())),
                    device.Strategy == ExportStrategy.ProjectDefault ? "project" : "type", g.Count(), size?.InstanceSize, size?.AddressBytes ?? 0);
            }).ToList();

        var placements = layout.Properties.Select(r => new CatalogPlacement(r.Instance, r.Property, r.Segment, r.Type, r.Offset, r.Bit, SizeOf(r.Type),
            StorageName(r.Storage), Name(r.Strategy), null)).ToList();
        var blocks = layout.Instances.Select(b => new CatalogBlock(b.Instance, [.. b.Elements], b.Type, b.Segment, b.Offset, b.ElementSize,
            b.Count, b.Size, [.. b.Addresses], null)).ToList();

        var segments = layout.Segments.Select(s => new CatalogSegment(s.Name, s.Period, s.Offset, ExportLayout.HeaderSize, s.DataLength, s.Size,
            placements.Where(p => p.Segment == s.Name).Select(p => p.Device)
                .Concat(blocks.Where(b => b.Segment == s.Name).SelectMany(b => b.Devices)).Distinct().Count(), null, null)).ToList();

        CatalogCommands? channel = null;
        if (layout.Commands is { } c)
        {
            channel = new CatalogCommands(c.MailboxSize, c.Arguments,
                Enum.GetValues<CommandResult>().ToDictionary(r => JsonNamingPolicy.CamelCase.ConvertName(r.ToString()), r => (int)r),
                [.. c.Mailboxes.Select(m => new CatalogMailbox(m.Client, m.Offset,
                    [.. m.Members.OrderBy(x => x.Value).Select(x => new CatalogMember(x.Key, MemberType(x.Key), x.Value, null))], null))],
                [.. c.Commands.Select(x => new CatalogCommand(x.Id, x.Instance, x.Name, x.Kind, Targets(x.Targets))
                {
                    Direct = c.Direct.TryGetValue(x.Id, out var direct) ? new CatalogDirectWrite([.. direct]) : null,
                    DispatchReason = x.DispatchReason,
                })]);
        }

        var plc = new CatalogPlc(new CatalogSymbol(RevisionSymbol, "UDINT", 4, null), new CatalogSymbol(ExportLayout.Root, "BYTE", layout.Size, null),
            layout.Commands is { Mailboxes.IsEmpty: false } cl ? new CatalogSymbol(CommandMailbox.Root, "BYTE", cl.Size, null) : null);
        return new ExportCatalog(SchemaName, CurrentVersion, project, target, HaCatalog.Revision(revision), layoutHash, false,
            Name(options.Strategy), homeAssistant, plc, segments, types, devices, new CatalogLayout(placements, blocks), channel) { SymbolicEntities = new JsonArray() };
    }

    /// <summary>SHA-256 (lowercase hex) of a file text as written (UTF-8 without BOM).</summary>
    public static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string Name(ExportStrategy strategy) => strategy == ExportStrategy.Split ? "split" : "full";

    private static string KindName(DeviceExportMemberKind kind) => kind switch
    {
        DeviceExportMemberKind.Status => "status",
        DeviceExportMemberKind.Control => "control",
        _ => "command",
    };

    public static string StorageName(ExportStorage storage) => storage switch
    {
        ExportStorage.Field => "field",
        ExportStorage.Getter => "getter",
        ExportStorage.Port => "port",
        _ => "fieldcopy",
    };

    private static string ValueName(CommandValueKind kind) => kind switch
    {
        CommandValueKind.Bool => "bool",
        CommandValueKind.Integer => "integer",
        _ => "real",
    };

    /// <summary>bool, integer or real for an IEC type.</summary>
    public static string ValueOf(string iecType) => iecType switch
    {
        "BOOL" => "bool",
        "REAL" or "LREAL" => "real",
        _ => "integer",
    };

    /// <summary>Bytes of a cell of an IEC type (a BOOL occupies one bit of a byte: 1).</summary>
    public static int SizeOf(string iecType) => iecType switch
    {
        "BOOL" or "SINT" or "USINT" or "BYTE" => 1,
        "INT" or "UINT" or "WORD" => 2,
        "LREAL" or "LINT" or "ULINT" or "LWORD" or "DATE" or "DT" or "DATE_AND_TIME" => 8,
        var text when Takt.Compiler.Symbols.StringTypeSymbol.FromIec(text) is { } type => type.Capacity + 1,
        _ => 4,
    };

    private static string MemberType(string member) => member switch
    {
        _ when CommandMailbox.Words.Contains(member) => "UDINT",
        CommandMailbox.Ack or CommandMailbox.Result or CommandMailbox.Command or CommandMailbox.Sequence => "UINT",
        _ => "LREAL",
    };

    public static IReadOnlyList<string> Targets(ExportTargets targets) =>
        [.. new[] { (ExportTargets.Web, "web"), (ExportTargets.HomeAssistant, "ha") }.Where(t => targets.HasFlag(t.Item1)).Select(t => t.Item2)];

    /// <summary>Invariant text of a number for messages and templates.</summary>
    public static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>The controller (PLC) as Home Assistant knows it: <c>haControllerId</c> and <c>haName</c> of the project (as in entities.json).</summary>
public sealed record CatalogController(string ControllerId, string Name)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlcTimeZone { get; init; }
}

/// <summary>A PLC global of the export: the build number, the export root or the command root; <see cref="Address"/> byte in R.</summary>
public sealed record CatalogSymbol(string Symbol, string Type, int Size, int? Address);

public sealed record CatalogPlc(CatalogSymbol Revision, CatalogSymbol Export, CatalogSymbol? Commands);

/// <summary>A segment: header at <see cref="Offset"/> of the export root, <see cref="DataLength"/> bytes of data after it.</summary>
/// <param name="Size">Header + data: the bytes a web page receives from its <c>DATA</c> element.</param>
/// <param name="Instances">Devices with data in the segment.</param>
public sealed record CatalogSegment(string Name, int Period, int Offset, int HeaderSize, int DataLength, int Size, int Instances,
    int? Address, int? DataAddress);

/// <summary>A device type: profile, effective strategy and whether the project or the type chose it, instance size by the layout rule.</summary>
public sealed record CatalogType(string Type, string Profile, string Strategy, string StrategySource, int Instances, int? InstanceSize,
    int AddressBytes);

/// <summary>An exported instance (logical identity): path as in <c>.pub</c>, selections for the web and Home Assistant, exported members.</summary>
public sealed record CatalogDevice(string Path, string Type, string Profile, string Strategy, IReadOnlyList<string> Targets, CatalogWeb? Web,
    CatalogHa? Ha, IReadOnlyList<CatalogDeviceMember> Members);

public sealed record CatalogWeb(string Id, string? Name);

public sealed record CatalogHa(string Id, string Name, string Platform, string? DeviceClass);

/// <summary>
/// An exported member of a device: <c>status</c> (read), <c>control</c> (read, written through the setter) or <c>command</c> (a method).
/// <see cref="Type"/> and <see cref="Value"/> are the IEC type and value kind of a readable property, <see cref="Parameters"/> the arguments
/// of a command (a control has one, <c>value</c>) with the range the PLC accepts.
/// </summary>
public sealed record CatalogDeviceMember(string Name, string Kind, string Member, string? Type, string? Value, string? Unit, double? Min, double? Max,
    bool Read, bool Write, IReadOnlyList<CatalogParameter>? Parameters);

public sealed record CatalogParameter(string Name, string Type, string Value, double Min, double Max);

/// <summary>Where the values of this build are: readable properties and, for strategy full, the blocks of the instances.</summary>
public sealed record CatalogLayout(IReadOnlyList<CatalogPlacement> Properties, IReadOnlyList<CatalogBlock> Blocks);

/// <summary>A readable property in its segment: <see cref="Offset"/> from the first data byte of the segment, <see cref="Bit"/> of a BOOL.</summary>
/// <param name="Storage"><c>field</c> (the stored field itself), <c>fieldcopy</c>, <c>getter</c> or <c>port</c> (materialized at the end of the cycle).</param>
public sealed record CatalogPlacement(string Device, string Property, string Segment, string Type, int Offset, int? Bit, int Size, string Storage,
    string Strategy, int? Address);

/// <summary>The block of a full declaration (D-091): <see cref="Count"/> instances of <see cref="ElementSize"/> bytes; <see cref="Addresses"/>
/// are offsets of references inside one instance (no values for a client).</summary>
public sealed record CatalogBlock(string Declaration, IReadOnlyList<string> Devices, string Type, string Segment, int Offset, int ElementSize,
    int Count, int Size, IReadOnlyList<int> Addresses, int? Address);

/// <summary>The command channel of this build (D-090): mailboxes and the command table; the ids belong to <see cref="ExportCatalog.Revision"/>.</summary>
public sealed record CatalogCommands(int MailboxSize, int Arguments, IReadOnlyDictionary<string, int> Results, IReadOnlyList<CatalogMailbox> Mailboxes,
    IReadOnlyList<CatalogCommand> Table)
{
    public int Protocol => CommandMailbox.Protocol;

    public CatalogMailbox? Mailbox(string client) => Mailboxes.FirstOrDefault(m => m.Client == client);
}

public sealed record CatalogMailbox(string Client, int Offset, IReadOnlyList<CatalogMember> Members, int? Address)
{
    public CatalogMember Member(string name) => Members.First(m => m.Name == name);
}

public sealed record CatalogMember(string Name, string Type, int Offset, int? Address);

/// <summary>A command id of this build: the device and named member it addresses and the clients whose mailbox accepts it.</summary>
public sealed record CatalogCommand(int Id, string Device, string Name, string Kind, IReadOnlyList<string> Clients)
{
    /// <summary>D-106: what the clients write instead of sending the command. The dispatcher does not know such a command (D-107).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CatalogDirectWrite? Direct { get; init; }

    /// <summary>D-106: why the command goes through the dispatcher.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DispatchReason { get; init; }
}

/// <summary>D-106: values next to each other in memory, written with one request. The address comes from <c>mosaic-verify</c>.</summary>
public sealed record CatalogDirectWrite(IReadOnlyList<DirectTarget> Values)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Register { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Address { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Bit { get; init; }
}
