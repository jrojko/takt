using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Exports;

/// <summary>One step of a PUBLIC symbol path: a member name, optionally followed by an array index (<c>lights[1]</c>).</summary>
public sealed record PathSegment(string Name, int? Index = null);

public enum HaPlatform
{
    Light,
    Switch,
    BinarySensor,
    Button,
    Sensor,

    /// <summary>Profile binding of a <c>[Device("cover")]</c> instance (D-088); no catalog entry until the export outputs exist.</summary>
    Cover,
}

/// <summary>
/// Storage cell of a published variable in the PUBLIC mirror (D-034): a data member of a static instance or a global.
/// Every instance of an indirect field gets a cell; <see cref="Public"/>/<see cref="Api"/> say whether this particular
/// path is exported to <c>.pub</c> / <c>TecoApi.pub</c>.
/// </summary>
public sealed record PublicCell(ImmutableArray<PathSegment> Path, TypeSymbol Type, bool Public, bool Api, Symbol Owner, SourceSpan Location, bool Out = false)
{
    /// <summary>The symbol as Mosaic writes it into <c>.pub</c> (experiment X7): <c>House.lights[0].state</c>.</summary>
    public string Symbol => PublicExports.Format(Path);
}

/// <summary>
/// A published global (D-034, D-074): its mirror root path, and for an array with explicit element names the path of every
/// element (<c>zal_101</c>, or <c>sk_zap.dum</c> when the elements are the members of one root).
/// </summary>
public sealed record PublicGlobal(GlobalSymbol Symbol, ImmutableArray<PathSegment> Path, ImmutableArray<ImmutableArray<PathSegment>> Elements)
{
    public bool HasNamedElements => !Elements.IsDefault;
}

/// <summary>Direction and API flags of a published cell while a global or struct is expanded.</summary>
internal readonly record struct PublicFlags(bool Public, bool Api, bool Out);

/// <summary>Home Assistant entity for <c>entities.json</c>; <see cref="Symbol"/> is a PLC symbol of <c>.pub</c>, never an address.</summary>
public sealed record HaEntity(string Id, string Name, HaPlatform Platform, string Symbol, string? Unit, string? DeviceClass,
    string? StateClass, SourceSpan Location);

/// <summary>
/// PUBLIC / PUBLIC_API exports and Home Assistant metadata of a compilation (stage F, D-034).
/// Paths are <c>Program.instance.member</c> (array elements <c>[i]</c>) for fields and the qualified name for globals;
/// <c>[HaLight]</c> on an instance publishes its <c>state</c> field, the other HA attributes publish the marked variable.
/// A profile binding (<c>[HaLight]</c>/<c>[HaCover]</c> on a <c>[Device]</c> instance) belongs to <see cref="DeviceExports"/>.
/// </summary>
public sealed class PublicExports
{
    /// <summary>Name of the field a light instance exposes to Home Assistant (state and command, D-034).</summary>
    public const string LightStateField = "state";

    private readonly List<PublicCell> _cells = [];
    private readonly HashSet<FieldSymbol> _indirect = [];
    private readonly List<HaEntity> _entities = [];
    private readonly Dictionary<GlobalSymbol, PublicGlobal> _globals = [];

    private PublicExports()
    {
    }

    /// <summary>All mirror cells: instance paths of indirect fields in walk order, then published globals in source order.</summary>
    public IReadOnlyList<PublicCell> Cells => _cells;

    /// <summary>Fields stored in the mirror instead of the instance (the instance keeps a reference bound before the first cycle).</summary>
    public IReadOnlySet<FieldSymbol> IndirectFields => _indirect;

    public IReadOnlyList<HaEntity> Entities => _entities;

    /// <summary>Published globals (scalars, strings, structs, arrays) with the paths of their mirror roots.</summary>
    public IReadOnlyDictionary<GlobalSymbol, PublicGlobal> Globals => _globals;

    public bool IsEmpty => _cells.Count == 0;

    public static string Format(IEnumerable<PathSegment> path)
    {
        var sb = new StringBuilder();
        foreach (var s in path)
        {
            if (sb.Length > 0) sb.Append('.');
            sb.Append(s.Name);
            if (s.Index is { } i) sb.Append('[').Append(i.ToString(CultureInfo.InvariantCulture)).Append(']');
        }

        return sb.ToString();
    }

    /// <summary>Home Assistant entity id from the Takt <c>Id</c>: '-' becomes '_' (ids of the catalog are [a-z0-9_]+).</summary>
    public static string EntityId(string id) => id.Replace('-', '_');

