using Takt.Compiler.Exports;

namespace Takt.Cli;

/// <summary>
/// Editor data of the shared web / Home Assistant export (D-088, block 8): the attributes with their targets and named
/// arguments, the device profiles from <see cref="DeviceProfiles"/> and the segments of the project. The VS Code extension builds
/// completion and hover from it; the checks themselves stay in the compiler (TK5013–TK5017 come with the diagnostics).
/// </summary>
public static class EditorExports
{
    public sealed record Argument(string Name, string Documentation, IReadOnlyList<string> Values);

    /// <param name="Positional">Documentation of the positional argument (profile or property name), or null.</param>
    public sealed record Attribute(string Name, string Target, string Documentation, string? Positional, IReadOnlyList<Argument> Arguments,
        bool BareSnippet = false);

    public sealed record Property(string Name, string Value, bool Required, bool Status, bool Control);

    public sealed record Parameter(string Name, string Value, bool Required);

    public sealed record Command(string Name, bool Required, IReadOnlyList<Parameter> Parameters);

    public sealed record Profile(string Name, string? HaPlatform, string? HaAttribute, IReadOnlyList<Property> Properties, IReadOnlyList<Command> Commands);

    public sealed record Segment(string Name, int Period);

    public sealed record Catalog(IReadOnlyList<Attribute> Attributes, IReadOnlyList<Profile> Profiles, IReadOnlyList<Segment> Segments,
        IReadOnlyList<Contract> Contracts);

    public sealed record Contract(string Id, string Attribute, string? Name, string? Description, string? HaDomain, bool Composite,
        IReadOnlyList<Property> Properties, IReadOnlyList<Command> Commands);

    private static readonly Argument SegmentArgument = new("Segment",
        "Export segment (a name from \"export\": { \"segments\" } of the project); default: the instance, the type, then the first segment.", []);

    private static readonly Argument[] PropertyArguments =
    [
        new("Min", "Lowest value a command may set (numeric literal in the range of the property type).", []),
        new("Max", "Highest value a command may set (numeric literal in the range of the property type).", []),
        new("Unit", "Unit shown by the clients, e.g. \"%\"; not for bool.", []),
        SegmentArgument,
    ];

    private static readonly Argument[] EntityArguments =
    [
        new("Name", "Name of the Home Assistant entity.", []),
        new("Id", "Entity id: lower-case letters, digits, '_' and '-'.", []),
    ];

    /// <summary>The export attributes. Argument names are the ones the compiler accepts (EditorExportsTests checks it).</summary>
    public static IReadOnlyList<Attribute> Attributes { get; } =
    [
        new(DeviceExports.DeviceAttribute, "type",
            "Groups the entities of an exposed instance. With a profile argument, it declares a device for the original shared export.",
            "Profile name from the compiler table, e.g. \"light\" or \"cover\".",
            [
                new("Strategy", "Storage strategy of the instances: \"full\" (the whole instance is read) or \"split\" (only the property cells); default from the project.", ["full", "split"]),
                SegmentArgument,
            ], BareSnippet: true),
        new(DeviceExports.StatusAttribute, "property with a getter",
            "Read-only property of a [Device] type: the clients read the getter value.",
            "Property name of the profile.", PropertyArguments),
        new(DeviceExports.ControlAttribute, "property with a getter and a setter",
            "Read and write property of a [Device] type: the clients read the getter value and commands call the setter.",
            "Property name of the profile.", PropertyArguments),
        new(DeviceExports.CommandAttribute, "void method with value parameters",
            "Command of a [Device] type without a stored value; the method parameters are the command arguments.",
            "Command name of the profile.", []),
        new(DeviceExports.WebAttribute, "instance of a [Device] type",
            "Selects the instance (or each element of a fixed-length component array) for the static web page.",
            null,
            [
                new("Name", "Name shown on the page.", []),
                new("Id", "Web id; default: the instance path. Not allowed on an array.", []),
                SegmentArgument,
            ]),
        new("HaLight", "instance of a [Device(\"light\")] type, or a member instance with 'bool state'",
            "Home Assistant light. On a [Device(\"light\")] type it binds the profile properties to one entity; otherwise it binds 'bool state' (entities.json version 1).",
            null, [.. EntityArguments, SegmentArgument]),
        new("HaCover", "instance of a [Device(\"cover\")] type",
            "Home Assistant cover bound to the properties and commands of the cover profile.",
            null, [.. EntityArguments, new("DeviceClass", "Device class of the Home Assistant cover, e.g. \"blind\".", []), SegmentArgument]),
    ];

