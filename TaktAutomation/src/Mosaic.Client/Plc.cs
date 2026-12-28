using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Mosaic.Client;

// Physical PLC (docs/developers/takt-automation.md). Only the targets of the user's allow-list
// (settings.json plc.allowedTargets) are ever addressed, and only after the .PLC of the open project names the same target.

/// <summary>plc.status of the Bridge: the Ethernet target of the open project's .PLC (read from disk, no COM).</summary>
public sealed record PlcStatus
{
    public PlcEthernetFile? PlcFile { get; init; }
    public PlcStatusTarget? Target { get; init; }
    /// <summary>Why the .PLC names no usable target (Czech), null when <see cref="Target"/> is set.</summary>
    public string? TargetProblem { get; init; }
}

public sealed record PlcStatusTarget
{
    public string Address { get; init; } = "";
    public int Port { get; init; }
}

public sealed record PlcEthernetFile
{
    public int? Connection { get; init; }
    public int? Mosaicplc { get; init; }
    public int? Networksel { get; init; }
    public int? Iptcp { get; init; }
    public int? Isdyn { get; init; }
    public string? Ipaddr { get; init; }
    public int? Altport { get; init; }
    public int? Udpport { get; init; }
    public int? Askrst { get; init; }
    public int? Genrst { get; init; }
    public int? Onlinechngs { get; init; }
    /// <summary>[filesystem] autofiletransfer: Mosaic sends the files of SendRoot together with the program.</summary>
    public int? Autofiletransfer { get; init; }
}

/// <summary>An EPSNET target "IPv4:port" (UDP, local network).</summary>
public sealed record PlcTarget(string Address, int Port)
{
    public const int DefaultPort = 61682;

    public override string ToString() => $"{Address}:{Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>"a.b.c.d" or "a.b.c.d:port" (port 1..65535, default 61682); strict dotted IPv4, nothing else.</summary>
    public static bool TryParse(string? text, out PlcTarget target)
    {
        target = new PlcTarget("", 0);
        if (string.IsNullOrEmpty(text) || text.Trim() != text) return false;
        var parts = text.Split(':');
        if (parts.Length > 2) return false;
        if (!IsStrictIpv4(parts[0])) return false;
        int port = DefaultPort;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535 ||
                                  parts[1].Length > 1 && parts[1][0] == '0'))
            return false;
        target = new PlcTarget(parts[0], port);
        return true;
    }

    public static PlcTarget Parse(string? text) =>
        TryParse(text, out var t) ? t : throw new FormatException(Tr($"'{text}' is not a PLC address in the form IPv4 or IPv4:port."));

    private static bool IsStrictIpv4(string s)
    {
        var octets = s.Split('.');
        if (octets.Length != 4) return false;
        foreach (var o in octets)
        {
            if (o.Length is < 1 or > 3 || o.Any(c => c is < '0' or > '9') || o.Length > 1 && o[0] == '0') return false;
            if (int.Parse(o, CultureInfo.InvariantCulture) > 255) return false;
        }
        return IPAddress.TryParse(s, out _);
    }
}

public static class PlcConstants
{
    /// <summary>Capability of a Bridge that knows plc.status and plc.deploy (Bridge 0.7.0).</summary>
    public const string DeployCapability = "plc.deploy";

    /// <summary>
    /// The CPU types whose IDENT is known and qualified, keyed by the CPU of the project (ProductName of the CPU device in
    /// IOConfigurator\CONFIG.XML) and its series (#useoption CPM in the .mak). Only CP-1001 series L (CPM = 10) answers
    /// "CP1001L" in the verified runs (2026-12-02 and 2026-12-22); anything else is refused until it is checked.
    /// </summary>
    public static readonly IReadOnlyDictionary<(string Product, int Cpm), string> QualifiedIdents = new Dictionary<(string, int), string>
    {
        [("CP-1001", 10)] = "CP1001L",
    };

    /// <summary>The largest file the verification downloads to compare its content: one EPSNET block (220 B) on CP-1001.</summary>
    public const int SingleBlockBytes = 220;
}

