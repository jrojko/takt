using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Binding;

/// <summary>
/// Semantic analysis of a whole Takt program. Passes:
/// 1. declare namespaces and top-level symbols,
/// 2. declare members and resolve all signatures,
/// 3. type-level checks (interfaces, instance cycles, program, attributes and exports),
/// 4. bind initializers and bodies (bound tree, flow analysis, call graph),
/// 5. whole-program checks (recursion, call depth, export name collisions).
/// </summary>
internal sealed partial class SemanticAnalyzer
{
    private readonly Compilation _c;
    private readonly DiagnosticBag _d;
    private readonly List<ConstantSymbol> _constants = [];
    private readonly Dictionary<ConstantMember, ConstantSymbol> _predeclaredConstants = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<StructTypeSymbol> _declaredStructs = [];
    private readonly HashSet<StructTypeSymbol> _activeStructs = [];
    private readonly HashSet<ComponentTypeSymbol> _declaredTypes = [];
    private readonly HashSet<GlobalSymbol> _resolvedGlobals = [];
    private readonly HashSet<GlobalSymbol> _activeGlobals = [];

    /// <summary>D-114: fields, reference members, properties and aliases already declared, also ahead of their turn.</summary>
    private readonly Dictionary<MemberDeclaration, Symbol> _dataMembers = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<MemberDeclaration> _activeMembers = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The component or struct whose member declarations are being resolved: array bounds may name its constants and ask
    /// for the length and size of its data members.
    /// </summary>
    private Symbol? _declaringOwner;
    private readonly List<TypeAliasSymbol> _aliases = [];
    private readonly List<NominalScalarTypeSymbol> _nominalTypes = [];
    private readonly Dictionary<(EnumTypeSymbol Enum, int Ordinal), long?> _enumValues = [];
    private readonly HashSet<(EnumTypeSymbol Enum, int Ordinal)> _activeEnumMembers = [];
    private readonly List<(StaticAssertion Assertion, LookupContext Lookup, ComponentTypeSymbol? Owner)> _assertions = [];

    public SemanticAnalyzer(Compilation compilation, DiagnosticBag diagnostics)
    {
        _c = compilation;
        _d = diagnostics;
    }

    public void Run()
    {
        foreach (var unit in _c.Units)
        {
            DeclareUnit(unit);
        }

        CheckUsings();
        // TaktFuzz N-021: 'implements' may stand in a constant an array bound needs, so before any constant is evaluated
        foreach (var t in _c.Types) BindInterfaces(t);
        // L37: array bounds may need constants, enum items and struct layouts before their pass comes
        foreach (var t in _c.Types) PredeclareMemberConstants(t);
        foreach (var e in _c.Enums) DeclareEnumSignature(e);
        foreach (var alias in _aliases.Where(alias => !IsValueAlias(alias))) ResolveTypeAlias(alias, alias.Location);
        foreach (var nominal in _nominalTypes) ResolveNominalType(nominal);

        foreach (var s in _c.Structs) EnsureStructFields(s);
        CheckStructCycles();
        foreach (var i in _c.Interfaces) DeclareInterfaceMembers(i);
        foreach (var t in _c.Types) DeclareTypeMembers(t);
        foreach (var f in _c.Functions) DeclareFunctionSignature(f);
        foreach (var g in _c.Globals) EnsureGlobalType(g, g.Declaration.Name.Span);
        foreach (var constant in _constants) ResolveConstantType(constant);

        foreach (var t in _c.Types) CheckInterfaces(t);
        CheckInstanceCycles();
        CheckInstanceArrayPorts();
        CheckProgram();
        DeclareEventHandlers();
        CheckAttributes();
        foreach (var e in _c.Enums) EvaluateEnumMembers(e);
        foreach (var constant in _constants) EvaluateConstant(constant, constant.Definition);
        foreach (var alias in _aliases.Where(IsValueAlias)) ValidateValueAlias(alias);
        foreach (var type in _c.Types)
            foreach (var alias in type.Aliases.Values) ValidateValueAlias(alias);
        foreach (var iface in _c.Interfaces)
            foreach (var method in iface.Methods) BindParameterDefaults(method, iface.Context);
        foreach (var type in _c.Types)
            foreach (var method in type.Methods) BindParameterDefaults(method, type.Context, type);
        foreach (var function in _c.Functions) BindParameterDefaults(function, function.Context);

        foreach (var s in _c.Structs)
        {
            foreach (var f in s.Fields) BindStructFieldDefault(s, f);
        }

        foreach (var g in _c.Globals) BindGlobalInitializer(g);
        foreach (var t in _c.Types)
        {
            // In declaration order: program references (A15) and fields may use the references declared before them.
            foreach (var member in t.Members)
            {
                if (member is FieldSymbol f) BindFieldInitializer(t, f);
                else if (t.IsProgram && member is PortSymbol { Declaration.Initializer: not null } port) BindProgramReference(t, port);
            }
        }

        ClassifyForwardedInputs();
        ConnectEventHandlers();

        foreach (var (assertion, lookup, owner) in _assertions)
        {
            _ctx = new BodyContext { Lookup = lookup, This = owner };
            BindAssertion(assertion);
        }

        foreach (var t in _c.Types)
        {
            foreach (var m in t.Methods) BindBody(m, t, t.Context);
        }

        foreach (var f in _c.Functions) BindBody(f, null, f.Context);

        _c.Types.AddRange(_newAdapters);
        _c.DependencySites = _dependencySites;
        CheckExportNames();
        if (!_d.HasErrors) CheckCalls();
    }

    private void Error(DiagnosticDescriptor descriptor, SourceSpan span, params object[] args) =>
        _d.Add(descriptor.Create(span, args));

    // --- Pass 1: namespaces and top-level declarations ---------------------------------------

