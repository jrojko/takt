using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private void RecordEditorSymbolUse(SourceSpan span, Symbol symbol)
    {
        if (_c.Options.IncludeEditorSymbols && span != SourceSpan.None)
            _c.EditorSymbolUses.Add(new EditorSymbolUse(span, symbol));
    }

    private void CollectEditorScopeSymbols(LookupContext context)
    {
        var symbols = new List<Symbol>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Add(IEnumerable<Symbol> values)
        {
            foreach (var symbol in values)
                if (names.Add(symbol.Name)) symbols.Add(symbol);
        }

        if (_ctx is not null && ReferenceEquals(_ctx.Lookup, context))
        {
            for (var i = _ctx.Scopes.Count - 1; i >= 0; i--) Add(_ctx.Scopes[i].Values);
            if (_ctx.This is { } owner)
            {
                Add(owner.Members);
                Add(owner.Aliases.Values);
            }
            if (_ctx.EnumInitializer is { } enumType) Add(EnumEditorSymbols(enumType));
        }

        // Enumerate candidate names, then use the same lookup as the binder for shadowing and ambiguity.
        var candidates = new List<Symbol>();
        for (var ns = context.Namespace; ns is not null; ns = ns.Parent) candidates.AddRange(ns.Members);
        foreach (var u in context.Usings)
        {
            switch (ResolveUsingTarget(u.Name))
            {
                case NamespaceSymbol ns: candidates.AddRange(ns.Members); break;
                case IecContainerSymbol iec: candidates.AddRange(iec.Members); break;
            }
        }
        candidates.AddRange(_c.Iec.EditorRootSymbols);
        foreach (var name in candidates.Select(symbol => symbol.Name).Distinct(StringComparer.Ordinal))
        {
            if (!names.Contains(name) && LookupName(name, context) is [var resolved]) Add([resolved]);
        }
        Add(BuiltinTypeSymbol.ByName.Values);
        Add([new EditorSyntheticSymbol(ProgramProcesses.TasksName, "namespace", SourceSpan.None)]);
        _c.EditorScopeSymbols = symbols;
    }

    private void CollectEditorProbeSymbols(Resolved target)
    {
        IEnumerable<Symbol> members = target switch
        {
            RContainer { Container: NamespaceSymbol ns } => ns.Members,
            RContainer { Container: IecContainerSymbol iec } => iec.Members.Where(member => iec.Lookup(member.Name).Count == 1),
            RType { Type: ComponentTypeSymbol component } => component.Members.OfType<ConstantSymbol>(),
            RType { Type: EnumTypeSymbol enumeration } => EnumEditorSymbols(enumeration),
            RExpr { Expr.Type: ComponentTypeSymbol component } => component.Members.Where(member => member is not ConstantSymbol),
            RExpr { Expr.Type: InterfaceSymbol iface } => iface.Methods.Cast<Symbol>().Concat(iface.Events),
            RExpr { Expr.Type: StructTypeSymbol structure } => structure.Fields,
            RExpr { Expr.Type: IecFbTypeSymbol fb } => fb.Parameters.Where(member =>
                member.Parameter.Direction != Iec.IecParameterDirection.InOut),
            RExpr { Expr.Type: ArrayTypeSymbol { Element: ComponentTypeSymbol component } } => component.Methods,
            RExpr { Expr.Type: ArrayTypeSymbol { Element: InterfaceSymbol iface } } => iface.Methods,
            _ => [],
        };
        _c.EditorProbeSymbols = members.ToArray();
    }

    private static IEnumerable<Symbol> EnumEditorSymbols(EnumTypeSymbol enumeration)
    {
        foreach (var entry in enumeration.Members)
        {
            var location = enumeration.Declaration.Items.FirstOrDefault(m => m.Name.Text == entry.Name)?.Name.Span
                ?? SourceSpan.None;
            yield return new EditorSyntheticSymbol(entry.Name, "enum member", location);
        }
    }
}
