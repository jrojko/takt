using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Exports;

/// <summary>How an exported member is exposed: read (<c>[Status]</c>), read and write (<c>[Control]</c>) or an action (<c>[Command]</c>).</summary>
public enum DeviceExportMemberKind
{
    Status,
    Control,
    Command,
}

/// <summary>Storage strategy of an exported instance (D-088); <see cref="ProjectDefault"/> leaves it to <c>.taktproj</c>.</summary>
public enum ExportStrategy
{
    ProjectDefault,
    Full,
    Split,
}

/// <summary>Where the value of a readable property comes from.</summary>
public enum PropertySourceKind
{
    /// <summary>The getter is <c>get =&gt; field</c> of the same type: reading the field is the same as calling the getter.</summary>
    Field,

    /// <summary>The getter is <c>get =&gt; port</c> of the same type: the value lives where the port is bound.</summary>
    Port,

    /// <summary>Any other getter: the value exists only when the getter is evaluated.</summary>
    Computed,
}

[Flags]
public enum ExportTargets
{
    None = 0,
    Web = 1,
    HomeAssistant = 2,
}

/// <summary>
/// Source of a readable property. <see cref="Member"/> is the <see cref="FieldSymbol"/> or <see cref="PortSymbol"/> of the device
/// type for <see cref="PropertySourceKind.Field"/> and <see cref="PropertySourceKind.Port"/>, null for a computed getter.
/// </summary>
public sealed record PropertySource(PropertySourceKind Kind, VariableSymbol? Member);

/// <summary>
/// An exported member of a device type (D-088). A property has a <see cref="Getter"/> always, <see cref="Setter"/>
/// for control. A command is a method (<see cref="Method"/>) whose parameters are the arguments of the command.
/// <see cref="SetterField"/> is set when the setter is exactly <c>set =&gt; field = value</c>.
/// </summary>
public sealed record DeviceExportMember(
    string Name,
    DeviceExportMemberKind Kind,
    string Member,
    TypeSymbol? Type,
    MethodSymbol? Getter,
    MethodSymbol? Setter,
    MethodSymbol? Method,
    PropertySource? Source,
    FieldSymbol? SetterField,
    double? Min,
    double? Max,
    string? Unit,
    string? Segment,
    SourceSpan Location)
{
    public bool CanRead => Kind != DeviceExportMemberKind.Command;

    public bool CanWrite => Kind != DeviceExportMemberKind.Status;

    /// <summary>Parameters of a command (empty for status and control properties).</summary>
    public IReadOnlyList<ParameterSymbol> Parameters => Method?.Parameters ?? [];
}

/// <summary>A component type marked <c>[Device("profile")]</c> with its checked exported members in declaration order.</summary>
public sealed record DeviceType(
    ComponentTypeSymbol Type,
    DeviceProfile Profile,
    ExportStrategy Strategy,
    string? Segment,
    ImmutableArray<DeviceExportMember> Members,
    SourceSpan Location)
{
    public DeviceExportMember? Member(string name) => Members.FirstOrDefault(r => r.Name == name);

    /// <summary>Status and control properties (state values).</summary>
    public IEnumerable<DeviceExportMember> States => Members.Where(r => r.Kind != DeviceExportMemberKind.Command);

    public IEnumerable<DeviceExportMember> Commands => Members.Where(r => r.Kind == DeviceExportMemberKind.Command);
}

/// <summary>Selection of an instance for the web: a stable id (explicit, or the instance path) and an optional label.</summary>
public sealed record DeviceWeb(string Id, string? Name, bool IsExplicitId);

/// <summary>Home Assistant entity of a profile binding (<c>[HaLight]</c>, <c>[HaCover]</c> on a device instance).</summary>
public sealed record DeviceEntity(string Id, string Name, HaPlatform Platform, string? DeviceClass);