    private void DeclareUnit(CompilationUnit unit)
    {
        // Compiler-only namespace, deliberately not registered in the user's global scope.
        var runtime = _c.RuntimeOf(unit);
        var unitNamespace = runtime == RuntimeKind.Tangent
            ? new NamespaceSymbol("<taktRuntime>", _c.GlobalNamespace)
            : _c.GlobalNamespace;
        var fileContext = new LookupContext(unitNamespace, unit.Usings, unit.FilePath) { SymbolChanges = unit.SymbolChanges, Runtime = runtime };
        foreach (var d in unit.Declarations)
        {
            DeclareTopLevel(d, unitNamespace, fileContext);
        }

        foreach (var nsDecl in unit.Namespaces)
        {
            var ns = _c.GlobalNamespace;
            foreach (var part in nsDecl.Name.Parts)
            {
                CheckTaskName(part);
                var existing = ns.Lookup(part.Text);
                if (existing is not null and not NamespaceSymbol)
                {
                    Error(NamespaceConflict, part.Span, part.Text);
                }

                ns = ns.GetOrAddNamespace(part.Text);
                if (ns.EditorDeclarationLocation == SourceSpan.None) ns.EditorDeclarationLocation = part.Span;
            }

            var context = new LookupContext(ns, [.. unit.Usings, .. nsDecl.Usings], unit.FilePath) { SymbolChanges = unit.SymbolChanges, Runtime = runtime };
            foreach (var d in nsDecl.Declarations)
            {
                DeclareTopLevel(d, ns, context);
            }
        }
    }

    private void DeclareTopLevel(Declaration declaration, NamespaceSymbol ns, LookupContext context)
    {
        if (declaration is StaticAssertionDeclaration check)
        {
            _assertions.Add((check.Assertion, context, null));
            return;
        }

        Symbol? symbol = declaration switch
        {
            TypeDeclaration or ProgramDeclaration => new ComponentTypeSymbol(declaration, ns, context),
            InterfaceDeclaration i => new InterfaceSymbol(i, ns, context),
            FunctionDeclaration f => new FunctionSymbol(f, ns, context),
            GlobalDeclaration or ExternDeclaration => new GlobalSymbol(declaration, ns, context),
            EnumDeclaration e => new EnumTypeSymbol(e, ns, context),
            StructDeclaration s => new StructTypeSymbol(s, ns, context),
            ConstantDeclaration c => new ConstantSymbol(c.Definition, context, null),
            TypeAliasDeclaration a => new TypeAliasSymbol(a, context),
            NominalTypeDeclaration n => new NominalScalarTypeSymbol(n, ns, context),
            _ => throw new InvalidOperationException(declaration.GetType().Name),
        };

        if (declaration.Name.Text == ProgramProcesses.TasksName)
        {
            CheckTaskName(declaration.Name);
            return;
        }

        if (BuiltinTypeSymbol.ByName.ContainsKey(symbol.Name) || symbol.Name == "void")
        {
            Error(ReservedName, symbol.Location, symbol.Name);
            return;
        }

        if (!ns.TryAdd(symbol))
        {
            var existing = ns.Lookup(symbol.Name)!;
            if (existing is NamespaceSymbol)
            {
                Error(NamespaceConflict, symbol.Location, symbol.Name);
            }
            else
            {
                Error(DuplicateDeclaration, symbol.Location, symbol.Name, Where(ns));
            }

            return;
        }

        switch (symbol)
        {
            case ComponentTypeSymbol t: _c.Types.Add(t); break;
            case InterfaceSymbol i: _c.Interfaces.Add(i); break;
            case FunctionSymbol f: _c.Functions.Add(f); break;
            case GlobalSymbol g: _c.Globals.Add(g); break;
            case EnumTypeSymbol e: _c.Enums.Add(e); break;
            case StructTypeSymbol s: _c.Structs.Add(s); break;
            case ConstantSymbol c: _constants.Add(c); break;
            case TypeAliasSymbol a: _aliases.Add(a); break;
            case NominalScalarTypeSymbol n: _nominalTypes.Add(n); break;
        }
    }

    private static string Where(NamespaceSymbol ns) => ns.IsGlobal ? "the global namespace" : $"namespace '{ns.FullName}'";

    // --- Pass 2: members and signatures --------------------------------------------------------

    private void ResolveNominalType(NominalScalarTypeSymbol nominal)
    {
        var syntax = nominal.Declaration.UnderlyingType;
        var type = ResolveType(syntax, nominal.Context);
        if (type is BuiltinTypeSymbol builtin && (builtin.IsNumeric || builtin.IsBitString))
        {
            nominal.Underlying = builtin;
        }
        else if (!type.IsError)
        {
            Error(TypedefUnderlyingType, syntax.Span, nominal.DisplayName, type.DisplayName);
        }
    }

    /// <summary>
    /// Declares the fields once, also on demand while another declaration needs them (L37, L40). False while the
    /// fields of <paramref name="s"/> are being declared, i.e. the struct depends on itself.
    /// </summary>
    private bool EnsureStructFields(StructTypeSymbol s)
    {
        if (s.Declaration is null || _declaredStructs.Contains(s)) return true;
        if (!_activeStructs.Add(s)) return false;
        var owner = _declaringOwner;
        _declaringOwner = s;
        try
        {
            DeclareStructFields(s);
            _declaredStructs.Add(s);
            return true;
        }
        finally
        {
            _declaringOwner = owner;
            _activeStructs.Remove(s);
        }
    }

