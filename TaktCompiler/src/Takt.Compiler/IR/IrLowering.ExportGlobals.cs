using System.Collections.Immutable;

namespace Takt.Compiler.IR;

public sealed partial class IrLowering
{
    /// <summary>
    /// O08: a scalar member of a global struct which the export only copies is stored in its export cell, as a field of a component
    /// is (D-089). Every access is a fixed address before and after, so just the copy disappears. The struct must be used member by
    /// member: a copy or a reference of the whole global needs its members together.
    /// </summary>
    private void StoreGlobalsInExport(ref ImmutableArray<IrGlobal> globals, ref ImmutableArray<IrStruct> structs)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.StaticReferences) || _export is null || _c.IsLibrary) return;
        var finalNames = _cycleFinal.ToHashSet(StringComparer.Ordinal);
        var candidates = globals.Where(g => !g.Retain && g.Type is IrStructType { IsData: true, IsIec: false })
            .ToDictionary(g => g.Name, StringComparer.Ordinal);
        var cells = new Dictionary<(string Global, string Field), IrPublicPlace>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in _functions.Where(f => finalNames.Contains(f.Name)).SelectMany(f => f.Body))
        {
            if (statement is IrAssign { Target: IrPublicPlace cell, Value: IrLoad { Place: IrFieldPlace { Base: IrGlobalPlace global } field } }
                && candidates.ContainsKey(global.Name) && field.Type is IrScalarType && field.Type.Equals(cell.Type)
                && !cells.ContainsKey((global.Name, field.Field)) && taken.Add(IrPrinter.Place(cell)))
                cells.Add((global.Name, field.Field), cell);
        }

        if (cells.Count == 0) return;

        // every occurrence of the global must be the base of a member
        var whole = new Dictionary<string, int>(StringComparer.Ordinal);
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        void Type(IrType type)
        {
            while (type is IrArrayType or IrPointerType) type = type is IrArrayType array ? array.Element : ((IrPointerType)type).Target;
            if (type is IrStructType { IsData: true } data) types[data.Name] = types.GetValueOrDefault(data.Name) + 1;
        }

        void Place(IrPlace place)
        {
            if (place is IrGlobalPlace global) whole[global.Name] = whole.GetValueOrDefault(global.Name) + 1;
            else Type(place.Type);
            if (place is IrFieldPlace { Base: IrGlobalPlace owner }) whole[owner.Name] = whole.GetValueOrDefault(owner.Name) - 1;
        }

        foreach (var function in _functions)
        {
            if (function.ReturnType is { } result) Type(result);
            foreach (var variable in function.Parameters.Concat(function.Locals)) Type(variable.Type);
            foreach (var statement in function.Body) IrWalk.Statement(statement, e => Type(e.Type), Place);
        }

        foreach (var global in globals) Type(global.Type);
        foreach (var cell in _exportCells) Type(cell.Type);
        foreach (var field in structs.SelectMany(s => s.Fields)) Type(field.Type);

        // The type of the global loses the moved members, so no other variable may have it.
        foreach (var name in cells.Keys.Select(k => k.Global).Distinct(StringComparer.Ordinal).ToList())
            if (whole.GetValueOrDefault(name) != 0 || types.GetValueOrDefault(((IrStructType)candidates[name].Type).Name) != 1)
                foreach (var key in cells.Keys.Where(k => k.Global == name).ToList()) cells.Remove(key);
        if (cells.Count == 0) return;

        IrPlace? Moved(IrPlace place) => place is IrFieldPlace { Base: IrGlobalPlace global } field
            && cells.TryGetValue((global.Name, field.Field), out var cell) ? cell with { Location = place.Location } : null;
        for (var i = 0; i < _functions.Count; i++)
            _functions[i] = _functions[i] with
            {
                Body = [.. _functions[i].Body.Select(s => IrRewrite.Places(s, Moved))
                    .Where(s => s is not IrAssign { Target: IrPublicPlace target, Value: IrLoad { Place: IrPublicPlace source } } || !target.Equals(source)
                        && IrPrinter.Place(target) != IrPrinter.Place(source))],
            };

        // D-106: the clients write a command straight into the member
        if (_commands is { } commands)
            _commands = commands with
            {
                Commands = [.. commands.Commands.Select(e => e.Direct.IsDefaultOrEmpty ? e
                    : e with { Direct = [.. e.Direct.Select(d => d with { Place = IrRewrite.Place(d.Place, Moved) })] })],
            };

        var members = cells.Keys.ToLookup(k => ((IrStructType)candidates[k.Global].Type).Name, k => k.Field, StringComparer.Ordinal);
        structs = [.. structs.Select(s => members.Contains(s.Name) ? s with { Fields = [.. s.Fields.Where(f => !members[s.Name].Contains(f.Name))] } : s)];
        var empty = structs.Where(s => members.Contains(s.Name) && s.Fields.IsEmpty).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        structs = [.. structs.Where(s => !empty.Contains(s.Name))];
        globals = [.. globals.Where(g => g.Type is not IrStructType type || !empty.Contains(type.Name))];
        Report.Add("O08", "stored-exports", cells.Count);
    }
}