    /// <summary>Computes the exports of an error-free compilation; diagnostics (collisions, duplicate ids) go to <paramref name="diagnostics"/>.</summary>
    public static PublicExports Compute(Compilation c, DiagnosticBag? diagnostics = null)
    {
        var e = new PublicExports();
        e.Run(c, diagnostics ?? new DiagnosticBag());
        return e;
    }

    private void Run(Compilation c, DiagnosticBag d)
    {
        var program = c.Program;
        var published = new Dictionary<string, (bool Public, bool Api, bool Out)>(StringComparer.Ordinal);
        if (program is not null)
        {
            // Pass 1: which instance paths are published, which fields therefore live in the mirror.
            var lightStates = new HashSet<string>(StringComparer.Ordinal);
            Walk(program, [new PathSegment(program.PublicRootName)], [], (field, path) =>
            {
                var key = Format(path);
                var outOnly = Has(field, SemanticAnalyzer.PublicOutAttribute);
                var pub = Has(field, SemanticAnalyzer.PublicAttribute) || outOnly || lightStates.Contains(key);
                var api = Has(field, SemanticAnalyzer.PublicApiAttribute);
                if (HaAttribute(field.Attributes) is { } ha && !DeviceExports.IsProfileBinding(ha, field.Type))
                {
                    if (ha.Name.FullName == SemanticAnalyzer.HaLightAttribute)
                    {
                        if (field.Type is ComponentTypeSymbol light && StateField(light) is not null)
                        {
                            var state = path.Add(new PathSegment(LightStateField));
                            if (Has(StateField(light)!, SemanticAnalyzer.PublicOutAttribute))
                                d.Error(HaTarget, field.Location, SemanticAnalyzer.HaLightAttribute,
                                    $"'{Format(state)}' is [PublicOut] and cannot be a command target");
                            else
                            {
                                lightStates.Add(Format(state));
                                AddEntity(ha, HaPlatform.Light, Format(state), field.Location);
                            }
                        }
                        else if (field.Type is ComponentTypeSymbol lightWithOutput && StatePort(lightWithOutput) is not null
                                 && BoundStateSymbol(field, d) is { } symbol)
                        {
                            // The state is the output itself (D-038): Home Assistant writes the PUBLIC symbol it is bound to.
                            AddEntity(ha, HaPlatform.Light, symbol, field.Location);
                        }
                    }
                    else
                    {
                        pub = true;
                        AddEntity(ha, PlatformOf(ha), key, field.Location);
                    }
                }

                if (pub || api)
                {
                    published[key] = (pub, api, outOnly);
                    _indirect.Add(field);
                }
            });

            // Pass 2: every instance of an indirect field gets a cell (the layout of a type is the same for all instances).
            Walk(program, [new PathSegment(program.PublicRootName)], [], (field, path) =>
            {
                if (!_indirect.Contains(field)) return;
                var flags = published.GetValueOrDefault(Format(path));
                _cells.Add(new PublicCell(path, field.Type, flags.Public, flags.Api, field, field.Location, flags.Out));
            });
        }

        foreach (var g in c.Globals.Where(g => !g.IsExtern).OrderBy(g => g.Location.FilePath, StringComparer.Ordinal).ThenBy(g => g.Location.StartOffset))
        {
            var outOnly = HasAny(g.Attributes, SemanticAnalyzer.PublicOutAttribute);
            var pub = HasAny(g.Attributes, SemanticAnalyzer.PublicAttribute) || outOnly;
            var api = HasAny(g.Attributes, SemanticAnalyzer.PublicApiAttribute);
            var path = g.FullName.Split('.').Select(s => new PathSegment(s)).ToImmutableArray();
            if (HaAttribute(g.Attributes) is { } ha && ha.Name.FullName is not (SemanticAnalyzer.HaLightAttribute or SemanticAnalyzer.HaCoverAttribute))
            {
                pub = true;
                AddEntity(ha, PlatformOf(ha), Format(path), g.Location);
            }

            if (!(pub || api)) continue;
            if (g.Type is StructTypeSymbol or ArrayTypeSymbol)
            {
                ExpandGlobal(g, path, new PublicFlags(pub, api, outOnly), d);
                continue;
            }

            _globals[g] = new PublicGlobal(g, path, default);
            _cells.Add(new PublicCell(path, g.Type, pub, api, g, g.Location, outOnly));
        }

        CheckNames(d);
    }

    // --- struct and array globals (D-074) ------------------------------------------------------------