    /// <summary>
    /// Fields of a Takt struct (D-049): data members only, of a scalar or struct type or a fixed array of them, without
    /// attributes. Ports, methods and instances are reported (TK2028).
    /// </summary>
    private void DeclareStructFields(StructTypeSymbol s)
    {
        if (s.Declaration!.Attributes.Length > 0)
        {
            Error(NotSupported, s.Declaration.Attributes[0].Span, "attributes on a struct");
        }

        foreach (var member in s.Declaration.Members)
        {
            if (member is StaticAssertionMember check)
            {
                _assertions.Add((check.Assertion, s.Context!, null));
                continue;
            }

            if (member is not FieldDeclaration field)
            {
                var what = member switch
                {
                    PortDeclaration p => $"the reference '{p.Name.Text}' ({p.Kind.ToString().ToLowerInvariant()})",
                    MethodDeclaration m => $"the method '{m.Name.Text}' (structs hold data only; use a type for behaviour)",
                    _ => $"'{member.Name.Text}'",
                };
                Error(StructMember, member.Name.Span, what, s.FullName);
                continue;
            }

            if (DataMember(s, field, field.Name.Span) is StructFieldSymbol symbol && !s.TryAddField(symbol))
            {
                Error(DuplicateDeclaration, field.Name.Span, field.Name.Text, $"struct '{s.FullName}'");
            }
        }
    }

    private StructFieldSymbol DeclareStructField(StructTypeSymbol s, FieldDeclaration field)
    {
        if (field.IsReadOnly)
        {
            Error(ReadonlyField, field.Name.Span, field.Name.Text, "is only allowed in a type or program");
        }

        var type = ResolveType(field.Type, s.Context!);
        var element = type is ArrayTypeSymbol a ? a.Element : type;
        if (!type.IsError && !(element.IsValue || element is StructTypeSymbol))
        {
            Error(StructMember, field.Type.Span, $"a field of type '{element.DisplayName}'", s.FullName);
            type = ErrorTypeSymbol.Instance;
        }
        else if (type is ArrayTypeSymbol { Length: null })
        {
            Error(ArrayLengthRequired, field.Type.Span, field.Name.Text);
            type = ErrorTypeSymbol.Instance;
        }
        else if (element is StructTypeSymbol { Iec.HasInitialValues: true } iec)
        {
            Error(NotSupported, field.Type.Span, $"Takt variables of the IEC struct '{iec.Name}', which has initial values");
            type = ErrorTypeSymbol.Instance;
        }

        return new StructFieldSymbol(field.Name.Text, field.Name.Span, s, field) { Type = type };
    }

    /// <summary>
    /// D-114: declares a data member once, also ahead of its turn when the bound of another declaration asks for its length
    /// or size. Null after reporting a type which depends on itself.
    /// </summary>
    private Symbol? DataMember(Symbol owner, MemberDeclaration member, SourceSpan use)
    {
        if (_dataMembers.TryGetValue(member, out var known)) return known;
        if (!_activeMembers.Add(member))
        {
            Error(TypeDependsOnItself, use, "member", member.Name.Text);
            return null;
        }

        var previous = _declaringOwner;
        _declaringOwner = owner;
        try
        {
            Symbol symbol = (owner, member) switch
            {
                (StructTypeSymbol s, FieldDeclaration field) => DeclareStructField(s, field),
                (ComponentTypeSymbol type, FieldDeclaration field) => DeclareField(type, field),
                (ComponentTypeSymbol type, PortDeclaration port) => DeclarePort(type, port),
                (ComponentTypeSymbol type, PropertyDeclaration property) => DeclareProperty(type, property),
                (ComponentTypeSymbol type, AliasMember alias) => new TypeAliasSymbol(alias.Alias, type.Context) { Owner = type, IsValue = true },
                _ => throw new InvalidOperationException(member.GetType().Name),
            };
            _dataMembers.Add(member, symbol);
            return symbol;
        }
        finally
        {
            _declaringOwner = previous;
            _activeMembers.Remove(member);
        }
    }

    /// <summary>Member <paramref name="name"/>, declared now if its turn has not come yet. False after reporting a cycle.</summary>
    private bool TryFindMember(ComponentTypeSymbol type, string name, SourceSpan use, bool aliases, out Symbol? member)
    {
        member = type.LookupMember(name);
        if (member is not null || _declaredTypes.Contains(type) || type.Declaration is not (TypeDeclaration or ProgramDeclaration)) return true;
        var declaration = MembersOf(type).FirstOrDefault(m => m.Name.Text == name
            && (m is FieldDeclaration or PortDeclaration or PropertyDeclaration || aliases && m is AliasMember));
        return declaration is null || (member = DataMember(type, declaration, use)) is not null;
    }

    /// <summary>The same for the field of a struct.</summary>
    private bool TryFindField(StructTypeSymbol s, string name, SourceSpan use, out StructFieldSymbol? field)
    {
        field = s.LookupField(name);
        if (field is not null || s.Declaration is null || _declaredStructs.Contains(s)) return true;
        var declaration = s.Declaration.Members.OfType<FieldDeclaration>().FirstOrDefault(m => m.Name.Text == name);
        return declaration is null || (field = (StructFieldSymbol?)DataMember(s, declaration, use)) is not null;
    }

    /// <summary>A struct must not contain itself (directly, through another struct or an array element).</summary>
    private void CheckStructCycles()
    {
        var state = new Dictionary<StructTypeSymbol, int>();
        var stack = new List<string>();

        void Visit(StructTypeSymbol s)
        {
            if (state.TryGetValue(s, out var st))
            {
                if (st == 1 && s.Declaration is not null)
                {
                    Error(InstanceCycle, s.Location, s.FullName, string.Join(" -> ", stack) + $" -> {s.Name}");
                }

                return;
            }

            state[s] = 1;
            foreach (var f in s.Fields)
            {
                if ((f.Type is ArrayTypeSymbol a ? a.Element : f.Type) is not StructTypeSymbol child) continue;
                stack.Add($"{s.Name}.{f.Name}");
                Visit(child);
                stack.RemoveAt(stack.Count - 1);
            }

            state[s] = 2;
        }

        foreach (var s in _c.Structs) Visit(s);
    }

