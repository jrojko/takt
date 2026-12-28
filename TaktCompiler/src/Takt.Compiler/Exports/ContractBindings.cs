using System.Globalization;
using System.Text.Json;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using static Takt.Compiler.Exports.EntityContracts;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Exports;

internal sealed record ContractOption(string Symbol, string Code, long Value);

internal sealed record ContractValueBinding(ContractValue Definition, TypeSymbol Type, string? Unit, double? Min, double? Max,
    double? Step, IReadOnlyList<ContractOption> Options);

internal sealed record ContractPropertyBinding(Symbol Member, ContractValueBinding Value, bool Writable, bool Explicit, string? Segment);

internal sealed record ContractCommandBinding(MethodSymbol? Method, ContractPropertyBinding? Write,
    IReadOnlyList<ContractValueBinding> Parameters, SourceSpan Location);

internal sealed record ContractEntityBinding(string Key, EntityContract Contract, string? Name, string? Description,
    string? DeviceClass, string? StateClass, IReadOnlyList<FieldSymbol> Path,
    IReadOnlyDictionary<string, ContractPropertyBinding> Properties, IReadOnlyDictionary<string, ContractCommandBinding> Commands,
    IReadOnlyList<string> Features)
{
    /// <summary>D-100: clients that read the entity and send its commands; <c>Clients = "web"</c> keeps it away from Home Assistant.</summary>
    public ExportTargets Targets { get; init; } = ExportTargets.Web | (Contract.HaDomain is null ? ExportTargets.None : ExportTargets.HomeAssistant);
}

internal sealed record ContractExposure(string Id, string? Name, string? Area, ExportStrategy Strategy, string? Segment,
    IReadOnlyList<PathSegment> Path, VariableSymbol Declaration, string? DeviceId, IReadOnlyList<ContractEntityBinding> Entities)
{
    /// <summary>D-105: the block Home Assistant writes, or null.</summary>
    public ContractInputBlock? Inputs { get; init; }
}

/// <summary>D-105: <c>[Input]</c> fields of a type in declaration order and its <c>[InputMark]</c>; they lie next to each other in the PLC.</summary>
internal sealed record ContractInputBlock(IReadOnlyList<(FieldSymbol Field, ContractValueBinding Value)> Values, FieldSymbol Mark);

internal sealed record ContractGroupCommand(string ContractId, string EntityKey, string Name, IReadOnlyList<ContractValueBinding> Parameters);
internal sealed record ContractGroup(string Id, string Name, string? Area, IReadOnlyList<string> Members, IReadOnlyList<ContractGroupCommand> Commands);

/// <summary>Resolves external contract keys to program symbols after signatures, enums and initializers have been bound.</summary>
internal sealed class ContractBindings(Compilation compilation, DiagnosticBag diagnostics)
{
    private readonly Dictionary<ComponentTypeSymbol, IReadOnlyList<ContractEntityBinding>> _types = [];
    private readonly HashSet<ComponentTypeSymbol> _active = [];
    private readonly Dictionary<ComponentTypeSymbol, ContractInputBlock> _inputs = [];
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<AttributeNode> _explicitIds = new(ReferenceEqualityComparer.Instance);
    private EntityContracts Library => compilation.Options.Contracts;

    public IReadOnlyList<ContractExposure> Exposures { get; private set; } = [];
    public IReadOnlyList<ContractGroup> Groups { get; private set; } = [];

    public static ContractBindings Compute(Compilation compilation, DiagnosticBag diagnostics)
    {
        var result = new ContractBindings(compilation, diagnostics);
        foreach (var type in compilation.Types.Where(type => !type.IsProgram && type.Group is null))
            result.BindType(type);
        result.Exposures = [.. result.BindExposures()];
        result.Groups = [.. result.BindGroups()];
        return result;
    }

