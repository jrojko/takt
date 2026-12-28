using System.Text;
using System.Text.Json;
using Takt.Compiler;

namespace Takt.Cli;

/// <summary>O13: machine-readable optimization report of one build (<c>takt build --optimization-report FILE</c>).</summary>
internal static class OptimizationReportFile
{
    public const int SchemaVersion = 1;

    public static void Write(string path, string program, TargetPlatform target, OptimizationReport report)
    {
        var document = new
        {
            schemaVersion = SchemaVersion,
            program,
            target = target.ToString(),
            enabled = report.EnabledPasses,
            rules = report.Rules.Select(rule => new { pass = rule.Pass, rule = rule.Rule, description = rule.Description, count = rule.Count }),
            instructions = report.InstructionsBeforePeephole is { } before
                ? new { beforePeephole = before, afterPeephole = report.InstructionsAfterPeephole ?? before }
                : null,
        };
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }) + "\n",
            new UTF8Encoding(false));
    }
}
