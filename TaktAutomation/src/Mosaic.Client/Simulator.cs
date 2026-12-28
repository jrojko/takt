using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mosaic.Client;

// Simulator of the K series inside Mosaic. Everything here talks to 127.0.0.1 only: no physical PLC is
// ever addressed by V1.

/// <summary>SimulatorStatus.</summary>
public sealed record SimulatorStatus
{
    public string Communication { get; init; } = "unknown";
    public int? ConnectionStatus { get; init; }
    public bool? Run { get; init; }
    public string? StatusAt { get; init; }
    public SimulatorPlcFile? PlcFile { get; init; }
    public List<int> PortOwners { get; init; } = [];
    public bool SimulatorVerified { get; init; }
    public SimulatorLastDeploy? LastDeploy { get; init; }
    public int BuildsSinceDeploy { get; init; }
}

public sealed record SimulatorPlcFile
{
    public int? Connection { get; init; }
    public int? Mosaicplc { get; init; }
    public int? Askrst { get; init; }
    public int? Genrst { get; init; }
    /// <summary>Project setting "Enable 'Online changes'" (0/1); null when missing or when the Bridge is older.</summary>
    public int? Onlinechngs { get; init; }

    /// <summary>12.3.2 point 1: only connection=3 with mosaicplc=1 is the simulator.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSimulator => Connection == 3 && Mosaicplc == 1;
}

public sealed record SimulatorLastDeploy
{
    public string BuildId { get; init; } = "";
    public string OperationId { get; init; } = "";
    public string Restart { get; init; } = "";
    public string CompletedAt { get; init; } = "";
}

/// <summary>Artifact parameter of simulator.deploy: size and FILETIME mtime of the program, as in BuildFacts.</summary>
public sealed record SimulatorArtifact(string Path, long Size, string Mtime);

public static class SimulatorConstants
{
    public const int Port = 61682;
    /// <summary>The only address V1 ever uses for the simulator (it listens on all interfaces).</summary>
    public const string Target = "127.0.0.1:61682";
    /// <summary>IDENT id_string of the K simulator (three spaces).</summary>
    public const string Ident = "Sim   K";
    /// <summary>plc.exe getsw: program running / halted with a program / empty simulator (X-4).</summary>
    public const int SwRun = 160, SwHalt = 96, SwEmpty = 0;
    public static readonly string[] RestartTypes = ["cold", "warm", "none"];
    /// <summary>simulator.deploy: how to get the program into the PLC, and what to do when an online change is not possible.</summary>
    public static readonly string[] DeployMethods = ["standard", "online"];
    public static readonly string[] IfOnlineUnavailable = ["fail", "standard"];
    /// <summary>Capability of a Bridge that knows these parameters; an older one would silently ignore them.</summary>
    public const string DeployMethodCapability = "simulator.deployMethod";
    /// <summary>simulator.deploy: answer to Mosaic's "program names verification" (the PLC runs a program of another name):
    /// fail = nothing is sent (default), replace = the program of the other name is replaced (X-6).</summary>
    public static readonly string[] IfProgramNameDiffers = ["fail", "replace"];
    /// <summary>Capability of a Bridge that knows ifProgramNameDiffers; an older one would leave the dialog to a person.</summary>
    public const string ProgramNameCheckCapability = "simulator.programNameCheck";
}

/// <summary>Result of one plc.exe call.</summary>
public sealed record PlcCall(int ExitCode, string Stdout, string Stderr, long Ms, bool TimedOut = false)
{
    /// <summary>Windows error 10054 (connection reset): nothing listens on the port - communication is off.</summary>
    public bool ConnectionReset => Stderr.Contains("10054", StringComparison.Ordinal);
}

/// <summary>Runs Mosaic's own plc.exe (plc-cli) against one fixed target. Replaceable in tests.</summary>
public interface IPlcRunner
{
    PlcCall Run(IReadOnlyList<string> command, TimeSpan timeout);
}