    /// <summary>
    /// Underlying type and values of an enum (D-046): an integer built-in type (default <c>int</c>); an item without a
    /// value is one more than the previous item (the first is 0); every value must fit the underlying type.
    /// </summary>
    private void DeclareEnumSignature(EnumTypeSymbol e)
    {
        if (e.Declaration.UnderlyingType is { } tref)
        {
            var type = ResolveType(tref, e.Context);
            if (type is BuiltinTypeSymbol { IsInteger: true } b && !tref.IsArray)
            {
                e.Underlying = b;
            }
            else if (!type.IsError)
            {
                Error(EnumUnderlyingType, tref.Span, e.FullName, type.DisplayName);
            }
        }

        e.IsFlags = HasAttribute(e.Declaration.Attributes, FlagsAttribute);
        for (var ordinal = 0; ordinal < e.Declaration.Items.Length; ordinal++)
        {
            var item = e.Declaration.Items[ordinal];
            if (!e.TryDeclareMember(item.Name.Text, ordinal))
                Error(DuplicateDeclaration, item.Name.Span, item.Name.Text, $"enum '{e.FullName}'");
        }
    }

    private void EvaluateEnumMembers(EnumTypeSymbol e)
    {
        // Populate the public member list in declaration order even when dependencies were evaluated earlier.
        for (var ordinal = 0; ordinal < e.Declaration.Items.Length; ordinal++)
        {
            var item = e.Declaration.Items[ordinal];
            if (EvaluateEnumMember(e, ordinal, item) is long value) e.TryAddMember(item.Name.Text, value);
        }
    }

    private long? EvaluateEnumMember(EnumTypeSymbol e, int ordinal, Node site)
    {
        var key = (e, ordinal);
        var item = e.Declaration.Items[ordinal];
        if (_enumValues.TryGetValue(key, out var cached)) return cached;
        if (!_activeEnumMembers.Add(key))
        {
            Error(ConstantCycle, site.Span, $"{e.FullName}.{item.Name.Text}");
            return null;
        }

        try
        {
            var value = EnumInitializer(e, ordinal, item);
            var (min, max) = e.Underlying.IntegerRange;
            if (value is long number && (number < min || number > max))
            {
                Error(EnumValueOutOfRange, item.Span, e.FullName, item.Name.Text,
                    number.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Underlying.DisplayName);
                value = null;
            }

            _enumValues.Add(key, value);
            return value;
        }
        finally
        {
            _activeEnumMembers.Remove(key);
        }
    }

    private long? EnumInitializer(EnumTypeSymbol e, int ordinal, EnumItem item)
    {
        // Retain the original literal range diagnostics, including signed decimal literals.
        if (item.Value is long literal) return literal;
        if (item.Initializer is not { } expression)
            return ordinal == 0 ? 0L : EvaluateEnumMember(e, ordinal - 1, item) + 1L;

        var parent = _ctx;
        _ctx = new BodyContext { Lookup = e.Context, EnumInitializer = e, InCompileTimeCondition = true };
        try
        {
            var value = BindValue(expression);
            if (value.Type.IsError) return null;
            if (value.ConstantValue is long number && (value.Type == e || value.Type is BuiltinTypeSymbol { IsInteger: true }))
                return number;
            Error(EnumConstantInitializer, expression.Span, item.Name.Text);
            return null;
        }
        finally
        {
            _ctx = parent;
        }
    }

    private void DeclareInterfaceMembers(InterfaceSymbol iface)
    {
        foreach (var sig in iface.Declaration.Methods)
        {
            var method = new MethodSymbol(sig, iface, null);
            ResolveSignature(method, sig, iface.Context);
            if (!iface.TryAddMethod(method))
            {
                Error(DuplicateDeclaration, sig.Name.Span, sig.Name.Text, $"interface '{iface.FullName}'");
            }
        }

        foreach (var declaration in iface.Declaration.Events)
        {
            if (!iface.TryAddEvent(DeclareEvent(iface.Context, declaration)))
            {
                Error(DuplicateDeclaration, declaration.Name.Span, declaration.Name.Text, $"interface '{iface.FullName}'");
            }
        }
    }

    private static ImmutableArray<MemberDeclaration> MembersOf(ComponentTypeSymbol type) => type.Declaration switch
    {
        TypeDeclaration t => t.Members,
        ProgramDeclaration p => p.Members,
        _ => throw new InvalidOperationException(),
    };

    private void PredeclareMemberConstants(ComponentTypeSymbol type)
    {
        var members = MembersOf(type);
        foreach (var constant in members.OfType<ConstantMember>())
        {
            if (members.Count(m => m is not (EventHandlerDeclaration or StaticAssertionMember) && m.Name.Text == constant.Name.Text) != 1) continue;
            var symbol = new ConstantSymbol(constant.Definition, type.Context, type);
            _predeclaredConstants.Add(constant, symbol);
            type.PredeclareConstant(symbol);
        }
    }