/// <summary>The CPU the project is written for, and the IDENT the PLC must answer.</summary>
public sealed record PlcExpectation(string Product, int Cpm, string Ident);

public static class PlcProject
{
    private static readonly Regex CpmOption = new(@"^\s*#useoption\s+CPM\s*=\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Expected IDENT of the project: the CPU device of IOConfigurator\CONFIG.XML and the one "#useoption CPM" of the .mak,
    /// mapped through <see cref="PlcConstants.QualifiedIdents"/>. Missing, repeated or unknown values are refused.
    /// </summary>
    public static PlcExpectation Expectation(string projectDir, string projectName)
    {
        var mak = Path.Combine(projectDir, projectName + ".mak");
        var config = Path.Combine(projectDir, "IOConfigurator", "CONFIG.XML");
        int cpm = ReadCpm(mak);
        string product = ReadCpuProduct(config);
        if (!PlcConstants.QualifiedIdents.TryGetValue((product, cpm), out var ident))
            throw new MosaicException(ErrorCodes.Unsupported,
                Tr($"The project CPU {product} with CPM = {cpm} is not among the qualified types (only CP-1001 of series L is known, CPM = 10). Nothing was sent."),
                "cpuNotQualified");
        return new PlcExpectation(product, cpm, ident);
    }

    public static int ReadCpm(string makPath)
    {
        string text;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(1250).GetString(File.ReadAllBytes(makPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw NotVerified(Tr($"The file {makPath} cannot be read: {e.Message}"));
        }
        var values = text.Split('\n').Select(l => CpmOption.Match(l.TrimEnd('\r'))).Where(m => m.Success)
            .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
        if (values.Count != 1)
            throw NotVerified(Tr($"{makPath} must contain exactly one '#useoption CPM = <number>' (found: {values.Count})."));
        return values[0];
    }

    public static string ReadCpuProduct(string configXml)
    {
        XDocument doc;
        try { doc = LoadConfigXml(File.ReadAllBytes(configXml)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            throw NotVerified(Tr($"The configuration {configXml} cannot be read: {e.Message}"));
        }
        var cpus = doc.Descendants().Where(e => e.Name.LocalName == "Info" &&
                                                 e.Elements().Any(x => x.Name.LocalName == "DeviceGroup" && x.Value.Trim() == "CPU"))
            .Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "ProductName")?.Value.Trim())
            .ToList();
        if (cpus.Count != 1 || string.IsNullOrEmpty(cpus[0]))
            throw NotVerified(Tr($"{configXml} must describe exactly one central unit (DeviceGroup CPU), found: {cpus.Count}."));
        return cpus[0]!;
    }

    /// <summary>
    /// IOConfigurator writes CONFIG.XML in Windows-1250 without an XML declaration, which an XML parser would read as
    /// UTF-8. A file with a BOM or a declaration is left to the parser; any other is decoded as Windows-1250.
    /// </summary>
    internal static XDocument LoadConfigXml(byte[] bytes)
    {
        var hasBom = bytes.Length >= 2 && ((bytes[0] == 0xEF && bytes.Length >= 3 && bytes[1] == 0xBB && bytes[2] == 0xBF) ||
                                           (bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF));
        var hasDeclaration = bytes.Length >= 5 && Encoding.ASCII.GetString(bytes, 0, 5) == "<?xml";
        if (hasBom || hasDeclaration)
        {
            using var stream = new MemoryStream(bytes);
            return XDocument.Load(stream);
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return XDocument.Parse(Encoding.GetEncoding(1250).GetString(bytes));
    }

    private static MosaicException NotVerified(string message) => new(ErrorCodes.PermissionDenied, message, "identNotVerified");
}

/// <summary>Reads of a physical PLC through plc.exe (IDENT, state, file list, small files). Nothing here writes.</summary>
public static class PlcProbe
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(15);

    /// <summary>IDENT of the target must equal the expected id_string exactly.</summary>
    public static string Ident(IPlcRunner plc, PlcTarget target, string expected)
    {
        var r = plc.Run(["ident"], CallTimeout);
        if (r.ExitCode != 0)
            throw new MosaicException(ErrorCodes.PermissionDenied,
                Tr($"IDENT at {target} failed (exit {r.ExitCode}{(r.TimedOut ? Tr(", timed out") : "")}): {Short(r.Stderr)} Nothing was sent."), "identNotVerified");
        var id = StringField(r.Stdout, "id_string");
        if (id != expected)
            throw new MosaicException(ErrorCodes.PermissionDenied,
                Tr($"{target} answers '{(id ?? Short(r.Stdout))}', the project expects '{expected}'. Nothing was sent."), "identMismatch");
        return id;
    }

    /// <summary>plc.exe info: "run", "halt", … ; null when it cannot be read.</summary>
    public static string? State(IPlcRunner plc)
    {
        var r = plc.Run(["info"], CallTimeout);
        return r.ExitCode == 0 ? StringField(r.Stdout, "state") : null;
    }

    /// <summary>
    /// "run" or "halt" by bit 7 of the status word (TXV 004 03.01, GETSW); null when it cannot be read. Unlike info it does not
    /// take the programming channel of the PLC, which the PLC then keeps for 5 s (measured on a CP-1001).
    /// </summary>
    public static string? Mode(IPlcRunner plc) =>
        SimulatorProbe.StatusWord(plc) is { } word ? (word & 0x80) != 0 ? "run" : "halt" : null;

    /// <summary>Names in one PLC directory ("//" or "//WWW/"), as the PLC lists them (subdirectories end with '/').</summary>
    public static List<string>? ListFiles(IPlcRunner plc, string directory)
    {
        var r = plc.Run(["list-files", directory], CallTimeout);
        if (r.ExitCode != 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(r.Stdout);
            return doc.RootElement.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Downloads one file into <paramref name="localFile"/>; false when it failed.</summary>
    public static bool Download(IPlcRunner plc, string plcFile, string localFile)
    {
        var r = plc.Run(["download-file", plcFile, "-o", localFile], CallTimeout);
        return r.ExitCode == 0 && File.Exists(localFile);
    }

    private static string? StringField(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var s) &&
                   s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static string Short(string s) => s.Length <= 300 ? s : s[..300] + "…";
}

/// <summary>One file of SendRoot as found on the PLC after a deploy.</summary>
public sealed record SendRootFile(string Path, long Size, bool Present, bool? ContentEqual);

/// <summary>
/// After a deploy: is every file of &lt;project&gt;\SendRoot in the file system of the PLC? Files of one EPSNET block are
/// also downloaded and compared byte for byte; larger ones cannot be downloaded from CP-1001 (the UDP transport of plc.exe
/// fails after the first block), so for them only their presence is known.
/// </summary>
public static class SendRootCheck
{
    public static List<SendRootFile> Verify(IPlcRunner plc, string sendRoot, string tempDir)
    {
        var result = new List<SendRootFile>();
        if (!Directory.Exists(sendRoot)) return result;
        var listings = new Dictionary<string, HashSet<string>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(sendRoot, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var rel = System.IO.Path.GetRelativePath(sendRoot, file).Replace('\\', '/');
            var slash = rel.LastIndexOf('/');
            var dir = slash < 0 ? "" : rel[..(slash + 1)];
            if (!listings.TryGetValue(dir, out var names))
            {
                // the PLC lists a directory with its path from the root: "WWW/X.JS" in //WWW/, "X.PUB" in //
                names = PlcProbe.ListFiles(plc, "//" + dir)?.ToHashSet(StringComparer.OrdinalIgnoreCase);
                listings[dir] = names;
            }
            long size = new FileInfo(file).Length;
            bool present = names is not null && (names.Contains(rel) || names.Contains(rel[(slash + 1)..]));
            bool? equal = null;
            if (present && size <= PlcConstants.SingleBlockBytes)
            {
                Directory.CreateDirectory(tempDir);
                var local = System.IO.Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
                try { equal = PlcProbe.Download(plc, "//" + rel, local) && File.ReadAllBytes(local).AsSpan().SequenceEqual(File.ReadAllBytes(file)); }
                finally { try { File.Delete(local); } catch (IOException) { } }
            }
            result.Add(new SendRootFile(rel, size, present, equal));
        }
        return result;
    }
}