    private void ExpandGlobal(GlobalSymbol g, ImmutableArray<PathSegment> path, PublicFlags flags, DiagnosticBag d)
    {
        var attribute = g.Attributes.First(a => a.Name.FullName is SemanticAnalyzer.PublicAttribute or SemanticAnalyzer.PublicOutAttribute
            or SemanticAnalyzer.PublicApiAttribute);
        if (g.Type is not ArrayTypeSymbol array)
        {
            if (attribute.Arguments.Length > 0)
            {
                d.Error(AttributeArgumentError, attribute.Arguments[0].Span, attribute.Name.FullName, "names of elements are for arrays");
            }

            _globals[g] = new PublicGlobal(g, path, default);
            Expand(path, g.Type, flags, g, g.Location, d);
            return;
        }

        if (array.Length is not { } length)
        {
            d.Error(PublicTarget, attribute.Name.Span, attribute.Name.FullName, $"{g.Name} : {g.Type.DisplayName} (the array has no fixed length)");
            return;
        }

        var elements = ElementPaths(g, attribute, length, path, d);
        _globals[g] = new PublicGlobal(g, path, elements);
        for (var i = 0; i < length; i++)
        {
            var element = elements.IsDefault ? path.SetItem(path.Length - 1, new PathSegment(path[^1].Name, i)) : elements[i];
            Expand(element, array.Element, flags, g, g.Location, d);
        }
    }

    /// <summary>
    /// Paths of the elements of a published global array: default <c>name[i]</c>; <c>[Public("a", "b", ...)]</c> gives each element its own root
    /// (one name for each element); <c>[Public("root", Names = Zone)]</c> makes the array one root whose members are the enumerators
    /// of the enum (the value of an enumerator is the index of its element). Default result: no element names.
    /// </summary>
    private ImmutableArray<ImmutableArray<PathSegment>> ElementPaths(GlobalSymbol g, AttributeNode attribute, int length,
        ImmutableArray<PathSegment> path, DiagnosticBag d)
    {
        var named = attribute.Arguments.FirstOrDefault(a => a.Name?.Text == "Names");
        var strings = new List<string>();
        foreach (var a in attribute.Arguments.Where(a => a != named))
        {
            if (a.Name is not null || a.Value is not LiteralExpression { Kind: LiteralKind.String } lit)
            {
                d.Error(AttributeArgumentError, a.Span, attribute.Name.FullName, "takes string literals (names of the elements) or Names = <enum>");
                return default;
            }

            var text = (string)lit.Value;
            if (text.Length == 0 || char.IsAsciiDigit(text[0]) || text.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c))
                || text.Contains("__", StringComparison.Ordinal))
            {
                d.Error(AttributeArgumentError, a.Span, attribute.Name.FullName, $"'{text}' is not an ST identifier");
                return default;
            }

