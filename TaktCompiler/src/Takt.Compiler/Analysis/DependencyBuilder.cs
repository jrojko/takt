using System.Globalization;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.Analysis;

internal sealed record DependencySite(CallableSymbol Caller, Symbol Callee, BoundExpression? Receiver,
    SourceSpan Source, bool Elements, bool Conditional, bool Unreachable, string? Kind = null)
{
    internal static string IdFor(SourceSpan source) => $"{source.FilePath}:{source.StartOffset}:{source.EndOffset}";
}

internal sealed class DependencyBuilder(Compilation compilation, IReadOnlyList<DependencySite> sites,
    IReadOnlyDictionary<LocalSymbol, (BoundExpression Target, bool Elements)> aliases,
    IReadOnlySet<ComponentTypeSymbol> exportedTypes)
{
    private sealed record Instance(string Path, ComponentTypeSymbol Type, bool Template)
    {
        public string Id => "instance:" + Path;
    }

    private sealed record Reference(string InstanceId, string Context, BoundExpression Target);
    private sealed record ComputedInput(string InstanceId, string Context, MethodSymbol Getter);

    private readonly DependencyGraph _graph = new();
    private readonly Dictionary<string, Instance> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<ComponentTypeSymbol, List<Instance>> _byType = [];
    private readonly Dictionary<string, Reference> _references = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ComputedInput> _computedInputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _arrayLengths = new(StringComparer.Ordinal);
    private readonly HashSet<MethodSymbol> _handlers = [];
    private readonly Dictionary<string, string> _display = new(StringComparer.Ordinal);
    // A13/A14: the array presented by each instance of a group adapter, and where it was first bound.
    private readonly Dictionary<string, (string Array, SourceSpan Binding)> _groups = new(StringComparer.Ordinal);
    // Reference members of uninstantiated declarations: nothing ever binds them.
    private readonly HashSet<string> _unbound = new(StringComparer.Ordinal);
    private bool _membersConnected;
    // Call sites without a receiver: a method calling its own instance.
    private readonly HashSet<string> _ownCalls = new(StringComparer.Ordinal);

    public DependencyGraph Build()
    {
        foreach (var evt in compilation.Types.SelectMany(type => type.Members.OfType<EventSymbol>()))
            foreach (var (_, handler, _) in evt.Subscriptions) _handlers.Add(handler);

        foreach (var declaration in TypeDeclarations(compilation.GlobalNamespace))
        {
            var kind = declaration is ComponentTypeSymbol { IsProgram: true } ? "program" : "type";
            var name = declaration is TypeSymbol type ? type.DisplayName :
                QualifiedAliasName((TypeAliasSymbol)declaration);
            var id = "type:" + name;
            Add(new(id, kind, name, declaration.Location, Type: name, TypeKind: declaration.KindName));
            if (declaration is InterfaceSymbol iface)
            {
                foreach (var method in iface.Methods)
                {
                    var member = Member(null, method, "method");
                    _graph.Connect(id, member, "contains", method.Location, false);
                }
                // E06: a contract event is only declared here; emit and handlers belong to the implementations.
                foreach (var evt in iface.Events)
                {
                    var member = "event:" + iface.DisplayName + "." + evt.Name;
                    Add(new(member, "event", evt.Name, evt.Location, 0, Type: iface.DisplayName, DeclarationId: member));
                    _graph.Connect(id, member, "contains", evt.Location, false);
                }
            }
            else if (declaration is ComponentTypeSymbol component)
                foreach (var implementedInterface in component.Interfaces)
                    _graph.Connect(id, TypeId(implementedInterface), "implements", component.Location, false);
        }

        Instance? root = null;
        if (compilation.Program is { } program)
            root = AddInstance(program.FullName, program, TypeId(program), program.Location, null, null, false);

        // Uninstantiated declarations still have executable bodies. Analyze them in a separate template context.
        foreach (var type in compilation.Types.Where(type =>
            type.Group is null && (!_byType.ContainsKey(type) || exportedTypes.Contains(type))))
            AddInstance("<" + type.FullName + ">", type, TypeId(type), type.Location, null, null, true);

        foreach (var (path, reference) in _references)
        {
            var targets = Addresses(reference.Target, reference.Context);
            foreach (var target in targets)
            {
                if (_computedInputs.TryGetValue(target, out var input))
                {
                    ConnectInput(reference.InstanceId, input, reference.Target.Syntax.Span, path, targets.Count > 1);
                    continue;
                }
                var id = _instances.TryGetValue(target, out var instance) ? instance.Id : "storage:" + target;
                if (instance is null) Add(new(id, "storage", target, reference.Target.Syntax.Span));
                _graph.Connect(reference.InstanceId, id, "reference", reference.Target.Syntax.Span,
                    synchronous: false, possible: targets.Count > 1, siteId: path);
            }
        }

        foreach (var fn in compilation.Functions) Member(null, fn, "function");
        foreach (var instance in _instances.Values) ConnectMembers(instance);
        foreach (var (path, binding) in _computedInputs)
            ConnectInput(binding.InstanceId, binding, binding.Getter.Location, path);
        _membersConnected = true;

        if (root is not null)
        {
            foreach (var evt in compilation.Types.SelectMany(t => t.Members.OfType<EventSymbol>()))
            {
                var order = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (source, handler, _) in evt.Subscriptions)
                    foreach (var path in Addresses(source, root.Path))
                    {
                        if (!_instances.TryGetValue(path, out var instance)) continue;
                        var ordinal = order.GetValueOrDefault(path);
                        order[path] = ordinal + 1;
                        var handlerId = Member(root, handler, "handler");
                        _graph.NodesById[handlerId] = _graph.NodesById[handlerId] with { Name = $"on {path}.{evt.Name} #{ordinal + 1}" };
                        _graph.Connect(Member(instance, evt, "event"), handlerId,
                            "handler", handler.Location, conditional: !evt.ReturnsVoid && ordinal > 0, order: ordinal);
                    }
            }

            Entry(root, root.Type.CycleStart, "P 0");
            foreach (var entry in compilation.ProcessMethods.Where(entry => entry.Process == 0))
                Entry(root, entry.Method, "P 0");
            Entry(root, root.Type.CycleEnd, "P 0");
            foreach (var entry in compilation.ProcessMethods.Where(entry => entry.Process != 0).OrderBy(entry => entry.Process))
                Entry(root, entry.Method, FormattableString.Invariant($"P {entry.Process}"));
            Entry(root, root.Type.Startup, "P 58");
        }

        foreach (var type in exportedTypes)
        {
            var instance = _instances["<" + type.FullName + ">"];
            Entry(instance, type.LookupMember("Takt") as MethodSymbol, "ST program", external: true);
        }

        // The sites of adapters come last: a local reference to a group can add an adapter instance.
        foreach (var site in sites.Where(site => !site.Unreachable)
            .OrderBy(site => site.Caller is MethodSymbol { Owner: ComponentTypeSymbol { Group: not null } }))
        {
            if (site.Caller is MethodSymbol { Owner: ComponentTypeSymbol owner })
                foreach (var instance in _byType.GetValueOrDefault(owner)?.ToArray() ?? []) AddSite(site, instance);
            else AddSite(site, null);
        }

        DependencyAnalysis.Run(_graph, compilation.Options, _display, _ownCalls);
        CheckEmptyGroups(); // after Run, which starts with an empty list of messages
        return _graph;
    }

    private void ConnectInput(string from, ComputedInput input, SourceSpan source, string path, bool possible = false) =>
        _graph.Connect(from, Member(_instances[input.Context], input.Getter, "method"), "computedInput",
            source, synchronous: false, possible: possible, siteId: path);

    private void ConnectMembers(Instance instance)
    {
        foreach (var method in instance.Type.Methods)
            _graph.Connect(instance.Id, Member(instance, method, _handlers.Contains(method) ? "handler" : "method"),
                "contains", method.Location, false);
        foreach (var evt in instance.Type.Members.OfType<EventSymbol>())
            _graph.Connect(instance.Id, Member(instance, evt, "event"), "contains", evt.Location, false);
    }

    /// <summary>A13/A14: one instance of the adapter for each array presented as one component.</summary>
    private string GroupInstance(string array, ComponentTypeSymbol adapter, SourceSpan binding)
    {
        var iface = adapter.Group!.Interface;
        var path = $"{array}<{iface.DisplayName}>";
        if (_groups.TryAdd(path, (array, binding)))
        {
            var instance = AddInstance(path, adapter, TypeId(iface), binding, null, null, array.StartsWith('<'));
            if (_membersConnected) ConnectMembers(instance);
        }
        return path;
    }

    private int GroupLength(string path, ComponentTypeSymbol adapter) =>
        _arrayLengths.TryGetValue(_groups[path].Array, out var bound) ? bound : adapter.Group!.Array.Length ?? 0;

    /// <summary>A11: min and max have no value for no elements, so an empty group cannot give one.</summary>
    private void CheckEmptyGroups()
    {
        foreach (var (path, group) in _groups)
        {
            var instance = _instances[path];
            if (instance.Template || GroupLength(path, instance.Type) != 0) continue;
            var iface = instance.Type.Group!.Interface;
            foreach (var method in iface.Methods.Where(m => m.GroupAggregate is ArrayAggregate.Min or ArrayAggregate.Max))
            {
                _graph.Messages.Add(new(SemanticErrors.GroupEmpty.Create(group.Binding, group.Array, iface.DisplayName,
                    method.Name, method.GroupAggregate.ToString()!.ToLowerInvariant()), "emptyGroup", []));
            }
        }
    }

    private static IEnumerable<Symbol> TypeDeclarations(NamespaceSymbol space)
    {
        foreach (var member in space.Members)
        {
            if (member is NamespaceSymbol nested)
            {
                foreach (var declaration in TypeDeclarations(nested)) yield return declaration;
            }
            else if (member is TypeSymbol or TypeAliasSymbol { IsValue: not true }) yield return member;
        }
    }

    private static string QualifiedAliasName(TypeAliasSymbol alias) =>
        alias.Context.Namespace.IsGlobal ? alias.Name : $"{alias.Context.Namespace.FullName}.{alias.Name}";

    private void Entry(Instance instance, MethodSymbol? method, string process, bool external = false)
    {
        if (method is null) return;
        _graph.Entries.Add(new(Member(instance, method, "method"), process, compilation.Options.MaxCallDepth,
            external ? 1 : 0, external));
    }

    private Instance AddInstance(string path, ComponentTypeSymbol type, string parent, SourceSpan source,
        BoundObjectInitializer? initializer, string? context, bool template)
    {
        var instance = new Instance(path, type, template);
        _instances.Add(path, instance);
        if (!_byType.TryGetValue(type, out var siblings)) _byType[type] = siblings = [];
        siblings.Add(instance);
        Add(new(instance.Id, "instance", path, source, InstancePath: path, Type: type.FullName,
            DeclarationId: TypeId(type), Template: template));
        _graph.Connect(parent, instance.Id, "contains", source, false);

        if (initializer is not null && context is not null)
            foreach (var binding in initializer.Members)
            {
                if (binding.Member is PortSymbol bound) Bind(bound, binding.Value, context);
            }

        // A15: reference members of the root program bind themselves, relative to the program.
        if (type.IsProgram)
            foreach (var port in type.Ports)
                if (port.Initializer is { } value) Bind(port, value, path);

        foreach (var field in type.Fields)
        {
            var child = path + "." + field.Name;
            if (field.Type is ComponentTypeSymbol childType)
                AddInstance(child, childType, instance.Id, field.Location, field.Initializer as BoundObjectInitializer, path, template);
            if (field.Type is ArrayTypeSymbol { Element: ComponentTypeSymbol elementType, Length: { } count } shape)
            {
                var elements = (field.Initializer as BoundArrayInitializer)?.Elements;
                for (var i = 0; i < count; i++)
                    AddInstance(Element(child, shape, i), elementType, instance.Id, field.Location,
                        elements is { } list && i < list.Length ? list[i] as BoundObjectInitializer : null, path, template);
            }
        }
        return instance;

        void Bind(PortSymbol member, BoundInitializer value, string from)
        {
            var port = path + "." + member.Name;
            if (value is BoundArrayInitializer array && member.Type is ArrayTypeSymbol shape)
            {
                _arrayLengths.Add(port, array.Elements.Length);
                for (var i = 0; i < array.Elements.Length; i++)
                    BindElement(Element(port, shape, i), array.Elements[i]);
            }
            else BindElement(port, value);

            void BindElement(string slot, BoundInitializer binding)
            {
                if (binding is BoundReferenceInitializer reference)
                    _references.Add(slot, new(instance.Id, from, reference.Target));
                else if (binding is BoundComputedInput computed)
                    _computedInputs.Add(slot, new(instance.Id, from, computed.Getter));
            }
        }
    }

    private void AddSite(DependencySite site, Instance? instance)
    {
        var from = Member(instance, site.Caller, site.Caller is MethodSymbol handler && _handlers.Contains(handler)
            ? "handler" : instance is null ? "function" : "method");
        var siteId = DependencySite.IdFor(site.Source);
        if (site.Kind is { } taskOperation && site.Callee is MethodSymbol task && compilation.Program is { } program)
        {
            _graph.Connect(from, Member(_instances[program.FullName], task, "method"), taskOperation, site.Source,
                synchronous: false, conditional: site.Conditional, siteId: siteId);
            return;
        }

        void Connect(string to, string kind = "call", bool possible = false) =>
            _graph.Connect(from, to, kind, site.Source, conditional: site.Conditional, possible: possible, siteId: siteId);

        switch (site.Callee)
        {
            case PortSymbol { CanBeComputed: true }:
            {
                var targets = Addresses(site.Receiver, instance?.Path, site.Elements);
                foreach (var target in targets)
                    if (_computedInputs.TryGetValue(target, out var input))
                        Connect(Member(_instances[input.Context], input.Getter, "method"), "indirectCall", targets.Count > 1);
                break;
            }
            case EventSymbol evt:
                Connect(Member(instance, evt, "event"), "emit");
                break;
            case FunctionSymbol fn:
                Connect(Member(null, fn, "function"));
                break;
            case IecFunctionSymbol fn:
                Connect(External(fn.Name, "stFunction"));
                break;
            case IecFbTypeSymbol fb:
            {
                var paths = Addresses(site.Receiver, instance?.Path, site.Elements);
                if (paths.Count == 0) Connect(External(fb.Name, "stFunctionBlock"));
                foreach (var path in paths)
                    Connect(External(fb.Name, "stFunctionBlock", path), paths.Count > 1 ? "indirectCall" : "call", paths.Count > 1);
                break;
            }
            case MethodSymbol method:
            {
                if (site.Receiver is null) _ownCalls.Add(siteId);
                var paths = Addresses(site.Receiver, instance?.Path, site.Elements, out var throughUnbound, out var noElement);
                var candidates = paths.Select(path => _instances.GetValueOrDefault(path)).OfType<Instance>()
                    .Where(candidate => Implements(candidate.Type, method.Owner)).ToList();
                // No target because the bound array has no such element (D-120: a leaf of a tree). This is a complete answer.
                var noTarget = paths.Count == 0 && noElement;
                var unresolved = paths.Count == 0 && !noTarget || candidates.Count != paths.Count;
                if (unresolved)
                {
                    // A parameter or an unresolved alias may refer to any compatible receiver in this program.
                    candidates = method.Owner is ComponentTypeSymbol owner
                        ? (_byType.GetValueOrDefault(owner) ?? []).Where(candidate => !candidate.Template || instance?.Template is true).ToList()
                        : _instances.Values.Where(candidate => Implements(candidate.Type, method.Owner) &&
                            (!candidate.Template || instance?.Template is true) &&
                            (candidate.Type.Group is null || instance is not ({ Template: true } or { Type.Group: not null }))).ToList();
                }
                // A call through an unbound reference of a declaration without instances reaches no declaration without
                // instances: assuming that it may reach itself would report a cycle which no program can build.
                if (unresolved && throughUnbound) candidates.RemoveAll(candidate => candidate.Template);
                var possible = unresolved || candidates.Count > 1;
                var kind = method.IsInterfaceMethod || possible ? "indirectCall" : "call";
                foreach (var candidate in candidates)
                    if (candidate.Type.LookupMember(method.Name) is MethodSymbol implementation)
                        Connect(Member(candidate, implementation, "method"), kind, possible);
                    else if (method.Owner == candidate.Type) // Property accessors are stored on the property.
                        Connect(Member(candidate, method, "method"), kind, possible);
                if (candidates.Count == 0 && !noTarget || unresolved && (instance?.Template is true || compilation.IsLibrary))
                    Connect(External($"{method.Owner.DisplayName}.{method.Name}", "unknown"), "indirectCall", true);
                break;
            }
        }
    }

    private static bool Implements(ComponentTypeSymbol component, TypeSymbol owner) =>
        component == owner || owner is InterfaceSymbol iface && component.Interfaces.Contains(iface);

    private IReadOnlyList<string> Addresses(BoundExpression? expression, string? self, bool elements = false) =>
        Addresses(expression, self, elements, out _, out _);

    private IReadOnlyList<string> Addresses(BoundExpression? expression, string? self, bool elements,
        out bool throughUnbound, out bool noElement)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        var unbound = false;
        var missing = false;
        var unknown = false;
        string[] result = Resolve(expression, self, elements).Distinct(StringComparer.Ordinal).ToArray();
        throughUnbound = unbound;
        noElement = missing && !unknown;
        return result;

        IEnumerable<string> Resolve(BoundExpression? value, string? context, bool all = false)
        {
            if (!all) return Place(value, context);
            return value?.Type is ArrayTypeSymbol shape ? Elements(Place(value, context), shape, null) : Unknown();
        }

        IEnumerable<string> Place(BoundExpression? value, string? context) => value switch
        {
            null when context is not null => [context],
            BoundVariableAccess { Variable: FieldSymbol field, Receiver: var receiver } =>
                Place(receiver, context).Select(parent => parent + "." + field.Name),
            BoundVariableAccess { Variable: PortSymbol port, Receiver: var receiver } =>
                Place(receiver, context).SelectMany(parent => Port(parent, port)),
            BoundGroupAdapter group =>
                Place(group.Items, context).ToArray().Select(array => GroupInstance(array, group.Adapter, group.Syntax.Span)).ToArray(),
            // The array of an adapter, inside its generated methods.
            BoundVariableAccess { Variable: LocalSymbol items } when context is not null && _groups.TryGetValue(context, out var own)
                && _instances[context].Type.Group!.Items == items => Array(own.Array),
            BoundVariableAccess { Variable: LocalSymbol local } when aliases.TryGetValue(local, out var alias) =>
                Resolve(alias.Target, context, alias.Elements),
            BoundVariableAccess { Variable: IecVariableSymbol iec } => ["IEC." + IecNameComparer.Fold(iec.Name)],
            BoundVariableAccess { Variable: GlobalSymbol global } => [global.FullName],
            BoundElementAccess { Array.Type: ArrayTypeSymbol shape } element =>
                Elements(Place(element.Array, context), shape, element.Index.ConstantValue as long?),
            BoundConversion conversion => Place(conversion.Operand, context),
            _ => Unknown(),
        };

        IEnumerable<string> Unknown()
        {
            unknown = true;
            return [];
        }

        IEnumerable<string> Elements(IEnumerable<string> arrays, ArrayTypeSymbol shape, long? index)
        {
            foreach (var array in arrays)
            {
                var known = _arrayLengths.TryGetValue(array, out var bound);
                var count = known ? bound : shape.Length ?? 0;
                var offset = index ?? 0; // BoundArrayIndex is already normalized to a flat offset.
                var end = index is null ? count : offset < count ? offset + 1 : count;
                missing |= known && Math.Max(0, offset) >= Math.Min(count, end);
                for (var i = Math.Max(0, offset); i < Math.Min(count, end); i++)
                    foreach (var target in Follow(Element(array, shape, (int)i))) yield return target;
            }
        }

        IEnumerable<string> Port(string parent, PortSymbol port)
        {
            var path = parent + "." + port.Name;
            if (_instances.GetValueOrDefault(parent) is { Template: true } && !_references.ContainsKey(path)
                && !_arrayLengths.ContainsKey(path) && !_computedInputs.ContainsKey(path))
                _unbound.Add(path);
            unbound |= _unbound.Contains(path);
            return Follow(path);
        }

        IEnumerable<string> Array(string path)
        {
            unbound |= _unbound.Contains(path);
            return [path];
        }

        IEnumerable<string> Follow(string path)
        {
            if (!_references.TryGetValue(path, out var reference))
                return [path];
            if (!active.Add(path)) return Unknown();
            var targets = Place(reference.Target, reference.Context).ToArray();
            active.Remove(path);
            return targets;
        }
    }

    private static string Element(string array, ArrayTypeSymbol shape, int offset)
    {
        var dimensions = shape.Dimensions;
        if (dimensions.IsEmpty) return array + "[" + offset.ToString(CultureInfo.InvariantCulture) + "]";
        var indices = new string[dimensions.Length];
        for (var i = dimensions.Length - 1; i >= 0; i--)
        {
            var dimension = dimensions[i];
            indices[i] = (offset % dimension.Length + dimension.Lower).ToString(CultureInfo.InvariantCulture);
            offset /= dimension.Length;
        }
        return $"{array}[{string.Join(",", indices)}]";
    }

    private static string TypeId(TypeSymbol type) => "type:" + type.DisplayName;

    private string Member(Instance? instance, Symbol symbol, string kind)
    {
        if (symbol is MethodSymbol handler && _handlers.Contains(handler)) kind = "handler";
        var type = instance?.Type.DisplayName ?? (symbol as MethodSymbol)?.Owner.DisplayName;
        var qualified = symbol is FunctionSymbol fn ? fn.FullName : $"{type}.{symbol.Name}";
        var declarationId = kind + ":" + qualified;
        if (symbol is CallableSymbol callable) _graph.CallableDeclarations.TryAdd(callable, declarationId);
        var id = instance is null ? declarationId : $"{kind}:{instance.Path}/{symbol.Name}";
        Add(new(id, kind, symbol is FunctionSymbol ? qualified : symbol.Name, symbol.Location, kind == "event" ? 0 : 1,
            instance?.Id, instance?.Path, type, declarationId, Template: instance?.Template is true));
        _display[id] = qualified;
        return id;
    }

    private string External(string name, string kind, string? path = null)
    {
        var id = kind + ":" + (kind == "unknown" ? name : IecNameComparer.Fold(name)) + (path is null ? "" : "/" + path);
        Add(new(id, kind, name, SourceSpan.None, 1, InstancePath: path, Opaque: true));
        return id;
    }

    private void Add(DependencyNode node) => _graph.NodesById.TryAdd(node.Id, node);
}
