using System.Collections.Immutable;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// O03: Takt functions and methods which nothing can run are left out of the xPRO text, together with their frames,
/// start value tables and parameter blocks. Only code is removed: globals, instance layouts, hidden state, published and
/// retain data stay, and so does the IR of <c>takt dump-ir</c> and of the dependency analysis.
/// <para>Roots: the entry points of the processes (init, hooks, program, web view methods) and every method of an
/// <c>[IecExport]</c> type, which ST callers reach through its adapter. From a root, direct calls are followed, and the
/// label of an interface entry (<see cref="IrMethodLabel"/>): an interface call or event can only run a method whose
/// label some reachable code has stored in a reference. A root which this pass missed would leave an undefined label,
/// so the Mosaic build would fail; it cannot change the behaviour silently.</para>
/// </summary>
public sealed partial class XProEmitter
{
    internal static IrModule RemoveUnreachable(IrModule module)
    {
        var functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var work = new Stack<IrFunction>();

        void Reach(string? name)
        {
            if (name is not null && functions.TryGetValue(name, out var f) && reached.Add(name)) work.Push(f);
        }

        Reach(module.RootInit);
        foreach (var process in module.Processes.Values)
            foreach (var method in process) Reach(method);
        Reach(module.Startup);
        Reach(module.CycleStart);
        Reach(module.CycleEnd);
        foreach (var name in module.CycleBefore) Reach(name);
        foreach (var name in module.CycleAfter) Reach(name);
        foreach (var name in module.CycleFinal) Reach(name);
        var exported = module.Structs.Where(s => s.IecExportName is not null).Select(s => s.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var f in module.Functions.Where(f => f.Owner is not null && exported.Contains(f.Owner))) Reach(f.Name);

        while (work.TryPop(out var function))
        {
            foreach (var statement in function.Body)
            {
                Walk(statement, expression =>
                {
                    if (expression is IrCall call) Reach(call.Function);
                    else if (expression is IrMethodLabel label) Reach(label.Function);
                }, _ => { });
            }
        }

        return reached.Count == functions.Count
            ? module
            : module with { Functions = module.Functions.Where(f => reached.Contains(f.Name)).ToImmutableArray() };
    }
}
