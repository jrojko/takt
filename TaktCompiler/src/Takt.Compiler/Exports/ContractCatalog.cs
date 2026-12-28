using Takt.Compiler.Symbols;
using System.Text;
using System.Text.Json.Serialization;

namespace Takt.Compiler.Exports;

/// <summary>Contract identities and resolved language bindings, independent of Mosaic addresses.</summary>
public sealed record ContractCatalog(
    IReadOnlyDictionary<string, EntityContract> Contracts,
    IReadOnlyList<CatalogExposure> Instances,
    IReadOnlyList<CatalogEntityGroup> Groups)
{
    public string StringEncoding { get; init; } = "windows-1250";
    public IReadOnlyList<string?>? StringBytes { get; init; }

    internal static string InstanceTransport(string id) => "<contract>:" + id;
    /// <summary>D-105: layout key of the <c>[InputMark]</c> of an instance; member keys contain a dot.</summary>
    internal const string InputMarkTransport = "<mark>";
    internal static string GroupTransport(string id) => "<group>:" + id;
    internal static string MemberTransport(string key, string member) => key + "." + member;
    internal static string GroupCommandTransport(string contract, string key, string member) => contract + ":" + key + ":" + member;
    internal static Encoding EncodingFor(CompilationOptions options) =>
        LiteralEncoding.Resolve(options.StringLiteralEncoding ?? "windows-1250")!;

    internal static (double Min, double Max)? WireRange(ContractValueBinding value) => value.Definition.Type switch
    {
        ContractValueType.Bool => (0, 1),
        ContractValueType.Time => (0, 86_399_999),
        ContractValueType.Date => (-62_135_596_800_000, 253_402_214_400_000),
        ContractValueType.DateTime => (-62_135_596_800_000, 253_402_300_799_999),
        ContractValueType.Integer or ContractValueType.Number or ContractValueType.Duration =>
            (value.Min ?? double.MinValue, value.Max ?? double.MaxValue),
        _ => null,
    };

    public static ContractCatalog? Create(Compilation compilation)
    {
        var model = compilation.ContractBindings;
        if (model is null || model.Exposures.Count == 0 && model.Groups.Count == 0) return null;

        var definitions = model.Exposures.SelectMany(i => i.Entities).Select(e => e.Contract)
            .DistinctBy(c => c.Id).OrderBy(c => c.Id, StringComparer.Ordinal).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var instances = model.Exposures.Select(instance =>
        {
            var path = PublicExports.Format(instance.Path);
            var strategy = instance.Strategy == ExportStrategy.ProjectDefault ? compilation.Options.Export.Strategy : instance.Strategy;
            var period = instance.Segment ?? compilation.Options.Export.Segments[0].Name;
            var entities = instance.Entities.Select(entity =>
            {
                var target = PublicExports.Format(instance.Path.Concat(entity.Path.Select(f => new PathSegment(f.Name))));
                string Source(Symbol member) => instance.Declaration == member ? target : $"{target}.{member.Name}";
                return new CatalogContractEntity(entity.Key, entity.Contract.Id, entity.Name ?? (entity.Key.Length > 0 ? entity.Key : instance.Id),
                    entity.Description, entity.Contract.HaDomain, entity.DeviceClass, entity.StateClass, entity.Features,
                    entity.Properties.ToDictionary(p => p.Key, p => new CatalogContractProperty(Source(p.Value.Member),
                        p.Value.Segment ?? period, p.Value.Writable ? "readWrite" : "read", Value(p.Value.Value))),
                    entity.Commands.ToDictionary(c => c.Key, c =>
                    {
                        var binding = c.Value;
                        var write = binding.Write;
                        return new CatalogContractCommand(Source((Symbol?)binding.Method ?? write!.Member),
                            write?.Member switch { PropertySymbol => "setter", FieldSymbol => "field", _ => "method" },
                            [.. binding.Parameters.Select(Value)]);
                    })) { Clients = ExportCatalog.Targets(entity.Targets) };
            }).ToArray();
            return new CatalogExposure(instance.Id, path, instance.Name, instance.Area, instance.DeviceId, ExportCatalog.Name(strategy), entities)
            {
                Input = instance.Inputs is not { } inputs ? null : new CatalogInput($"{path}.{inputs.Mark.Name}",
                    [.. inputs.Values.Select(v => new CatalogInputValue(v.Field.Name, $"{path}.{v.Field.Name}", Value(v.Value)))]),
            };
        }).ToArray();
        var groups = model.Groups.Select(group => new CatalogEntityGroup(group.Id, group.Name, group.Area, group.Members,
            [.. group.Commands.Select(command => new CatalogGroupCommand(command.ContractId, command.EntityKey, command.Name,
                [.. command.Parameters.Select(Value)]))])).ToArray();
        var encoding = EncodingFor(compilation.Options);
        return new ContractCatalog(definitions, instances, groups)
        {
            StringEncoding = encoding.WebName,
            StringBytes = encoding.IsSingleByte ? Enumerable.Range(0, 256).Select(i => DecodeByte(encoding, (byte)i)).ToArray() : null,
        };
    }

    private static string? DecodeByte(Encoding encoding, byte value)
    {
        try { return encoding.GetString([value]); }
        catch (DecoderFallbackException) { return null; }
    }

    internal ContractCatalog WithTransport(ExportCatalog catalog)
    {
        var properties = catalog.Layout.Properties.ToLookup(p => (p.Device, p.Property));
        var commands = (catalog.Commands?.Table ?? []).ToDictionary(c => (c.Device, c.Name));
        return this with
        {
            Instances = [.. Instances.Select(instance => instance with
            {
                Entities = [.. instance.Entities.Select(entity => entity with
                {
                    Properties = entity.Properties.ToDictionary(p => p.Key, p =>
                    {
                        var key = (InstanceTransport(instance.Id), MemberTransport(entity.Key, p.Key));
                        return p.Value with { Placement = properties[key].SingleOrDefault(), WriteCommand = commands.GetValueOrDefault(key)?.Id };
                    }),
                    Commands = entity.Commands.ToDictionary(c => c.Key, c => c.Value with
                    {
                        CommandId = commands.GetValueOrDefault((InstanceTransport(instance.Id), MemberTransport(entity.Key, c.Key)))?.Id,
                    }),
                })],
                Input = instance.Input?.WithTransport(instance, key => properties[(InstanceTransport(instance.Id), key)].SingleOrDefault()),
            })],
            Groups = [.. Groups.Select(group => group with
            {
                Commands = [.. group.Commands.Select(command => command with
                {
                    CommandId = commands.GetValueOrDefault((GroupTransport(group.Id),
                        GroupCommandTransport(command.ContractId, command.EntityKey, command.Name)))?.Id,
                })],
            })],
        };
    }

    private static CatalogContractValue Value(ContractValueBinding value)
    {
        var iecType = value.Type switch
        {
            BuiltinTypeSymbol b => b.IecName,
            EnumTypeSymbol e => e.Underlying.IecName,
            StringTypeSymbol s => $"STRING[{s.Capacity}]",
            _ => null,
        };
        return new CatalogContractValue(value.Definition.Name, value.Definition.Description, value.Definition.Type,
            value.Type.DisplayName, iecType, value.Unit, value.Min, value.Max, value.Step,
            [.. value.Options.Select(option => new CatalogContractOption(option.Symbol, option.Code, option.Value))])
        {
            StringCapacity = (value.Type as StringTypeSymbol)?.Capacity,
        };
    }
}