/// <summary>An instance selected for the web and/or Home Assistant, one per element of a component array.</summary>
public sealed record DeviceInstance(
    ImmutableArray<PathSegment> Path,
    DeviceType Device,
    FieldSymbol Declaration,
    DeviceWeb? Web,
    DeviceEntity? Ha,
    string? Segment,
    SourceSpan Location)
{
    /// <summary>The instance path as in <c>.pub</c>: <c>House.lights[1]</c>.</summary>
    public string Symbol => PublicExports.Format(Path);

    public ExportTargets Targets => (Web is null ? ExportTargets.None : ExportTargets.Web)
                                    | (Ha is null ? ExportTargets.None : ExportTargets.HomeAssistant);

    /// <summary>Segment of a property of this instance: the property's own, else the instance's, else the type's; null = first segment.</summary>
    public string? SegmentOf(DeviceExportMember exportedMember) => exportedMember.Segment ?? Segment ?? Device.Segment;
}

/// <summary>
/// Declarative model of the shared web / Home Assistant export (D-088): device types with their exported members and the selected
/// instances. It is the result of analysis only; layout, mirror and outputs use it in later stages. Types without
/// <c>[Device]</c> and instances without a selection do not appear in it.
/// </summary>
public sealed class DeviceExports
{
    public const string DeviceAttribute = "Device";
    public const string StatusAttribute = "Status";
    public const string ControlAttribute = "Control";
    public const string CommandAttribute = "Command";
    public const string WebAttribute = "Web";

    private readonly Dictionary<ComponentTypeSymbol, DeviceType> _types = [];
    private readonly List<DeviceInstance> _instances = [];
    private DiagnosticBag _d = new();
    private ExportOptions _options = ExportOptions.Default;

    private DeviceExports()
    {
    }

    /// <summary>Checked device types (types whose <c>[Device]</c> names a known profile).</summary>
    public IReadOnlyDictionary<ComponentTypeSymbol, DeviceType> Types => _types;

    /// <summary>Selected instances in walk order of the program tree.</summary>
    public IReadOnlyList<DeviceInstance> Instances => _instances;

    public bool IsEmpty => _instances.Count == 0;

    public static readonly DeviceExports Empty = new();

    /// <summary>
    /// Checks device types, exported members and instance selections; diagnostics go to <paramref name="diagnostics"/>.
    /// <paramref name="entities"/> are the HA entities of the other attributes (<see cref="PublicExports"/>) for id collisions.
    /// </summary>
    public static DeviceExports Compute(Compilation c, DiagnosticBag? diagnostics = null, IReadOnlyList<HaEntity>? entities = null)
    {
        var e = new DeviceExports { _d = diagnostics ?? new DiagnosticBag(), _options = c.Options.Export };
        e.Run(c, entities ?? []);
        return e;
    }

    /// <summary>The <c>[Device]</c> attribute of a type, or null.</summary>
    internal static AttributeNode? DeviceOf(ComponentTypeSymbol type) =>
        type.IsProgram ? null : type.Attributes.FirstOrDefault(a => a.Name.FullName == DeviceAttribute);

    /// <summary>The profile named by <c>[Device]</c> of a type, or null (no attribute, or an unknown profile).</summary>
    internal static DeviceProfile? ProfileOf(TypeSymbol type) =>
        type is ComponentTypeSymbol c && DeviceOf(c) is { } device && Positional(device) is { } name ? DeviceProfiles.Find(name) : null;

    /// <summary>Is <paramref name="ha"/> a profile binding: <c>[HaCover]</c> always, <c>[HaLight]</c> on a <c>[Device]</c> type.</summary>
    internal static bool IsProfileBinding(AttributeNode ha, TypeSymbol type) =>
        ha.Name.FullName == SemanticAnalyzer.HaCoverAttribute
        || (ha.Name.FullName == SemanticAnalyzer.HaLightAttribute && type is ComponentTypeSymbol c && DeviceOf(c) is not null);

    private void Run(Compilation c, IReadOnlyList<HaEntity> entities)
    {
        foreach (var t in c.Types.Where(t => !t.IsProgram && t.Group is null))
        {
            CheckType(t);
        }

        foreach (var t in c.Types)
        {
            foreach (var f in t.Fields) CheckSelection(f);
        }

        if (c.Program is { } program)
        {
            Walk(program, [new PathSegment(program.PublicRootName)], []);
        }

        CheckIds(entities);
    }

    // --- types and exported members ------------------------------------------------------------------------