    public static IReadOnlyList<Profile> Profiles { get; } = [.. DeviceProfiles.All.Values
        .OrderBy(p => p.Name, StringComparer.Ordinal)
        .Select(p => new Profile(p.Name, p.HaPlatform?.ToString().ToLowerInvariant(), p.HaAttribute,
            [.. p.Properties.Select(r => new Property(r.Name, Value(r.Value), r.Required, r.AllowStatus, r.AllowControl))],
            [.. p.Commands.Select(c => new Command(c.Name, c.Required, [.. c.Parameters.Select(a => new Parameter(a.Name, Value(a.Value), a.Required))]))]))];

    public static Catalog For(ExportOptions options, EntityContracts? library = null)
    {
        var metadata = new Argument[] { new("Name", "Display name.", []), new("Id", "Stable local entity key.", []) };
        Argument[] values = [.. PropertyArguments.Where(a => a.Name != "Segment"), new("Step", "Positive step for a numeric control.", [])];
        var attributes = new Attribute[]
        {
            new(EntityContracts.Expose, "program instance, reference group or standalone global",
                "Publishes the entities declared for this instance.", "Stable instance id.",
                [.. metadata, new("Area", "Area containing the instance.", [])], BareSnippet: true),
            new(EntityContracts.Bind, "contract property, field or method",
                "Binds a member of the main or a named entity to a contract key.", "Contract key, e.g. Position or vent.Percentage.", values),
            new(EntityContracts.Entity, "nested component", "Imports the main entity of the nested component.", null, metadata),
            new(EntityContracts.Full, "exposed instance", "Reads stored component data in a single block.", null, []),
            new(EntityContracts.Split, "exposed instance", "Places readable values in separate polling segments.", null, []),
            new(EntityContracts.Fast, "exposed instance or readable member", "Selects the fast polling segment.", null, []),
            new(EntityContracts.Slow, "exposed instance or readable member", "Selects the slow polling segment.", null, []),
            new(EntityContracts.Input, "number or enum field of an exposed component",
                "Value written directly by Home Assistant (action takt.write_block) and read by the web.", null,
                [new("Name", "Display name.", []), new("Description", "Description for catalog clients.", []),
                    new("DeviceClass", "Home Assistant device class.", []), .. values]),
            new(EntityContracts.InputMark, "byte field of a component with [Input] fields",
                "Counter that changes with every block written by Home Assistant.", null, []),
            new(EntityContracts.Checked, "command, writable member, component type or exposed instance",
                "The PLC checks and confirms the commands; Home Assistant does not write them directly.", null, []),
        };
        var contracts = (library ?? EntityContracts.Standard).Definitions.ToArray();
        return new Catalog([.. Attributes, .. attributes, .. contracts.GroupBy(c => c.Attribute, StringComparer.Ordinal).Select(group =>
        {
            var first = group.First();
            var composite = group.Any(c => c.IsComposite);
            var target = composite ? "component type or nested component"
                : group.Any(c => c.IsSimpleCommand) ? "method or nested component" : "value or nested component";
            return new Attribute(first.Attribute, target, first.Description ?? first.Name ?? first.Id,
                composite ? "Local key of a secondary composite entity." : null,
                [.. metadata, new("Description", "Description for catalog clients.", []),
                    new("DeviceClass", "Home Assistant device class.", []),
                    new("StateClass", "Statistics class of a numeric sensor.", ["measurement", "total", "total_increasing"]),
                    .. (group.Any(c => c.IsSimpleProperty) ? values : [])], BareSnippet: true);
        })], Profiles, [.. options.Segments.Select(s => new Segment(s.Name, s.Period))],
            [.. contracts.Select(c => new Contract(c.Id, c.Attribute, c.Name, c.Description, c.HaDomain, c.IsComposite,
                [.. c.Properties.Select(p => new Property(p.Key, Value(p.Value.Type), p.Value.Required, true, p.Value.Access == ContractAccess.ReadWrite))],
                [.. c.Commands.Select(m => new Command(m.Key, m.Value.Required,
                    [.. m.Value.Parameters.Select(p => new Parameter(p.Name!, Value(p.Type), true))]))]))]);
    }

    private static string Value(ContractValueType type) => type.ToString().ToLowerInvariant();

    private static string Value(ExportValueKind kind) => kind switch
    {
        ExportValueKind.Bool => "bool",
        ExportValueKind.Integer => "integer",
        _ => "number",
    };
}
