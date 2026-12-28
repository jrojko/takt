using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// O15: instances which are initialized alike share one routine. An inline store costs two instructions, a value left on the
/// operand stack for the routine costs one, and a value common to the instances none. The routine runs in the same place as the
/// stores it replaces: bindings, the init routine of the type, then the initial values of the declaration.
/// </summary>
public sealed partial class IrLowering
{
    /// <summary>With the address of the instance they fill the operand stack of eight levels.</summary>
    private const int MaxStackArguments = 7;

    /// <summary>Estimated bytes: a store with its operand, an instruction, the frame of the routine, the least worthwhile saving.</summary>
    private const int StoreBytes = 8, InstructionBytes = 4, RoutineBytes = 28, MinimumSaving = 32;

    private readonly bool _shareInitializers;
    private int _initRoutines;

    private sealed record InitStore(string Key, IrPlace Target, IrExpr Value, IrStmt Statement);

    private sealed record InitRecord(IrPlace Instance, ImmutableArray<IrStmt> All, List<IrStmt> First, List<InitStore> Bindings, string? Init,
        List<InitStore> Values, List<IrStmt> Last);

    /// <summary>Adds the initialization of <paramref name="instances"/> of type <paramref name="type"/>, in their order.</summary>
    private void AddInstances(ImmutableArray<IrStmt>.Builder body, ComponentTypeSymbol type, IReadOnlyList<(IrPlace Place, ImmutableArray<IrStmt> Statements)> instances)
    {
        var records = _shareInitializers && !IecExported(type)
            ? instances.Select(i => ReadInitRecord(i.Place, i.Statements)).ToList() : [];
        var shared = new Dictionary<int, IReadOnlyList<IrStmt>>();
        foreach (var group in Enumerable.Range(0, records.Count).Where(i => records[i] is not null)
                     .GroupBy(i => $"{records[i]!.Init}|{string.Join('|', records[i]!.Bindings.Select(b => $"{b.Key}:{b.Target.Type}"))}", StringComparer.Ordinal))
        {
            var members = group.ToList();
            if (ShareInitRecords(type, [.. members.Select(i => records[i]!)]) is not { } code) continue;
            for (var i = 0; i < members.Count; i++) shared[members[i]] = code[i];
        }

        for (var i = 0; i < instances.Count; i++) body.AddRange(shared.TryGetValue(i, out var code) ? code : instances[i].Statements);
    }