    private void DeclareTypeMembers(ComponentTypeSymbol type)
    {
        var members = MembersOf(type);
        _declaringOwner = type;

        foreach (var member in members)
        {
            CheckTaskName(member.Name);
            Symbol symbol;
            switch (member)
            {
                case StaticAssertionMember check:
                    _assertions.Add((check.Assertion, type.Context, type));
                    continue;

                case PortDeclaration or FieldDeclaration or PropertyDeclaration:
                    if (DataMember(type, member, member.Name.Span) is not { } data) continue;
                    symbol = data;
                    break;
                case MethodDeclaration method:
                {
                    var ms = new MethodSymbol(method.Signature, type, method);
                    ResolveSignature(ms, method.Signature, type.Context);
                    symbol = ms;
                    break;
                }
                case LifecycleHandler handler:
                    symbol = DeclareLifecycleHandler(type, handler);
                    break;
                case EventDeclaration declaration:
                    symbol = DeclareEvent(type.Context, declaration);
                    break;
                case EventHandlerDeclaration handler:
                    _eventHandlers.Add((type, handler));
                    continue;
                case AliasMember alias:
                    DeclareMemberAlias(type, alias);
                    continue;
                case ConstantMember constant:
                    symbol = _predeclaredConstants.TryGetValue(constant, out var predeclared)
                        ? predeclared
                        : new ConstantSymbol(constant.Definition, type.Context, type);
                    break;
                default:
                    throw new InvalidOperationException(member.GetType().Name);
            }

            if (!type.TryAddMember(symbol))
            {
                if (member is LifecycleHandler handler)
                    Error(AttributeArgumentError, handler.Phase.Span, LifecycleAttribute(handler.Phase.Text), "only one method can be assigned to this phase");
                else
                    Error(DuplicateDeclaration, member.Name.Span, member.Name.Text, $"{type.KindName} '{type.FullName}'");
            }
            else if (symbol is ConstantSymbol constant)
            {
                _constants.Add(constant);
            }
        }

        foreach (var alias in type.Aliases.Values.Where(alias => type.LookupMember(alias.Name) is not null))
            Error(DuplicateDeclaration, alias.Location, alias.Name, $"{type.KindName} '{type.FullName}'");

        _declaringOwner = null;
        _declaredTypes.Add(type);
    }

    private PortSymbol DeclarePort(ComponentTypeSymbol type, PortDeclaration port)
    {
        if (port.Initializer is not null && !type.IsProgram)
        {
            Error(ProgramReferenceInitializer, port.Initializer.Span, port.Name.Text,
                "only a reference member of the root program has its own initializer (bind it in the initializer of the instance)");
        }

        return new PortSymbol(port, type) { Type = ResolvePortType(port, type.Context) };
    }

    private FieldSymbol DeclareField(ComponentTypeSymbol type, FieldDeclaration field)
    {
        var symbol = new FieldSymbol(field, type) { Type = ResolveFieldType(field.Type, field.Name.Text, type.Context, isGlobal: false) };
        var element = symbol.Type is ArrayTypeSymbol array ? array.Element : symbol.Type;
        if (field.IsReadOnly && !element.IsError && !(element.IsValue || element is StructTypeSymbol))
        {
            Error(ReadonlyField, field.Name.Span, field.Name.Text, "must contain data values");
        }

        return symbol;
    }

    private void DeclareMemberAlias(ComponentTypeSymbol type, AliasMember declaration)
    {
        if (DataMember(type, declaration, declaration.Name.Span) is not TypeAliasSymbol alias) return;
        if (!type.Aliases.TryAdd(alias.Name, alias))
            Error(DuplicateDeclaration, alias.Location, alias.Name, $"{type.KindName} '{type.FullName}'");
    }

    private static MethodSymbol DeclareLifecycleHandler(ComponentTypeSymbol owner, LifecycleHandler handler)
    {
        var phase = handler.Phase;
        var attributeName = LifecycleAttribute(phase.Text);
        var attribute = new AttributeNode(new QualifiedName([new Identifier(attributeName, phase.Span)], phase.Span),
            [], phase.Span);
        var signature = new MethodSignature(null, new Identifier($"<on>.{phase.Text}", phase.Span), [], phase.Span);
        return new MethodSymbol(signature, owner, new MethodDeclaration([attribute], signature, handler.Body, handler.Span));
    }

    private static string LifecycleAttribute(string phase) => phase switch
    {
        "startup" => StartupAttribute,
        "cycleStart" => CycleStartAttribute,
        "cycleEnd" => CycleEndAttribute,
        _ => throw new InvalidOperationException(phase),
    };

    private PropertySymbol DeclareProperty(ComponentTypeSymbol owner, PropertyDeclaration declaration)
    {
        var type = ResolveType(declaration.Type, owner.Context);
        if (!type.IsError && !(type.IsScalar || type is StringTypeSymbol))
        {
            Error(PropertyUse, declaration.Type.Span, declaration.Name.Text, "requires a scalar or string type");
            type = ErrorTypeSymbol.Instance;
        }

        var property = new PropertySymbol(declaration) { Type = type };
        foreach (var accessor in declaration.Accessors)
        {
            var existing = accessor.IsSetter ? property.Setter : property.Getter;
            if (existing is not null)
            {
                Error(PropertyUse, accessor.Span, property.Name, accessor.IsSetter ? "has more than one setter" : "has more than one getter");
                continue;
            }

            var name = new Identifier($"<{(accessor.IsSetter ? "set" : "get")}>.{property.Name}", declaration.Name.Span);
            var value = new Parameter(ParameterMode.Value, declaration.Type, new Identifier("value", accessor.Span), accessor.Span);
            var signature = new MethodSignature(accessor.IsSetter ? null : declaration.Type, name,
                accessor.IsSetter ? [value] : [], accessor.Span);
            var body = accessor.Body;
            if (body is null && accessor.Expression is { } expression)
            {
                Statement statement = accessor.IsSetter
                    ? new ExpressionStatement(expression, expression.Span)
                    : new ReturnStatement(expression, expression.Span);
                body = new BlockStatement([statement], accessor.Span);
            }
            var method = new MethodSymbol(signature, owner,
                new MethodDeclaration([], signature, body ?? new BlockStatement([], accessor.Span), accessor.Span))
                { ReturnType = accessor.IsSetter ? BuiltinTypeSymbol.Void : type };
            if (accessor.IsSetter)
            {
                method.Parameters.Add(new ParameterSymbol(value, 0) { Type = type });
                property.Setter = method;
            }
            else
            {
                property.Getter = method;
            }
        }

        if (property.Getter is null) Error(PropertyUse, declaration.Name.Span, property.Name, "requires a getter");
        return property;
    }