    private IReadOnlyList<ContractEntityBinding> BindType(ComponentTypeSymbol type)
    {
        if (_types.TryGetValue(type, out var cached)) return cached;
        if (!_active.Add(type)) return [];
        var entities = new Dictionary<string, ContractEntityBinding>(StringComparer.Ordinal);
        var explicitBindings = new Dictionary<string, (Symbol Member, AttributeNode Attribute, Arguments Args)>(StringComparer.Ordinal);
        var members = type.Members.Where(member => member is FieldSymbol or MethodSymbol or PropertySymbol).ToArray();
        foreach (var member in members)
        {
            foreach (var attribute in Attributes(member).Where(a => a.Name.FullName == Bind))
            {
                var args = ReadArgs(attribute, "binding key", "Unit", "Min", "Max", "Step");
                if (args.Text("") is not { Length: > 0 } key)
                    Error(attribute, "requires a contract member key");
                else if (!explicitBindings.TryAdd(key.Contains('.') ? key : $"main.{key}", (member, attribute, args)))
                    Error(attribute, $"duplicate binding for '{key}'");
            }
        }

        void Add(ContractEntityBinding? entity, AttributeNode attribute)
        {
            if (entity is not null && !entities.TryAdd(entity.Key, entity))
                Error(attribute, $"entity key '{entity.Key}' is already used by '{type.FullName}'");
        }

        foreach (var attribute in type.Attributes.Where(a => Library.HasAttribute(a.Name.FullName)))
        {
            var args = ReadArgs(attribute, "local entity key", "Name", "Description", "DeviceClass", "StateClass", "Clients");
            var key = args.Text("") ?? "main";
            if (args.Text("") is not null && !CheckLocalKey(attribute, key)) continue;
            var contract = Library.ForAttribute(attribute.Name.FullName).SingleOrDefault(c => c.IsComposite);
            if (contract is null)
            {
                Error(attribute, "requires a composite contract on a type");
                continue;
            }

            var properties = new Dictionary<string, ContractPropertyBinding>(StringComparer.Ordinal);
            var commands = new Dictionary<string, ContractCommandBinding>(StringComparer.Ordinal);
            IEnumerable<Symbol> Candidates(string name) => members.Where(member => member.Name == name
                && member is PropertySymbol or MethodSymbol
                && !Attributes(member).Any(a => a.Name.FullName == Bind || Library.HasAttribute(a.Name.FullName)));

            foreach (var (name, spec) in contract.Properties)
            {
                if (explicitBindings.Remove($"{key}.{name}", out var binding))
                    AddProperty(name, spec, binding.Member, binding.Attribute, binding.Args);
                else if (key == "main" && Candidates(name).FirstOrDefault() is { } member)
                    AddProperty(name, spec, member, null, default);
            }

            void AddProperty(string name, ContractProperty spec, Symbol member, AttributeNode? marker, Arguments args)
            {
                if (BindProperty(spec, member, marker, args) is { } property) properties.Add(name, property);
            }

            foreach (var (name, spec) in contract.Commands)
            {
                if (explicitBindings.Remove($"{key}.{name}", out var binding))
                {
                    if (binding.Args.HasMetadata)
                        Error(binding.Attribute, "value metadata is only valid on a property binding");
                    if (BindMethod(spec, [binding.Member], binding.Attribute) is { } method) commands.Add(name, method);
                }
                else if (key == "main" && Candidates(name).ToArray() is { Length: > 0 } candidates)
                {
                    if (BindMethod(spec, candidates, attribute) is { } method) commands.Add(name, method);
                }
                else if (spec.Write is { } write && properties.TryGetValue(write.Property, out var target)
                    && (target.Member is PropertySymbol { Setter: not null } || target.Explicit && target.Member is FieldSymbol { IsWritable: true }))
                {
                    if (write.Parameter is null && !CanWriteConstant(write.Value, target.Value))
                    {
                        Error(attribute, $"constant of '{name}' is outside the effective range of '{write.Property}'");
                        continue;
                    }

                    var parameters = spec.Parameters.Select(p => BindValue(p, target.Value.Type, default, attribute.Span, p.Name ?? name,
                        target.Value, writable: true)).ToArray();
                    if (parameters.All(p => p is not null))
                        commands.Add(name, new ContractCommandBinding(null, target, parameters.Select(p => p!).ToArray(), attribute.Span));
                }
            }

            Add(Finish(key, contract, attribute, args, properties, commands), attribute);
        }

        foreach (var (_, attribute, _) in explicitBindings.Values)
            Error(attribute, "binding does not name a member of a declared composite entity");

        foreach (var member in members)
        {
            CheckPeriod(Attributes(member));
            foreach (var attribute in Attributes(member).Where(a => a.Name.FullName == Entity || Library.HasAttribute(a.Name.FullName)))
            {
                if (member is FieldSymbol { Type: ComponentTypeSymbol nested } field)
                {
                    var args = ReadArgs(attribute, null, "Name", "Id", "Clients");
                    var key = args.Text("Id") ?? field.Name;
                    if (!CheckLocalKey(attribute, key)) continue;
                    var inherited = BindType(nested)
                        .Where(e => attribute.Name.FullName == Entity ? e.Key == "main" : e.Contract.Attribute == attribute.Name.FullName).ToArray();
                    if (inherited.Length != 1)
                        Error(attribute, inherited.Length == 0 ? $"'{nested.FullName}' has no matching entity" : $"'{nested.FullName}' has multiple matching entities");
                    else
                        Add(inherited[0] with { Key = key, Name = args.Text("Name") ?? inherited[0].Name,
                            Path = [field, .. inherited[0].Path],
                            Targets = Clients(attribute, args, inherited[0].Contract) is { } narrowed ? narrowed & inherited[0].Targets : inherited[0].Targets }, attribute);
                }
                else if (attribute.Name.FullName == Entity)
                    Error(attribute, "requires a field holding a component with a main entity");
                else
                    Add(BindSingle(member, attribute, standalone: false), attribute);
            }
        }

        if (BindInputs(members, Add) is { } inputs) _inputs.Add(type, inputs);

        _active.Remove(type);
        return _types[type] = entities.Values.ToArray();
    }