    private List<IReadOnlyList<IrStmt>>? ShareInitRecords(ComponentTypeSymbol type, ImmutableArray<InitRecord> records)
    {
        var n = records.Length;
        var self = new IrThisPlace(new IrStructType(type.FullName));
        var parameters = new List<(string Key, IrVariable Variable)>();
        var constants = new Dictionary<string, IrConst>(StringComparer.Ordinal);
        var computed = new HashSet<string>(StringComparer.Ordinal);
        var extra = new List<IrVariable>();
        var saving = -RoutineBytes - (records[0].Init is null ? 2 * InstructionBytes * n : 2 * InstructionBytes);
        var before = new List<IrStmt>();
        var after = new List<IrStmt>();

        // a parameter: one instruction per instance; in the routine a store into the frame, the next stack level, a load and a store
        bool AddParameter(InitStore store, List<IrStmt> target)
        {
            var gain = n * (StoreBytes - InstructionBytes) - 4 * InstructionBytes;
            if (gain <= 0 || parameters.Count == MaxStackArguments) return false;
            var variable = new IrVariable("value" + parameters.Count.ToString(CultureInfo.InvariantCulture), store.Target.Type);
            parameters.Add((store.Key, variable));
            target.Add(new IrAssign(store.Target, new IrLoad(new IrLocalPlace(variable.Name, variable.Type))));
            saving += gain;
            return true;
        }

        var derived = DerivedBindings(records);
        if (derived is { } cells && AddParameter(records[0].Bindings[cells.Base], before))
        {
            var given = new IrLoad(new IrLocalPlace(parameters[^1].Variable.Name, IrTypes.UInt));
            IrLocalPlace bytes = new("bytes", IrTypes.UInt), bits = new("bits", IrTypes.UInt);
            before.Add(new IrAssign(bytes, new IrBinary(IrBinaryOp.Sub, given, records[0].Bindings[cells.Base].Value, IrTypes.UInt)));
            extra.Add(new IrVariable(bytes.Name, bytes.Type));
            if (cells.Others.Any(o => IsBit(records[0].Bindings[o])))
            {
                before.Add(new IrAssign(bits, new IrBinary(IrBinaryOp.Mul, new IrLoad(bytes), new IrConst(IrTypes.UInt, 8L), IrTypes.UInt)));
                extra.Add(new IrVariable(bits.Name, bits.Type));
            }

            foreach (var other in cells.Others)
            {
                var store = records[0].Bindings[other];
                before.Add(new IrAssign(store.Target, new IrBinary(IrBinaryOp.Add, store.Value, new IrLoad(IsBit(store) ? bits : bytes), store.Target.Type)));
                computed.Add(store.Key);
            }

            saving += cells.Others.Count * (n * StoreBytes - 4 * InstructionBytes) - 6 * InstructionBytes;
            Report.Add("O15", "derived-bindings", cells.Others.Count * n);
        }

        for (var i = 0; i < records[0].Bindings.Count; i++)
        {
            var store = records[0].Bindings[i];
            if (computed.Contains(store.Key) || parameters.Any(p => p.Key == store.Key)) continue;
            // The init routine of the type may forward a binding, so all instances must agree on a constant.
            if (store.Value is IrConst constant && records.All(r => constant.Equals(r.Bindings[i].Value)))
            {
                constants[store.Key] = constant;
                before.Add(new IrAssign(store.Target, constant));
                saving += (n - 1) * StoreBytes;
            }
            else
            {
                AddParameter(store, before);
            }
        }

        foreach (var store in records[0].Values)
        {
            var all = records.Select(r => r.Values.FirstOrDefault(v => v.Key == store.Key)?.Value as IrConst).ToList();
            if (all.Any(v => v is null)) continue;
            // The most frequent value; the other instances overwrite it at once.
            var common = all.GroupBy(v => v!).OrderByDescending(g => g.Count()).First();
            var gain = (common.Count() - 1) * StoreBytes;
            if (gain < n * (StoreBytes - InstructionBytes) - 4 * InstructionBytes && AddParameter(store, after)) continue;
            if (gain <= 0) continue;
            constants[store.Key] = common.Key;
            after.Add(new IrAssign(store.Target, common.Key));
            saving += gain;
        }

        if (saving < MinimumSaving) return null;
        var name = $"{InitFunctionName(type)}.shared{(_initRoutines++).ToString(CultureInfo.InvariantCulture)}";
        if (records[0].Init is { } init) before.Add(new IrEval(new IrCall(init, self, [], IrTypes.Void)));
        _functions.Add(new IrFunction(name, IrFunctionKind.Init, type.FullName, IrTypes.Void, [], [.. parameters.Select(p => p.Variable), .. extra],
            [.. before, .. after], type.Location) { StackArguments = parameters.Count });
        Report.Add("O15", "shared-initializers");
        Report.Add("O15", "shared-instances", n);

        return [.. records.Select(IReadOnlyList<IrStmt> (r) =>
        {
            var stores = r.Bindings.Concat(r.Values).ToDictionary(s => s.Key, StringComparer.Ordinal);
            bool Inline(InitStore s) => parameters.All(p => p.Key != s.Key) && !computed.Contains(s.Key) && !(constants.TryGetValue(s.Key, out var value) && value.Equals(s.Value));
            return
            [
                .. r.First,
                .. r.Bindings.Where(Inline).Select(s => s.Statement),
                new IrEval(new IrCall(name, r.Instance, [.. parameters.Select(p => stores[p.Key].Value)], IrTypes.Void)),
                .. r.Values.Where(Inline).Select(s => s.Statement),
                .. r.Last,
            ];
        })];
    }

    private static bool IsBit(InitStore store) => store.Value is IrAddressOf { Place.Type: IrScalarType { Kind: IrScalar.Bool } };

    private Dictionary<string, int>? _exportCellIndex;

