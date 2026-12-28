using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax;

namespace Takt.Compiler.Exports;

public enum ContractValueType
{
    Bool, Integer, Number, String, Enum, Duration, Time, Date,
    [JsonStringEnumMemberName("datetime")] DateTime,
}

public enum ContractAccess { Read, ReadWrite }

public abstract record ContractValue
{
    public required ContractValueType Type { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Unit { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public IReadOnlyDictionary<string, string>? Options { get; init; }

    public bool Accepts(TypeSymbol type) => Type switch
    {
        ContractValueType.Bool => type == BuiltinTypeSymbol.Bool,
        ContractValueType.Integer => type is BuiltinTypeSymbol { IsInteger: true },
        ContractValueType.Number => type is BuiltinTypeSymbol { IsNumeric: true },
        ContractValueType.String => type is StringTypeSymbol { IsTracked: false },
        ContractValueType.Enum => type is EnumTypeSymbol,
        ContractValueType.Duration => type == BuiltinTypeSymbol.Time,
        ContractValueType.Time => type == BuiltinTypeSymbol.TimeOfDay,
        ContractValueType.Date => type == BuiltinTypeSymbol.Date,
        ContractValueType.DateTime => type == BuiltinTypeSymbol.DateAndTime,
        _ => false,
    };
}

public sealed record ContractProperty : ContractValue
{
    public ContractAccess Access { get; init; }
    public bool Required { get; init; } = true;
    public double? DefaultMin { get; init; }
    public double? DefaultMax { get; init; }
}

public sealed record ContractParameter : ContractValue;

public sealed record ContractWrite
{
    public required string Property { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Value { get; init; }
    public string? Parameter { get; init; }
}

public sealed record ContractCommand
{
    public bool Required { get; init; } = true;
    public string? Name { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<ContractParameter> Parameters { get; init; } = [];
    public ContractWrite? Write { get; init; }
}

public sealed record ContractFeature
{
    public required IReadOnlyList<string> Members { get; init; }
    public IReadOnlyList<string> Requires { get; init; } = [];
}

public sealed record EntityContract
{
    public required int SchemaVersion { get; init; }
    public required string Id { get; init; }
    public required string Attribute { get; init; }
    public string? HaDomain { get; init; }
    public string? DeviceClass { get; init; }
    public string? StateClass { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public IReadOnlyDictionary<string, ContractProperty> Properties { get; init; } = FrozenDictionary<string, ContractProperty>.Empty;
    public IReadOnlyDictionary<string, ContractCommand> Commands { get; init; } = FrozenDictionary<string, ContractCommand>.Empty;
    public IReadOnlyDictionary<string, ContractFeature> Features { get; init; } = FrozenDictionary<string, ContractFeature>.Empty;

    [JsonIgnore]
    public bool IsSimpleProperty => Properties.Count == 1 && Commands.Count == 0 && Properties.Single().Value.Required;
    [JsonIgnore]
    public bool IsSimpleCommand => Commands.Count == 1 && Properties.Count == 0 && Commands.Single().Value.Required;
    [JsonIgnore]
    public bool IsComposite => !IsSimpleProperty && !IsSimpleCommand;
}

/// <summary>Validated contract definitions for one compilation, indexed by the attribute used in source.</summary>
public sealed class EntityContracts
{
    public const string Expose = "Expose";
    public const string Bind = "Bind";
    public const string Entity = "Entity";
    public const string Full = "Full";
    public const string Split = "Split";
    public const string Fast = "Fast";
    public const string Slow = "Slow";
    /// <summary>D-105: a field Home Assistant writes directly, as a part of the block of its instance.</summary>
    public const string Input = "Input";
    /// <summary>D-105: the counter Home Assistant changes with every write of the block.</summary>
    public const string InputMark = "InputMark";
    /// <summary>D-106: the commands go through the dispatcher even when they only assign.</summary>
    public const string Checked = "Checked";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters =
        {
            new JsonStringEnumConverter<ContractValueType>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ContractAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
        },
    };

    private static readonly Regex ContractId = new(@"\A[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Identifier = new(@"\A[a-zA-Z_][a-zA-Z0-9_]*\z", RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Lazy<EntityContracts> StandardLibrary = new(() => new(ReadStandard()));

    private readonly FrozenDictionary<string, IReadOnlyList<EntityContract>> _attributes;
    private readonly IReadOnlyList<(EntityContract Contract, string Source)> _definitions;

    private EntityContracts(IEnumerable<(EntityContract Contract, string Source)> definitions)
    {
        _definitions = definitions.OrderBy(d => d.Contract.Id, StringComparer.Ordinal).ToArray();
        foreach (var group in _definitions.GroupBy(d => d.Contract.Id, StringComparer.Ordinal))
        {
            if (group.Skip(1).FirstOrDefault() is { Source: not null } duplicate)
                throw Invalid(duplicate.Source, $"duplicate contract id '{group.Key}' also defined by {group.First().Source}");
        }

        foreach (var group in _definitions.GroupBy(d => d.Contract.Attribute, StringComparer.Ordinal))
        {
            var entries = group.ToArray();
            for (var i = 0; i < entries.Length; i++)
                for (var j = 0; j < i; j++)
                    if (Overlap(entries[i].Contract, entries[j].Contract))
                        throw Invalid(entries[i].Source, $"attribute '{group.Key}' overlaps contract '{entries[j].Contract.Id}' from {entries[j].Source}");
        }

        _attributes = _definitions.GroupBy(d => d.Contract.Attribute, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<EntityContract>)g.Select(d => d.Contract).ToArray(), StringComparer.Ordinal);
    }

    public static EntityContracts Standard => StandardLibrary.Value;
    public IEnumerable<EntityContract> Definitions => _definitions.Select(d => d.Contract);
    public IReadOnlyList<EntityContract> ForAttribute(string attribute) => _attributes.GetValueOrDefault(attribute) ?? [];
    public bool HasAttribute(string attribute) => _attributes.ContainsKey(attribute);

    public static EntityContracts Load(IEnumerable<string> files)
    {
        var custom = files.Select(path => (Read(File.ReadAllBytes(path), path, standard: false), path)).ToArray();
        return custom.Length == 0 ? Standard : new EntityContracts(Standard._definitions.Concat(custom));
    }

    internal static bool IsIdentifier(string value) =>
        Identifier.IsMatch(value) && SyntaxParser.Parse($"global int {value};").Success;

    private static bool Overlap(EntityContract a, EntityContract b)
    {
        if (a.IsComposite && b.IsComposite || a.IsSimpleCommand && b.IsSimpleCommand) return true;
        if (!a.IsSimpleProperty || !b.IsSimpleProperty) return false;
        var x = a.Properties.Single().Value.Type;
        var y = b.Properties.Single().Value.Type;
        return x == y || x is ContractValueType.Integer or ContractValueType.Number && y is ContractValueType.Integer or ContractValueType.Number;
    }

    private static IEnumerable<(EntityContract, string)> ReadStandard()
    {
        var assembly = typeof(EntityContracts).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Takt.Contracts.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            yield return (Read(bytes.ToArray(), resource, standard: true), resource);
        }
    }

    private static EntityContract Read(byte[] data, string source, bool standard)
    {
        try
        {
            ReadOnlySpan<byte> bytes = data;
            if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
            var contract = JsonSerializer.Deserialize<EntityContract>(Utf8.GetString(bytes), Json)
                ?? throw Invalid(source, "expected a JSON object");
            Validate(contract, source, standard);
            return contract;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            throw Invalid(source, ex.Message);
        }
    }

    private static InvalidDataException Invalid(string source, string reason) => new($"{source}: {reason}");

    private static void Validate(EntityContract contract, string source, bool standard)
    {
        void Check(bool condition, string message)
        {
            if (!condition) throw Invalid(source, message);
        }

        Check(contract.SchemaVersion == 1, "schemaVersion must be 1");
        Check(ContractId.IsMatch(contract.Id), "invalid contract id");
        Check(standard || !contract.Id.StartsWith("takt.", StringComparison.Ordinal), "the 'takt.' prefix belongs to the standard library");
        Check(IsIdentifier(contract.Attribute) && !SemanticAnalyzer.IsBuiltinAttribute(contract.Attribute),
            $"contract attribute '{contract.Attribute}' is invalid or reserved");
        Check(contract.Properties.Count + contract.Commands.Count > 0, "the contract must have at least one member");
        Check(!contract.Properties.Keys.Intersect(contract.Commands.Keys, StringComparer.Ordinal).Any(), "property and command keys overlap");

        void ValidateValue(string key, ContractValue value, double? defaultMin = null, double? defaultMax = null)
        {
            var numeric = value.Type is ContractValueType.Number or ContractValueType.Integer or ContractValueType.Duration;
            var whole = value.Type is ContractValueType.Integer or ContractValueType.Duration;
            foreach (var number in new[] { value.Min, value.Max, value.Step, defaultMin, defaultMax }.OfType<double>())
                Check(numeric && double.IsFinite(number) && (!whole || double.IsInteger(number)), $"invalid numeric metadata for '{key}'");
            Check(value.Unit is null || numeric, $"unit requires a numeric value in '{key}'");
            Check(value.Min <= value.Max || value.Min is null || value.Max is null, $"inverted limits for '{key}'");
            Check(defaultMin <= defaultMax || defaultMin is null || defaultMax is null, $"inverted default limits for '{key}'");
            Check(value.Step is null or > 0, $"step must be positive in '{key}'");
            if (value.Options is { } options)
                Check(value.Type == ContractValueType.Enum && options.Keys.All(IsIdentifier)
                    && options.Values.All(code => !string.IsNullOrEmpty(code))
                    && options.Values.Distinct(StringComparer.Ordinal).Count() == options.Count, $"invalid enum options for '{key}'");
        }

        foreach (var (key, property) in contract.Properties)
        {
            Check(IsIdentifier(key) && property is not null, $"invalid property '{key}'");
            Check(property!.Access == ContractAccess.ReadWrite || property.DefaultMin is null && property.DefaultMax is null,
                $"default limits require readWrite access in '{key}'");
            Check(property.Type != ContractValueType.String || property.Access == ContractAccess.Read,
                $"string property '{key}' must be read-only");
            ValidateValue(key, property, property.DefaultMin, property.DefaultMax);
        }

        foreach (var (key, command) in contract.Commands)
        {
            Check(IsIdentifier(key) && command is not null, $"invalid command '{key}'");
            var names = new HashSet<string>(StringComparer.Ordinal);
            Check(command!.Parameters.Count <= 6, $"command '{key}' exceeds the 6 argument limit");
            foreach (var parameter in command.Parameters)
            {
                Check(parameter?.Name is { } name && IsIdentifier(name) && names.Add(name), $"invalid or duplicate parameter in '{key}'");
                Check(parameter!.Type != ContractValueType.String, $"string command parameter '{key}.{parameter.Name}' is unsupported");
                ValidateValue($"{key}.{parameter.Name}", parameter);
            }

            if (command.Write is not { } write) continue;
            Check(contract.Properties.TryGetValue(write.Property, out var property), $"write in '{key}' refers to an unknown property");
            Check(property!.Type != ContractValueType.String, $"string command target '{key}' is unsupported");
            if (write.Parameter is not null)
                Check(command.Parameters.Count == 1 && write.Parameter == command.Parameters[0].Name
                    && command.Parameters[0].Type == property!.Type && write.Value.ValueKind == JsonValueKind.Undefined,
                    $"write in '{key}' must refer to its single compatible parameter");
            else
                Check(command.Parameters.Count == 0 && ValidConstant(write.Value, property!),
                    $"write in '{key}' must supply a compatible constant to a command without parameters");
        }

        var memberKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, feature) in contract.Features)
        {
            Check(IsIdentifier(key) && feature is { Members.Count: > 0 }, $"invalid feature '{key}'");
            foreach (var member in feature!.Members)
                Check(member is not null && memberKeys.Add(member) && (contract.Properties.GetValueOrDefault(member) is { Required: false }
                    || contract.Commands.GetValueOrDefault(member) is { Required: false }), $"feature '{key}' has an invalid or repeated optional member '{member}'");
            foreach (var required in feature.Requires)
                Check(required is not null && (contract.Properties.ContainsKey(required) || contract.Commands.ContainsKey(required)),
                    $"feature '{key}' requires unknown member '{required}'");
        }

        Check(contract.DeviceClass is null || ContractHaMetadata.AcceptsDeviceClass(contract, contract.DeviceClass),
            $"device class '{contract.DeviceClass}' is incompatible with domain '{contract.HaDomain}'");
        Check(contract.StateClass is null || ContractHaMetadata.AcceptsStateClass(contract, contract.StateClass),
            $"state class '{contract.StateClass}' requires a numeric sensor");
    }

    private static bool ValidConstant(JsonElement value, ContractProperty property)
    {
        switch (property.Type)
        {
            case ContractValueType.Bool:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            case ContractValueType.Integer or ContractValueType.Number or ContractValueType.Duration:
                return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
                    && (property.Type == ContractValueType.Number || double.IsInteger(number))
                    && number >= (property.Min ?? double.MinValue) && number <= (property.Max ?? double.MaxValue);
            default:
                if (value.ValueKind != JsonValueKind.String) return false;
                var text = value.GetString()!;
                return property.Type switch
                {
                    ContractValueType.String => !text.Contains('\0'),
                    ContractValueType.Enum => text.Length > 0 && (property.Options is null || property.Options.Values.Contains(text)),
                    ContractValueType.Time => TimeOnly.TryParseExact(text, ["HH:mm:ss", "HH:mm:ss.fff"],
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                    ContractValueType.Date => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                    ContractValueType.DateTime => DateTime.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.fff"],
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                    _ => false,
                };
        }
    }
}