    private void DeclareFunctionSignature(FunctionSymbol function) =>
        ResolveSignature(function, function.Declaration.Signature, function.Context);

    private void ResolveSignature(CallableSymbol callable, MethodSignature sig, LookupContext context)
    {
        if (sig.ReturnType is { } rt)
        {
            var type = ResolveType(rt, context);
            // D-050: a string result like an IEC FUNCTION ... : STRING[n]; not for interface methods (shared block)
            var stringResult = type is StringTypeSymbol && callable is not MethodSymbol { Owner: InterfaceSymbol };
            if (!type.IsError && !type.IsScalar && !stringResult)
            {
                Error(NotSupported, rt.Span, type is StructTypeSymbol or StringTypeSymbol
                    ? $"returning the {(type is StringTypeSymbol ? "string" : "struct")} '{type.DisplayName}' (use an out parameter)"
                    : $"return type '{type.DisplayName}' (only built-in scalar types and enums can be returned)");
                type = ErrorTypeSymbol.Instance;
            }
            else if (rt.IsArray && !stringResult)
            {
                Error(NotSupported, rt.Span, "returning arrays");
                type = ErrorTypeSymbol.Instance;
            }

            callable.ReturnType = type;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < sig.Parameters.Length; i++)
        {
            var p = sig.Parameters[i];
            CheckTaskName(p.Name);
            var ps = new ParameterSymbol(p, i);
            var type = ResolveType(p.Type, context);
            if (p.Mode == ParameterMode.In)
            {
                Error(NotSupported, p.Span, "parameter mode 'in' (design decision D-011)");
            }

            if (!type.IsError && (!(type.IsValue || type is StructTypeSymbol) || (p.Type.IsArray && type is not StringTypeSymbol)))
            {
                Error(NotSupported, p.Type.Span, $"parameters of type '{type.DisplayName}' (only built-in scalar types, enums and structs)");
                type = ErrorTypeSymbol.Instance;
            }
            else if (type is StructTypeSymbol { Iec.HasInitialValues: true } iecStruct && p.Mode == ParameterMode.Value)
            {
                Error(NotSupported, p.Type.Span, $"Takt variables of the IEC struct '{iecStruct.Name}', which has initial values");
                type = ErrorTypeSymbol.Instance;
            }

            ps.Type = type;
            if (!names.Add(p.Name.Text))
            {
                Error(DuplicateDeclaration, p.Name.Span, p.Name.Text, $"the parameter list of '{sig.Name.Text}'");
            }

            callable.Parameters.Add(ps);
        }
    }

    private void BindParameterDefaults(CallableSymbol callable, LookupContext context, ComponentTypeSymbol? owner = null)
    {
        if (!callable.Parameters.Any(p => p.Declaration.Default is not null)) return;
        _ctx = new BodyContext { Lookup = context, This = owner, InCompileTimeCondition = true };
        var sawDefault = false;

        foreach (var parameter in callable.Parameters)
        {
            if (parameter.Declaration.Default is not { } expression)
            {
                if (sawDefault) Error(RequiredAfterOptional, parameter.Location, parameter.Name);
                continue;
            }

            sawDefault = true;
            if (parameter.Type.IsError) continue;
            if (parameter.Mode != ParameterMode.Value || !parameter.Type.IsValue)
            {
                Error(ParameterDefaultNotAllowed, expression.Span, parameter.Name);
                continue;
            }

            var initializer = new ExpressionInitializer(expression, expression.Span);
            if (BindDataInitializer(initializer, parameter.Type, parameter.Name) is not BoundValueInitializer value) continue;
            if (parameter.Type is StringTypeSymbol str && ByteString.LengthOf(value.Value.ConstantValue) is int textLength && textLength > str.Capacity)
            {
                Error(ConstantStringTooLong, expression.Span, parameter.Name, str.Capacity);
                continue;
            }

            parameter.DefaultValue = value.Value.ConstantValue;
        }
    }

    /// <summary>Type of a data member or global. Interfaces and programs are not allowed by value.</summary>
    private TypeSymbol ResolveFieldType(TypeReference tref, string name, LookupContext context, bool isGlobal)
    {
        var type = ResolveType(tref, context);
        var element = type is ArrayTypeSymbol a ? a.Element : type;
        switch (element)
        {
            case InterfaceSymbol i:
                Error(InterfaceByValue, tref.Span, i.FullName);
                return ErrorTypeSymbol.Instance;
            case ComponentTypeSymbol { IsProgram: true } p:
                Error(ProgramAsType, tref.Span, p.FullName);
                return ErrorTypeSymbol.Instance;
            case ComponentTypeSymbol or IecFbTypeSymbol when isGlobal:
                Error(NotSupported, tref.Span, "global instances of components (declare the instance in the program)");
                return ErrorTypeSymbol.Instance;
            case StructTypeSymbol { Iec.HasInitialValues: true } iec:
                Error(NotSupported, tref.Span, $"Takt variables of the IEC struct '{iec.Name}', which has initial values");
                return ErrorTypeSymbol.Instance;
        }

        if (type is ArrayTypeSymbol { Length: null })
        {
            Error(ArrayLengthRequired, tref.Span, name);
            return ErrorTypeSymbol.Instance;
        }

        return type;
    }

