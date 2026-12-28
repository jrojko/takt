using System.Text;
using System.Text.Json;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// Layout manifest (D-075): what the layout rule of <see cref="StructLayout"/> expects of the memory that Mosaic allocates, written as
/// <c>&lt;name&gt;.layout.json</c> next to the generated sources. <c>tests/Integration/layout_verify.py</c> compares it with the .map of
/// the Mosaic compile and fails on any difference, so the empirical rule is never trusted without a check.
/// Objects: every published root of the ST mirror, and the sample instance of each Takt struct whose offsets became constants.
/// </summary>
public sealed partial class XProEmitter
{
    /// <summary>Sample instance (map name) per Takt struct whose member offsets were emitted as constants.</summary>
    private readonly Dictionary<string, string> _layoutSamples = new(StringComparer.Ordinal);

    internal string? LayoutManifest()
    {
        var objects = new List<(string Name, string Kind, List<(string Name, int Byte, int? Bit)> Cells)>();

        if (_mirrorRoots is { } roots)
        {
            foreach (var root in roots.Children)
            {
                if (root.Leaf is not null && root.ArrayLength is null) continue;   // a scalar is a variable of its own: nothing to lay out
                var cells = new List<(string Name, int Byte, int? Bit)>();
                if (MirrorSize(root) is null) continue;
                MirrorCells(root, "", 0, cells);
                objects.Add((root.Name, "mirror", cells));
            }
        }

        foreach (var (structName, sample) in _layoutSamples.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var cells = new List<(string Name, string Type, int Byte, int? Bit)>();
            if (!_layout.Flatten("", new IrStructType(structName, false, true), 0, cells, (s, f) => _names.Field(s, f))) continue;
            objects.Add((sample, "struct", [.. cells.Select(c => (c.Name, c.Byte, c.Bit))]));
        }

        // D-091: the layout instance of every type of a full block: the gate compares all its members (references included) with the map
        foreach (var (structName, sample) in _layoutInstances.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var cells = new List<(string Name, string Type, int Byte, int? Bit)>();
            if (!_layout.Flatten("", new IrStructType(structName), 0, cells, (s, f) => _names.Field(s, f))) continue;
            objects.Add((sample, "instance", [.. cells.Select(c => (c.Name, c.Byte, c.Bit))]));
        }

        if (objects.Count == 0) return null;
        var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("rule", 1);
            w.WriteStartArray("objects");
            foreach (var (name, kind, cells) in objects)
            {
                w.WriteStartObject();
                w.WriteString("name", name);
                w.WriteString("kind", kind);
                w.WriteStartArray("cells");
                foreach (var (cell, byteOffset, bit) in cells)
                {
                    w.WriteStartArray();
                    w.WriteStringValue(cell);
                    w.WriteNumberValue(byteOffset);
                    if (bit is { } b) w.WriteNumberValue(b); else w.WriteNullValue();
                    w.WriteEndArray();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            if (_exportLayout is { } export) WriteExport(w, export);
            if (_exportLayout?.Commands is { } commands) WriteCommands(w, commands);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n";
    }

    /// <summary>
    /// D-089: the export root for the gate and for the outputs that need offsets (blocks 3–5): every segment with the offset of its
    /// header from the root, the offset of its data and the value both length fields hold; every property with its cell and offset from
    /// the first data byte of its segment.
    /// </summary>
    private static void WriteExport(Utf8JsonWriter w, ExportLayout export)
    {
        w.WriteStartObject("export");
        w.WriteString("root", ExportLayout.Root);
        w.WriteString("privateRoot", ExportLayout.PrivateRoot);
        w.WriteNumber("size", export.Size);
        w.WriteNumber("headerSize", ExportLayout.HeaderSize);
        w.WriteNumber("tag", ExportLayout.HeaderTag);
        w.WriteStartArray("segments");
        foreach (var s in export.Segments)
        {
            w.WriteStartObject();
            w.WriteString("name", s.Name);
            w.WriteNumber("period", s.Period);
            w.WriteNumber("offset", s.Offset);
            w.WriteNumber("dataOffset", s.DataOffset);
            w.WriteNumber("dataLength", s.DataLength);
            w.WriteNumber("length", s.LengthField);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("properties");
        foreach (var r in export.Properties)
        {
            w.WriteStartObject();
            w.WriteString("instance", r.Instance);
            w.WriteString("property", r.Property);
            w.WriteString("segment", r.Segment);
            w.WriteString("cell", r.Cell);
            w.WriteString("type", r.Type);
            w.WriteNumber("offset", r.Offset);
            if (r.Bit is { } bit) w.WriteNumber("bit", bit); else w.WriteNull("bit");
            w.WriteString("storage", r.Storage.ToString().ToLowerInvariant());
            w.WriteStartArray("targets");
            if (r.Targets.HasFlag(ExportTargets.Web)) w.WriteStringValue("web");
            if (r.Targets.HasFlag(ExportTargets.HomeAssistant)) w.WriteStringValue("ha");
            w.WriteEndArray();
            w.WriteString("strategy", r.Strategy == ExportStrategy.Full ? "full" : "split");
            if (r.Member is { } member)
            {
                // D-091: a stored field inside a full block: its member (map spelling) and offset in the instance, the element
                w.WriteString("member", member);
                w.WriteNumber("memberOffset", r.MemberOffset!.Value);
                if (r.Element is { } element) w.WriteNumber("element", element); else w.WriteNull("element");
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        if (!export.Instances.IsEmpty)
        {
            // D-091: the blocks of the full declarations: where they lie in their segment, the instance size, the layout instance
            w.WriteStartArray("instances");
            foreach (var i in export.Instances)
            {
                w.WriteStartObject();
                w.WriteString("instance", i.Instance);
                w.WriteString("segment", i.Segment);
                w.WriteString("cell", i.Cell);
                w.WriteString("type", i.Type);
                w.WriteNumber("offset", i.Offset);
                w.WriteNumber("size", i.Size);
                w.WriteNumber("elementSize", i.ElementSize);
                w.WriteNumber("count", i.Count);
                w.WriteString("layout", i.LayoutInstance);
                w.WriteStartArray("elements");
                foreach (var e in i.Elements) w.WriteStringValue(e);
                w.WriteEndArray();
                w.WriteStartArray("addresses");
                foreach (var a in i.Addresses) w.WriteNumberValue(a);
                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    /// <summary>
    /// D-090: the command channel: the mailbox root, each mailbox with the offsets of its members, the result codes and the command
    /// table (id → instance, name, kind, member, clients, parameters with IEC type and the accepted range).
    /// </summary>
    private static void WriteCommands(Utf8JsonWriter w, CommandLayout commands)
    {
        w.WriteStartObject("commands");
        w.WriteString("root", CommandMailbox.Root);
        w.WriteNumber("size", commands.Size);
        w.WriteNumber("mailboxSize", commands.MailboxSize);
        w.WriteNumber("arguments", commands.Arguments);
        w.WriteStartObject("results");
        foreach (var result in Enum.GetValues<CommandResult>()) w.WriteNumber(result.ToString().ToLowerInvariant(), (int)result);
        w.WriteEndObject();
        w.WriteStartArray("mailboxes");
        foreach (var m in commands.Mailboxes)
        {
            w.WriteStartObject();
            w.WriteString("client", m.Client);
            w.WriteNumber("offset", m.Offset);
            w.WriteStartObject("members");
            foreach (var (name, offset) in m.Members.OrderBy(p => p.Value)) w.WriteNumber(name, offset);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("table");
        foreach (var c in commands.Commands)
        {
            w.WriteStartObject();
            w.WriteNumber("id", c.Id);
            w.WriteString("instance", c.Instance);
            w.WriteString("name", c.Name);
            w.WriteString("kind", c.Kind);
            w.WriteString("member", c.Member);
            w.WriteStartArray("targets");
            if (c.Targets.HasFlag(ExportTargets.Web)) w.WriteStringValue("web");
            if (c.Targets.HasFlag(ExportTargets.HomeAssistant)) w.WriteStringValue("ha");
            w.WriteEndArray();
            w.WriteStartArray("parameters");
            foreach (var p in c.Parameters)
            {
                w.WriteStartObject();
                w.WriteString("name", p.Name);
                w.WriteString("type", p.Type);
                w.WriteString("kind", p.Kind.ToString().ToLowerInvariant());
                w.WriteNumber("min", p.Min);
                w.WriteNumber("max", p.Max);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    // --- layout of the ST mirror (the same rule over the tree of published paths) --------------------------------

    private static bool IsBoolLeaf(MirrorNode n) => n is { Leaf.Type: IrScalarType { Kind: IrScalar.Bool }, ArrayLength: null };

    private int? MirrorSize(MirrorNode n)
    {
        var element = MirrorElementSize(n);
        return element is null ? null : n.ArrayLength is { } len ? (n.Leaf is { Type: IrScalarType { Kind: IrScalar.Bool } } ? (len + 7) / 8 : element * len) : element;
    }

    private int? MirrorElementSize(MirrorNode n)
    {
        if (n.Leaf is { } leaf)
        {
            return leaf.Type switch
            {
                IrStringType { IsTracked: false } s => s.Capacity + 1,
                IrScalarType { Kind: IrScalar.Bool } => 1,   // only reached for the element of a bool array: the array size is by bits
                IrScalarType t => _layout.SizeOf(t),
                IrStructType { IsData: false } or IrArrayType { Element: IrStructType { IsData: false } } => _layout.InstanceSizeOf(leaf.Type),   // D-091
                _ => null,
            };
        }

        var position = 0;
        var bit = 8;
        foreach (var c in n.Children)
        {
            if (IsBoolLeaf(c))
            {
                if (bit == 8)
                {
                    position++;
                    bit = 0;
                }

                bit++;
                continue;
            }

            bit = 8;
            if (MirrorSize(c) is not { } size) return null;
            position += size;
        }

        return position;
    }

    private void MirrorCells(MirrorNode n, string prefix, int baseByte, List<(string Name, int Byte, int? Bit)> cells)
    {
        if (n.ArrayLength is { } len)
        {
            if (n.Leaf is { Type: IrScalarType { Kind: IrScalar.Bool } })
            {
                for (var i = 0; i < len; i++) cells.Add(($"{prefix}[{i}]", baseByte + i / 8, i % 8));
                return;
            }

            var size = MirrorElementSize(n)!.Value;
            for (var i = 0; i < len; i++) MirrorElement(n, $"{prefix}[{i}]", baseByte + i * size, cells);
            return;
        }

        MirrorElement(n, prefix, baseByte, cells);
    }

    private void MirrorElement(MirrorNode n, string prefix, int baseByte, List<(string Name, int Byte, int? Bit)> cells)
    {
        if (n.Leaf is not null)
        {
            cells.Add((prefix, baseByte, null));
            return;
        }

        var position = baseByte;
        var bit = 8;
        foreach (var c in n.Children)
        {
            var child = $"{prefix}~{c.Name}";
            if (IsBoolLeaf(c))
            {
                if (bit == 8)
                {
                    position++;
                    bit = 0;
                }

                cells.Add((child, position - 1, bit));
                bit++;
                continue;
            }

            bit = 8;
            MirrorCells(c, child, position, cells);
            position += MirrorSize(c)!.Value;
        }
    }
}
