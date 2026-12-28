using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;

namespace Takt.Compiler;

/// <summary>Presentation of a symbol already resolved by the editor's semantic analysis.</summary>
public static class EditorSymbolDetails
{
    public sealed record Parameter(string Type, string Name);
    public sealed record Description(string Kind, string Signature, string Type, IReadOnlyList<Parameter> Parameters,
        string Documentation, bool Callable = false);

    public static Description Describe(Symbol symbol) => symbol switch
    {
        CallableSymbol callable => Callable(callable.KindName, callable.Name, callable.ReturnType.DisplayName,
            callable.Parameters.Select(p => new Parameter(
                (p.RefKind == RefKind.None ? "" : p.RefKind.ToString().ToLowerInvariant() + " ") + p.Type.DisplayName, p.Name)),
            callable is MethodSymbol method ? method.Owner.DisplayName : callable.KindName),
        IecFunctionSymbol function => Callable("function", function.Name,
            function.ReturnType.IsError ? function.Pou.ReturnType ?? "void" : function.ReturnType.DisplayName,
            function.Inputs.Select(p => new Parameter(
                (p.Parameter.Direction == IecParameterDirection.InOut ? "ref " : "") + (p.Type?.DisplayName ?? p.Parameter.Type),
                p.Parameter.Name)), IecDescription(function.Pou.Library, function.KindName)),
        PropertySymbol property => new("property",
            $"{property.Type.DisplayName} {property.Name} {{ get;{(property.Setter is null ? "" : " set;")} }}",
            property.Type.DisplayName, [], "Property"),
        ConstantSymbol constant => Value("constant", constant.Name, constant.Type.DisplayName, "Constant", "const "),
        VariableSymbol { Type: IecFbTypeSymbol block } instance => Callable(
            instance is FieldSymbol ? "field" : "variable", instance.Name, block.DisplayName,
            block.Parameters.Where(p => p.Parameter.Direction != IecParameterDirection.Output).Select(p => new Parameter(
                (p.Parameter.Direction == IecParameterDirection.InOut ? "ref " : "") +
                    (p.Type.IsError ? p.Parameter.Type : p.Type.DisplayName), p.Name)),
            IecDescription(block.Pou.Library, block.KindName)),
        VariableSymbol variable => Value(variable switch
        {
            ParameterSymbol => "parameter",
            FieldSymbol or StructFieldSymbol or PortSymbol or IecFbMemberSymbol => "field",
            _ => "variable",
        }, variable.Name, variable.Type.DisplayName, variable.KindName,
            variable.RefKind == RefKind.None ? "" : variable.RefKind.ToString().ToLowerInvariant() + " "),
        TypeAliasSymbol alias => new(alias.KindName == "alias" ? "variable" : "type",
            alias.Target is { } type ? $"alias {alias.Name} = {type.DisplayName}" : $"alias {alias.Name}",
            alias.Target?.DisplayName ?? "", [], alias.KindName),
        NamespaceSymbol ns => new("namespace", $"namespace {ns.FullName}", "", [], "Namespace"),
        IecContainerSymbol container => new("namespace", container.FullName, "", [], container.KindName),
        TypeSymbol type => new("type", type is BuiltinTypeSymbol ? type.DisplayName : $"{type.KindName} {type.DisplayName}",
            type.DisplayName, [], type.KindName),
        { KindName: "enum member" } => new("enumMember", symbol.Name, "", [], "Enum member"),
        { KindName: "namespace" } => new("namespace", $"namespace {symbol.Name}", "", [], "Namespace"),
        _ => new("variable", symbol.Name, "", [], symbol.KindName),
    };

    private static Description Value(string kind, string name, string type, string documentation, string modifier) =>
        new(kind, $"{modifier}{type} {name}", type, [], documentation);

    private static Description Callable(string kind, string name, string type, IEnumerable<Parameter> parameters, string documentation)
    {
        var list = parameters.ToArray();
        return new(kind, $"{type} {name}({string.Join(", ", list.Select(p => $"{p.Type} {p.Name}"))})", type, list, documentation, Callable: true);
    }

    private static string IecDescription(string? library, string kind) => library is null ? kind : $"{kind} · {library}";
}