    /// <summary>D-105: the input block of a type; an invalid declaration is reported and leaves the type without a block.</summary>
    private ContractInputBlock? BindInputs(IReadOnlyList<Symbol> members, Action<ContractEntityBinding?, AttributeNode> add)
    {
        AttributeNode? Marker(Symbol member, string name) => Attributes(member).FirstOrDefault(a => a.Name.FullName == name);
        var fields = members.OfType<FieldSymbol>().Where(f => Marker(f, Input) is not null).ToArray();
        var marks = members.OfType<FieldSymbol>().Where(f => Marker(f, InputMark) is not null).ToArray();
        if (fields.Length == 0 && marks.Length == 0) return null;
        if (fields.Length == 0 || marks.Length != 1)
        {
            if (fields.Length == 0) Error(Marker(marks[0], InputMark)!, "requires an [Input] field in the same type");
            else if (marks.Length == 0) Error(Marker(fields[0], Input)!, "requires one [InputMark] byte field in the same type");
            else Error(Marker(marks[1], InputMark)!, "a type has a single [InputMark]");
            return null;
        }

        var valid = true;
        void Invalid(AttributeNode attribute, string message)
        {
            Error(attribute, message);
            valid = false;
        }

        foreach (var field in fields.Append(marks[0]))
        {
            var marker = Marker(field, Input) ?? Marker(field, InputMark)!;
            if (Attributes(field).FirstOrDefault(a => a != marker) is { } other)
                Invalid(marker, $"cannot be combined with [{other.Name.FullName}] on a field");
        }

        if (marks[0].Type != BuiltinTypeSymbol.Byte) Invalid(Marker(marks[0], InputMark)!, "requires a byte field");
        var values = new List<(FieldSymbol, ContractValueBinding)>();
        var size = 1;   // the mark
        foreach (var field in fields)
        {
            var attribute = Marker(field, Input)!;
            var args = ReadArgs(attribute, null, "Name", "Description", "DeviceClass", "Unit", "Min", "Max", "Step");
            if (InputContract(field.Type) is not { } contract)
            {
                Invalid(attribute, "requires a number or an enum field");
                continue;
            }

            if (BindValue(contract.Properties.Single().Value, field.Type, args, attribute.Span, field.Name, writable: true) is not { } value)
            {
                valid = false;
                continue;
            }

            size += ExportCatalog.SizeOf(field.Type is EnumTypeSymbol e ? e.Underlying.IecName! : ((BuiltinTypeSymbol)field.Type).IecName!);
            values.Add((field, value));
            if (!CheckLocalKey(attribute, field.Name))
            {
                valid = false;
                continue;
            }

            // The web reads an input as a sensor. Home Assistant is its source, so it gets no entity there.
            var property = new ContractPropertyBinding(field, value, false, false, null);
            add(Finish(field.Name, contract, attribute, args, new() { [contract.Properties.Single().Key] = property }, [])
                with { Targets = ExportTargets.Web }, attribute);
        }

        // One EPSNET write reaches the PLC whole, between two cycles; two writes need not.
        if (size > ExportReport.EpsnetFrame)
            Invalid(Marker(marks[0], InputMark)!, $"the block has {size} bytes, one write carries at most {ExportReport.EpsnetFrame}");
        return valid ? new ContractInputBlock(values, marks[0]) : null;
    }

    private EntityContract? InputContract(TypeSymbol type) =>
        type is EnumTypeSymbol or BuiltinTypeSymbol { IsInteger: true } or BuiltinTypeSymbol { IsReal: true }
            ? Library.ForAttribute("Sensor").SingleOrDefault(c => c.IsSimpleProperty && c.Properties.Single().Value.Accepts(type)) : null;

    private ContractEntityBinding? BindSingle(Symbol member, AttributeNode attribute, bool standalone)
    {
        var choices = Library.ForAttribute(attribute.Name.FullName);
        var key = standalone ? "" : member.Name;
        if (member is MethodSymbol)
        {
            var args = ReadArgs(attribute, null, "Name", "Id", "Description", "DeviceClass", "StateClass", "Clients");
            key = args.Text("Id") ?? key;
            if (!CheckLocalKey(attribute, key)) return null;
            var contract = choices.SingleOrDefault(c => c.IsSimpleCommand);
            if (contract is not null)
            {
                var (name, command) = contract.Commands.Single();
                var binding = BindMethod(command, [member], attribute);
                return Finish(key, contract, attribute, args, [], binding is null ? [] : new() { [name] = binding });
            }
        }
        else if (ValueType(member) is { } type)
        {
            var args = ReadArgs(attribute, null, "Name", "Id", "Description", "DeviceClass", "StateClass", "Unit", "Min", "Max", "Step", "Clients");
            if (standalone && args.Text("Id") is not null) Error(attribute, "set the identity of a standalone value on [Expose]");
            key = args.Text("Id") ?? key;
            if (!standalone && !CheckLocalKey(attribute, key)) return null;
            var contract = choices.SingleOrDefault(c => c.IsSimpleProperty && c.Properties.Single().Value.Accepts(type));
            if (contract is not null)
            {
                var (name, property) = contract.Properties.Single();
                var binding = BindProperty(property, member, attribute, args);
                return Finish(key, contract, attribute, args, binding is null ? [] : new() { [name] = binding }, []);
            }
        }

        Error(attribute, $"no compatible one-member contract for '{member.Name}'");
        return null;
    }

