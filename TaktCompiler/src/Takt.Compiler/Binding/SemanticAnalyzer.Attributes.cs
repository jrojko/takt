using Takt.Compiler.Symbols;
using Takt.Compiler.Exports;
using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    public const string IecExportAttribute = "IecExport";
    public const string PublicAttribute = "Public";
    public const string PublicApiAttribute = "PublicApi";
    public const string PublicOutAttribute = "PublicOut";
    public const string NotPublicAttribute = "NotPublic";
    private const string StartupAttribute = "Startup";
    private const string ConditionalAttribute = "Conditional";
    private const string FlagsAttribute = "Flags";
    private const string CycleStartAttribute = "CycleStart";
    private const string CycleEndAttribute = "CycleEnd";
    public const string HaLightAttribute = "HaLight";
    public const string HaSwitchAttribute = "HaSwitch";
    public const string HaBinarySensorAttribute = "HaBinarySensor";
    public const string HaButtonAttribute = "HaButton";
    public const string HaSensorAttribute = "HaSensor";
    public const string HaCoverAttribute = "HaCover";
    private const string DeviceAttribute = Exports.DeviceExports.DeviceAttribute;
    private const string StatusAttribute = Exports.DeviceExports.StatusAttribute;
    private const string ControlAttribute = Exports.DeviceExports.ControlAttribute;
    private const string CommandAttribute = Exports.DeviceExports.CommandAttribute;
    private const string WebAttribute = Exports.DeviceExports.WebAttribute;

    /// <summary>Home Assistant attributes (stage F, D-034): one per entity platform of the catalog.</summary>
    internal static readonly HashSet<string> HaAttributes = new(StringComparer.Ordinal)
    {
        HaLightAttribute, HaSwitchAttribute, HaBinarySensorAttribute, HaButtonAttribute, HaSensorAttribute, HaCoverAttribute,
    };

    private static readonly HashSet<string> KnownAttributes = new(StringComparer.Ordinal)
    {
        IecExportAttribute, PublicAttribute, PublicApiAttribute, PublicOutAttribute, NotPublicAttribute, StartupAttribute, CycleStartAttribute, CycleEndAttribute,
        ConditionalAttribute, FlagsAttribute, AggregateAttribute,
        HaLightAttribute, HaSwitchAttribute, HaBinarySensorAttribute, HaButtonAttribute, HaSensorAttribute, HaCoverAttribute,
        DeviceAttribute, StatusAttribute, ControlAttribute, CommandAttribute, WebAttribute,
        EntityContracts.Expose, EntityContracts.Bind, EntityContracts.Entity, EntityContracts.Full, EntityContracts.Split,
        EntityContracts.Fast, EntityContracts.Slow, EntityContracts.Input, EntityContracts.InputMark, EntityContracts.Checked,
        JsonNameAttribute, JsonFormatAttribute, JsonIgnoreAttribute,
    };

    internal static bool IsBuiltinAttribute(string name) =>
        KnownAttributes.Contains(name) || ProgramProcesses.Attributes.ContainsKey(name);

    internal static bool HasAttribute(IEnumerable<AttributeNode> attributes, string name) =>
        attributes.Any(a => a.Name.FullName == name);

    private void CheckAttributes()
    {
        foreach (var unit in _c.Units)
        {
            foreach (var d in unit.Declarations.Concat(unit.Namespaces.SelectMany(n => n.Declarations)))
            {
                CheckAttributeList(d.Attributes, d switch
                {
                    TypeDeclaration => "type",
                    ProgramDeclaration => "program",
                    InterfaceDeclaration => "interface",
                    EnumDeclaration => "enum",
                    FunctionDeclaration => "function",
                    GlobalDeclaration => "global variable",
                    ExternDeclaration => "extern variable",
                    _ => "declaration",
                });

                if (d is InterfaceDeclaration contract)
                {
                    foreach (var method in contract.Methods) CheckAttributeList(method.Attributes, "interface method");
                    foreach (var evt in contract.Events) CheckAttributeList(evt.Attributes, "event");
                }

                var members = d switch
                {
                    TypeDeclaration t => t.Members,
                    ProgramDeclaration p => p.Members,
                    _ => [],
                };
                foreach (var m in members)
                {
                    CheckAttributeList(m.Attributes, m switch
                    {
                        EventDeclaration => "event",
                        EventHandlerDeclaration => "event handler",
                        PortDeclaration => "reference member",
                        MethodDeclaration when d is ProgramDeclaration => "program method",
                        MethodDeclaration => "method",
                        PropertyDeclaration => "property",
                        _ => "field",
                    }, isProgramMember: d is ProgramDeclaration);
                }
            }
        }

        AssignProgramProcesses();
        CheckAggregateContracts();

        foreach (var s in _c.Structs) CheckJsonAttributes(s);

        foreach (var g in _c.Globals)
        {
            CheckPublicTarget(g.Attributes, g.Type, g.Name, aggregates: true);
            CheckHa(g.Attributes, g.Type, $"global '{g.Name}'");
        }

        foreach (var f in _c.Functions) CheckConditional(f, f.Declaration.Attributes, unsupported: null);

        foreach (var t in _c.Types)
        {
            t.Startup = CheckRootHook(t, StartupAttribute);
            t.CycleStart = CheckRootHook(t, CycleStartAttribute);
            t.CycleEnd = CheckRootHook(t, CycleEndAttribute);
            foreach (var m in t.Methods)
            {
                if (m.Declaration is not { } declaration) continue;
                var unsupported = m.Name == "Takt" || m == t.Startup || m == t.CycleStart || m == t.CycleEnd
                    || _c.ProcessMethods.Any(entry => entry.Method == m)
                    ? "the cycle calls it automatically"
                    : t.Interfaces.Any(contract => contract.Methods.Any(required => required.Name == m.Name))
                        ? "it implements an interface method, and calls through the interface are always performed"
                        : null;
                CheckConditional(m, declaration.Attributes, unsupported);
            }
            foreach (var f in t.Fields)
            {
                CheckPublicTarget(f.Attributes, f.Type, f.Name);
                CheckHa(f.Attributes, f.Type, $"field '{f.Name}'");
                if (!f.IsWritable)
                {
                    foreach (var a in f.Attributes.Where(a => a.Name.FullName is PublicAttribute or PublicApiAttribute or PublicOutAttribute
                        || HaAttributes.Contains(a.Name.FullName)))
                    {
                        Error(ReadonlyField, a.Span, f.Name, $"cannot be published with [{a.Name.FullName}]");
                    }
                }
            }

            if (HasAttribute(t.Attributes, IecExportAttribute))
            {
                CheckIecExport(t);
            }
        }
    }

    /// <summary>Unknown attributes, wrong targets and duplicates.</summary>
    private void CheckAttributeList(IEnumerable<AttributeNode> attributes, string target, bool isProgramMember = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CheckPublicCombination(attributes);
        foreach (var a in attributes)
        {
            var name = a.Name.FullName;
            var contract = _c.Options.Contracts.HasAttribute(name);
            if (!contract && !IsBuiltinAttribute(name))
            {
                Error(UnknownAttribute, a.Name.Span, name);
                continue;
            }

            if (!contract && name != EntityContracts.Bind && !seen.Add(name))
            {
                Error(AttributeArgumentError, a.Span, name, "specified more than once");
                continue;
            }

            var allowed = name switch
            {
                IecExportAttribute => target == "type",
                PublicAttribute or PublicApiAttribute or PublicOutAttribute => target is "field" or "global variable" or "struct field",
                NotPublicAttribute => target == "struct field",
                StartupAttribute or CycleStartAttribute or CycleEndAttribute => target is "method" or "program method",
                ConditionalAttribute => target is "function" or "method" or "program method",
                FlagsAttribute => target == "enum",
                AggregateAttribute => target == "interface method",
                JsonNameAttribute or JsonFormatAttribute or JsonIgnoreAttribute => target == "struct field",
                HaLightAttribute or HaCoverAttribute or WebAttribute => target == "field",
                DeviceAttribute => target == "type",
                EntityContracts.Expose => target == "global variable" || isProgramMember && target is "field" or "reference member",
                EntityContracts.Full or EntityContracts.Split =>
                    target == "global variable" || isProgramMember && target == "field",
                EntityContracts.Fast or EntityContracts.Slow => target is "global variable" or "field" or "property",
                EntityContracts.Bind => !isProgramMember && target is "field" or "property" or "method",
                EntityContracts.Input or EntityContracts.InputMark => !isProgramMember && target == "field",
                EntityContracts.Checked => target is "type" or "field" or "property" or "method" or "global variable",
                EntityContracts.Entity => !isProgramMember && target == "field",
                StatusAttribute or ControlAttribute => target == "property",
                CommandAttribute => target == "method",
                HaSwitchAttribute or HaBinarySensorAttribute or HaButtonAttribute or HaSensorAttribute => target is "field" or "global variable",
                _ when contract => target is "type" or "field" or "property" or "method" or "global variable",
                _ => target == "program method" && ProgramProcesses.Attributes.ContainsKey(name),
            };
            if (!allowed)
            {
                var hint = name == IecExportAttribute && target == "function"
                    ? $"{target} (exporting functions as IEC FUNCTION comes later)"
                    : name == ConditionalAttribute && target is "event" or "event handler" or "interface method"
                        ? $"an {target} (events and calls through an interface are always performed)"
                    : (name is WebAttribute || HaAttributes.Contains(name)) && target == "reference member"
                        ? "a reference member (mark the instance it refers to)"
                    : name is StatusAttribute or ControlAttribute && target == "field"
                        ? "a field (the attribute requires a property, e.g. 'get => field;')"
                    : $"a {target}";
                Error(AttributeTarget, a.Name.Span, name, hint);
                continue;
            }

            if (name is not (ConditionalAttribute or AggregateAttribute or JsonNameAttribute or JsonFormatAttribute
                    or DeviceAttribute or StatusAttribute or ControlAttribute or CommandAttribute or WebAttribute
                    or EntityContracts.Expose or EntityContracts.Bind or EntityContracts.Entity
                    or EntityContracts.Input) && !contract && !HaAttributes.Contains(name)
                && !(name is PublicAttribute or PublicOutAttribute && target == "global variable")
                && a.Arguments.Length > 0)
            {
                Error(AttributeArgumentError, a.Arguments[0].Span, name, "takes no arguments");
            }
        }
    }

    /// <summary>Direction attributes exclude each other (D-074): one cell is either PUBLIC or PUBLIC_OUT, and [NotPublic] hides it.</summary>
    private void CheckPublicCombination(IEnumerable<AttributeNode> attributes)
    {
        var list = attributes.ToList();
        var pub = list.FirstOrDefault(a => a.Name.FullName == PublicAttribute);
        var outOnly = list.FirstOrDefault(a => a.Name.FullName == PublicOutAttribute);
        if (pub is not null && outOnly is not null)
        {
            Error(AttributeArgumentError, outOnly.Name.Span, PublicOutAttribute, "cannot be combined with [Public]");
        }

        if (list.FirstOrDefault(a => a.Name.FullName == NotPublicAttribute) is { } hidden
            && (pub ?? outOnly ?? list.FirstOrDefault(a => a.Name.FullName == PublicApiAttribute)) is { } other)
        {
            Error(AttributeArgumentError, hidden.Name.Span, NotPublicAttribute, $"cannot be combined with [{other.Name.FullName}]");
        }
    }

    private void CheckConditional(CallableSymbol callable, IReadOnlyList<AttributeNode> attributes, string? unsupported)
    {
        var attribute = attributes.FirstOrDefault(a => a.Name.FullName == ConditionalAttribute);
        if (attribute is null) return;
        if (!callable.ReturnsVoid) unsupported = "only a void function or method can be omitted";
        if (unsupported is not null)
        {
            Error(AttributeTarget, attribute.Name.Span, ConditionalAttribute, $"'{callable}' ({unsupported})");
            return;
        }
        if (attribute.Arguments is not [{ Name: null, Value: NameExpression { Name.Text: var symbol } }] ||
            !(SyntaxParser.IsUserDefine(symbol) || symbol is "TAKT" or "FOXTROT_2" or "FOXTROT_K" or "FOXTROT_L"))
        {
            Error(AttributeArgumentError, attribute.Name.Span, ConditionalAttribute, "requires one positional build symbol");
            return;
        }

        callable.ConditionalSymbol = symbol;
    }

    private bool IsConditionalSymbolDefined(string symbol, int offset)
    {
        var changes = _ctx.Lookup.SymbolChanges;
        for (var i = changes.Length - 1; i >= 0; i--)
        {
            var change = changes[i];
            if (change.Offset <= offset && change.Symbol == symbol) return change.IsDefined;
        }

        return symbol switch
        {
            "TAKT" => true,
            "FOXTROT_2" => _c.Options.Target == TargetPlatform.F2,
            "FOXTROT_K" => _c.Options.Target == TargetPlatform.K,
            "FOXTROT_L" => _c.Options.Target == TargetPlatform.L,
            _ => _c.Options.Defines.Contains(symbol, StringComparer.Ordinal),
        };
    }

    private MethodSymbol? CheckRootHook(ComponentTypeSymbol type, string name)
    {
        MethodSymbol? hook = null;
        foreach (var method in type.Methods)
        {
            var attribute = method.Declaration?.Attributes.FirstOrDefault(a => a.Name.FullName == name);
            if (attribute is null) continue;
            if (type != _c.Program || method.Name == "Takt" || !method.ReturnsVoid || method.Parameters.Count != 0)
            {
                Error(AttributeTarget, attribute.Name.Span, name,
                    $"'{type.FullName}.{method.Name}' (requires a separate parameterless void method of the root program)");
            }
            else if (hook is not null)
            {
                Error(AttributeArgumentError, attribute.Name.Span, name, "only one method can be assigned to this phase");
            }
            else
            {
                hook = method;
            }
        }
        return hook;
    }

    private void CheckPublicTarget(IReadOnlyList<AttributeNode> attributes, TypeSymbol type, string name, bool aggregates = false)
    {
        foreach (var a in attributes.Where(a => a.Name.FullName is PublicAttribute or PublicApiAttribute or PublicOutAttribute))
        {
            if (aggregates && a.Arguments.Length > 0 && !type.IsError && type is not (StructTypeSymbol or ArrayTypeSymbol))
            {
                Error(AttributeArgumentError, a.Arguments[0].Span, a.Name.FullName, "names of elements are for arrays");
                continue;
            }

            if (type is StringTypeSymbol { IsTracked: true })
            {
                Error(PublicTarget, a.Name.Span, a.Name.FullName,
                    $"tracked string '{name}' requires a read-only snapshot with tracked-layout-aware addressing");
                continue;
            }

            if (!type.IsError && !type.IsScalar && type is not StringTypeSymbol && !(aggregates && type is StructTypeSymbol { IsIec: false } or ArrayTypeSymbol))   // string[N]: STRING[N] in the mirror (D-052)
            {
                Error(PublicTarget, a.Name.Span, a.Name.FullName, $"{name} : {type.DisplayName}");
            }
        }
    }

    /// <summary>
    /// Home Assistant attributes (D-034): <c>[HaLight]</c> on a component instance whose type has a <c>bool state</c> data
    /// member; <c>[HaSwitch]</c>, <c>[HaBinarySensor]</c>, <c>[HaButton]</c> on a <c>bool</c>; <c>[HaSensor]</c> on a numeric
    /// or <c>string[N]</c> variable (a text sensor, D-052). Arguments are named string literals: Name and Id always,
    /// Unit/DeviceClass/StateClass for numeric sensors, DeviceClass for binary sensors.
    /// </summary>
    private void CheckHa(IReadOnlyList<AttributeNode> attributes, TypeSymbol type, string what)
    {
        var has = attributes.Where(a => HaAttributes.Contains(a.Name.FullName)).ToList();
        if (has.Count > 1)
        {
            Error(HaTarget, has[1].Name.Span, has[1].Name.FullName, $"cannot be combined with [{has[0].Name.FullName}] (one entity per variable)");
        }

        foreach (var a in has)
        {
            var name = a.Name.FullName;
            if (!type.IsError)
            {
                var profile = Exports.DeviceExports.ProfileOf(type is ArrayTypeSymbol array ? array.Element : type);
                var expected = Exports.DeviceProfiles.ForHaAttribute(name);
                var bad = name switch
                {
                    // D-088: [HaLight]/[HaCover] on an instance of a [Device] type bind the profile properties
                    HaLightAttribute or HaCoverAttribute when type is ArrayTypeSymbol { Element: ComponentTypeSymbol element }
                                                              && (name == HaCoverAttribute || Exports.DeviceExports.DeviceOf(element) is not null) =>
                        $"cannot bind the array {what} to one entity; mark each instance separately",
                    HaLightAttribute or HaCoverAttribute when type is ComponentTypeSymbol c && Exports.DeviceExports.DeviceOf(c) is not null =>
                        profile is not null && profile != expected
                            ? $"expects an instance of a [Device(\"{expected!.Name}\")] type, not '{type.DisplayName}' with profile '{profile.Name}'"
                            : null,   // an unknown profile is reported on the type
                    HaCoverAttribute =>
                        $"expects an instance of a [Device(\"{expected!.Name}\")] type, not {what} of type '{type.DisplayName}'",
                    HaSensorAttribute when type is StringTypeSymbol { IsTracked: true } =>
                        $"cannot publish tracked string '{what}' until the read-only snapshot handles its tracked layout",
                    HaLightAttribute when type is not ComponentTypeSymbol =>
                        $"expects a component instance, not {what} of type '{type.DisplayName}'",
                    HaLightAttribute when type is ComponentTypeSymbol c && Exports.PublicExports.StateField(c) is { IsWritable: false } =>
                        $"cannot use the readonly state of '{type.DisplayName}' as a command target",
                    HaLightAttribute when type is ComponentTypeSymbol c && Exports.PublicExports.StateField(c) is null && Exports.PublicExports.StatePort(c) is null =>
                        $"needs type '{type.DisplayName}' to declare 'bool {Exports.PublicExports.LightStateField}' (data member) or 'out bool {Exports.PublicExports.LightStateField}' (the output itself), the state and command of the light",
                    HaSwitchAttribute or HaButtonAttribute when HasAttribute(attributes, PublicOutAttribute) =>
                        "requires a writable target and cannot be combined with [PublicOut]",
                    HaSwitchAttribute or HaBinarySensorAttribute or HaButtonAttribute when type is not BuiltinTypeSymbol { Kind: BuiltinKind.Bool } =>
                        $"expects a bool, not {what} of type '{type.DisplayName}'",
                    HaSensorAttribute when type is not (BuiltinTypeSymbol { IsNumeric: true }
                        or NominalScalarTypeSymbol { Underlying.IsNumeric: true } or StringTypeSymbol) =>
                        $"expects a numeric variable (byte, sbyte, short, ushort, int, uint, float) or a string[N], not {what} of type '{type.DisplayName}'",
                    _ => null,
                };
                if (bad is not null) Error(HaTarget, a.Name.Span, name, bad);
            }

            var binding = Exports.DeviceExports.IsProfileBinding(a, type is ArrayTypeSymbol list ? list.Element : type);
            string[] allowed = name switch
            {
                HaCoverAttribute => ["Name", "Id", "DeviceClass", "Segment"],
                HaLightAttribute when binding => ["Name", "Id", "Segment"],
                HaSensorAttribute when type is StringTypeSymbol => ["Name", "Id"],   // text sensor: no unit, class or statistics
                HaSensorAttribute => ["Name", "Id", "Unit", "DeviceClass", "StateClass"],
                HaBinarySensorAttribute => ["Name", "Id", "DeviceClass"],        // e.g. DeviceClass = "light" (catalog allows it)
                _ => ["Name", "Id"],
            };
            var given = new HashSet<string>(StringComparer.Ordinal);
            foreach (var arg in a.Arguments)
            {
                if (arg.Name is null)
                {
                    Error(AttributeArgumentError, arg.Span, name, "arguments must be named (Name = \"…\", Id = \"…\")");
                    continue;
                }

                if (!allowed.Contains(arg.Name.Text))
                {
                    Error(AttributeArgumentError, arg.Name.Span, name, name == HaSensorAttribute && type is StringTypeSymbol
                        ? $"argument '{arg.Name.Text}' is not allowed for a text sensor (string[N] takes Name and Id only)"
                        : $"unknown argument '{arg.Name.Text}'");
                    continue;
                }

                if (!given.Add(arg.Name.Text))
                {
                    Error(AttributeArgumentError, arg.Name.Span, name, $"argument '{arg.Name.Text}' given twice");
                }

                if (arg.Name.Text == "Segment") continue;   // checked with the device export (D-088)
                if (arg.Value is not LiteralExpression { Kind: LiteralKind.String } lit || string.IsNullOrWhiteSpace((string)lit.Value))
                {
                    Error(AttributeArgumentError, arg.Value.Span, name, $"'{arg.Name.Text}' must be a non-empty string literal");
                }
                else if (arg.Name.Text == "Id" && !IsEntityId((string)lit.Value))
                {
                    Error(AttributeArgumentError, arg.Value.Span, name, "'Id' may contain lowercase letters, digits, '_' and '-' only");
                }
            }

            foreach (var required in new[] { "Name", "Id" }.Where(r => !given.Contains(r)))
            {
                Error(AttributeArgumentError, a.Span, name, $"missing required argument '{required}'");
            }
        }
    }

    private static bool IsEntityId(string id) => id.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-');

    /// <summary>
    /// Spec § 7: <c>in</c> → VAR_INPUT, <c>out</c> → VAR_OUTPUT of elementary types; <c>ref</c> members cannot
    /// be initialised by an IEC caller; entry point <c>void Takt()</c>.
    /// </summary>
    private void CheckIecExport(ComponentTypeSymbol type)
    {
        if (type.IsProgram)
        {
            return; // reported as wrong attribute target
        }

        if (!IsEntryMethod(type))
        {
            Error(IecExportEntry, type.Location, type.FullName);
        }

        foreach (var port in type.Ports.Where(p => ContainsTrackedString(p.Type)))
        {
            Error(IecExportMember, port.Location, type.FullName,
                $"member '{port.Name}' contains tracked string storage, which has no IEC representation");
        }

        foreach (var method in type.Methods.Where(m => ContainsTrackedString(m.ReturnType) || m.Parameters.Any(p => ContainsTrackedString(p.Type))))
        {
            Error(IecExportMember, method.Location, type.FullName,
                $"method '{method.Name}' has a tracked string in its signature, which has no IEC representation");
        }

        foreach (var port in type.Ports)
        {
            if (port.RefKind == RefKind.Ref)
            {
                Error(IecExportMember, port.Location, type.FullName,
                    $"'ref' member '{port.Name}' cannot be bound by an IEC caller; only 'in' and 'out' members form the FB interface");
            }
            else if (!port.Type.IsError && !port.Type.IsScalar)
            {
                Error(IecExportMember, port.Location, type.FullName,
                    $"member '{port.Name}' of type '{port.Type.DisplayName}' has no IEC elementary type");
            }
        }

        // D-054: the adapter declares arrays as ARRAY[0..n-1] of the flat block; other bounds would change their indices
        foreach (var field in type.Fields.Where(f => f.Type is ArrayTypeSymbol { IsPlain: false }))
        {
            Error(IecExportMember, field.Location, type.FullName,
                $"array member '{field.Name}' with bounds or several dimensions (not supported in an exported type yet)");
        }

        foreach (var field in type.Fields.Where(f => !f.IsWritable))
        {
            Error(IecExportMember, field.Location, type.FullName,
                $"readonly member '{field.Name}' cannot be exposed through an ST adapter");
        }

        foreach (var field in type.Fields.Where(f => ContainsTrackedString(f.Type)))
        {
            Error(IecExportMember, field.Location, type.FullName,
                $"member '{field.Name}' contains tracked string storage, which has no IEC representation");
        }

        foreach (var field in type.Fields)
        {
            if ((field.Type is ArrayTypeSymbol array ? array.Element : field.Type) is ComponentTypeSymbol)
            {
                Error(XProTargetLimitation, field.Location,
                    $"nested Takt component in member '{field.Name}' of [IecExport] type '{type.FullName}' (ST adapter layout)");
            }
        }
    }

    private static bool ContainsTrackedString(TypeSymbol type) => ContainsTrackedString(type, new HashSet<StructTypeSymbol>());

    private static bool ContainsTrackedString(TypeSymbol type, HashSet<StructTypeSymbol> visited) => type switch
    {
        StringTypeSymbol text => text.IsTracked,
        ArrayTypeSymbol array => ContainsTrackedString(array.Element, visited),
        StructTypeSymbol structure when visited.Add(structure) => structure.Fields.Any(field => ContainsTrackedString(field.Type, visited)),
        _ => false,
    };

    /// <summary>Case-insensitive uniqueness of final external names (spec § 2.1, export rules).</summary>
    private void CheckExportNames()
    {
        // IEC export: the FB name is the simple type name.
        var iecNames = new Dictionary<string, (string Name, SourceSpan Span)>(IecNameComparer.Instance);
        foreach (var pou in _c.Iec.Pous)
        {
            iecNames.TryAdd(pou.Name, (pou is IecFbTypeSymbol fb && fb.Pou.Library is { } l ? $"{l}.{pou.Name}" : pou.Name, SourceSpan.None));
        }

        foreach (var t in _c.Types.Where(t => !t.IsProgram && HasAttribute(t.Attributes, IecExportAttribute)).OrderBy(t => t.Location.StartOffset).OrderBy(t => t.Location.FilePath, StringComparer.Ordinal))
        {
            if (iecNames.TryGetValue(t.Name, out var existing))
            {
                Error(IecNameCollision, t.Location, t.Name, existing.Name);
            }
            else
            {
                iecNames[t.Name] = (t.Name, t.Location);
            }
        }

        // PUBLIC/PUBLIC_API and Home Assistant: final symbol names and entity ids (D-024, D-034).
        foreach (var global in _c.Globals)
        {
            var attribute = global.Attributes.FirstOrDefault(a => a.Name.FullName is PublicAttribute or PublicOutAttribute or PublicApiAttribute);
            if (attribute?.Arguments.FirstOrDefault(a => a.Name?.Text == "Names")?.Value is NameExpression ne
                && LookupName(ne.Name.Text, global.Context) is [EnumTypeSymbol names])
                global.PublicNames = names;
        }

        var publics = _c.Program is not null || _c.IsLibrary ? Exports.PublicExports.Compute(_c, _d) : null;

        // Web and Home Assistant export of [Device] types (D-088): properties, commands, profile bindings, selected instances.
        _c.DeviceExports = Exports.DeviceExports.Compute(_c, _d, publics?.Entities);
        _c.ContractBindings = Exports.ContractBindings.Compute(_c, _d);
    }
}