    /// <summary>
    /// Port type (D-018): <c>in</c>/<c>out</c> ports refer to built-in scalars (or arrays of them);
    /// <c>ref</c> ports may also refer to component instances and interfaces.
    /// </summary>
    private TypeSymbol ResolvePortType(PortDeclaration port, LookupContext context)
    {
        var type = ResolveType(port.Type, context);
        var element = type is ArrayTypeSymbol a ? a.Element : type;
        if (element.IsError)
        {
            return type;
        }

        if (type is ArrayTypeSymbol { IsPlain: false })
        {
            Error(NotSupported, port.Type.Span, "bounds or several dimensions in the type of a reference member (D-054)");
            return ErrorTypeSymbol.Instance;
        }

        if (element is ComponentTypeSymbol { IsProgram: true } p)
        {
            Error(ProgramAsType, port.Type.Span, p.FullName);
            return ErrorTypeSymbol.Instance;
        }

        if (port.Kind != PortKind.Ref && !element.IsValue && element is not StructTypeSymbol)
        {
            if (element is InterfaceSymbol i)
            {
                Error(InterfaceByValue, port.Type.Span, i.FullName);
            }
            else
            {
                Error(NotSupported, port.Type.Span,
                    $"'{port.Kind.ToString().ToLowerInvariant()}' references to '{element.DisplayName}' (use 'ref'; design decision D-018)");
            }

            return ErrorTypeSymbol.Instance;
        }

        return type;
    }

    /// <summary>
    /// Resolves the type of a global once, also on demand when the bound of another declaration reads its length or size
    /// (TaktFuzz N-020). False after reporting a type which depends on itself.
    /// </summary>
    private bool EnsureGlobalType(GlobalSymbol global, SourceSpan use)
    {
        if (_resolvedGlobals.Contains(global)) return true;
        if (!_activeGlobals.Add(global))
        {
            Error(TypeDependsOnItself, use, "global variable", global.Name);
            return false;
        }

        var owner = _declaringOwner;
        _declaringOwner = null;
        try
        {
            ResolveGlobal(global);
            _resolvedGlobals.Add(global);
            return true;
        }
        finally
        {
            _declaringOwner = owner;
            _activeGlobals.Remove(global);
        }
    }

    private void ResolveGlobal(GlobalSymbol global)
    {
        switch (global.Declaration)
        {
            case GlobalDeclaration g:
                global.Type = ResolveFieldType(g.Type, g.Name.Text, global.Context, isGlobal: true);
                break;
            case ExternDeclaration x:
            {
                var type = ResolveType(x.Type, global.Context);
                if (!type.IsError && (!(type.IsValue || type is StructTypeSymbol) || (x.Type.IsArray && type is not StringTypeSymbol)))
                {
                    Error(NotSupported, x.Type.Span, $"extern variables of type '{type.DisplayName}'");
                    type = ErrorTypeSymbol.Instance;
                }

                if (ContainsTrackedString(type))
                {
                    Error(NotSupported, x.Type.Span, $"extern variables of tracked string type '{type.DisplayName}' (external writes cannot update Truncated)");
                    type = ErrorTypeSymbol.Instance;
                }

                global.Type = type;
                var matches = _c.Iec.Globals.Where(v => IecNameComparer.Instance.Equals(v.Name, x.Name.Text)).ToList();
                if (matches.Count == 0)
                {
                    Error(ExternNotFound, x.Name.Span, x.Name.Text);
                }
                else if (matches.Count > 1)
                {
                    Error(Ambiguous, x.Name.Span, x.Name.Text, string.Join(", ", matches.Select(m => $"IEC global '{m.Name}'")));
                }
                else
                {
                    global.ExternTarget = matches[0];
                    // An enum or typedef extern binds an IEC variable of its underlying type.
                    if (!type.IsError && !matches[0].Type.IsSameType(type.Representation ?? type))
                    {
                        Error(BindingTypeMismatch, x.Type.Span, x.Name.Text, type.DisplayName, matches[0].Name, matches[0].Variable.Type);
                    }
                }

                break;
            }
        }
    }

    // --- Pass 3: type-level checks --------------------------------------------------------------

    /// <summary>Resolves the interfaces a type declares; whether it fulfils them is checked by <see cref="CheckInterfaces"/>.</summary>
    private void BindInterfaces(ComponentTypeSymbol type)
    {
        if (type.Declaration is not TypeDeclaration decl) return;
        foreach (var qn in decl.Interfaces)
        {
            var symbol = ResolveQualified(qn, type.Context, out var reported);
            if (symbol is not InterfaceSymbol iface)
            {
                if (!reported)
                {
                    if (symbol is null) Error(TypeNotFound, qn.Span, qn.FullName);
                    else Error(NotAnInterface, qn.Span, qn.FullName);
                }

                continue;
            }

            if (type.Interfaces.Contains(iface))
            {
                Error(DuplicateInterface, qn.Span, iface.FullName);
                continue;
            }

            type.Interfaces.Add(iface);
        }
    }

    private void CheckInterfaces(ComponentTypeSymbol type)
    {
        if (type.Declaration is not TypeDeclaration decl)
        {
            return;
        }

        var contracts = new Dictionary<MethodSymbol, List<string>>();
        foreach (var iface in type.Interfaces)
        {
            foreach (var required in iface.Methods)
            {
                if (type.LookupMember(required.Name) is not MethodSymbol impl)
                {
                    Error(InterfaceMethodMissing, decl.Name.Span, type.FullName, $"{iface.FullName}.{required.Name}");
                    continue;
                }

                var mismatch = SignatureMismatch(impl, required);
                if (mismatch is not null)
                {
                    Error(InterfaceSignatureMismatch, impl.Location, impl.Name, $"{iface.FullName}.{required.Name}", mismatch);
                    continue;
                }

                if (!contracts.TryGetValue(impl, out var interfaces)) contracts.Add(impl, interfaces = []);
                interfaces.Add(iface.FullName);
            }

            CheckInterfaceEvents(type, decl, iface);
        }

        foreach (var (method, interfaces) in contracts.Where(c => c.Value.Count > 1))
        {
            Error(XProTargetLimitation, method.Location,
                $"method '{type.FullName}.{method.Name}' implementing the same method of multiple interfaces ({string.Join(", ", interfaces)})");
        }
    }