    private ContractEntityBinding Finish(string key, EntityContract contract, AttributeNode attribute, Arguments args,
        Dictionary<string, ContractPropertyBinding> properties, Dictionary<string, ContractCommandBinding> commands)
    {
        bool Has(string member) => properties.ContainsKey(member) || commands.ContainsKey(member);
        foreach (var name in contract.Properties.Where(p => p.Value.Required).Select(p => p.Key)
                     .Concat(contract.Commands.Where(c => c.Value.Required).Select(c => c.Key)).Where(name => !Has(name)))
            Error(attribute, $"contract '{contract.Id}' requires '{name}'");

        var features = new List<string>();
        foreach (var (name, feature) in contract.Features)
        {
            if (!feature.Members.Any(Has)) continue;
            var missing = feature.Members.Concat(feature.Requires).Where(member => !Has(member)).Distinct().ToArray();
            if (missing.Length > 0) Error(attribute, $"feature '{name}' requires {string.Join(", ", missing)}");
            else features.Add(name);
        }

        var deviceClass = args.Text("DeviceClass") ?? contract.DeviceClass;
        if (deviceClass is not null && !ContractHaMetadata.AcceptsDeviceClass(contract, deviceClass))
            Error(attribute, $"device class '{deviceClass}' is incompatible with contract '{contract.Id}'");
        var stateClass = args.Text("StateClass") ?? contract.StateClass;
        if (stateClass is not null && !ContractHaMetadata.AcceptsStateClass(contract, stateClass))
            Error(attribute, $"state class '{stateClass}' is incompatible with contract '{contract.Id}'");

        var entity = new ContractEntityBinding(key, contract, args.Text("Name") ?? contract.Name, args.Text("Description") ?? contract.Description,
            deviceClass, stateClass, [], properties, commands, features);
        return Clients(attribute, args, contract) is { } targets ? entity with { Targets = targets } : entity;
    }

    /// <summary>D-100: <c>Clients = "web"</c>, <c>"ha"</c> or <c>"web, ha"</c>; null when the argument is absent.</summary>
    private ExportTargets? Clients(AttributeNode attribute, Arguments args, EntityContract contract)
    {
        if (args.Text("Clients") is not { } text) return null;
        var targets = ExportTargets.None;
        foreach (var token in text.Split(',', StringSplitOptions.TrimEntries))
        {
            targets |= token switch
            {
                "web" => ExportTargets.Web,
                "ha" when contract.HaDomain is not null => ExportTargets.HomeAssistant,
                "ha" => Invalid($"contract '{contract.Id}' has no Home Assistant domain"),
                _ => Invalid($"unknown client '{token}' (use web, ha)"),
            };
        }

        return targets == ExportTargets.None ? null : targets;

        ExportTargets Invalid(string message)
        {
            Error(attribute, message);
            return ExportTargets.None;
        }
    }

    private ContractPropertyBinding? BindProperty(ContractProperty spec, Symbol member, AttributeNode? attribute, Arguments args)
    {
        var type = ValueType(member);
        var writable = spec.Access == ContractAccess.ReadWrite;
        if (type is null || !spec.Accepts(type) || member is PropertySymbol { Getter: null }
            || writable && member is not (PropertySymbol { Setter: not null } or VariableSymbol { IsWritable: true }))
        {
            diagnostics.Error(DeviceMemberError, attribute?.Span ?? member.Location, member.Name, "contract",
                $"requires a {(writable ? "readable and writable" : "readable")} {spec.Type} value");
            return null;
        }

        var value = BindValue(spec, type, args, attribute?.Span ?? member.Location, member.Name, writable: writable);
        return value is null ? null : new ContractPropertyBinding(member, value, writable, attribute?.Name.FullName == Bind, Period(Attributes(member)));
    }

    private ContractCommandBinding? BindMethod(ContractCommand spec, IEnumerable<Symbol> candidates, AttributeNode attribute)
    {
        var methods = candidates.OfType<MethodSymbol>().Where(m => m.ReturnsVoid && m.ConditionalSymbol is null
            && m.Parameters.Count == spec.Parameters.Count && m.Parameters.Zip(spec.Parameters).All(pair =>
                pair.First.RefKind is not (RefKind.Ref or RefKind.Out) && pair.Second.Accepts(pair.First.Type))).ToArray();
        if (methods.Length != 1)
        {
            Error(attribute, methods.Length == 0 ? $"'{candidates.First().Name}' has an incompatible contract command signature"
                : $"'{methods[0].Name}' has more than one compatible contract command signature");
            return null;
        }

        var method = methods[0];
        var parameters = spec.Parameters.Zip(method.Parameters).Select(pair =>
            BindValue(pair.First, pair.Second.Type, default, pair.Second.Location, pair.First.Name!, writable: true)).ToArray();
        return parameters.Any(p => p is null) ? null : new ContractCommandBinding(method, null, parameters.Select(p => p!).ToArray(), method.Location);
    }

