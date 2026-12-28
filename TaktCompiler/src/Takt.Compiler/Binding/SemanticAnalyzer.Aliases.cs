using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;

namespace Takt.Compiler.Binding;

/// <summary>
/// L38: a value alias is a second name of a static path. Every use binds the path again as it reads at the declaration,
/// so the result has the type, writability and identity of the original and costs nothing at run time.
/// </summary>
internal sealed partial class SemanticAnalyzer
{
    private readonly HashSet<TypeAliasSymbol> _activeValueAliases = [];

    private void BindLocalAlias(TypeAliasDeclaration declaration)
    {
        var alias = new TypeAliasSymbol(declaration, _ctx.Lookup)
        {
            IsValue = true,
            Owner = _ctx.This,
            Scopes = [.. _ctx.Scopes.Select(scope => new Dictionary<string, Symbol>(scope, StringComparer.Ordinal))],
        };
        ValidateValueAlias(alias);
        DeclareLocal(alias, declaration.Name);
    }

    private Resolved ResolveValueAlias(TypeAliasSymbol alias) =>
        ValidateValueAlias(alias) ? BindAliasPath(alias) : new RError();

    /// <summary>Checks the target once; its diagnostics are reported at the declaration only.</summary>
    private bool ValidateValueAlias(TypeAliasSymbol alias)
    {
        if (alias.IsValidPath is { } known) return known;
        var path = alias.Declaration.Path;
        if (path is null || !_activeValueAliases.Add(alias))
        {
            Error(AliasTargetInvalid, alias.Location, alias.Name,
                path is null ? "a static path, not a type (type aliases are declared at the top level)"
                    : "a static path that does not refer back to itself");
            return (alias.IsValidPath = false).Value;
        }

        try
        {
            var errors = _d.Items.Count;
            var target = BindAliasPath(alias);
            var valid = target is RConstant || target is RExpr { Expr: var expression } && IsStaticPath(expression);
            if (!valid && _d.Items.Count == errors)
            {
                Error(AliasTargetInvalid, path.Span, alias.Name,
                    "a type or a static path: a variable, field, constant, bit or array element with constant indices");
            }

            // a cycle detected while binding has already marked the alias
            return alias.IsValidPath ??= valid;
        }
        finally
        {
            _activeValueAliases.Remove(alias);
        }
    }

    private Resolved BindAliasPath(TypeAliasSymbol alias)
    {
        var use = _ctx;
        _ctx = new BodyContext
        {
            Lookup = alias.Context,
            This = alias.Owner,
            Callable = use?.Callable,
            InitField = use?.InitField,
            InitPort = use?.InitPort,
            InCompileTimeCondition = use?.InCompileTimeCondition ?? false,
            InIntrospection = use?.InIntrospection ?? false,
            OmittingCallArguments = use?.OmittingCallArguments ?? false,
            ConditionalExecution = use?.ConditionalExecution ?? false,
            UnreachableExecution = use?.UnreachableExecution ?? false,
        };
        if (alias.Scopes is { } scopes) _ctx.Scopes.AddRange(scopes);
        try
        {
            return Resolve(alias.Declaration.Path!);
        }
        finally
        {
            _ctx = use!;
        }
    }

    private static bool IsStaticPath(BoundExpression expression) => expression switch
    {
        BoundVariableAccess variable => variable.Receiver is null || IsStaticPath(variable.Receiver),
        BoundElementAccess element => element.Index.ConstantValue is not null && IsStaticPath(element.Array),
        BoundBitSelection bits => bits.DynamicIndex is null && IsStaticPath(bits.Receiver),
        _ => false,
    };
}