/// <summary>
/// plc.exe of the Mosaic installation with a target fixed at construction: the simulator 127.0.0.1:61682, or a physical PLC
/// that the caller has already checked against the allow-list (plc.allowedTargets) and the .PLC of the project.
/// </summary>
public sealed class PlcExe(string mosaicExePath, PlcTarget? physical = null) : IPlcRunner
{
    public string ExePath { get; } = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(mosaicExePath)!, "plc.exe");

    /// <summary>The fixed part of the command line for the simulator; the target is not configurable.</summary>
    public static IReadOnlyList<string> Arguments(IReadOnlyList<string> command) =>
        ["--json", "local", "--timeout", "2", SimulatorConstants.Target, .. command];

    /// <summary>The same for a physical PLC (3 s per attempt; UDP, the transport CP-1xxx handles).</summary>
    public static IReadOnlyList<string> Arguments(PlcTarget target, IReadOnlyList<string> command) =>
        ["--json", "local", "--timeout", "3", target.ToString(), .. command];

    public PlcCall Run(IReadOnlyList<string> command, TimeSpan timeout)
    {
        if (!File.Exists(ExePath)) throw new MosaicException(ErrorCodes.PermissionDenied, Tr($"plc.exe not found: {ExePath}"), physical is null ? "simulatorNotVerified" : "identNotVerified");
        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = System.IO.Path.GetDirectoryName(ExePath)!,
        };
        foreach (var a in physical is null ? Arguments(command) : Arguments(physical, command)) psi.ArgumentList.Add(a);
        // plc.exe would take PLC logins and TecoRoute accounts from the environment: none of them is needed or wanted here
        foreach (var key in psi.Environment.Keys.Where(k => k.StartsWith("PLC_", StringComparison.OrdinalIgnoreCase)).ToList())
            psi.Environment.Remove(key);
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new MosaicException(ErrorCodes.PermissionDenied, Tr($"{ExePath} cannot be started."), physical is null ? "simulatorNotVerified" : "identNotVerified");
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new PlcCall(-1, "", "timeout", sw.ElapsedMilliseconds, TimedOut: true);
        }
        Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(2));
        return new PlcCall(p.ExitCode, stdout.IsCompletedSuccessfully ? stdout.Result.Trim() : "",
            stderr.IsCompletedSuccessfully ? stderr.Result.Trim() : "", sw.ElapsedMilliseconds);
    }
}