    private ContractValueBinding? BindValue(ContractValue spec, TypeSymbol type, Arguments args, SourceSpan location, string name,
        ContractValueBinding? writeTarget = null, bool writable = false)
    {
        void Invalid(string reason) => diagnostics.Error(DeviceRangeError, location, name, "contract", reason);
        var (typeMin, typeMax) = WireRange(type);
        var numeric = spec.Type is ContractValueType.Integer or ContractValueType.Number or ContractValueType.Duration;
        var integral = type is BuiltinTypeSymbol { IsInteger: true } || spec.Type == ContractValueType.Duration;
        var min = args.Number("Min");
        var max = args.Number("Max");
        var step = args.Number("Step") ?? spec.Step ?? (spec is ContractProperty && writable && integral ? 1 : (double?)null);
        var unit = args.Text("Unit") ?? spec.Unit;
        if (!numeric && (args.HasMetadata || step is not null))
        {
            Invalid("unit, limits and step require a numeric value");
            return null;
        }
        var wholeMetadata = spec.Type is ContractValueType.Integer or ContractValueType.Duration;
        if (spec.Unit is not null && unit != spec.Unit || min < spec.Min || max > spec.Max || step <= 0
            || new[] { min, max, step }.OfType<double>().Any(n => !double.IsFinite(n) || wholeMetadata && !double.IsInteger(n)))
        {
            Invalid("unit, limits or step are incompatible with the contract or Takt type");
            return null;
        }

        // A Number may use integer storage. Round its bounds inward, never its step.
        // Keep binding the member after this error to avoid a spurious missing-Value diagnostic.
        if (writable && integral && step is { } increment && !double.IsInteger(increment))
        {
            Invalid("Step must be a whole number for integer storage");
        }

        min ??= spec.Min ?? (spec as ContractProperty)?.DefaultMin;
        max ??= spec.Max ?? (spec as ContractProperty)?.DefaultMax;
        if (writable && numeric)
        {
            min = Math.Max(typeMin, Math.Max(min ?? typeMin, writeTarget?.Min ?? typeMin));
            max = Math.Min(typeMax, Math.Min(max ?? typeMax, writeTarget?.Max ?? typeMax));
            if (integral)
            {
                min = Math.Ceiling(min.Value);
                max = Math.Floor(max.Value);
            }
            if (type == BuiltinTypeSymbol.Float)
            {
                var low = (float)min;
                var high = (float)max;
                if (low < min) low = MathF.BitIncrement(low);
                if (high > max) high = MathF.BitDecrement(high);
                if (low > high) min = double.PositiveInfinity;
            }
        }
        if (min > max || min > typeMax || max < typeMin)
        {
            Invalid("the effective range contains no representable value");
            return null;
        }

        IReadOnlyList<ContractOption> options = [];
        if (type is EnumTypeSymbol enumeration)
        {
            var codes = spec.Options ?? writeTarget?.Definition.Options;
            if (enumeration.Members.Select(m => m.Value).Distinct().Count() != enumeration.Members.Count
                || enumeration.Members.Count == 0 || codes is not null && enumeration.Members.Any(m => !codes.ContainsKey(m.Name)))
            {
                Invalid($"enum '{enumeration.FullName}' requires unique values and a code for every member");
                return null;
            }
            options = [.. enumeration.Members.Select(m => new ContractOption(m.Name, codes?[m.Name] ?? m.Name, m.Value))];
        }

        return new ContractValueBinding(spec, type, unit, min, max, step, options);
    }

    private IEnumerable<ContractExposure> BindExposures()
    {
        if (compilation.Program is { } program)
        {
            foreach (var field in program.Fields)
            {
                CheckPeriod(field.Attributes);
                foreach (var instance in BindExposure(field, field.Attributes, [new PathSegment(program.PublicRootName), new PathSegment(field.Name)]))
                    yield return instance;
            }
        }

        foreach (var global in compilation.Globals.Where(g => !g.IsExtern))
        {
            var attributes = global.Declaration.Attributes;
            CheckPeriod(attributes);
            foreach (var instance in BindExposure(global, attributes, global.FullName.Split('.').Select(n => new PathSegment(n)).ToArray()))
                yield return instance;
        }

        if (compilation.Program is { } root)
        {
            var nested = new List<ContractExposure>();
            VisitInstances(root, [new PathSegment(root.PublicRootName)], nested);
            foreach (var instance in nested) yield return instance;
        }
    }