    /// <summary>E06: the implementation declares every event of the contract itself, with the same result and types.</summary>
    private void CheckInterfaceEvents(ComponentTypeSymbol type, TypeDeclaration declaration, InterfaceSymbol iface)
    {
        foreach (var required in iface.Events)
        {
            if (type.LookupMember(required.Name) is not EventSymbol impl)
            {
                Error(InterfaceEventMissing, declaration.Name.Span, type.FullName, $"{iface.FullName}.{required.Name}");
                continue;
            }

            if (SignatureMismatch(impl, required) is { } mismatch)
            {
                Error(InterfaceEventMismatch, impl.Location, impl.Name, $"{iface.FullName}.{required.Name}", mismatch);
            }
        }
    }

    /// <summary><paramref name="skip"/> leading parameters of <paramref name="impl"/> are not part of the contract.</summary>
    private static string? SignatureMismatch(CallableSymbol impl, CallableSymbol required, int skip = 0)
    {
        if (!impl.ReturnType.IsSameType(required.ReturnType))
        {
            return $"return type is '{impl.ReturnType.DisplayName}', expected '{required.ReturnType.DisplayName}'";
        }

        if (impl.Parameters.Count - skip != required.Parameters.Count)
        {
            return $"{impl.Parameters.Count - skip} parameter(s), expected {required.Parameters.Count}";
        }

        for (var i = 0; i < required.Parameters.Count; i++)
        {
            var (a, b) = (impl.Parameters[i + skip], required.Parameters[i]);
            if (a.Mode != b.Mode || !a.Type.IsSameType(b.Type))
            {
                return $"parameter {i + 1} is '{Describe(a)}', expected '{Describe(b)}'";
            }
        }

        return null;

        static string Describe(ParameterSymbol p) =>
            (p.Mode == ParameterMode.Value ? "" : p.Mode.ToString().ToLowerInvariant() + " ") + p.Type.DisplayName;
    }

    /// <summary>A type that (transitively) contains an instance of itself has no finite static size.</summary>
    private void CheckInstanceCycles()
    {
        var state = new Dictionary<ComponentTypeSymbol, int>();
        var stack = new List<(ComponentTypeSymbol Type, FieldSymbol? Via)>();

        void Visit(ComponentTypeSymbol type)
        {
            state[type] = 1;
            foreach (var field in type.Fields)
            {
                var element = field.Type is ArrayTypeSymbol a ? a.Element : field.Type;
                if (element is not ComponentTypeSymbol child) continue;

                stack.Add((type, field));
                if (!state.TryGetValue(child, out var s))
                {
                    Visit(child);
                }
                else if (s == 1)
                {
                    var start = stack.FindIndex(e => e.Type == child);
                    var path = string.Join(" -> ", stack.Skip(start).Select(e => $"{e.Type.Name}.{e.Via!.Name}"));
                    Error(InstanceCycle, field.Declaration.Type.Span, child.FullName, path);
                    field.Type = ErrorTypeSymbol.Instance;
                }

                stack.RemoveAt(stack.Count - 1);
            }

            state[type] = 2;
        }

        foreach (var t in _c.Types)
        {
            if (!state.ContainsKey(t)) Visit(t);
        }
    }

    private void CheckInstanceArrayPorts()
    {
        foreach (var field in _c.Types.SelectMany(t => t.Fields))
        {
            if (field.Type is not ArrayTypeSymbol { Element: ComponentTypeSymbol component }) continue;
            var ports = component.Ports.Where(p => p.Type is ArrayTypeSymbol { Length: null }).Select(p => p.Name).ToArray();
            if (ports.Length == 0) continue;
            Error(XProTargetLimitation, field.Location,
                $"instance array '{field.Name}' of type '{component.FullName}' with inferred-length reference array ports ({string.Join(", ", ports)})");
        }
    }

    private void CheckProgram()
    {
        var programs = _c.Types.Where(t => t.IsProgram).ToList();
        if (programs.Count == 0)
        {
            _c.IsLibrary = true;
            return;
        }

        foreach (var extra in programs.Skip(1))
        {
            Error(ProgramCount, extra.Location,
                $"only one root program is allowed; '{extra.FullName}' conflicts with '{programs[0].FullName}'");
        }

        foreach (var program in programs)
        {
            foreach (var port in program.Ports)
            {
                // A15: a reference to an interface may bind itself; every other reference has nobody to bind it.
                if (port.Declaration.Initializer is null)
                {
                    Error(ProgramPorts, port.Location, program.FullName, port.Name);
                }
                else if (port.Declaration.Kind != PortKind.Ref
                    || (port.Type is ArrayTypeSymbol array ? array.Element : port.Type) is not (InterfaceSymbol or ErrorTypeSymbol))
                {
                    Error(ProgramReferenceInitializer, port.Location, port.Name,
                        "only a 'ref' member of an interface type, or an array of them, can be bound by its own initializer");
                }
            }
        }

        if (programs.Count == 1)
        {
            _c.Program = programs[0];
        }
    }

    /// <summary><c>void Takt()</c> with exact (ordinal) spelling and no parameters.</summary>
    internal static bool IsEntryMethod(ComponentTypeSymbol type) =>
        type.LookupMember("Takt") is MethodSymbol { ReturnsVoid: true, Parameters.Count: 0 };
}