/// <summary>Checks and reads of the simulator performed by .NET.</summary>
public static class SimulatorProbe
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private static MosaicException Denied(string reason, string message) => new(ErrorCodes.PermissionDenied, message, reason);

    public static MosaicException Off(string detail) => Denied("simulatorOff",
        Tr($"Communication with the simulator is off ({detail}): turn it on (simulator connect, or in Mosaic PLC → Communication On)."));

    /// <summary>IDENT must answer exactly "Sim   K". 10054 = communication off; anything else = not verified.</summary>
    public static string Ident(IPlcRunner plc)
    {
        var r = plc.Run(["ident"], CallTimeout);
        if (r.ExitCode != 0)
        {
            if (r.ConnectionReset) throw Off(Tr("IDENT: connection refused, error 10054"));
            throw Denied("simulatorNotVerified", Tr($"IDENT at {SimulatorConstants.Target} failed (exit {r.ExitCode}{(r.TimedOut ? Tr(", timed out") : "")}): {Short(r.Stderr)}"));
        }
        string? id = null;
        try
        {
            using var doc = JsonDocument.Parse(r.Stdout);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("id_string", out var s) && s.ValueKind == JsonValueKind.String)
                id = s.GetString();
        }
        catch (JsonException) { }
        if (id != SimulatorConstants.Ident)
            throw Denied("simulatorNotVerified", Tr($"{SimulatorConstants.Target} is not answered by the K simulator (IDENT id_string '{(id ?? Short(r.Stdout))}')."));
        return id;
    }

    /// <summary>getsw: the status word of the simulator; null when it cannot be read.</summary>
    public static int? StatusWord(IPlcRunner plc)
    {
        var r = plc.Run(["getsw"], CallTimeout);
        return r.ExitCode == 0 && int.TryParse(r.Stdout, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    // GETSW SW_H bit 1 is reserved (TXV 004 03.01, GETSW). Sim K may set it while in RUN.
    public static bool MatchesStatusWord(int? value, int expected) =>
        value is int word && (word & ~0x02) == expected;

    /// <summary>readn R offset size: JSON array of hex bytes.</summary>
    public static byte[] ReadRegisters(IPlcRunner plc, int offset, int size)
    {
        var r = plc.Run(["readn", "R", offset.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture)], CallTimeout);
        if (r.ExitCode != 0)
        {
            if (r.ConnectionReset) throw Off(Tr("reading: error 10054"));
            throw new MosaicException(ErrorCodes.InternalError, Tr($"Reading R{offset} ({size} B) failed (exit {r.ExitCode}): {Short(r.Stderr)}"));
        }
        try
        {
            using var doc = JsonDocument.Parse(r.Stdout);
            var bytes = doc.RootElement.EnumerateArray()
                .Select(x => byte.Parse(x.GetString()!, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            if (bytes.Length != size) throw new FormatException(Tr($"{bytes.Length} bytes instead of {size}"));
            return bytes;
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentNullException or OverflowException)
        {
            throw new MosaicException(ErrorCodes.InternalError, Tr($"Unexpected output of plc.exe readn: {Short(r.Stdout)} ({e.Message})"));
        }
    }

    /// <summary>12.3.2 point 2 as seen by .NET: every owner of UDP 61682 must be the Mosaic instance (for simulator.read).</summary>
    public static void RequirePortOwner(IReadOnlyCollection<int> owners, int mosaicPid)
    {
        if (owners.Count == 0) throw Off(Tr("UDP port 61682 has no owner"));
        if (owners.Any(o => o != mosaicPid))
            throw Denied("simulatorNotVerified", Tr($"UDP port 61682 is also held by another process (PID {string.Join(", ", owners)}; Mosaic PID {mosaicPid})."));
    }

    private static string Short(string s) => s.Length <= 300 ? s : s[..300] + "…";
}

/// <summary>Owners of a local UDP port on IPv4 and IPv6 (GetExtendedUdpTable).</summary>
public static class UdpPorts
{
    private const int AF_INET = 2, AF_INET6 = 23, UDP_TABLE_OWNER_PID = 1;

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    public static List<int> Owners(int port)
    {
        var pids = new SortedSet<int>();
        foreach (var (family, rowSize, portOffset, pidOffset) in new[] { (AF_INET, 12, 4, 8), (AF_INET6, 28, 20, 24) })
        {
            int size = 16 * 1024;
            for (int attempt = 0; ; attempt++)
            {
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    uint rc = GetExtendedUdpTable(buf, ref size, false, family, UDP_TABLE_OWNER_PID, 0);
                    if (rc == 122 && attempt < 5) { size += 4096; continue; }   // ERROR_INSUFFICIENT_BUFFER
                    if (rc != 0) throw new MosaicException(ErrorCodes.PermissionDenied, Tr($"The owners of UDP port {port} cannot be determined (error {rc})."), "simulatorNotVerified");
                    int n = Marshal.ReadInt32(buf);
                    for (int i = 0; i < n; i++)
                    {
                        var row = buf + 4 + i * rowSize;
                        int raw = Marshal.ReadInt32(row, portOffset);
                        if ((((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)) == port) pids.Add(Marshal.ReadInt32(row, pidOffset));
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        return [.. pids];
    }
}

/// <summary>One symbol of &lt;project&gt;\Sysgen\&lt;project&gt;.map.</summary>
public sealed record MapSymbol(string Name, string Type, int Offset, int? End, int? Bit, bool Ambiguous = false);

/// <summary>
/// Symbol file of a build (cp1250). Lines look like "RL 64 : 67 = UDINT GPLAIN", "RL108 &gt; UDINT C1~CYCLES" or
/// "RL72 &gt;&gt; UDINT C1~ND~DEPTH" (members of instances); names are upper case and compared without regard to case.
/// </summary>
public static class SymbolMap
{
    private static readonly System.Text.RegularExpressions.Regex Line = new(
        @"^\s*R[A-Z]?\s*(?<off>\d+)(?:\.(?<bit>\d+))?\s*(?::\s*(?<end>\d+)(?:\.\d+)?)?\s*(?:=|>+)\s*(?<rest>[^;]+)",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Types of V1 and their sizes in registers (little-endian, whole registers).</summary>
    public static readonly IReadOnlyDictionary<string, int> SupportedTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["SINT"] = 1, ["USINT"] = 1, ["INT"] = 2, ["UINT"] = 2, ["DINT"] = 4, ["UDINT"] = 4, ["REAL"] = 4, ["LREAL"] = 8,
    };

    public static Dictionary<string, MapSymbol> Parse(string text)
    {
        var map = new Dictionary<string, MapSymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var m = Line.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var tokens = m.Groups["rest"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            // an array is "INT TARR [3]{0..2}" (its elements "INT TARR[0]{0}"): V1 refuses both as arrays
            bool dimension = tokens.Length >= 3 && tokens[^1].StartsWith('[');
            if (dimension) tokens = tokens[..^1];
            if (tokens.Length < 2) continue;
            var name = tokens[^1];
            var type = string.Join(' ', tokens[..^1]);
            if (dimension) type += " ARRAY";
            else if (name.Contains('[')) type += " ARRAY ELEMENT";
            if (!int.TryParse(m.Groups["off"].Value, out var off)) continue;
            int? end = m.Groups["end"].Success && int.TryParse(m.Groups["end"].Value, out var e) ? e : null;
            int? bit = m.Groups["bit"].Success && int.TryParse(m.Groups["bit"].Value, out var b) ? b : null;
            var s = new MapSymbol(name, type, off, end, bit);
            map[name] = map.TryGetValue(name, out var existing) && (existing.Offset != off || existing.Type != type || existing.Bit != bit)
                ? s with { Ambiguous = true } : s;
        }
        return map;
    }

    public static Dictionary<string, MapSymbol> Parse(byte[] bytes) => Parse(CodePage(bytes));

    private static string CodePage(byte[] bytes)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1250).GetString(bytes);
    }

    /// <summary>The symbol with its size, or NotFound / Unsupported (bit variables, arrays and other types).</summary>
    public static (MapSymbol Symbol, int Size) Resolve(IReadOnlyDictionary<string, MapSymbol> map, string name)
    {
        if (!map.TryGetValue(name, out var s))
            throw new MosaicException(ErrorCodes.NotFound, Tr($"The variable '{name}' is not in the symbols of the loaded build."));
        if (s.Ambiguous) throw new MosaicException(ErrorCodes.Unsupported, Tr($"The variable '{name}' is ambiguous in the symbols."));
        if (s.Bit is not null) throw new MosaicException(ErrorCodes.Unsupported, Tr($"The variable '{name}' is a bit ({s.Type}); V1 does not read bits."));
        if (!SupportedTypes.TryGetValue(s.Type, out var size))
            throw new MosaicException(ErrorCodes.Unsupported, Tr($"V1 does not read the type '{s.Type}' of the variable '{name}' (only SINT, USINT, INT, UINT, DINT, UDINT, REAL, LREAL)."));
        if (s.End is { } end && end - s.Offset + 1 != size)
            throw new MosaicException(ErrorCodes.Unsupported, Tr($"The variable '{name}' ({s.Type}) takes {end - s.Offset + 1} registers, expected {size} (an array?)."));
        return (s, size);
    }

    /// <summary>Little-endian value of a supported type as JSON (non-finite REAL/LREAL as a string).</summary>
    public static JsonNode Decode(string type, byte[] b)
    {
        var le = (byte[])b.Clone();
        if (!BitConverter.IsLittleEndian) Array.Reverse(le);
        return type.ToUpperInvariant() switch
        {
            "SINT" => JsonValue.Create((sbyte)le[0]),
            "USINT" => JsonValue.Create(le[0]),
            "INT" => JsonValue.Create(BitConverter.ToInt16(le)),
            "UINT" => JsonValue.Create(BitConverter.ToUInt16(le)),
            "DINT" => JsonValue.Create(BitConverter.ToInt32(le)),
            "UDINT" => JsonValue.Create(BitConverter.ToUInt32(le)),
            "REAL" => Finite(BitConverter.ToSingle(le)) ?? JsonValue.Create(BitConverter.ToSingle(le).ToString(CultureInfo.InvariantCulture))!,
            "LREAL" => Finite(BitConverter.ToDouble(le)) ?? JsonValue.Create(BitConverter.ToDouble(le).ToString(CultureInfo.InvariantCulture))!,
            _ => throw new MosaicException(ErrorCodes.Unsupported, Tr($"V1 does not read the type {type}.")),
        };
    }

    private static JsonNode? Finite(float v) => float.IsFinite(v) ? JsonValue.Create(v) : null;
    private static JsonNode? Finite(double v) => double.IsFinite(v) ? JsonValue.Create(v) : null;
}