    /// <summary>
    /// D-099: walks the static instances below the program and exposes those whose initializer carries <c>[Expose]</c>: an element
    /// of a component array or a nested component field, at any depth. A nested instance is initialized only in its declaring
    /// type (D-021), so the declaration initializer of the field is the one that counts.
    /// </summary>
    private void VisitInstances(ComponentTypeSymbol type, PathSegment[] path, List<ContractExposure> result)
    {
        foreach (var field in type.Fields)
        {
            var value = field.Initializer;
            var declared = type.IsProgram && field.Attributes.Any(a => a.Name.FullName == Expose);
            switch (field.Type)
            {
                case ComponentTypeSymbol child:
                {
                    PathSegment[] childPath = [.. path, new PathSegment(field.Name)];
                    var element = value as BoundObjectInitializer;
                    if (BindInitializerExposure(field, child, element, childPath, declared) is { } exposed) result.Add(exposed);
                    VisitInstances(child, childPath, result);
                    break;
                }
                case ArrayTypeSymbol { Element: ComponentTypeSymbol child, Length: { } count }:
                {
                    var elements = (value as BoundArrayInitializer)?.Elements;
                    for (var i = 0; i < count; i++)
                    {
                        PathSegment[] childPath = [.. path, new PathSegment(field.Name, i)];
                        var element = elements is { } list && i < list.Length ? list[i] as BoundObjectInitializer : null;
                        if (BindInitializerExposure(field, child, element, childPath, declared) is { } exposed) result.Add(exposed);
                        VisitInstances(child, childPath, result);
                    }
                    break;
                }
            }
        }
    }

    private ContractExposure? BindInitializerExposure(FieldSymbol field, ComponentTypeSymbol type, BoundObjectInitializer? initializer,
        PathSegment[] path, bool declared)
    {
        if (initializer?.Syntax is not ObjectInitializer { Attributes: { Length: > 0 } attributes }) return null;
        CheckPeriod(attributes);
        var exposure = attributes.FirstOrDefault(a => a.Name.FullName == Expose);
        if (exposure is null)
        {
            Error(attributes[0], "requires [Expose] on the same instance initializer");
            return null;
        }
        if (declared)
        {
            Error(exposure, $"'{field.Name}' is already exposed on its declaration");
            return null;
        }

        var args = ReadArgs(exposure, "instance id", "Id", "Name", "Area");
        if (args.Text("") is not null && args.Text("Id") is not null) Error(exposure, "specify the instance id once");
        if ((args.Text("Id") ?? args.Text("")) is not { } id)
        {
            Error(exposure, "an exposed instance initializer requires an explicit instance id");
            return null;
        }

        var entities = BindType(type);
        if (entities.Count == 0)
        {
            Error(exposure, "the instance has no contract entities");
            return null;
        }

        if (!_ids.Add(id)) Error(exposure, $"instance id '{id}' is already used");
        var name = args.Text("Name");
        var device = type.Attributes.Any(a => a.Name.FullName == DeviceExports.DeviceAttribute && a.Arguments.Length == 0);
        var named = entities.Select(entity => entity.Key is "main" or "" ? entity with { Name = name ?? entity.Name } : entity).ToArray();
        // A nested instance never moves into a Full block of its own: its values are read through the split cells.
        return new ContractExposure(id, name, args.Text("Area"), ExportStrategy.Split, Period(attributes), path, field,
            device ? id : null, named) { Inputs = _inputs.GetValueOrDefault(type) };
    }

    private IEnumerable<ContractExposure> BindExposure(VariableSymbol variable, IReadOnlyList<AttributeNode> attributes, PathSegment[] path)
    {
        var exposure = attributes.FirstOrDefault(a => a.Name.FullName == Expose);
        var type = variable.Type is ArrayTypeSymbol array ? array.Element : variable.Type;
        var component = type as ComponentTypeSymbol;
        var ownContracts = attributes.Where(a => Library.HasAttribute(a.Name.FullName)).ToArray();
        var entities = component is not null ? BindType(component) : ownContracts.Select(a => BindSingle(variable, a, standalone: true))
            .OfType<ContractEntityBinding>().ToArray();
        var strategies = attributes.Where(a => a.Name.FullName is Full or Split).ToArray();
        if (strategies.Length > 1) Error(strategies[1], "[Full] and [Split] cannot be combined");
        if (exposure is null && strategies.FirstOrDefault() is { } unused)
            Error(unused, "requires [Expose] on the same declaration");
        if (exposure is null) yield break;

        var args = ReadArgs(exposure, "instance id", "Id", "Name", "Area");
        if (args.Text("") is not null && args.Text("Id") is not null) Error(exposure, "specify the instance id once");
        if (entities.Count == 0)
        {
            Error(exposure, "the instance has no contract entities");
            yield break;
        }
        if (component is null && entities.Count != 1 || component is not null && ownContracts.Length > 0)
        {
            Error(exposure, "a standalone value requires exactly one contract, and a component declares its contracts on its type");
            yield break;
        }

        var id = args.Text("Id") ?? args.Text("");
        if (id is not null && !_explicitIds.Add(exposure))
            Error(exposure, "an explicit instance id requires a single declarator");
        var strategy = attributes.Any(a => a.Name.FullName == Full) ? ExportStrategy.Full
            : attributes.Any(a => a.Name.FullName == Split) ? ExportStrategy.Split : ExportStrategy.ProjectDefault;
        var inputs = component is null ? null : _inputs.GetValueOrDefault(component);
        if (inputs is not null)
        {
            // The block needs its cells next to each other; inside a full instance other fields may lie between them.
            if (strategy == ExportStrategy.Full) Error(attributes.First(a => a.Name.FullName == Full), "cannot be used with [Input] fields");
            strategy = ExportStrategy.Split;
        }
        var device = component?.Attributes.Any(a => a.Name.FullName == DeviceExports.DeviceAttribute && a.Arguments.Length == 0) == true;
        var segment = Period(attributes);
        var name = args.Text("Name");
        var area = args.Text("Area");
        var count = variable.Type is ArrayTypeSymbol { Length: { } length } ? length : 1;
        for (var index = 0; index < count; index++)
        {
            PathSegment[] elementPath = variable.Type is ArrayTypeSymbol ? [.. path[..^1], new PathSegment(path[^1].Name, index)] : path;
            var key = id is null ? PublicExports.Format(elementPath) : variable.Type is ArrayTypeSymbol ? $"{id}[{index}]" : id;
            if (!_ids.Add(key)) Error(exposure, $"instance id '{key}' is already used");
            var named = entities.Select(entity => entity.Key is "main" or "" ? entity with { Name = name ?? entity.Name } : entity).ToArray();
            yield return new ContractExposure(key, name, area, strategy, segment, elementPath, variable, device ? key : null, named)
                { Inputs = inputs };
        }
    }

