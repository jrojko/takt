using Takt.Syntax.Ast;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.Binding;

/// <summary>
/// IEC symbols as seen from Takt (spec § 2.1): the IEC namespace is flat and case-insensitive,
/// libraries additionally act as qualifiers (<c>StdLib.TON</c>), I/O symbols are reachable only
/// below the container <c>IO</c>.
/// </summary>
public sealed class IecScope
{
    public const string IoRootName = "IO";

    private readonly Dictionary<string, List<Symbol>> _root = new(IecNameComparer.Instance);

    public IecScope(IecCatalog catalog)
    {
        Catalog = catalog;
        Io = new IecContainerSymbol(IoRootName, null, isIo: true);

        var libraries = new Dictionary<string, IecContainerSymbol>(IecNameComparer.Instance);
        foreach (var lib in catalog.Libraries)
        {
            var container = new IecContainerSymbol(lib, null, isIo: false);
            libraries[lib] = container;
            AddRoot(container);
        }

        foreach (var pou in catalog.Pous)
        {
            Symbol symbol = pou.Kind == IecPouKind.FunctionBlock ? CreateFb(pou) : CreateFunction(pou);
            Pous.Add(symbol);
            AddRoot(symbol);
            if (pou.Library is not null && libraries.TryGetValue(pou.Library, out var lib))
            {
                lib.Add(symbol);
            }
        }

        // STRUCT types (D-049): all declared first, so that members can name other structures; the first of a name wins.
        foreach (var s in catalog.Structs)
        {
            if (Structs.Any(x => IecNameComparer.Instance.Equals(x.Name, s.Name))) continue;
            var symbol = new StructTypeSymbol(s);
            Structs.Add(symbol);
            AddRoot(symbol);
        }

        foreach (var symbol in Structs)
        {
            foreach (var m in symbol.Iec!.Members)
            {
                var element = MapType(m.Type);
                // D-054: any bounds (the member type may also be a whole ARRAY[..] OF text, see MapType)
                TypeSymbol type = m.Length is not { } n || element.IsError ? element
                    : new ArrayTypeSymbol(element, [new ArrayDimension(m.Lower, n)]);
                if (type is ArrayTypeSymbol { IsPlain: true, Length: { } len }) type = new ArrayTypeSymbol(element, len);
                symbol.TryAddField(new StructFieldSymbol(m.Name, SourceSpan.None, symbol, null) { Type = type });
            }
        }

        // D-071: a VAR_IN_OUT of a block may be a structure (known only now); the instance holds its address
        foreach (var fb in Pous.OfType<IecFbTypeSymbol>())
        {
            foreach (var member in fb.Parameters.Where(m => m.Parameter.Direction == IecParameterDirection.InOut && m.Type.IsError))
            {
                var type = MapType(member.Parameter.Type);
                if (type is StructTypeSymbol or ArrayTypeSymbol) member.Type = type;   // D-073: a named array type (BLIND_SCENE_ARRAY) is allowed in VAR_IN_OUT, an inline ARRAY is not
            }
        }

        foreach (var g in catalog.Globals)
        {
            // The same global may come from a symbol catalog and from the project's ST sources (D-049): keep the first.
            // Only an identical declaration is dropped; names differing in case stay ambiguous (spec § 2.1).
            if (Globals.Any(x => x.Variable.Name == g.Name && x.Variable.PlcSymbol == g.PlcSymbol
                && x.Variable.Access == g.Access && IecNameComparer.Instance.Equals(x.Variable.Type, g.Type))) continue;
            var symbol = new IecVariableSymbol(g, g.Name, isIo: false) { Type = MapType(g.Type) };
            Globals.Add(symbol);
            AddRoot(symbol);
        }

        foreach (var io in catalog.Io)
        {
            var parts = io.Name.Split('.');
            var container = Io;
            foreach (var part in parts[..^1])
            {
                container = container.GetOrAddChild(part);
            }

            var symbol = new IecVariableSymbol(io, parts[^1], isIo: true) { Type = MapType(io.Type) };
            container.Add(symbol);
        }

        if (catalog.Io.Count > 0)
        {
            AddRoot(Io);
        }
    }

    public IecCatalog Catalog { get; }

    public IecContainerSymbol Io { get; }

    public List<Symbol> Pous { get; } = [];

    public List<IecVariableSymbol> Globals { get; } = [];

    /// <summary>IEC STRUCT types (D-049).</summary>
    public List<StructTypeSymbol> Structs { get; } = [];

    /// <summary>Unqualified case-insensitive lookup; more than one result = ambiguous reference.</summary>
    public IReadOnlyList<Symbol> Lookup(string name) =>
        _root.TryGetValue(name, out var list) ? list : (IReadOnlyList<Symbol>)[];

    internal IEnumerable<Symbol> EditorRootSymbols => _root.Values.SelectMany(symbols => symbols);

    private void AddRoot(Symbol symbol)
    {
        if (!_root.TryGetValue(symbol.Name, out var list))
        {
            _root[symbol.Name] = list = [];
        }

        list.Add(symbol);
    }

    /// <summary>Takt type of an IEC type name; the error type if Takt 0.2 cannot represent it.</summary>
    public TypeSymbol MapType(string iecType)
    {
        if (Elementary(iecType) is { } builtin)
        {
            return builtin;
        }

        // D-054: ARRAY[lo..hi(, lo..hi)*] OF T of values or structures, stored like Takt arrays (one block, row by row, X15)
        if (IecArray.Parse(iecType) is { } array)
        {
            var element = MapType(array.Element);
            if (element.IsError || element is not ({ IsValue: true } or StructTypeSymbol)) return ErrorTypeSymbol.Instance;
            return array.Dimensions is [{ Lower: 0, Length: var n }] ? new ArrayTypeSymbol(element, n) : new ArrayTypeSymbol(element, array.Dimensions);
        }

        return Pous.OfType<IecFbTypeSymbol>().FirstOrDefault(p => IecNameComparer.Instance.Equals(p.Name, iecType))
               ?? Structs.FirstOrDefault(s => IecNameComparer.Instance.Equals(s.Name, iecType))
               ?? (TypeSymbol)ErrorTypeSymbol.Instance;
    }

    /// <summary>Elementary IEC type: a built-in scalar or a STRING[n] (D-050); null otherwise.</summary>
    public static TypeSymbol? Elementary(string iecType) =>
        (TypeSymbol?)BuiltinTypeSymbol.FromIec(iecType) ?? StringTypeSymbol.FromIec(iecType);

    private static IecFbTypeSymbol CreateFb(IecPou pou)
    {
        var fb = new IecFbTypeSymbol(pou);
        foreach (var p in pou.Parameters)
        {
            var type = Elementary(p.Type);
            // Members of unsupported types are still declared (with the error type) so that a use
            // reports "type not supported" rather than "member not found".
            fb.AddMember(new IecFbMemberSymbol(p) { Type = type ?? ErrorTypeSymbol.Instance });
        }

        return fb;
    }

    private static IecFunctionSymbol CreateFunction(IecPou pou)
    {
        var fn = new IecFunctionSymbol(pou)
        {
            ReturnType = Elementary(pou.ReturnType ?? "") ?? ErrorTypeSymbol.Instance,
        };
        // VAR_IN_OUT parameters take a 'ref' argument (D-050: e.g. STRING_TO_UPPER(ref text) of ConvertLib)
        foreach (var p in pou.Parameters.Where(p => p.Direction is IecParameterDirection.Input or IecParameterDirection.InOut))
        {
            fn.Inputs.Add((p, Elementary(p.Type)));
        }

        return fn;
    }
}
