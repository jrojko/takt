using System.Collections.Immutable;

namespace Takt.Compiler.Exports;

/// <summary>Where the value of an exported property is stored in its segment (D-089).</summary>
public enum ExportStorage
{
    /// <summary>The cell is the stored field of the instance itself (pointer to a member, D-034): no copy.</summary>
    Field,

    /// <summary>A computed getter (or a computed input port) evaluated into the cell at the end of the cycle.</summary>
    Getter,

    /// <summary>The value of a port copied into the cell at the end of the cycle.</summary>
    Port,

    /// <summary>
    /// The field is stored elsewhere (the [Public]/Home Assistant mirror cell of D-034, or the cell of another property in
    /// another segment) and copied into the cell at the end of the cycle.
    /// </summary>
    FieldCopy,
}

/// <summary>A segment of the export root as laid out after the layout rule of D-075.</summary>
/// <param name="Offset">Byte offset of the 8-byte header from the start of the export root.</param>
/// <param name="DataLength">Bytes of data after the header (N); both length fields of the header hold N + 4.</param>
public sealed record ExportSegmentLayout(string Name, int Period, int Offset, int DataLength)
{
    /// <summary>Offset of the first data byte from the start of the export root.</summary>
    public int DataOffset => Offset + ExportLayout.HeaderSize;

    /// <summary>Value of both length fields of the header (bytes after the first four).</summary>
    public int LengthField => DataLength + 4;

    public int Size => ExportLayout.HeaderSize + DataLength;
}

/// <summary>A readable property of an exported instance in its segment.</summary>
/// <param name="Instance">Instance path as in <c>.pub</c> (<c>House.lights[1]</c>).</param>
/// <param name="Cell">Path of the cell in the ST mirror (<c>TaktExport.fast.House.lights[1].on</c>); for a property stored inside the
/// block of a <c>full</c> instance the block (<c>TaktExport.fast.House.lights.self</c>).</param>
/// <param name="Type">IEC type of the cell (<c>BOOL</c>, <c>INT</c> …).</param>
/// <param name="Offset">Byte offset from the first data byte of the segment.</param>
/// <param name="Bit">Bit in that byte for a BOOL, else null.</param>
/// <param name="Strategy">Strategy of the instance: <see cref="ExportStrategy.Split"/> or <see cref="ExportStrategy.Full"/>.</param>
/// <param name="Member">D-091, a stored field inside a <c>full</c> block: the member as the map spells it below the instance
/// (<c>~ISON</c>), its offset in the instance <see cref="MemberOffset"/> and the element of a component array; else null.</param>
public sealed record ExportPropertyLayout(string Instance, string Property, string Segment, string Cell, string Type, int Offset, int? Bit,
    ExportStorage Storage, ExportTargets Targets)
{
    public ExportStrategy Strategy { get; init; } = ExportStrategy.Split;

    public string? Member { get; init; }

    public int? MemberOffset { get; init; }

    public int? Element { get; init; }
}

/// <summary>
/// D-091: the block of a <c>full</c> declaration in its segment – the stored data of the instance (or of every element of a
/// component array, one after another) that the client reads as it is, helper fields and references included.
/// </summary>
/// <param name="Instance">The declaration as in <c>.pub</c> (<c>House.lights</c> for an array).</param>
/// <param name="Cell">ST name of the block (<c>TaktExport.fast.House.lights.self</c>, an <c>ARRAY OF BYTE</c>).</param>
/// <param name="Type">Takt type of the instance.</param>
/// <param name="Offset">Byte offset of the block from the first data byte of the segment.</param>
/// <param name="ElementSize">Size of one instance by the layout rule; the block has <see cref="Count"/> of them.</param>
/// <param name="Elements">Instance paths of the elements in memory order.</param>
/// <param name="Addresses">Offsets inside one instance of the members that hold addresses (references, ports, [Public] fields and
/// nested full blocks): their bytes are no values for a client.</param>
/// <param name="LayoutInstance">Static instance of the type that the layout gate checks against the map (members and size).</param>
public sealed record ExportInstanceLayout(string Instance, string Segment, string Cell, string Type, int Offset, int ElementSize,
    int Count, ImmutableArray<string> Elements, ImmutableArray<int> Addresses, string LayoutInstance)
{
    public int Size => ElementSize * Count;
}

/// <summary>
/// The export root of a build (D-089): one ST global (<see cref="Root"/>) with the segments in project order, each an 8-byte header
/// followed by its data. Produced by the backend from the layout rule (D-075) and checked by <c>layout_verify.py</c> after the
/// Mosaic compile; blocks 3–5 (commands, catalog, web templates) read it instead of computing offsets again.
/// </summary>
public sealed record ExportLayout(int Size, ImmutableArray<ExportSegmentLayout> Segments, ImmutableArray<ExportPropertyLayout> Properties)
{
    /// <summary>ST global of the read range (all segments): its contiguity does not depend on the order of ST globals.</summary>
    public const string Root = "TaktExport";

    /// <summary>ST global with the cells of exported fields of instances that are not exported (outside the read range).</summary>
    public const string PrivateRoot = "TaktExportPrivate";

    public const int HeaderSize = 8;

    /// <summary>Bytes 4–5 of the header, <c>01 02</c> (little endian 0x0201), required by the web server (X18).</summary>
    public const int HeaderTag = 0x0201;

    /// <summary>Members of the header in the mirror: change marker, outer length, tag, inner length (all UINT).</summary>
    public const string MarkMember = "mark", LengthMember = "len", TagMember = "tag", InnerLengthMember = "ilen";

    public ExportSegmentLayout? Segment(string name) => Segments.FirstOrDefault(s => s.Name == name);

    /// <summary>D-091: blocks of the <c>full</c> declarations in layout order (empty when every exported instance is <c>split</c>).</summary>
    public ImmutableArray<ExportInstanceLayout> Instances { get; init; } = [];

    /// <summary>D-090: mailboxes and command table of the command channel, or null when no exported instance has a command.</summary>
    public CommandLayout? Commands { get; init; }

    /// <summary>Block 5: the size of an instance of every device type by the layout rule, for the catalog and the export report.</summary>
    public ImmutableArray<ExportTypeLayout> Types { get; init; } = [];
}

/// <summary>
/// The stored data of one instance of a device type by the layout rule of D-075 (block 5, export report): <see cref="InstanceSize"/>
/// bytes, of which <see cref="AddressBytes"/> are references (pointers to [Public]/exported cells, ports, references). Null when
/// the type has no verified layout (interface reference, tracked string, IEC block …).
/// </summary>
public sealed record ExportTypeLayout(string Type, int? InstanceSize, int AddressBytes);