    private IEnumerable<ContractGroup> BindGroups()
    {
        if (compilation.Program is not { } program) yield break;
        var instances = Exposures.ToLookup(instance => PublicExports.Format(instance.Path), StringComparer.Ordinal);
        foreach (var port in program.Ports)
        {
            if (port.Declaration.Attributes.FirstOrDefault(a => a.Name.FullName == Expose) is not { } marker) continue;
            if (port.RefKind != RefKind.Ref || port.Type is not ArrayTypeSymbol { Element: InterfaceSymbol or ComponentTypeSymbol }
                || port.Initializer is not BoundArrayInitializer initializer)
            {
                Error(marker, "a group must be a program reference array initialized with static component references");
                continue;
            }

            var args = ReadArgs(marker, "instance id", "Id", "Name", "Area");
            if (args.Text("") is not null && args.Text("Id") is not null) Error(marker, "specify the group id once");
            var id = args.Text("Id") ?? args.Text("") ?? $"{program.PublicRootName}.{port.Name}";
            if (!_ids.Add(id)) Error(marker, $"instance id '{id}' is already used");
            var members = new List<ContractExposure>();
            foreach (var item in initializer.Elements)
            {
                if (item is BoundReferenceInitializer reference && StaticPath(reference.Target) is { } path
                    && instances[PublicExports.Format(path)].FirstOrDefault() is { } instance)
                    members.Add(instance);
                else
                    diagnostics.Error(AttributeArgumentError, item.Syntax.Span, Expose, "group member must refer to an exposed instance");
            }

            if (members.Count != initializer.Elements.Length) continue;
            var commands = GroupCommands(members);
            yield return new ContractGroup(id, args.Text("Name") ?? port.Name, args.Text("Area"), members.Select(m => m.Id).ToArray(), commands);
        }
    }

    private static IReadOnlyList<ContractGroupCommand> GroupCommands(List<ContractExposure> members)
    {
        if (members.Count == 0) return [];
        var commands = members.Select(member => member.Entities.SelectMany(entity => entity.Commands.Select(command =>
                (Key: (Id: entity.Contract.Id, EntityKey: entity.Key, Name: command.Key), command.Value)))
            .ToDictionary(command => command.Key, command => command.Value)).ToArray();
        var result = new List<ContractGroupCommand>();
        foreach (var (key, command) in commands[0])
        {
            if (commands.Any(member => !member.ContainsKey(key))) continue;
            var parameters = command.Parameters.Select((p, index) => Intersect(commands.Select(m => m[key].Parameters[index]).ToArray())).ToArray();
            if (parameters.All(p => p is not null))
                result.Add(new ContractGroupCommand(key.Id, key.EntityKey, key.Name, [.. parameters.Select(p => p!)]));
        }

        return result;
    }

    private static ContractValueBinding? Intersect(ContractValueBinding[] values)
    {
        var first = values[0];
        var integer = values.FirstOrDefault(value => value.Type is BuiltinTypeSymbol { IsInteger: true });
        var min = values.Max(v => v.Min);
        var max = values.Min(v => v.Max);
        if (integer is not null)
        {
            if (min is { } low) min = Math.Ceiling(low);
            if (max is { } high) max = Math.Floor(high);
        }

        if (min > max) return null;
        var options = first.Options.Where(option => values.All(v => v.Options.Any(o => o.Code == option.Code))).ToArray();
        if (first.Options.Count > 0 && options.Length == 0) return null;
        var type = first.Type is StringTypeSymbol
            ? values.Select(v => (StringTypeSymbol)v.Type).MinBy(v => v.Capacity)!
            : integer?.Type ?? first.Type;
        return first with { Type = type, Min = min, Max = max, Options = options };
    }

