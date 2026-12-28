using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private readonly Dictionary<string, ProgramProcessMethod> _tasks = new(StringComparer.Ordinal);

    private void CheckTaskName(Identifier name)
    {
        if (name.Text == ProgramProcesses.TasksName)
            Error(TaskUse, name.Span, "'Tasks' is reserved for native program tasks");
    }

    private void AssignProgramProcesses()
    {
        if (_c.Program is not { } program) return;

        var entries = new List<ProgramProcessMethod>();
        var occupied = _c.Options.OccupiedIecProcesses;
        var free = new Queue<int>(Enumerable.Range(ProgramProcesses.FirstTask,
            ProgramProcesses.LastTask - ProgramProcesses.FirstTask + 1)
            .Where(p => ProgramProcesses.IsAvailable(_c.Options.Target, p) && !occupied.Contains(p)));
        var explicitCycle = program.Methods.Any(m => m.Declaration is { } d && HasAttribute(d.Attributes, "Cycle"));
        foreach (var method in program.Methods)
        {
            if (method.Declaration is not { } declaration) continue;
            var attributes = declaration.Attributes.Where(a => ProgramProcesses.Attributes.ContainsKey(a.Name.FullName))
                .DistinctBy(a => a.Name.FullName).ToArray();
            if (attributes.Length == 0)
            {
                if (method.Name != "Takt" || explicitCycle) continue;
                if (method.ReturnsVoid && method.Parameters.Count == 0) entries.Add(new(method, 0));
                else Error(ProgramEntry, method.Location, program.FullName);
                continue;
            }

            var task = HasAttribute(attributes, ProgramProcesses.TaskAttribute);
            if (task && attributes.Length > 1)
            {
                Error(AttributeArgumentError, attributes[0].Span, ProgramProcesses.TaskAttribute,
                    "cannot be combined with another process attribute");
                continue;
            }

            if (!method.ReturnsVoid || method.Parameters.Count > 0)
            {
                Error(AttributeTarget, attributes[0].Span, attributes[0].Name.FullName,
                    $"'{program.FullName}.{method.Name}' (requires a parameterless void method)");
                continue;
            }

            if (task)
            {
                if (!free.TryDequeue(out var process))
                {
                    Error(ProcessAssignment, method.Location,
                        $"no native task process is available for '{method.Name}' on {_c.Options.Target} (P10–P40)");
                    continue;
                }

                var entry = new ProgramProcessMethod(method, process, IsTask: true);
                _tasks.Add(method.Name, entry);
                entries.Add(entry);
                continue;
            }

            foreach (var attribute in attributes)
            {
                var process = ProgramProcesses.Attributes[attribute.Name.FullName]!.Value;
                if (!ProgramProcesses.IsAvailable(_c.Options.Target, process))
                    Error(ProcessAssignment, attribute.Span, $"P{process} is unavailable on {_c.Options.Target}");
                else if (process != 0 && occupied.Contains(process))
                    Error(ProcessAssignment, attribute.Span, $"P{process} is already occupied by IEC code");
                else
                    entries.Add(new(method, process));
            }
        }

        _c.ProcessMethods = entries;
    }

    private static bool IsTasksNamespace(Expression syntax) =>
        syntax is NameExpression { Name.Text: ProgramProcesses.TasksName };

    private Resolved ResolveTaskMember(MemberAccessExpression syntax, MemberAccessExpression? task)
    {
        if (task is null)
        {
            if (syntax.Member.Text == Compilation.EditorProbeName) _c.EditorProbeTasks = ProgramProcesses.TasksName;
            else if (_tasks.ContainsKey(syntax.Member.Text))
                Error(TaskUse, syntax.Span, "a native task cannot be used as a value or reference");
            else MissingTask(syntax);
            return new RError();
        }

        if (!_tasks.TryGetValue(task.Member.Text, out var entry))
        {
            MissingTask(task);
            return new RError();
        }
        if (syntax.Member.Text == Compilation.EditorProbeName)
        {
            _c.EditorProbeTasks = "task";
            return new RError();
        }
        if (syntax.Member.Text == "Enabled" && IsRunTimeValue())
            return new RExpr(new BoundNativeTask(syntax, entry, B.Bool, Enable: null));

        Error(TaskUse, syntax.Member.Span, syntax.Member.Text switch
        {
            "Enabled" => "'Enabled' requires a run-time expression",
            "Enable" or "Disable" => $"call '{syntax.Member.Text}()' to change the task state",
            _ => $"native task '{entry.Method.Name}' has no member '{syntax.Member.Text}'",
        });
        return new RError();
    }

    private BoundExpression BindTaskCall(CallExpression call, MemberAccessExpression operation, MemberAccessExpression task)
    {
        if (!_tasks.TryGetValue(task.Member.Text, out var entry))
            MissingTask(task);
        else if (operation.Member.Text == Compilation.EditorProbeName)
            _c.EditorProbeTasks = "task";
        else if (operation.Member.Text is not ("Enable" or "Disable"))
            Error(TaskUse, operation.Member.Span, $"'{operation.Member.Text}' is not an operation of native task '{entry.Method.Name}'");
        else if (call.Arguments.Length != 0 || !IsRunTimeValue())
            Error(TaskUse, call.Span, $"'{operation.Member.Text}()' requires a parameterless run-time call");
        else
        {
            var enable = operation.Member.Text == "Enable";
            RecordEdge(entry.Method, call, kind: enable ? "taskEnable" : "taskDisable");
            return new BoundNativeTask(call, entry, B.Void, enable);
        }
        return new BoundError(call);
    }

    private void MissingTask(MemberAccessExpression syntax) =>
        Error(TaskUse, syntax.Member.Span, $"native task '{syntax.Member.Text}' is not declared in this application");
}
