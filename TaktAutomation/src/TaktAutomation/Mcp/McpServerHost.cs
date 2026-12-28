using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TaktAutomation.Mcp;

/// <summary>
/// <c>TaktAutomation.exe mcp</c>: MCP server over stdio built on the official C# SDK. stdout carries only
/// MCP frames; diagnostics go to stderr. The server offers exactly the tools of <see cref="MosaicTools"/> – no change of the allowed
/// folders, installation, quit, process start or COM.
/// </summary>
internal sealed class McpServerHost(AppPaths paths, bool verbose)
{
    public const string Instructions = """
        The tools control Mosaic (Teco Foxtrot) with TaktBridge installed.
        Procedure: mosaic_list_instances → mosaic_project_info → (mosaic_open_project) → mosaic_build → mosaic_build_diagnostics.
        Mutations (open, build, close) are allowed only for groups below mcp.allowedRoots in %LOCALAPPDATA%\TaktAutomation\settings.json;
        otherwise PermissionDenied – only the user changes the settings. Mutations are never repeated automatically: after a Timeout error the build
        continues, get its state with mosaic_build_result and the returned buildId. Modal windows of Mosaic (InteractionRequired) must be closed by the user.
        A build through the API is a standard (incremental) compilation identical to Compile in the Mosaic window. No physical PLC is controlled.
        Simulator (only inside Mosaic): mosaic_open_project → mosaic_build → mosaic_simulator_connect → mosaic_simulator_deploy → mosaic_simulator_read.
        Always choose the restart type and the upload method (method) explicitly. An upload can take minutes; do not repeat the operation after a Timeout, mosaic_simulator_operation gives its state.
        """;

    public int Run() => RunAsync(CancellationToken.None).GetAwaiter().GetResult();

    private void Log(string line) => Console.Error.WriteLine($"[mcp {DateTime.Now:HH:mm:ss.fff}] {line}");

    public async Task<int> RunAsync(CancellationToken ct)
    {
        Log(Tr($"TaktAutomation {Known.Version} MCP server (stdio), settings {paths.SettingsFile}"));
        var options = CreateOptions(paths, Log, verbose);
        await using var transport = new StdioServerTransport(options.ServerInfo!.Name);
        await using var server = McpServer.Create(transport, options);
        await server.RunAsync(ct);
        Log(Tr("MCP server ended"));
        return 0;
    }

    /// <summary>Server options with the tools of ch. 11 (also used by the in-process tests).</summary>
    public static McpServerOptions CreateOptions(AppPaths paths, Action<string> log, bool verbose = false)
    {
        var tools = new MosaicTools(paths, new McpPolicy(paths.SettingsFile), log, verbose);
        var collection = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var m in typeof(MosaicTools).GetMethods(BindingFlags.Public | BindingFlags.Instance))
            if (m.GetCustomAttribute<McpServerToolAttribute>() is not null)
                collection.Add(McpServerTool.Create(m, tools));
        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "TaktAutomation", Version = Known.Version },
            ServerInstructions = Instructions,
            ToolCollection = collection,
        };
    }
}