            var previous = strings.FindIndex(s => IecNameComparer.Instance.Equals(s, text));
            if (previous >= 0)
            {
                d.Error(PublicNameCollision, g.Location, $"{text} (index {strings.Count})", $"{strings[previous]} (index {previous})");
                return default;
            }
            strings.Add(text);
        }

        if (named is not null)
        {
            if (strings.Count > 1)
            {
                d.Error(AttributeArgumentError, attribute.Span, attribute.Name.FullName, "Names = <enum> takes at most the name of the root");
                return default;
            }

            var enumType = g.PublicNames;
            if (enumType is null)
            {
                d.Error(AttributeArgumentError, named.Span, attribute.Name.FullName, "Names must be the name of an enum");
                return default;
            }

            var byValue = new string?[length];
            var ok = enumType.Members.Count == length;
            foreach (var (name, value) in enumType.Members)
            {
                if (value < 0 || value >= length || byValue[value] is not null) ok = false;
                else byValue[value] = name;
            }

            if (!ok)
            {
                d.Error(AttributeArgumentError, named.Span, attribute.Name.FullName,
                    $"the enum '{enumType.Name}' must have exactly {length} enumerators with the values 0..{length - 1} (the size of '{g.Name}')");
                return default;
            }

            var root = strings.Count == 1 ? [new PathSegment(strings[0])] : path;
            return [.. byValue.Select(n => root.Add(new PathSegment(n!)))];
        }

        if (strings.Count == 0) return default;
        if (strings.Count != length)
        {
            d.Error(AttributeArgumentError, attribute.Span, attribute.Name.FullName,
                $"{strings.Count} names for {length} elements of '{g.Name}'");
            return default;
        }

        return [.. strings.Select(n => ImmutableArray.Create(new PathSegment(n)))];
    }

    private void Expand(ImmutableArray<PathSegment> path, TypeSymbol type, PublicFlags flags, Symbol owner, SourceSpan at, DiagnosticBag d)
    {
        switch (type)
        {
            case StructTypeSymbol { IsIec: false } s:
                // The ST mirror has no leaf for xPRO's synthetic __empty byte.
                // Neither a block copy nor ref access can safely use that mirror.
                if (s.Fields.Count == 0)
                    d.Error(PublicTarget, at, "Public", $"{Format(path)} : {type.DisplayName} (empty structure)");
                foreach (var field in s.Fields)
                {
                    var attributes = field.Declaration?.Attributes ?? [];
                    var f = flags;
                    if (HasAny(attributes, SemanticAnalyzer.NotPublicAttribute)) f = new PublicFlags(false, false, false);
                    else if (HasAny(attributes, SemanticAnalyzer.PublicAttribute) || HasAny(attributes, SemanticAnalyzer.PublicOutAttribute)
                             || HasAny(attributes, SemanticAnalyzer.PublicApiAttribute))
                    {
                        var outOnly = HasAny(attributes, SemanticAnalyzer.PublicOutAttribute);
                        f = new PublicFlags(HasAny(attributes, SemanticAnalyzer.PublicAttribute) || outOnly,
                            HasAny(attributes, SemanticAnalyzer.PublicApiAttribute), outOnly);
                    }

                    Expand(path.Add(new PathSegment(field.Name)), field.Type, f, owner, at, d);
                }

                break;

            case ArrayTypeSymbol { Length: { } n } a when path[^1].Index is null && a.Element is not ArrayTypeSymbol:
                for (var i = 0; i < n; i++)
                {
                    Expand(path.SetItem(path.Length - 1, new PathSegment(path[^1].Name, i)), a.Element, flags, owner, at, d);
                }

                break;

            case StringTypeSymbol { IsTracked: true }:
                d.Error(PublicTarget, at, "Public", $"{Format(path)} : {type.DisplayName} (tracked string)");
                break;

            default:
                if (!type.IsError && !type.IsScalar && type is not StringTypeSymbol)
                {
                    d.Error(PublicTarget, at, "Public", $"{Format(path)} : {type.DisplayName}");
                    break;
                }

                _cells.Add(new PublicCell(path, type, flags.Public, flags.Api, owner, at, flags.Out));
                break;
        }
    }

    /// <summary>Final names are case-insensitive PLC symbols; a published name must not also be a structure of other names.</summary>
    private void CheckNames(DiagnosticBag d)
    {
        var names = new Dictionary<string, PublicCell>(IecNameComparer.Instance);
        foreach (var cell in _cells)
        {
            if (names.TryGetValue(cell.Symbol, out var other))
            {
                if (!ReferenceEquals(other.Owner, cell.Owner) || !string.Equals(other.Symbol, cell.Symbol, StringComparison.Ordinal))
                {
                    d.Error(PublicNameCollision, cell.Location, cell.Symbol, other.Symbol);
                }

                continue;
            }

            names[cell.Symbol] = cell;
        }

        foreach (var cell in _cells)
        {
            // Prefixes of a cell path are structures in the mirror; they must not be cells themselves.
            for (var n = 1; n < cell.Path.Length; n++)
            {
                var prefix = Format(cell.Path.Take(n));
                if (names.TryGetValue(prefix, out var other))
                {
                    d.Error(PublicNameCollision, cell.Location, cell.Symbol, other.Symbol);
                    break;
                }
            }
        }

        var ids = new Dictionary<string, HaEntity>(StringComparer.Ordinal);
        foreach (var e in _entities)
        {
            if (ids.TryGetValue(e.Id, out var first))
            {
                d.Error(HaEntityIdCollision, e.Location, e.Id, e.Symbol, first.Symbol);
            }
            else
            {
                ids[e.Id] = e;
            }
        }
    }

    private void AddEntity(AttributeNode ha, HaPlatform platform, string symbol, SourceSpan at)
    {
        _entities.Add(new HaEntity(EntityId(Arg(ha, "Id") ?? ""), Arg(ha, "Name") ?? "", platform, symbol,
            Arg(ha, "Unit"), Arg(ha, "DeviceClass"), Arg(ha, "StateClass"), at));
    }

    internal static string? Arg(AttributeNode a, string name) =>
        a.Arguments.FirstOrDefault(x => x.Name?.Text == name)?.Value is LiteralExpression { Kind: LiteralKind.String } lit ? (string)lit.Value : null;

    internal static AttributeNode? HaAttribute(IEnumerable<AttributeNode> attributes) =>
        attributes.FirstOrDefault(a => SemanticAnalyzer.HaAttributes.Contains(a.Name.FullName));

    internal static HaPlatform PlatformOf(AttributeNode a) => a.Name.FullName switch
    {
        SemanticAnalyzer.HaLightAttribute => HaPlatform.Light,
        SemanticAnalyzer.HaSwitchAttribute => HaPlatform.Switch,
        SemanticAnalyzer.HaBinarySensorAttribute => HaPlatform.BinarySensor,
        SemanticAnalyzer.HaButtonAttribute => HaPlatform.Button,
        SemanticAnalyzer.HaCoverAttribute => HaPlatform.Cover,
        _ => HaPlatform.Sensor,
    };

    /// <summary>
    /// The PLC symbol an <c>out bool state</c> port of a [HaLight] instance is bound to: a PUBLIC I/O alias of the
    /// IOConfigurator or a [Public] global. Anything else cannot be read and written by Home Assistant (TK5011).
    /// </summary>
    private static string? BoundStateSymbol(FieldSymbol field, DiagnosticBag d)
    {
        var target = (field.Initializer as BoundObjectInitializer)?.Members
            .FirstOrDefault(m => m.Member is PortSymbol { Name: LightStateField })?.Value is BoundReferenceInitializer r ? r.Target : null;
        switch (target)
        {
            case BoundVariableAccess { Variable: IecVariableSymbol { IsIo: true } io } when io.Variable.Public:
                return io.Variable.PlcSymbol;
            case BoundVariableAccess { Variable: IecVariableSymbol { IsIo: true } io }:
                d.Error(HaTarget, field.Location, SemanticAnalyzer.HaLightAttribute,
                    $"'{field.Name}.{LightStateField}' is bound to the I/O alias '{io.Variable.PlcSymbol}', which is not PUBLIC in the IOConfigurator");
                return null;
            case BoundVariableAccess { Variable: GlobalSymbol g } when HasAny(g.Attributes, SemanticAnalyzer.PublicAttribute):
                return g.FullName;
            default:
                d.Error(HaTarget, field.Location, SemanticAnalyzer.HaLightAttribute,
                    $"'{field.Name}.{LightStateField}' must be bound to a PUBLIC I/O alias or a [Public] global");
                return null;
        }
    }

    /// <summary>An <c>out bool state</c> port: the light's state is the output it drives (D-038).</summary>
    internal static PortSymbol? StatePort(ComponentTypeSymbol type) =>
        type.Ports.FirstOrDefault(p => p.Name == LightStateField && p.RefKind is RefKind.Out or RefKind.Ref
            && p.Type is BuiltinTypeSymbol { Kind: BuiltinKind.Bool });

    /// <summary>The <c>bool state</c> data member a light type exposes, or null.</summary>
    internal static FieldSymbol? StateField(ComponentTypeSymbol type) =>
        type.Fields.FirstOrDefault(f => f.Name == LightStateField && f.Type is BuiltinTypeSymbol { Kind: BuiltinKind.Bool });

    private static bool Has(FieldSymbol f, string attribute) => HasAny(f.Attributes, attribute);

    private static bool HasAny(IEnumerable<AttributeNode> attributes, string name) => attributes.Any(a => a.Name.FullName == name);

    /// <summary>Visits every data member of every static instance below <paramref name="type"/> with its path.</summary>
    internal static void Walk(ComponentTypeSymbol type, ImmutableArray<PathSegment> path, HashSet<ComponentTypeSymbol> active,
        Action<FieldSymbol, ImmutableArray<PathSegment>> visit)
    {
        if (!active.Add(type)) return;
        foreach (var field in type.Fields)
        {
            switch (field.Type)
            {
                case ComponentTypeSymbol child:
                {
                    var p = path.Add(new PathSegment(field.Name));
                    visit(field, p);
                    Walk(child, p, active, visit);
                    break;
                }

                case ArrayTypeSymbol { Element: ComponentTypeSymbol child, Length: { } n }:
                    visit(field, path.Add(new PathSegment(field.Name)));
                    for (var i = 0; i < n; i++) Walk(child, path.Add(new PathSegment(field.Name, i)), active, visit);
                    break;

                default:
                    visit(field, path.Add(new PathSegment(field.Name)));
                    break;
            }
        }

        active.Remove(type);
    }
}
