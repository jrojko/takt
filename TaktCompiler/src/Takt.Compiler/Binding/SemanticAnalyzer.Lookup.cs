using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private readonly HashSet<TypeAliasSymbol> _activeAliases = [];

    /// <summary>
    /// Unqualified lookup of a top-level name (spec § 2.1):
    /// 1. enclosing namespaces from the innermost outwards (ordinal),
    /// 2. namespaces and IEC libraries imported by <c>using</c> (ambiguity is an error),
    /// 3. imported IEC symbols, case-insensitive (two distinct matches = ambiguous).
    /// Returns the candidates of the first level that has any.
    /// </summary>
    private IReadOnlyList<Symbol> LookupName(string name, LookupContext context)
    {
        for (var ns = context.Namespace; ns is not null; ns = ns.Parent)
        {
            if (ns.Lookup(name) is { } found)
            {
                return [found];
            }
        }

        var viaUsing = new List<Symbol>();
        foreach (var u in context.Usings)
        {
            switch (ResolveUsingTarget(u.Name))
            {
                case NamespaceSymbol ns when ns.Lookup(name) is { } s and not NamespaceSymbol:
                    viaUsing.Add(s);
                    break;
                case IecContainerSymbol lib:
                    viaUsing.AddRange(lib.Lookup(name));
                    break;
            }
        }

        viaUsing = viaUsing.Distinct(ReferenceEqualityComparer.Instance).Cast<Symbol>().ToList();
        if (viaUsing.Count > 0)
        {
            return viaUsing;
        }

        return _c.Iec.Lookup(name);
    }

    /// <summary>Target of <c>using X.Y;</c>: a Takt namespace (exact) or an IEC library.</summary>
    private Symbol? ResolveUsingTarget(QualifiedName name)
    {
        Symbol? current = _c.GlobalNamespace;
        foreach (var part in name.Parts)
        {
            current = (current as NamespaceSymbol)?.Lookup(part.Text);
            if (current is null) break;
        }

        if (current is NamespaceSymbol ns)
        {
            return ns;
        }

        return name.Parts.Length == 1
            ? _c.Iec.Lookup(name.Parts[0].Text).OfType<IecContainerSymbol>().FirstOrDefault(c => !c.IsIo)
            : null;
    }

    private void CheckUsings()
    {
        foreach (var unit in _c.Units)
        {
            foreach (var u in unit.Usings.Concat(unit.Namespaces.SelectMany(n => n.Usings)))
            {
                if (ResolveUsingTarget(u.Name) is null)
                {
                    Error(NamespaceNotFound, u.Name.Span, u.Name.FullName);
                }
            }
        }
    }

    /// <summary>
    /// Resolves a (qualified) name used as a type or interface name. Reports ambiguity and
    /// missing intermediate names itself (<paramref name="reported"/> = true).
    /// </summary>
    private Symbol? ResolveQualified(QualifiedName qn, LookupContext context, out bool reported)
    {
        reported = false;
        var first = qn.Parts[0];
        if (_c.Options.IncludeEditorSymbols && first.Text == Compilation.EditorProbeName)
            CollectEditorScopeSymbols(context);
        var candidates = LookupName(first.Text, context);
        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count > 1)
        {
            Error(Ambiguous, first.Span, first.Text, DescribeCandidates(candidates));
            reported = true;
            return null;
        }

        var current = candidates[0];
        RecordEditorSymbolUse(first.Span, current);
        for (var i = 1; i < qn.Parts.Length; i++)
        {
            var part = qn.Parts[i];
            if (_c.Options.IncludeEditorSymbols && part.Text == Compilation.EditorProbeName)
                CollectEditorProbeSymbols(new RContainer(current));
            Symbol? next;
            switch (current)
            {
                case NamespaceSymbol ns:
                    next = ns.Lookup(part.Text);
                    break;
                case IecContainerSymbol container:
                {
                    var found = container.Lookup(part.Text);
                    if (found.Count > 1)
                    {
                        Error(Ambiguous, part.Span, part.Text, DescribeCandidates(found));
                        reported = true;
                        return null;
                    }

                    next = found.Count == 1 ? found[0] : null;
                    break;
                }
                default:
                    next = null;
                    break;
            }

            if (next is null)
            {
                Error(MemberNotFound, part.Span, string.Join('.', qn.Parts.Take(i).Select(p => p.Text)), part.Text);
                reported = true;
                return null;
            }

            current = next;
            RecordEditorSymbolUse(part.Span, current);
        }

        if (current is TypeAliasSymbol alias && !IsValueAlias(alias))
        {
            var target = ResolveTypeAlias(alias, qn.Span);
            reported = target.IsError;
            return target;
        }
        return current;
    }

    private TypeSymbol ResolveTypeAlias(TypeAliasSymbol alias, SourceSpan site)
    {
        if (alias.Target is { } target) return target;
        if (!_activeAliases.Add(alias))
        {
            Error(TypeAliasCycle, site, alias.Name);
            return ErrorTypeSymbol.Instance;
        }

        var owner = _declaringOwner;
        _declaringOwner = null;
        try
        {
            return alias.Target = ResolveType(alias.Declaration.Target!, alias.Context);
        }
        finally
        {
            _declaringOwner = owner;
            _activeAliases.Remove(alias);
        }
    }

    private readonly HashSet<TypeAliasSymbol> _classifying = [];

    /// <summary>
    /// L38: whether <c>alias x = a.b[1];</c> names a value: its names lead to a variable, a constant or another value
    /// alias. Anything else is a type alias (with the diagnostics of an unknown type).
    /// </summary>
    private bool IsValueAlias(TypeAliasSymbol alias)
    {
        if (alias.IsValue is { } known) return known;
        if (alias.Declaration.Target is null) return (alias.IsValue = true).Value;
        if (alias.Declaration.Path is null || !_classifying.Add(alias)) return false; // a cycle is a type alias cycle
        try
        {
            return (alias.IsValue = NamesValue(alias.Declaration.Target.Name, alias.Context)).Value;
        }
        finally
        {
            _classifying.Remove(alias);
        }
    }

    private bool NamesValue(QualifiedName name, LookupContext context)
    {
        var candidates = LookupName(name.Parts[0].Text, context);
        for (var i = 0; candidates.Count == 1; i++)
        {
            var more = i + 1 < name.Parts.Length;
            switch (candidates[0])
            {
                case VariableSymbol or ConstantSymbol:
                    return true;
                case TypeAliasSymbol other:
                    if (IsValueAlias(other)) return true;
                    return more && !_classifying.Contains(other)
                        && ResolveTypeAlias(other, name.Parts[i].Span) is ComponentTypeSymbol or EnumTypeSymbol;
                case NamespaceSymbol space when more:
                    candidates = space.Lookup(name.Parts[i + 1].Text) is { } next ? [next] : [];
                    break;
                case IecContainerSymbol container when more:
                    candidates = container.Lookup(name.Parts[i + 1].Text);
                    break;
                case ComponentTypeSymbol or EnumTypeSymbol when more:
                    return true; // a static member: Program.value, Type.Constant, Mode.Item
                default:
                    return false;
            }
        }

        return false;
    }

    internal static string DescribeCandidates(IEnumerable<Symbol> candidates) =>
        string.Join(", ", candidates.Select(c => $"{c.KindName} '{QualifiedDisplay(c)}'"));

    private static string QualifiedDisplay(Symbol s) => s switch
    {
        IecFbTypeSymbol fb when fb.Pou.Library is { } lib => $"{lib}.{fb.Name}",
        IecFunctionSymbol fn when fn.Pou.Library is { } lib => $"{lib}.{fn.Name}",
        GlobalSymbol g => g.FullName,
        StructTypeSymbol structure => structure.FullName,
        ConstantSymbol c when !c.Context.Namespace.IsGlobal => $"{c.Context.Namespace.FullName}.{c.Name}",
        TypeAliasSymbol a when !a.Context.Namespace.IsGlobal => $"{a.Context.Namespace.FullName}.{a.Name}",
        ComponentTypeSymbol t => t.FullName,
        InterfaceSymbol i => i.FullName,
        NamespaceSymbol n => n.FullName,
        _ => s.Name,
    };

    /// <summary>Resolves a type reference; reports errors and returns the error type on failure.</summary>
    private TypeSymbol ResolveType(TypeReference tref, LookupContext context)
    {
        if (tref.HasPendingBounds)
        {
            if (EvaluateBounds(tref, context) is not { } evaluated) return ErrorTypeSymbol.Instance;
            tref = evaluated;
        }

        if (tref.IsTracked && (tref.Name.Parts.Length != 1 || tref.Name.FullName != "string"))
        {
            Error(NotSupported, tref.Span, "the 'tracked' modifier is only valid on string[N]");
            return ErrorTypeSymbol.Instance;
        }

        TypeSymbol element;
        if (tref.Name.Parts.Length == 1 && BuiltinTypeSymbol.ByName.TryGetValue(tref.Name.FullName, out var builtin))
        {
            RecordEditorSymbolUse(tref.Name.Parts[0].Span, builtin);
            if (builtin == BuiltinTypeSymbol.String)
            {
                // D-050: string[N] is a string of capacity N (like IEC STRING[N]), not an array; plain string = string[80].
                // D-051: string[N][M] is an array of M such strings.
                var capacity = tref.Inner.Present ? tref.Inner.Length : tref.IsArray ? tref.ArrayLength : StringTypeSymbol.DefaultCapacity;
                if (capacity is not (>= 1 and <= StringTypeSymbol.MaxCapacity) || (!tref.Inner.Present && !tref.Dimensions.IsDefaultOrEmpty))
                {
                    var written = tref.Inner.Present ? tref.Inner.Length : tref.ArrayLength;
                    Error(StringCapacity, tref.Span, written?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
                    return ErrorTypeSymbol.Instance;
                }

                var str = new StringTypeSymbol(capacity.Value, tref.IsTracked);
                return tref.Inner.Present ? MakeArray(str, tref) : str;
            }

            if (tref.Inner.Present)
            {
                Error(NotSupported, tref.Span, "multi-dimensional arrays (only string[N][M], an array of strings)");
                return ErrorTypeSymbol.Instance;
            }

            element = builtin;
        }
        else if (tref.Inner.Present)
        {
            Error(NotSupported, tref.Span, "multi-dimensional arrays (only string[N][M], an array of strings)");
            return ErrorTypeSymbol.Instance;
        }
        else if (tref.Name.FullName == "void")
        {
            Error(NotSupported, tref.Name.Span, "'void' outside of a return type");
            return ErrorTypeSymbol.Instance;
        }
        else
        {
            var symbol = ResolveQualified(tref.Name, context, out var reported);
            switch (symbol)
            {
                case TypeSymbol t:
                    element = t;
                    break;
                case null when !reported:
                    if (tref.Name.FullName == "signal") Error(SignalUsage, tref.Name.Span, "it only declares a local variable");
                    else Error(TypeNotFound, tref.Name.Span, tref.Name.FullName);
                    return ErrorTypeSymbol.Instance;
                case null:
                    return ErrorTypeSymbol.Instance;
                default:
                    Error(WrongSymbolKind, tref.Name.Span, tref.Name.FullName, symbol.KindName, "type");
                    return ErrorTypeSymbol.Instance;
            }
        }

        if (tref.IsArray && element is ArrayTypeSymbol)
        {
            Error(NotSupported, tref.Span, "additional array dimensions on an array type alias");
            return ErrorTypeSymbol.Instance;
        }
        return tref.IsArray ? MakeArray(element, tref) : element;
    }

    /// <summary>
    /// L37: evaluates the constant expressions in the bounds of an array and in the capacity of a string. In a body the
    /// local constants are visible; a declaration sees the constants of its namespace and of the declaring type.
    /// </summary>
    private TypeReference? EvaluateBounds(TypeReference tref, LookupContext context)
    {
        var parent = _ctx;
        if (parent?.Callable is null)
        {
            _ctx = new BodyContext { Lookup = context, This = _declaringOwner as ComponentTypeSymbol, Struct = _declaringOwner as StructTypeSymbol };
        }

        var wasCompileTime = _ctx!.InCompileTimeCondition;
        _ctx.InCompileTimeCondition = true;
        try
        {
            var failed = false;
            var groups = new List<ImmutableArray<ArrayDimension>?>();
            foreach (var group in tref.PendingGroups)
            {
                if (group is not { } dimensions)
                {
                    groups.Add(null);
                    continue;
                }

                var evaluated = ImmutableArray.CreateBuilder<ArrayDimension>(dimensions.Length);
                foreach (var dimension in dimensions)
                {
                    var lower = dimension.Lower is null ? null : EvaluateBound(dimension.Lower);
                    var upper = EvaluateBound(dimension.Upper);
                    if (upper is not { } high || (dimension.Lower is not null && lower is null))
                    {
                        failed = true;
                        continue;
                    }

                    // the rules of literal bounds (D-054)
                    if (dimension.Lower is null && high is > 0 and <= int.MaxValue)
                        evaluated.Add(new ArrayDimension(0, (int)high));
                    else if (lower is { } low && low is >= int.MinValue and <= int.MaxValue && high <= int.MaxValue
                        && high >= low && high - low < int.MaxValue)
                        evaluated.Add(new ArrayDimension((int)low, (int)(high - low + 1)));
                    else
                    {
                        var values = lower is { } l ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{l}..{high}")
                            : high.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var text = values == dimension.Text ? values : $"{dimension.Text}' = '{values}";
                        _d.Add(Takt.Syntax.Diagnostics.SyntaxErrors.InvalidArrayLength.Create(dimension.Span, text));
                        failed = true;
                    }
                }

                groups.Add(evaluated.ToImmutable());
            }

            if (failed) return null;
            var (reference, invalidCapacity) = TypeReference.Create(tref.Name, groups, tref.IsTracked, tref.Span);
            if (invalidCapacity is null) return reference;
            _d.Add(Takt.Syntax.Diagnostics.SyntaxErrors.InvalidArrayLength.Create(tref.Span, invalidCapacity));
            return null;
        }
        finally
        {
            _ctx.InCompileTimeCondition = wasCompileTime;
            _ctx = parent!;
        }
    }

    private long? EvaluateBound(Expression expression)
    {
        var errors = _d.Items.Count;
        var value = BindValue(expression);
        if (value.ConstantValue is long number && value.Type is BuiltinTypeSymbol { IsInteger: true }) return number;
        if (!value.Type.IsError || _d.Items.Count == errors) Error(ArrayBoundNotConstant, expression.Span);
        return null;
    }

    /// <summary>
    /// <c>T[n]</c>, or D-054 bounds / several dimensions (<c>T[1..5]</c>, <c>T[3, 4]</c>) for arrays of values and
    /// structures; arrays of instances and references keep plain indices (their paths and slices count from 0).
    /// </summary>
    private TypeSymbol MakeArray(TypeSymbol element, TypeReference tref)
    {
        if (tref.Dimensions.IsDefaultOrEmpty) return new ArrayTypeSymbol(element, tref.ArrayLength);
        if (!element.IsError && element is not ({ IsValue: true } or StructTypeSymbol))
        {
            Error(NotSupported, tref.Span, $"bounds or several dimensions for an array of {element.KindName}s (only values and structures)");
            return ErrorTypeSymbol.Instance;
        }

        return new ArrayTypeSymbol(element, tref.Dimensions);
    }
}