    private void CheckType(ComponentTypeSymbol t)
    {
        var device = DeviceOf(t);
        var marked = ExportMembers(t).ToList();
        if (device is { Arguments.Length: 0 } && marked.Count == 0) return;
        if (device is null)
        {
            foreach (var (_, attribute) in marked)
            {
                _d.Error(DeviceMemberError, attribute.Name.Span, ExportMemberName(attribute) ?? "?", t.FullName,
                    $"[{attribute.Name.FullName}] requires [Device(\"profile\")] on the type");
            }

            return;
        }

        var profileName = Positional(device);
        if (profileName is null || device.Arguments.Count(a => a.Name is null) != 1)
        {
            _d.Error(AttributeArgumentError, device.Span, DeviceAttribute, "requires one positional profile name (Device(\"light\"))");
            return;
        }

        var strategy = ExportStrategy.ProjectDefault;
        string? segment = null;
        foreach (var arg in device.Arguments.Where(a => a.Name is not null))
        {
            switch (arg.Name!.Text)
            {
                case "Strategy":
                    switch (StringValue(arg))
                    {
                        case "full": strategy = ExportStrategy.Full; break;
                        case "split": strategy = ExportStrategy.Split; break;
                        default:
                            _d.Error(AttributeArgumentError, arg.Value.Span, DeviceAttribute, "'Strategy' must be \"full\" or \"split\"");
                            break;
                    }

                    break;
                case "Segment":
                    segment = SegmentValue(arg, DeviceAttribute);
                    break;
                default:
                    _d.Error(AttributeArgumentError, arg.Name.Span, DeviceAttribute, $"unknown argument '{arg.Name.Text}'");
                    break;
            }
        }

        if (DeviceProfiles.Find(profileName) is not { } profile)
        {
            _d.Error(DeviceTypeError, PositionalSpan(device), t.FullName,
                $"unknown profile '{profileName}' (known: {string.Join(", ", DeviceProfiles.All.Keys.Order(StringComparer.Ordinal))})");
            return;
        }

        var exportedMembers = new List<DeviceExportMember>();
        var seen = new Dictionary<string, DeviceExportMember>(StringComparer.Ordinal);
        foreach (var (member, attribute) in marked)
        {
            if (CheckExportMember(t, profile, member, attribute) is not { } exportedMember) continue;
            if (seen.TryGetValue(exportedMember.Name, out var first))
            {
                _d.Error(DeviceMemberError, PositionalSpan(attribute), exportedMember.Name, t.FullName, $"already assigned to '{first.Member}'");
                continue;
            }

            seen[exportedMember.Name] = exportedMember;
            exportedMembers.Add(exportedMember);
        }

        // Bind after collecting all properties so declaration order cannot change command ranges.
        foreach (var command in exportedMembers.Where(m => m.Kind == DeviceExportMemberKind.Command))
        {
            var spec = profile.Command(command.Name)!;
            for (var i = 0; i < command.Parameters.Count; i++)
            {
                var parameter = command.Parameters[i];
                if (seen.TryGetValue(spec.Parameters[i].Name, out var property)
                    && (property.Min != null || property.Max != null))
                    CheckRange(parameter.Type, property.Min, property.Max, parameter.Location,
                        $"{property.Name} ({property.Type!.DisplayName}) for {command.Member}.{parameter.Name}", t);
            }
        }

        // an exported member whose own declaration is wrong is reported there, not again as missing
        var named = marked.Select(m => ExportMemberName(m.Attribute)).ToHashSet(StringComparer.Ordinal);
        foreach (var required in profile.Properties.Where(r => r.Required && !named.Contains(r.Name)))
        {
            _d.Error(DeviceTypeError, device.Name.Span, t.FullName,
                $"profile '{profile.Name}' requires property '{required.Name}' ([{(required.AllowStatus ? StatusAttribute : ControlAttribute)}(\"{required.Name}\")] property of {DeviceProfiles.Describe(required.Value)})");
        }

        foreach (var required in profile.Commands.Where(r => r.Required && !named.Contains(r.Name)))
        {
            _d.Error(DeviceTypeError, device.Name.Span, t.FullName, $"profile '{profile.Name}' requires command '{required.Name}' ([Command(\"{required.Name}\")] method)");
        }

        // D-091: an instance of strategy full is one block in one segment; a segment of a single property cannot be honoured
        if ((strategy == ExportStrategy.ProjectDefault ? _options.Strategy : strategy) == ExportStrategy.Full)
        {
            foreach (var exportedMember in exportedMembers.Where(r => r.Segment is not null))
            {
                _d.Error(DeviceMemberError, exportedMember.Location, exportedMember.Name, t.FullName,
                    $"'Segment' of a property has no meaning with export strategy 'full' (the whole instance lies in one segment); "
                    + "put 'Segment' on the type or the instance, or use Strategy = \"split\"");
            }
        }

        _types[t] = new DeviceType(t, profile, strategy, segment, [.. exportedMembers], device.Span);
    }