public sealed record CatalogExposure(string Id, string Path, string? Name, string? Area, string? DeviceId, string Strategy,
    IReadOnlyList<CatalogContractEntity> Entities)
{
    /// <summary>D-105: values Home Assistant writes to the instance with one request.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CatalogInput? Input { get; init; }
}

/// <summary>D-105: the input block, its values in memory order and the counter right after them.</summary>
public sealed record CatalogInput(string MarkSource, IReadOnlyList<CatalogInputValue> Values)
{
    public CatalogPlacement? Mark { get; init; }

    internal CatalogInput WithTransport(CatalogExposure instance, Func<string, CatalogPlacement?> placement)
    {
        var resolved = this with
        {
            Mark = placement(ContractCatalog.InputMarkTransport),
            Values = [.. Values.Select(value => value with
            {
                Placement = placement(ContractCatalog.MemberTransport(value.Key, instance.Entities.Single(e => e.Key == value.Key).Properties.Single().Key)),
            })],
        };
        var cells = resolved.Values.Select(v => v.Placement).Append(resolved.Mark).ToArray();
        if (cells.All(c => c is null)) return resolved;   // the logical catalog has no layout
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { Bit: null } cell || cell.Segment != cells[0]!.Segment || i > 0 && cell.Offset != cells[i - 1]!.Offset + cells[i - 1]!.Size)
                throw new InvalidOperationException($"the input block of '{instance.Id}' is not contiguous");
        }

        return resolved;
    }
}

public sealed record CatalogInputValue(string Key, string Source, CatalogContractValue Value)
{
    public CatalogPlacement? Placement { get; init; }
}

public sealed record CatalogContractEntity(string Key, string ContractId, string Name, string? Description, string? HaDomain,
    string? DeviceClass, string? StateClass, IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, CatalogContractProperty> Properties, IReadOnlyDictionary<string, CatalogContractCommand> Commands)
{
    /// <summary>D-100: clients of the entity (<c>web</c>, <c>ha</c>); Home Assistant gets only entities listing <c>ha</c>.</summary>
    public IReadOnlyList<string> Clients { get; init; } = ["web", "ha"];

    internal bool ForHomeAssistant => HaDomain is not null && Clients.Contains("ha");
}

public sealed record CatalogContractProperty(string Source, string Period, string Access, CatalogContractValue Value)
{
    public CatalogPlacement? Placement { get; init; }
    public int? WriteCommand { get; init; }

    /// <summary>D-107: only in the web bindings, instead of <see cref="WriteCommand"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CatalogWebWrite>? Direct { get; init; }
}
public sealed record CatalogContractCommand(string Source, string Binding, IReadOnlyList<CatalogContractValue> Parameters)
{
    public int? CommandId { get; init; }

    /// <summary>D-107: only in the web bindings, instead of <see cref="CommandId"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CatalogWebWrite>? Direct { get; init; }
}

/// <summary>D-107: a form field of the PLC web server and what the page posts there: a parameter of the command, or a constant.</summary>
public sealed record CatalogWebWrite(string Field, string? Parameter, double? Value);

public sealed record CatalogContractValue(string? Name, string? Description, ContractValueType Type, string TaktType, string? IecType,
    string? Unit, double? Min, double? Max, double? Step, IReadOnlyList<CatalogContractOption> Options)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StringCapacity { get; init; }
}
public sealed record CatalogContractOption(string Symbol, string Code, long Value);
public sealed record CatalogEntityGroup(string Id, string Name, string? Area, IReadOnlyList<string> Members, IReadOnlyList<CatalogGroupCommand> Commands);
public sealed record CatalogGroupCommand(string ContractId, string EntityKey, string Name, IReadOnlyList<CatalogContractValue> Parameters)
{
    public int? CommandId { get; init; }
}
