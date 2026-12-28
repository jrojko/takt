using System.Collections.Immutable;

namespace Takt.Compiler.Exports;

/// <summary>A segment of the shared export (D-089): a contiguous block with its own 8-byte header and change marker.</summary>
/// <param name="Name">Name used by <c>Segment = "…"</c> on types, properties and instances (<c>[a-z][a-z0-9_]*</c>).</param>
/// <param name="Period">Milliseconds between two increments of the change marker; 0 = every cycle.</param>
public sealed record ExportSegmentOptions(string Name, int Period);

/// <summary>
/// The <c>"export"</c> section of <c>.taktproj</c> (D-089): the default storage strategy of device types and the segments of the
/// export root, in the order they are laid out. The first segment is the default of properties without <c>Segment</c>.
/// </summary>
public sealed record ExportOptions(ExportStrategy Strategy, ImmutableArray<ExportSegmentOptions> Segments)
{
    /// <summary>Default marker period (ms) of a segment that does not give one.</summary>
    public const int DefaultPeriod = 100;

    public int WebMailboxes { get; init; } = 2;

    /// <summary>Longest accepted marker period (ms): one hour.</summary>
    public const int MaxPeriod = 3_600_000;

    /// <summary>Strategy <c>full</c>, segments <c>fast</c> (100 ms) and <c>slow</c> (1000 ms).</summary>
    public static readonly ExportOptions Default = new(ExportStrategy.Full,
        [new ExportSegmentOptions("fast", DefaultPeriod), new ExportSegmentOptions("slow", 1000)]);

    public ExportSegmentOptions? Segment(string name) => Segments.FirstOrDefault(s => s.Name == name);

    /// <summary>Segment names: lowercase letters, digits and '_', starting with a letter (as property names).</summary>
    public static bool IsSegmentName(string name) =>
        name.Length > 0 && name[0] is >= 'a' and <= 'z' && name.All(ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
}
