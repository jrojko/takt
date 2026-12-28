using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Mosaic.Client;

/// <summary>JSON conventions of the protocol: camelCase, nulls written.</summary>
public static class MosaicJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static readonly JsonSerializerOptions Indented = new(Options) { WriteIndented = true };

    public static T Deserialize<T>(JsonElement e) => e.Deserialize<T>(Options) ?? throw new JsonException($"{typeof(T).Name}: null");

    public static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, Options);
}

/// <summary>InstanceInfo.</summary>
public sealed record InstanceInfo
{
    public string InstanceId { get; init; } = "";
    public int Pid { get; init; }
    public string ProcessStartTime { get; init; } = "";
    public int SessionId { get; init; }
    public string MosaicPath { get; init; } = "";
    public string MosaicVersion { get; init; } = "";
    public string MosaicSha256 { get; init; } = "";
    public bool Qualified { get; init; }
    public string BridgeVersion { get; init; } = "";
    public int ProtocolVersion { get; init; }
    public int CodePage { get; init; }
    public List<string> Capabilities { get; init; } = [];
}

/// <summary>ProjectInfo.</summary>
public sealed record ProjectInfo
{
    public string GroupPath { get; init; } = "";
    public string GroupDir { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string ProjectDir { get; init; } = "";
    public string ProjectFile { get; init; } = "";
    public int ProjectEpoch { get; init; }
    public bool Conflict { get; init; }
}

public sealed record Interaction
{
    public string WindowClass { get; init; } = "";
    public string Caption { get; init; } = "";
    /// <summary>Texts of the dialog's windowed children in reading order (Bridge 0.6.1+; empty from older Bridges). VCL labels have no window and are missing.</summary>
    public IReadOnlyList<DialogText> Texts { get; init; } = [];

    /// <summary>One line for messages: class 'caption': text | text.</summary>
    public string Describe() =>
        $"{WindowClass} '{Caption}'" + (Texts.Count == 0 ? "" : ": " + string.Join(" | ", Texts.Select(t => t.Text.ReplaceLineEndings(" "))));
}

public sealed record DialogText
{
    public string WindowClass { get; init; } = "";
    public string Text { get; init; } = "";
}

/// <summary>Result of instance.status.</summary>
public sealed record InstanceStatus
{
    public string State { get; init; } = "";
    public bool Modal { get; init; }
    public Interaction? Interaction { get; init; }
    public ProjectInfo? Project { get; init; }
    public string? ActiveOperationId { get; init; }
    public string? ActiveBuildId { get; init; }
    /// <summary>IO configuration mode of the process: "ioConfigurator", "selectPlc", null when unknown (Bridge 0.6.3,
    /// qualified Mosaic only). A project of the other mode cannot be opened through the Bridge.</summary>
    public string? IoConfigMode { get; init; }
}

public sealed record ErrorInfo
{
    public int Code { get; init; }
    public string Name { get; init; } = "";
    public string Message { get; init; } = "";
    public string? Reason { get; init; }
    /// <summary>OnlineChangeUnavailable (1011): why the online change is not possible.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Reasons { get; init; }
}

/// <summary>Operation.</summary>
public sealed record OperationInfo
{
    public string OperationId { get; init; } = "";
    public string Kind { get; init; } = "";
    public string State { get; init; } = "";
    public string? Result { get; init; }
    public ErrorInfo? Error { get; init; }
    public string? BuildId { get; init; }
    public string AcceptedAt { get; init; } = "";
    public string? StartedAt { get; init; }
    public string? CompletedAt { get; init; }
    public Interaction? Interaction { get; init; }
    /// <summary>Operation.simulator of simulator.* operations (12.3.5), as the Bridge reports it; null for other kinds.</summary>
    public JsonElement? Simulator { get; init; }

    [JsonIgnore] public bool Completed => State == "completed";
}

public sealed record MutationAccepted
{
    public string OperationId { get; init; } = "";
    public string? BuildId { get; init; }
}

// ------------------------------------------------------------------------------------------------
// BuildFacts, produced by the Bridge
// ------------------------------------------------------------------------------------------------

public sealed record BuildFacts
{
    public string BuildId { get; init; } = "";
    public string Origin { get; init; } = "gui";
    public string? Mode { get; init; }
    public string? OperationId { get; init; }
    public string StartedAt { get; init; } = "";
    public string? EndedAt { get; init; }
    public string Phase { get; init; } = "gate";
    public FactsProject Project { get; init; } = new();
    public FactsGate Gate { get; init; } = new();
    public FactsCallbacks Callbacks { get; init; } = new();
    public FactsCompile? Compile { get; init; }
    public FactsArtifact Artifact { get; init; } = new();
    /// <summary>GetProgramCompiledOK read in OnEndCompiling of an allowed GUI build, otherwise null (6.1, X-2).</summary>
    public bool? ProgramCompiledOk { get; init; }
    /// <summary>Program code size in bytes from the result of the compile window "Překlad" (Bridge 0.6.6), otherwise null.</summary>
    public long? CodeBytes { get; init; }
    /// <summary>State of &lt;project&gt;.pch around an allowed GUI build, otherwise null (6.1, Z-59).</summary>
    public FactsPch? Pch { get; init; }
    public FactsCompilerMessages CompilerMessages { get; init; } = new();
    public FactsPostBuild PostBuild { get; init; } = new();

    public static BuildFacts Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return MosaicJson.Deserialize<BuildFacts>(doc.RootElement);
    }
}

public sealed record FactsProject
{
    public string GroupPath { get; init; } = "";
    public string GroupDir { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string ProjectDir { get; init; } = "";
    public int EpochAtStart { get; init; }
    public int EpochAtEnd { get; init; }
}

public sealed record FactsGate
{
    public bool Ran { get; init; }
    public string Decision { get; init; } = "allow";
    public string Reason { get; init; } = "ok";
    public int? HostExitCode { get; init; }
    public long DurationMs { get; init; }
    public JsonElement? Result { get; init; }
}

public sealed record FactsCallbacks
{
    public bool Start { get; init; }
    public bool Link { get; init; }
    public bool End { get; init; }
}

public sealed record FactsCompile
{
    public string Hresult { get; init; } = "0x00000000";
    public int Warnings { get; init; }
    public int Errors { get; init; }

    [JsonIgnore]
    public uint HresultValue => uint.TryParse(Hresult.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Hresult[2..] : Hresult,
        System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : 0xFFFFFFFF;
}

public sealed record FileStateFacts
{
    public bool Exists { get; init; }
    public long Size { get; init; }
    public string Mtime { get; init; } = "0";
    public bool? WriterFree { get; init; }

    [JsonIgnore] public ulong MtimeValue => ulong.TryParse(Mtime, out var v) ? v : 0;
}

public sealed record FactsArtifact
{
    public string Path { get; init; } = "";
    public FileStateFacts? Before { get; init; }
    public FileStateFacts? After { get; init; }
    public int Attempts { get; init; }
}

public sealed record FactsPch
{
    public string Path { get; init; } = "";
    public FileStateFacts? Before { get; init; }
    public FileStateFacts? After { get; init; }
}

public sealed record FactsCompilerMessages
{
    public bool Available { get; init; }
    public string Raw { get; init; } = "";
    public bool Truncated { get; init; }
}

public sealed record FactsPostBuild
{
    public bool Ran { get; init; }
    public int? HostExitCode { get; init; }
    public JsonElement? Result { get; init; }
    public string? Error { get; init; }
}
