using System.Collections.Immutable;
using Takt.Compiler.IR;
using Takt.Syntax.Text;

namespace Takt.Backend.XPro;

/// <summary>
/// D-063: an omitted default is not written by the caller. Between calls the static parameter block holds the resting
/// value of every parameter which some call omits: it is set before the first call and, because an online change need
/// not run P 58, again at the start of every cycle; the called method puts it back after each call. A library (D-057)
/// has no cycle of its own, so its callers keep writing every parameter.
/// </summary>
public sealed partial class XProEmitter
{
    /// <summary>Block → parameter index → resting value, for the parameters which some call does not write.</summary>
    private readonly SortedDictionary<string, SortedDictionary<int, IrConst>> _resting = new(StringComparer.Ordinal);

    private string? _restingRoutine;

    private void CollectRestingDefaults()
    {
        if (!_m.Processes.ContainsKey(0)) return;
        foreach (var statement in _m.Functions.SelectMany(f => f.Body))
        {
            Walk(statement, expression =>
            {
                if (expression is IrCall c) Add(BlockName(_functions[c.Function]), c.Arguments, c.AtRest);
                else if (expression is IrInterfaceCall ic) Add(ic.Method, ic.Arguments, ic.AtRest);
            }, _ => { });
        }

        void Add(string block, ImmutableArray<IrExpr> arguments, ImmutableArray<int> atRest)
        {
            foreach (var i in atRest)
            {
                if (!_resting.TryGetValue(block, out var values)) _resting[block] = values = [];
                values[i] = (IrConst)arguments[i];
            }
        }

        if (_resting.Count > 0) _restingRoutine = _names.OffsetCell("TaktParameterDefaults");
    }

    /// <summary>Is the routine with the resting values part of the POU <paramref name="pou"/> of a type?</summary>
    private bool HoldsRestingDefaults(IrStruct type) => _restingRoutine is not null && type.Name == _m.Root;

    /// <summary>Name of the parameter block which the calls of <paramref name="f"/> write.</summary>
    private static string BlockName(IrFunction f) => f.Kind == IrFunctionKind.Function ? f.Name : Block(f);

    /// <summary>Indexes of the arguments which a call writes into the parameter block.</summary>
    private IReadOnlyList<int> Written(int count, ImmutableArray<int> atRest) =>
        Enumerable.Range(0, count).Where(i => !_m.Processes.ContainsKey(0) || !atRest.Contains(i)).ToList();

    private static bool IsParameterCopy(IrStmt statement, string block) =>
        statement is IrAssign { Value: IrLoad { Place: IrParamPlace p } } && p.Function == block;

    private void RestoreDefaults(string block)
    {
        if (!_resting.TryGetValue(block, out var values)) return;
        foreach (var (index, value) in values)
        {
            var parameter = _interfaceMethods.TryGetValue(block, out var method)
                ? method.Parameters[index]
                : _functions[block].Parameters[index];
            var operand = $"{_names.ParamBlockInstance(block)}~{_names.Param(block, parameter.Name)}";
            CheckDepth(Depth(value));
            WriteArgument(value, operand, parameter.Type);
        }
    }

    /// <summary>
    /// One routine with the resting values of all blocks, called from P 58 and from P 0. It lives in the POU of the program:
    /// MosaicL limits the number of POU definitions, and a POU of its own would need a structure as well.
    /// </summary>
    private void EmitRestingDefaults()
    {
        if (_restingRoutine is null) return;
        _fn = new IrFunction("<defaults>", IrFunctionKind.Init, null, IrTypes.Void, [], [], [], SourceSpan.None);
        Line("; ---- resting values of the parameter blocks (D-063): callers do not write omitted arguments");
        Line("P     61");
        Line($"{_restingRoutine}_L0:");
        foreach (var block in _resting.Keys) RestoreDefaults(block);
        Line("RET");
        Line("E     61");
        Line();
    }

    private void CallRestingDefaults(string comment)
    {
        if (_restingRoutine is not null) Ins("CAL", $"{_restingRoutine}_L0", comment);
    }
}