    /// <summary>
    /// The bindings of the instances to their export cells whose distance from the cell of the binding <c>Base</c> is the same in every
    /// instance: the members of the segment lie one after another without gaps, bits packed (D-075), so equal types after a cell of
    /// whole bytes have equal offsets. The routine then needs just the address of that cell.
    /// </summary>
    private (int Base, List<int> Others)? DerivedBindings(ImmutableArray<InitRecord> records)
    {
        if (_exportCells.Count == 0 || records.Length < 4) return null;
        _exportCellIndex ??= _exportCells.Select((c, i) => (Key: PublicExports.Format(c.Path), i)).ToDictionary(c => c.Key, c => c.i, StringComparer.Ordinal);
        int? Cell(InitStore store) => store.Value is IrAddressOf { Place: IrPublicPlace cell } && _exportCellIndex.TryGetValue(PublicExports.Format(cell.Path), out var i) ? i : null;
        (int, List<int>)? best = null;
        for (var b = 0; b < records[0].Bindings.Count; b++)
        {
            if (Cell(records[0].Bindings[b]) is not { } start || !ByteCell(_exportCells[start])) continue;
            var others = Enumerable.Range(0, records[0].Bindings.Count).Where(o => o != b && Cell(records[0].Bindings[o]) is { } end && end > start
                && records.All(r => Cell(r.Bindings[b]) is { } from && Cell(r.Bindings[o]) == from + end - start
                    && Enumerable.Range(0, end - start + 1).All(k => _exportCells[from + k].Path[1].Name == _exportCells[from].Path[1].Name
                        && _exportCells[from + k].Type == _exportCells[start + k].Type
                        && (ByteCell(_exportCells[from + k]) || _exportCells[from + k].Type is IrScalarType { Kind: IrScalar.Bool })))).ToList();
            if (others.Count > (best?.Item2.Count ?? 1)) best = (b, others);
        }

        return best;

        static bool ByteCell(IrPublicCell cell) => cell.Header is null && cell.Type is IrScalarType { Kind: IrScalar.Byte or IrScalar.SByte };
    }

    /// <summary>The stores of one instance, or null when a statement does not allow another order.</summary>
    private static InitRecord? ReadInitRecord(IrPlace instance, ImmutableArray<IrStmt> statements)
    {
        var record = new InitRecord(instance, statements, [], [], statements.Select(s => InitCall(s, instance)).FirstOrDefault(c => c is not null), [], []);
        var bindings = record.Init is not null || statements.All(s => s is IrAssign { Value: not IrConst });
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in statements)
        {
            if (InitCall(statement, instance) is not null)
            {
                if (!bindings) return null;
                bindings = false;
                continue;
            }

            if (statement is not IrAssign { Value: var value } assign) return null;
            var simple = value is IrConst or IrBinary { Left: IrMethodLabel, Right: IrConst }
                         || value is IrAddressOf { Place: var designated } && FixedPlace(designated, instance)
                         || value is IrLoad { Place: var source } && OutsidePlace(source, instance);
            if (!simple || bindings && Relative(assign.Target, instance) is null) return null;
            var target = assign.Target.Type is IrPointerType or IrScalarType { IsWide: false } ? Relative(assign.Target, instance) : null;
            if (target is null || !bindings && value is not IrConst)
            {
                (bindings ? record.First : record.Last).Add(statement);
                continue;
            }

            var key = IrPrinter.Place(target);
            if (!keys.Add(key)) return null;
            (bindings ? record.Bindings : record.Values).Add(new InitStore(key, target, value, statement));
        }

        return record;
    }

    private static string? InitCall(IrStmt statement, IrPlace instance) =>
        statement is IrEval { Expression: IrCall { Receiver: { } receiver, Arguments.Length: 0 } call } && receiver.Equals(instance) ? call.Function : null;

    /// <summary><paramref name="place"/> with <paramref name="instance"/> as <c>this</c>, or null when it is not a fixed part of it.</summary>
    private static IrPlace? Relative(IrPlace place, IrPlace instance)
    {
        if (place.Equals(instance)) return new IrThisPlace(instance.Type);
        return place switch
        {
            IrFieldPlace f when Relative(f.Base, instance) is { } b => f with { Base = b },
            IrElementPlace { Index: IrConst } e when Relative(e.Array, instance) is { } a => e with { Array = a },
            _ => null,
        };
    }

    /// <summary>A place whose address does not depend on what the initialization of <paramref name="instance"/> writes.</summary>
    private static bool FixedPlace(IrPlace place, IrPlace instance) => place switch
    {
        IrFieldPlace f => FixedPlace(f.Base, instance),
        IrElementPlace { Index: IrConst } e => FixedPlace(e.Array, instance),
        IrDerefPlace { Pointer: IrLoad { Place: var pointer } } => OutsidePlace(pointer, instance),
        IrThisPlace or IrRootPlace or IrGlobalPlace or IrExternPlace or IrPublicPlace => true,
        _ => false,
    };

    /// <summary>A value at a fixed place outside <paramref name="instance"/>, which its initialization does not change.</summary>
    private static bool OutsidePlace(IrPlace place, IrPlace instance) => !place.Equals(instance) && place switch
    {
        IrFieldPlace f => OutsidePlace(f.Base, instance),
        IrElementPlace { Index: IrConst } e => OutsidePlace(e.Array, instance),
        IrThisPlace or IrRootPlace or IrGlobalPlace or IrExternPlace or IrPublicPlace => true,
        _ => false,
    };
}
