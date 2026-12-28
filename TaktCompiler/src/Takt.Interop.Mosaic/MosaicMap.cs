using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Takt.Interop.Mosaic;

/// <summary>
/// The symbol map <c>Sysgen\&lt;PROJECT&gt;.map</c> that Mosaic writes after a compile (F2: MosaicL, K and L: the GUI). Names are upper
/// case, members separated by '~', array elements as <c>NAME[i]</c>. Same reading as <c>tests/Integration/mosaic_sim.py</c>
/// (<c>parse_map</c>, <c>extents</c>), which the layout gate of D-075 used before block 5.
/// </summary>
public sealed partial class MosaicMap
{
    /// <summary>A map row: IEC type (upper case), byte in the register zone and bit of a BOOL.</summary>
    public readonly record struct Cell(string Type, int Byte, int? Bit, string Register = "R");

    private readonly Dictionary<string, Cell> _symbols;
    private readonly Dictionary<string, (int First, int Last)> _extents;

    private MosaicMap(Dictionary<string, Cell> symbols, Dictionary<string, (int, int)> extents)
    {
        _symbols = symbols;
        _extents = extents;
    }

    [GeneratedRegex(@"^\s*(?<zone>[RXY])(?<w>[LWFD]?)\s*(?<byte>\d+)(?:\.(?<bit>\d))?\s*(?::\s*\d+\s*)?(?:=|>+)\s*(?<type>\w+)\s+(?<name>[\w~\[\]{}@,\-]+)")]
    private static partial Regex Line();

    /// <summary>Header row of a variable: <c>R &lt;first byte&gt; : &lt;last byte&gt; = TYPE NAME</c>.</summary>
    [GeneratedRegex(@"^R\s+(?<first>\d+)\s*:\s*(?<last>\d+)\s*=\s*\w+\s+(?<name>[\w~]+)")]
    private static partial Regex Extent();

    [GeneratedRegex(@"^R\s+(?<byte>\d+)\s*:")]
    private static partial Regex Block();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex IndexNote();

    public static MosaicMap Load(string path) => Parse(File.ReadAllLines(path, MlbReader.FileEncoding));

    public static MosaicMap Parse(IEnumerable<string> lines)
    {
        var symbols = new Dictionary<string, Cell>(StringComparer.Ordinal);
        var extents = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var blockStart = 0;
        var nextByte = 0;
        var origins = new Dictionary<string, int>(StringComparer.Ordinal);
        string? array = null;
        var adjustment = 0;
        foreach (var line in lines)
        {
            if (Block().Match(line) is { Success: true } b)
            {
                nextByte = blockStart = int.Parse(b.Groups["byte"].Value, CultureInfo.InvariantCulture);
                origins.Clear();
                array = null;
            }
            if (Extent().Match(line) is { Success: true } e)
            {
                extents[e.Groups["name"].Value.ToUpperInvariant()] = (int.Parse(e.Groups["first"].Value, CultureInfo.InvariantCulture),
                    int.Parse(e.Groups["last"].Value, CultureInfo.InvariantCulture));
            }

            var m = Line().Match(line);
            if (!m.Success) continue;
            var raw = m.Groups["name"].Value;
            var type = m.Groups["type"].Value.ToUpperInvariant();
            var at = int.Parse(m.Groups["byte"].Value, CultureInfo.InvariantCulture);
            // In an array of records, relative bit offsets restart at each element.
            var parent = raw.LastIndexOf("}~", StringComparison.Ordinal);
            var origin = blockStart;
            if (parent >= 0)
            {
                var key = raw[..parent];
                origins.TryAdd(key, Math.Max(nextByte, at));
                origin = origins[key];
            }
            // Decide once per packed array. xPRO offsets can cross the block base,
            // or start at it after a DINT. Absolute ST arrays follow the previous member.
            if (type == "BOOL" && raw.Contains('~') && raw.EndsWith('}') && raw.LastIndexOf('[') is var index && index >= 0)
            {
                var group = raw[..index];
                if (array != group)
                {
                    array = group;
                    adjustment = at < nextByte ? origin : 0;
                }
                at += adjustment;
            }
            if (raw.Contains('~') && m.Groups["zone"].Value == "R")
            {
                var size = m.Groups["w"].Value switch { "W" => 2, "L" or "F" => 4, "D" => 8, _ => 1 };
                nextByte = Math.Max(nextByte, at + size);
            }
            symbols[IndexNote().Replace(raw, "").ToUpperInvariant()] =
                new Cell(type, at, m.Groups["bit"].Success ? int.Parse(m.Groups["bit"].Value, CultureInfo.InvariantCulture) : null, m.Groups["zone"].Value);
        }

        return new MosaicMap(symbols, extents);
    }