    /// <summary>Members with an export attribute: properties with [Status]/[Control], methods with [Command]; one attribute each.</summary>
    private IEnumerable<(Symbol Member, AttributeNode Attribute)> ExportMembers(ComponentTypeSymbol t)
    {
        foreach (var member in t.Members)
        {
            var attributes = member switch
            {
                PropertySymbol p => p.Declaration.Attributes,
                MethodSymbol { Declaration: { } m } => m.Attributes,
                _ => [],
            };
            var propertyAttributes = attributes.Where(a => a.Name.FullName is StatusAttribute or ControlAttribute or CommandAttribute).ToList();
            if (propertyAttributes.Count == 0) continue;
            if (propertyAttributes.Count > 1 && propertyAttributes[1].Name.FullName != propertyAttributes[0].Name.FullName)
            {
                _d.Error(AttributeArgumentError, propertyAttributes[1].Name.Span, propertyAttributes[1].Name.FullName,
                    $"cannot be combined with [{propertyAttributes[0].Name.FullName}] (one export attribute per member)");
            }

            // a wrong target (e.g. [Command] on a property) is reported by the attribute list check
            var valid = member is PropertySymbol
                ? propertyAttributes[0].Name.FullName is StatusAttribute or ControlAttribute
                : propertyAttributes[0].Name.FullName == CommandAttribute;
            if (valid) yield return (member, propertyAttributes[0]);
        }
    }

    private DeviceExportMember? CheckExportMember(ComponentTypeSymbol t, DeviceProfile profile, Symbol member, AttributeNode attribute)
    {
        var kind = attribute.Name.FullName switch
        {
            StatusAttribute => DeviceExportMemberKind.Status,
            ControlAttribute => DeviceExportMemberKind.Control,
            _ => DeviceExportMemberKind.Command,
        };
        var name = ExportMemberName(attribute);
        if (name is null || attribute.Arguments.Count(a => a.Name is null) != 1)
        {
            _d.Error(AttributeArgumentError, attribute.Span, attribute.Name.FullName, $"requires one positional name ({attribute.Name.FullName}(\"on\"))");
            return null;
        }

        if (!IsExportName(name))
        {
            _d.Error(AttributeArgumentError, PositionalSpan(attribute), attribute.Name.FullName,
                "an export name may contain lowercase letters, digits and '_' and starts with a letter");
            return null;
        }

        double? min = null, max = null;
        string? unit = null, segment = null;
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in attribute.Arguments.Where(a => a.Name is not null))
        {
            var argName = arg.Name!.Text;
            if (kind == DeviceExportMemberKind.Command || argName is not ("Min" or "Max" or "Unit" or "Segment"))
            {
                _d.Error(AttributeArgumentError, arg.Name.Span, attribute.Name.FullName, $"unknown argument '{argName}'");
                continue;
            }

            if (!named.Add(argName))
            {
                _d.Error(AttributeArgumentError, arg.Name.Span, attribute.Name.FullName, $"argument '{argName}' given twice");
                continue;
            }

            switch (argName)
            {
                case "Min": min = NumberValue(arg, attribute.Name.FullName); break;
                case "Max": max = NumberValue(arg, attribute.Name.FullName); break;
                case "Unit":
                    unit = StringValue(arg);
                    if (string.IsNullOrWhiteSpace(unit))
                    {
                        _d.Error(AttributeArgumentError, arg.Value.Span, attribute.Name.FullName, "'Unit' must be a non-empty string literal");
                    }

                    break;
                default: segment = SegmentValue(arg, attribute.Name.FullName); break;
            }
        }

