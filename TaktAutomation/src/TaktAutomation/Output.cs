using System.Text.Json.Nodes;

namespace TaktAutomation;

/// <summary>Command output: human text on stdout, or with --json exactly one document on stdout;
/// in JSON mode informational text goes to stderr.</summary>
internal sealed class Output(string command, bool json)
{
    public bool Json { get; } = json;
    public string Command { get; } = command;
    public JsonObject Result { get; } = new();

    public void Info(string line)
    {
        if (Json) Console.Error.WriteLine(line);
        else Console.Out.WriteLine(line);
    }

    public void Finish(int exitCode, string? errorName = null, string? errorMessage = null)
    {
        if (!Json)
        {
            if (errorMessage is not null) Console.Error.WriteLine(Tr($"Error: {errorMessage}"));
            return;
        }
        var doc = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["ok"] = exitCode == 0,
            ["command"] = Command,
            ["result"] = errorMessage is null || Result.Count > 0 ? Result : null,
            ["error"] = errorMessage is null ? null : new JsonObject { ["code"] = exitCode, ["name"] = errorName ?? "Error", ["message"] = errorMessage },
        };
        Console.Out.WriteLine(Util.ToJson(doc));
    }
}