    private static IReadOnlyList<PathSegment>? StaticPath(BoundExpression expression) => expression switch
    {
        BoundVariableAccess { Variable: FieldSymbol field, Receiver: null } when field.Owner.IsProgram =>
            [new PathSegment(field.Owner.PublicRootName), new PathSegment(field.Name)],
        BoundVariableAccess { Variable: FieldSymbol field, Receiver: { } receiver } when StaticPath(receiver) is { } path =>
            [.. path, new PathSegment(field.Name)],
        BoundElementAccess { Index.ConstantValue: long index } element when StaticPath(element.Array) is { Count: > 0 } path =>
            [.. path.Take(path.Count - 1), new PathSegment(path[^1].Name, (int)index)],
        _ => null,
    };

    private static TypeSymbol? ValueType(Symbol member) => member switch
    {
        VariableSymbol variable => variable.Type,
        PropertySymbol property => property.Type,
        _ => null,
    };

    internal static IEnumerable<AttributeNode> Attributes(Symbol member) => member switch
    {
        FieldSymbol field => field.Attributes,
        GlobalSymbol global => global.Attributes,
        ComponentTypeSymbol type => type.Attributes,
        MethodSymbol { Declaration: { } method } => method.Attributes,
        PropertySymbol property => property.Declaration.Attributes,
        _ => [],
    };

    private static (double Min, double Max) WireRange(TypeSymbol type) => type switch
    {
        BuiltinTypeSymbol { IsInteger: true } integer => ((double)integer.IntegerRange.Min, (double)integer.IntegerRange.Max),
        BuiltinTypeSymbol { Kind: BuiltinKind.Float } => (-float.MaxValue, float.MaxValue),
        BuiltinTypeSymbol { Kind: BuiltinKind.Time } => (int.MinValue, int.MaxValue),
        _ => (double.MinValue, double.MaxValue),
    };

    private static bool CanWriteConstant(JsonElement constant, ContractValueBinding target)
    {
        if (target.Type is EnumTypeSymbol)
            return target.Options.Any(option => option.Code == constant.GetString());
        if (constant.ValueKind != JsonValueKind.Number) return true;
        var (typeMin, typeMax) = WireRange(target.Type);
        var value = constant.GetDouble();
        return value >= Math.Max(target.Min ?? typeMin, typeMin) && value <= Math.Min(target.Max ?? typeMax, typeMax)
            && (target.Type is not BuiltinTypeSymbol { IsInteger: true } || double.IsInteger(value));
    }

    private void CheckPeriod(IEnumerable<AttributeNode> attributes)
    {
        var period = attributes.Where(a => a.Name.FullName is Fast or Slow).ToArray();
        if (period.Length > 1) Error(period[1], "[Fast] and [Slow] cannot be combined");
        if (period.FirstOrDefault() is { } marker && compilation.Options.Export.Segment(Period(period)!) is null)
            Error(marker, $"project has no '{Period(period)}' segment");
    }

    private static string? Period(IEnumerable<AttributeNode> attributes) =>
        attributes.FirstOrDefault(a => a.Name.FullName is Fast or Slow)?.Name.FullName.ToLowerInvariant();

    private bool CheckLocalKey(AttributeNode attribute, string key)
    {
        if (key != "main" && IsIdentifier(key)) return true;
        Error(attribute, $"invalid or reserved local entity key '{key}'");
        return false;
    }

    private void Error(AttributeNode attribute, string message) =>
        diagnostics.Error(AttributeArgumentError, attribute.Span, attribute.Name.FullName, message);

    private readonly record struct Arguments(Dictionary<string, object>? Values)
    {
        public string? Text(string key) => Values?.GetValueOrDefault(key) as string;
        public double? Number(string key) => Values?.GetValueOrDefault(key) as double?;
        public bool HasMetadata => Values?.Keys.Any(k => k is "Unit" or "Min" or "Max" or "Step") == true;
    }

    private Arguments ReadArgs(AttributeNode attribute, string? positional, params string[] named)
    {
        var result = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var arg in attribute.Arguments)
        {
            var key = arg.Name?.Text ?? "";
            if (key.Length == 0 ? positional is null : !named.Contains(key, StringComparer.Ordinal))
            {
                Error(attribute, key.Length == 0 ? "does not accept a positional argument" : $"unknown argument '{key}'");
                continue;
            }

            var number = key is "Min" or "Max" or "Step";
            object? value = number ? NumericLiteral(arg.Value) : arg.Value is LiteralExpression { Kind: LiteralKind.String } text ? text.Value : null;
            if (value is null || value is string { Length: 0 } && key is "" or "Id")
            {
                Error(attribute, $"'{arg.Name?.Text ?? positional}' requires a {(number ? "numeric" : "string")} literal");
            }
            else if (!result.TryAdd(key, value)) Error(attribute, $"'{arg.Name?.Text ?? positional}' was specified more than once");
        }
        return new Arguments(result);
    }

    private static double? NumericLiteral(Expression expression) => expression switch
    {
        LiteralExpression { Kind: LiteralKind.Integer or LiteralKind.Real } literal => Convert.ToDouble(literal.Value, CultureInfo.InvariantCulture),
        UnaryExpression { Operator: UnaryOperator.Minus, Operand: LiteralExpression literal } => -NumericLiteral(literal),
        _ => null,
    };
}