        var at = PositionalSpan(attribute);
        if (member is MethodSymbol method)
        {
            return CheckCommand(t, profile, method, name, at, attribute.Span);
        }

        var property = (PropertySymbol)member;
        var spec = profile.Property(name);
        if (spec is null)
        {
            var hint = profile.Command(name) is not null ? $"'{name}' is a command of profile '{profile.Name}'; mark a method with [Command]" : $"not a property of profile '{profile.Name}'";
            _d.Error(DeviceMemberError, at, name, t.FullName, hint);
            return null;
        }

        var ok = true;
        if (kind == DeviceExportMemberKind.Status && !spec.AllowStatus)
        {
            _d.Error(DeviceMemberError, attribute.Name.Span, name, t.FullName, $"must be writable in profile '{profile.Name}' (use [Control])");
            ok = false;
        }
        else if (kind == DeviceExportMemberKind.Control && !spec.AllowControl)
        {
            _d.Error(DeviceMemberError, attribute.Name.Span, name, t.FullName, $"read-only in profile '{profile.Name}' (use [Status])");
            ok = false;
        }

        if (!property.Type.IsError && !DeviceProfiles.Accepts(spec.Value, property.Type))
        {
            _d.Error(DeviceMemberError, at, name, t.FullName,
                $"expects {DeviceProfiles.Describe(spec.Value)}, not property '{property.Name}' of type '{property.Type.DisplayName}'");
            ok = false;
        }

        if (kind == DeviceExportMemberKind.Control && property.Setter is null)
        {
            _d.Error(DeviceMemberError, attribute.Name.Span, name, t.FullName, $"[Control] property '{property.Name}' requires a setter (or use [Status])");
            ok = false;
        }

        if (property.Getter is null) ok = false;   // reported by the property declaration
        if ((min is not null || max is not null) && !CheckRange(property.Type, min, max, attribute.Name.Span, name, t)) ok = false;
        if (unit is not null && property.Type is BuiltinTypeSymbol { Kind: BuiltinKind.Bool })
        {
            _d.Error(DeviceMemberError, attribute.Name.Span, name, t.FullName, "a bool property has no unit");
            ok = false;
        }

