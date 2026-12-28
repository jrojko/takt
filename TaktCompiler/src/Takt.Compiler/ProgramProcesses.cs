using Takt.Compiler.Symbols;

namespace Takt.Compiler;

public sealed record ProgramProcessMethod(MethodSymbol Method, int Process, bool IsTask = false)
{
    public string ActivationBit => FormattableString.Invariant($"%S{24 + (Process - 1) / 8}.{(Process - 1) % 8}");
}

public static class ProgramProcesses
{
    public const string TasksName = "Tasks";
    public const string TaskAttribute = "Task";
    public const int FirstTask = 10;
    public const int LastTask = 40;

    public static IReadOnlyDictionary<string, int?> Attributes { get; } =
        new Dictionary<string, int?>(StringComparer.Ordinal)
        {
            ["Cycle"] = 0,
            ["Phase1"] = 1,
            ["Phase2"] = 2,
            ["Phase3"] = 3,
            ["Phase4"] = 4,
            ["Every400ms"] = 5,
            ["Every3200ms"] = 6,
            ["Every25600ms"] = 7,
            ["Every204800ms"] = 8,
            ["Every1638400ms"] = 9,
            [TaskAttribute] = null,
            ["WarmRestart"] = 62,
            ["ColdRestart"] = 63,
            ["EndCycle"] = 64,
        };

    public static bool IsAvailable(TargetPlatform target, int process) => target switch
    {
        TargetPlatform.K or TargetPlatform.L or TargetPlatform.F2 => process is >= 0 and <= LastTask or >= 62 and <= 64,
        _ => false,
    };
}