    /// <summary>A symbol by its map name (any case).</summary>
    public Cell? Find(string name) => _symbols.TryGetValue(name.ToUpperInvariant(), out var cell) ? cell : null;

    /// <summary>A symbol, or the first element of it (a string or an ARRAY OF BYTE may be listed by its elements).</summary>
    public Cell? FindOrFirst(string name) => Find(name) ?? Find(name + "[0]");

    /// <summary>First and last byte of a global from its header row, or null.</summary>
    public (int First, int Last)? ExtentOf(string name) => _extents.TryGetValue(name.ToUpperInvariant(), out var e) ? e : null;

    /// <summary>The map of a Mosaic project: the only <c>.map</c> in its <c>Sysgen</c> folder, or null.</summary>
    public static string? Locate(string projectDir, string? projectName)
    {
        var sysgen = Path.Combine(projectDir, "Sysgen");
        if (!Directory.Exists(sysgen)) return null;
        if (projectName is not null && Path.Combine(sysgen, projectName.ToUpperInvariant() + ".map") is var named && File.Exists(named)) return named;
        var maps = Directory.GetFiles(sysgen, "*.map");
        return maps.Length == 1 ? maps[0] : null;
    }

    [GeneratedRegex(@"LD\s+udint\s+(?<number>\d+)\s*;\s*build number", RegexOptions.IgnoreCase)]
    private static partial Regex BuildNumber();

    /// <summary>
    /// The build number (D-039) the compiled program loads into <c>TaktRevision</c>, from the listing <c>Sysgen\&lt;PROJECT&gt;.lst</c>
    /// of the same compile (MosaicL writes it; the source line of P58 carries the number). Null when the listing has none.
    /// </summary>
    public static uint? ListingRevision(string listingPath)
    {
        foreach (var line in File.ReadLines(listingPath, MlbReader.FileEncoding))
        {
            if (BuildNumber().Match(line) is { Success: true } m && uint.TryParse(m.Groups["number"].Value, CultureInfo.InvariantCulture, out var n))
                return n;
        }

        return null;
    }

    /// <summary>
    /// The build number in the sources that Mosaic compiled, <c>Sysgen\*.mas</c> (D-125), or null: the Mosaic window writes no listing, but
    /// it keeps the text of every compiled source there. The newest file with a number decides. The number in a file name changes with the
    /// list of sources, so an older file can stay from an earlier compile; and a file older than the build of Takt still belongs to the
    /// program, because an incremental compile keeps the sources that Mosaic considers unchanged.
    /// </summary>
    public static uint? SourceRevision(string sysgenDir) =>
        Directory.GetFiles(sysgenDir, "*.mas").OrderByDescending(File.GetLastWriteTimeUtc).Select(ListingRevision).FirstOrDefault(r => r is not null);

    /// <summary>
    /// Does the program file contain the build number (D-125)? The format of <c>.prg</c> is not documented; for K and L the operand of the
    /// load instruction was measured as four bytes, the highest first.
    /// </summary>
    public static bool ProgramContains(string programPath, uint revision)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, revision);
        return File.ReadAllBytes(programPath).AsSpan().IndexOf(number) >= 0;
    }
}