        if (!ok) return null;
        return new DeviceExportMember(name, kind, property.Name, property.Type, property.Getter, kind == DeviceExportMemberKind.Control ? property.Setter : null, null,
            SourceOf(t, property), kind == DeviceExportMemberKind.Control ? SetterFieldOf(t, property) : null, min, max, unit, segment, attribute.Span);
    }

    private DeviceExportMember? CheckCommand(ComponentTypeSymbol t, DeviceProfile profile, MethodSymbol method, string name, SourceSpan at, SourceSpan span)
    {
        var spec = profile.Command(name);
        if (spec is null)
        {
            var hint = profile.Property(name) is not null ? $"'{name}' is a property of profile '{profile.Name}'; mark a property with [Status] or [Control]" : $"not a command of profile '{profile.Name}'";
            _d.Error(DeviceMemberError, at, name, t.FullName, hint);
            return null;
        }

        var ok = true;
        if (!method.ReturnsVoid && !method.ReturnType.IsError)
        {
            _d.Error(DeviceMemberError, at, name, t.FullName, $"command method '{method.Name}' must return void (the result of a command is its acceptance)");
            ok = false;
        }

        var parameters = method.Parameters;
        var required = spec.Parameters.Count(p => p.Required);
        if (parameters.Count < required || parameters.Count > spec.Parameters.Length)
        {
            var expected = spec.Parameters.Length == 0 ? "no parameters"
                : string.Join(", ", spec.Parameters.Select(p => p.Required ? p.Name : $"[{p.Name}]"));
            _d.Error(DeviceMemberError, at, name, t.FullName,
                $"method '{method.Name}' has {parameters.Count} parameter(s), profile '{profile.Name}' expects ({expected})");
            return null;
        }

        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            var specParameter = spec.Parameters[i];
            if (p.RefKind != RefKind.None)
            {
                _d.Error(DeviceMemberError, p.Location, name, t.FullName, $"parameter '{p.Name}' of a command must be passed by value (no ref, out or in)");
                ok = false;
            }
            else if (!p.Type.IsError && !DeviceProfiles.Accepts(specParameter.Value, p.Type))
            {
                _d.Error(DeviceMemberError, p.Location, name, t.FullName,
                    $"parameter '{p.Name}' ({specParameter.Name}) expects {DeviceProfiles.Describe(specParameter.Value)}, not '{p.Type.DisplayName}'");
                ok = false;
            }
        }

        return ok ? new DeviceExportMember(name, DeviceExportMemberKind.Command, method.Name, null, null, null, method, null, null, null, null, null, null, span) : null;
    }

    private bool CheckRange(TypeSymbol type, double? min, double? max, SourceSpan at, string name, ComponentTypeSymbol t)
    {
        var builtin = type switch
        {
            BuiltinTypeSymbol simple => simple,
            NominalScalarTypeSymbol n => n.Underlying,
            _ => null,
        };
        if (builtin is not { IsNumeric: true })
        {
            if (!type.IsError) _d.Error(DeviceMemberError, at, name, t.FullName, $"Min and Max need a numeric property, not '{type.DisplayName}'");
            return false;
        }

        var (low, high) = builtin.IsInteger ? ((double)builtin.IntegerRange.Min, (double)builtin.IntegerRange.Max)
            : builtin.Kind == BuiltinKind.Float ? (-(double)float.MaxValue, (double)float.MaxValue) : (double.MinValue, double.MaxValue);
        var ok = true;
        foreach (var (label, value) in new[] { ("Min", min), ("Max", max) })
        {
            if (value is not { } v) continue;
            if (v < low || v > high || (builtin.IsInteger && v != Math.Floor(v)))
            {
                _d.Error(DeviceRangeError, at, name, t.FullName,
                    $"{label} = {Format(v)} is not a value of '{type.DisplayName}' ({Format(low)} … {Format(high)})");
                ok = false;
            }
        }

        if (ok && min is { } a && max is { } b && a > b)
        {
            _d.Error(DeviceRangeError, at, name, t.FullName, $"Min = {Format(a)} is greater than Max = {Format(b)}");
            ok = false;
        }

        return ok;
    }

    private static string Format(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>
    /// The getter <c>get =&gt; member</c> (a single return of a data member or port of the same type, no conversion) reads exactly the
    /// stored value; anything else is computed.
    /// </summary>
    internal static PropertySource SourceOf(ComponentTypeSymbol t, PropertySymbol property)
    {
        if (property.Getter?.Body is { Statements: [BoundReturn { Value: BoundVariableAccess { Receiver: null, Variable: var v } }] }
            && v.Type.IsSameType(property.Type) && !v.Type.IsError)
        {
            switch (v)
            {
                case FieldSymbol f when f.Owner == t:
                    return new PropertySource(PropertySourceKind.Field, f);
                case PortSymbol p when p.Owner == t:
                    return new PropertySource(PropertySourceKind.Port, p);
            }
        }

        return new PropertySource(PropertySourceKind.Computed, null);
    }

    /// <summary>The field of a setter that is exactly <c>field = value</c>, or null.</summary>
    private static FieldSymbol? SetterFieldOf(ComponentTypeSymbol t, PropertySymbol property) =>
        property.Setter?.Body is { Statements: [BoundExpressionStatement { Expression: BoundAssignment
        {
            Target: BoundVariableAccess { Receiver: null, Variable: FieldSymbol f },
            Value: BoundVariableAccess { Receiver: null, Variable: ParameterSymbol { Ordinal: 0 } },
        } }] } && f.Owner == t && f.Type.IsSameType(property.Type) && f.IsWritable
            ? f
            : null;

    // --- instance selection ---------------------------------------------------------------------

    /// <summary>Declaration-level checks of <c>[Web]</c> and profile bindings on a field (also in types without instances).</summary>
    private void CheckSelection(FieldSymbol f)
    {
        var web = f.Attributes.FirstOrDefault(a => a.Name.FullName == WebAttribute);
        var ha = PublicExports.HaAttribute(f.Attributes) is { } h && IsProfileBinding(h, f.Type) ? h : null;
        if (web is null && ha is null) return;

        var element = f.Type is ArrayTypeSymbol array ? array.Element : f.Type;
        if (web is not null)
        {
            foreach (var arg in web.Arguments)
            {
                if (arg.Name is null)
                {
                    _d.Error(AttributeArgumentError, arg.Span, WebAttribute, "arguments must be named (Name = \"…\", Id = \"…\", Segment = \"…\")");
                }
                else if (arg.Name.Text is not ("Name" or "Id" or "Segment"))
                {
                    _d.Error(AttributeArgumentError, arg.Name.Span, WebAttribute, $"unknown argument '{arg.Name.Text}'");
                }
                else if (arg.Name.Text == "Segment")
                {
                    SegmentValue(arg, WebAttribute);
                }
                else if (StringValue(arg) is not { } text || string.IsNullOrWhiteSpace(text))
                {
                    _d.Error(AttributeArgumentError, arg.Value.Span, WebAttribute, $"'{arg.Name.Text}' must be a non-empty string literal");
                }
                else if (arg.Name.Text == "Id" && !IsEntityId(text))
                {
                    _d.Error(AttributeArgumentError, arg.Value.Span, WebAttribute, "'Id' may contain lowercase letters, digits, '_' and '-' only");
                }
            }

            if (!f.Type.IsError && (element is not ComponentTypeSymbol component || DeviceOf(component) is null))
            {
                _d.Error(DeviceInstanceError, web.Name.Span, f.Name,
                    $"[Web] expects an instance of a [Device] type, not '{f.Type.DisplayName}'");
            }
            else if (f.Type is ArrayTypeSymbol { IsPlain: false } or ArrayTypeSymbol { Length: null })
            {
                _d.Error(DeviceInstanceError, web.Name.Span, f.Name, "[Web] supports a component array with a fixed length and zero-based indices only");
            }
            else if (f.Type is ArrayTypeSymbol && Arg(web, "Id") is not null)
            {
                _d.Error(DeviceInstanceError, web.Name.Span, f.Name, "an explicit web 'Id' would be the same for all elements of the array (the default id is the path of each element)");
            }
        }

        if (ha?.Arguments.FirstOrDefault(a => a.Name?.Text == "Segment") is { } haSegment) SegmentValue(haSegment, ha.Name.FullName);
        if (web is not null && ha is not null && Arg(web, "Segment") is { } a && Arg(ha, "Segment") is { } b && a != b)
        {
            _d.Error(DeviceInstanceError, ha.Name.Span, f.Name, $"is assigned to segment '{b}' by [{ha.Name.FullName}] and to '{a}' by [Web]");
        }
    }

    private void Walk(ComponentTypeSymbol type, ImmutableArray<PathSegment> path, HashSet<ComponentTypeSymbol> active)
    {
        if (!active.Add(type)) return;
        foreach (var field in type.Fields)
        {
            switch (field.Type)
            {
                case ComponentTypeSymbol child:
                {
                    var p = path.Add(new PathSegment(field.Name));
                    Select(field, child, p);
                    Walk(child, p, active);
                    break;
                }

                case ArrayTypeSymbol { Element: ComponentTypeSymbol child, Length: { } n, IsPlain: true }:
                    for (var i = 0; i < n; i++)
                    {
                        var p = path.Add(new PathSegment(field.Name, i));
                        Select(field, child, p);
                        Walk(child, p, active);
                    }

                    break;
            }
        }

        active.Remove(type);
    }

    private void Select(FieldSymbol field, ComponentTypeSymbol type, ImmutableArray<PathSegment> path)
    {
        if (!_types.TryGetValue(type, out var device)) return;
        var web = field.Attributes.FirstOrDefault(a => a.Name.FullName == WebAttribute);
        var ha = PublicExports.HaAttribute(field.Attributes) is { } h && IsProfileBinding(h, type) ? h : null;
        if (web is null && ha is null) return;

        DeviceEntity? entity = null;
        if (ha is not null)
        {
            // the profile of the type and the attribute must agree; the attribute check reports a mismatch (TK5011)
            if (field.Type is ArrayTypeSymbol || device.Profile.HaAttribute != ha.Name.FullName || device.Profile.HaPlatform is not { } platform) return;
            if (platform == HaPlatform.Cover && device.Member("set_position") is { Parameters.Count: 2 } set
                && device.Member("tilt") is null)
            {
                _d.Error(DeviceMemberError, set.Location, set.Name, type.FullName,
                    "Home Assistant needs a readable tilt property to preserve it when changing position");
                return;
            }
            entity = new DeviceEntity(PublicExports.EntityId(Arg(ha, "Id") ?? ""), Arg(ha, "Name") ?? "", platform, Arg(ha, "DeviceClass"));
        }

        var symbol = PublicExports.Format(path);
        var webId = web is null || field.Type is ArrayTypeSymbol ? null : Arg(web, "Id");   // an array id is reported, not used
        var selection = web is null ? null : new DeviceWeb(webId ?? symbol, Arg(web, "Name"), webId is not null);
        var segment = (web is null ? null : Arg(web, "Segment")) ?? (ha is null ? null : Arg(ha, "Segment"));
        _instances.Add(new DeviceInstance(path, device, field, selection, entity, segment, field.Location));
    }

    private void CheckIds(IReadOnlyList<HaEntity> entities)
    {
        var ha = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in entities) ha.TryAdd(e.Id, e.Symbol);   // collisions among them are reported by PublicExports
        var web = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in _instances)
        {
            if (instance.Ha is { } entity)
            {
                if (ha.TryGetValue(entity.Id, out var first)) _d.Error(HaEntityIdCollision, instance.Location, entity.Id, instance.Symbol, first);
                else ha[entity.Id] = instance.Symbol;
            }

            if (instance.Web is { } selection)
            {
                if (web.TryGetValue(selection.Id, out var first))
                {
                    _d.Error(DeviceInstanceError, instance.Location, instance.Symbol, $"web id '{selection.Id}' is already used by '{first}'");
                }
                else
                {
                    web[selection.Id] = instance.Symbol;
                }
            }
        }
    }

    // --- arguments --------------------------------------------------------------------------------

    private static string? Positional(AttributeNode a) =>
        a.Arguments.FirstOrDefault(x => x.Name is null)?.Value is LiteralExpression { Kind: LiteralKind.String } lit ? (string)lit.Value : null;

    private static string? ExportMemberName(AttributeNode a) => Positional(a);

    private static SourceSpan PositionalSpan(AttributeNode a) => a.Arguments.FirstOrDefault(x => x.Name is null)?.Span ?? a.Span;

    private static string? Arg(AttributeNode a, string name) => PublicExports.Arg(a, name);

    private static string? StringValue(AttributeArgument arg) =>
        arg.Value is LiteralExpression { Kind: LiteralKind.String } lit ? (string)lit.Value : null;

    private string? SegmentValue(AttributeArgument arg, string attribute)
    {
        var value = StringValue(arg);
        if (value is null || !IsExportName(value))
        {
            _d.Error(AttributeArgumentError, arg.Value.Span, attribute, "'Segment' must be a string literal with a segment name (lowercase letters, digits, '_')");
            return null;
        }

        if (_options.Segment(value) is null)
        {
            _d.Error(ExportSegmentUnknown, arg.Value.Span, value, string.Join(", ", _options.Segments.Select(s => s.Name)));
            return null;
        }

        return value;
    }

    private double? NumberValue(AttributeArgument arg, string attribute)
    {
        var (negative, value) = arg.Value is UnaryExpression { Operator: UnaryOperator.Minus, Operand: var operand } ? (true, operand) : (false, arg.Value);
        double? number = value switch
        {
            LiteralExpression { Kind: LiteralKind.Integer, Value: long l } => l,
            LiteralExpression { Kind: LiteralKind.Real, Value: double d } => d,
            _ => null,
        };
        if (number is null)
        {
            _d.Error(AttributeArgumentError, arg.Value.Span, attribute, $"'{arg.Name!.Text}' must be a numeric literal");
            return null;
        }

        return negative ? -number : number;
    }

    private static bool IsExportName(string name) =>
        name.Length > 0 && name[0] is >= 'a' and <= 'z' && name.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    private static bool IsEntityId(string id) => id.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-');
}
