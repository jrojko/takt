using System.Text.Json;

namespace Takt.Interop.Mosaic;

/// <summary>
/// The layout gate of D-075 after the Mosaic compile, in the compiler itself (block 5, D-092): compares <c>&lt;name&gt;.layout.json</c>
/// with the map of the compile. Same checks as <c>tests/Integration/layout_verify.py</c>, which stays as an independent check of the
/// integration tests:
/// <list type="bullet">
/// <item>objects (mirror roots, sample instances of structs with constant offsets, layout instances of full blocks): every cell at its byte and bit;</item>
/// <item>export (D-089, D-091): one contiguous root of the expected size, segment headers directly before their data, segments without a gap,
/// lengths = data + 4, blocks and properties at their offsets, layout instances of the size the block assumes;</item>
/// <item>commands (D-090): one contiguous root, mailboxes one after another, <c>seq</c> last, every member at its offset.</item>
/// </list>
/// Any problem means the program must not be loaded: constant offsets, the web templates and Home Assistant would use other bytes.
/// </summary>
public static class LayoutVerifier
{
    public sealed record Result(int Checks, IReadOnlyList<string> Problems, bool RequiresCatalog)
    {
        public bool Ok => Problems.Count == 0;
    }

    public static Result Verify(string layoutJson, MosaicMap map, bool required = false)
    {
        using var doc = JsonDocument.Parse(layoutJson);
        var root = doc.RootElement;
        var problems = new List<string>();
        var checks = 0;
        if (root.TryGetProperty("rule", out var rule)
                ? rule.ValueKind != JsonValueKind.Number || !rule.TryGetInt32(out var version) || version != 1
                : required)
            return new Result(0, ["missing or unsupported layout rule (expected 1)"], false);
        if (root.TryGetProperty("objects", out var objects))
            checks += VerifyObjects(objects, map, problems);
        if (root.TryGetProperty("export", out var export) && export.ValueKind == JsonValueKind.Object)
            checks += VerifyExport(export, map, problems);
        if (root.TryGetProperty("commands", out var commands) && commands.ValueKind == JsonValueKind.Object)
            checks += VerifyCommands(commands, map, problems);
        if (required && checks == 0) problems.Add("required layout has no verifiable cells");
        return new Result(checks, problems, export.ValueKind == JsonValueKind.Object || commands.ValueKind == JsonValueKind.Object);
    }

    private static int VerifyObjects(JsonElement objects, MosaicMap map, List<string> problems)
    {
        var checks = 0;
        foreach (var obj in objects.EnumerateArray())
        {
            var name = obj.GetProperty("name").GetString()!.ToUpperInvariant();
            var kind = obj.GetProperty("kind").GetString();
            var cells = obj.GetProperty("cells").EnumerateArray().Select(c => (Name: c[0].GetString()!, Byte: c[1].GetInt32(), Bit: Bit(c[2]))).ToList();
            if (cells.Count == 0) continue;
            MosaicMap.Cell? Find((string Name, int Byte, int? Bit) cell) => map.FindOrFirst(name + cell.Name);
            if (Find(cells[0]) is not { } first)
            {
                problems.Add($"{kind} {name}: {(cells[0].Name.Length == 0 ? "(root)" : cells[0].Name)} is not in the map");
                continue;
            }

            var extent = map.ExtentOf(name);
            if (kind == "struct" && extent is null)
            {
                problems.Add($"struct {name}: missing map extent");
                continue;
            }

            var origin = kind == "struct" ? extent!.Value.First : first.Byte - cells[0].Byte;
            foreach (var cell in cells)
            {
                checks++;
                if (Find(cell) is not { } found)
                {
                    problems.Add($"{kind} {name}{cell.Name}: not in the map");
                    continue;
                }

                if (kind == "struct" && (found.Register != "R" || found.Byte < origin || found.Byte > extent!.Value.Last))
                    problems.Add($"struct {name}{cell.Name}: outside map extent");
                if (found.Byte - origin != cell.Byte || found.Bit != cell.Bit)
                    problems.Add($"{kind} {name}{cell.Name}: expected byte {cell.Byte} bit {Text(cell.Bit)}, the map has byte {found.Byte - origin} bit {Text(found.Bit)}");
            }
        }

        return checks;
    }

    private static int VerifyExport(JsonElement export, MosaicMap map, List<string> problems)
    {
        var checks = 0;
        var root = export.GetProperty("root").GetString()!.ToUpperInvariant();
        var header = export.GetProperty("headerSize").GetInt32();
        var size = export.GetProperty("size").GetInt32();
        var segments = export.GetProperty("segments").EnumerateArray().Select(s => new
        {
            Name = s.GetProperty("name").GetString()!,
            Offset = s.GetProperty("offset").GetInt32(),
            DataOffset = s.GetProperty("dataOffset").GetInt32(),
            DataLength = s.GetProperty("dataLength").GetInt32(),
            Length = s.GetProperty("length").GetInt32(),
        }).ToList();

        // the manifest itself: segments one after another, lengths = data + 4, the root ends with the last segment
        var position = 0;
        foreach (var s in segments)
        {
            checks++;
            if (s.Offset != position) problems.Add($"export {s.Name}: header at {s.Offset}, expected {position} (segments must follow each other)");
            if (s.DataOffset != s.Offset + header) problems.Add($"export {s.Name}: data at {s.DataOffset}, not directly after the header at {s.Offset}");
            if (s.Length != s.DataLength + 4) problems.Add($"export {s.Name}: length {s.Length} is not data {s.DataLength} + 4");
            position = s.DataOffset + s.DataLength;
        }

        if (position != size) problems.Add($"export: the segments end at {position}, the root has {size} bytes");
        if (segments.Count == 0 || map.Find($"{root}~{segments[0].Name}~MARK") is not { } first)
        {
            problems.Add($"export: {root} is not in the map");
            return checks;
        }

        var origin = first.Byte - segments[0].Offset;
        checks++;
        if (map.ExtentOf(root) is not { } extent)
            problems.Add($"export: the map has no extent of {root}");
        else if (extent.First != origin || extent.Last - extent.First + 1 != size)
            problems.Add($"export: {root} occupies bytes {extent.First}..{extent.Last}, expected {origin}..{origin + size - 1} (one contiguous block)");

        foreach (var s in segments)
        {
            foreach (var (member, offset) in new[] { ("MARK", 0), ("LEN", 2), ("TAG", 4), ("ILEN", 6) })
            {
                checks++;
                if (map.Find($"{root}~{s.Name}~{member}") is not { } found)
                    problems.Add($"export {s.Name}: header member {member.ToLowerInvariant()} is not in the map");
                else if (found.Byte - origin != s.Offset + offset)
                    problems.Add($"export {s.Name}: {member.ToLowerInvariant()} at byte {found.Byte - origin}, expected {s.Offset + offset}");
            }
        }

        var bySegment = segments.ToDictionary(s => s.Name);
        static string MapName(string cell) => cell.Replace('.', '~').ToUpperInvariant();

        var blocks = new Dictionary<string, (string Instance, string Type, int Offset, int ElementSize, string Layout)>(StringComparer.Ordinal);
        if (export.TryGetProperty("instances", out var instances))
        {
            foreach (var i in instances.EnumerateArray())
            {
                checks++;
                var instance = i.GetProperty("instance").GetString()!;
                var cell = i.GetProperty("cell").GetString()!;
                var segment = bySegment[i.GetProperty("segment").GetString()!];
                var offset = i.GetProperty("offset").GetInt32();
                var blockSize = i.GetProperty("size").GetInt32();
                var elementSize = i.GetProperty("elementSize").GetInt32();
                var count = i.GetProperty("count").GetInt32();
                var layout = i.GetProperty("layout").GetString()!;
                var type = i.GetProperty("type").GetString()!;
                blocks[cell] = (instance, type, offset, elementSize, layout);
                if (blockSize != elementSize * count || i.GetProperty("elements").GetArrayLength() != count)
                    problems.Add($"export instance {instance}: size {blockSize} is not {count} x {elementSize} or the elements do not match");
                if (offset < 0 || offset + blockSize > segment.DataLength)
                    problems.Add($"export instance {instance}: bytes {offset}..{offset + blockSize - 1} are outside the {segment.DataLength} data bytes of '{segment.Name}'");
                if (map.FindOrFirst(MapName(cell)) is not { } found)
                    problems.Add($"export instance {instance}: block {cell} is not in the map");
                else if (found.Byte - origin - segment.DataOffset != offset)
                    problems.Add($"export instance {instance}: block at data byte {found.Byte - origin - segment.DataOffset}, expected {offset}");
                checks++;
                if (map.ExtentOf(layout) is not { } layoutExtent)
                    problems.Add($"export instance {instance}: the map has no extent of the layout instance {layout}");
                else if (layoutExtent.Last - layoutExtent.First + 1 != elementSize)
                    problems.Add($"export instance {instance}: the type {type} has {layoutExtent.Last - layoutExtent.First + 1} bytes in the map, the block assumes {elementSize}");
            }
        }

        foreach (var r in export.GetProperty("properties").EnumerateArray())
        {
            checks++;
            var label = $"{r.GetProperty("instance").GetString()}.{r.GetProperty("property").GetString()}";
            var segment = bySegment[r.GetProperty("segment").GetString()!];
            var cell = r.GetProperty("cell").GetString()!;
            var offset = r.GetProperty("offset").GetInt32();
            var bit = Bit(r.GetProperty("bit"));
            var type = r.GetProperty("type").GetString()!;
            var text = Takt.Compiler.Symbols.StringTypeSymbol.FromIec(type);
            MosaicMap.Cell? FindProperty(string name)
            {
                if (text is null) return map.Find(name);
                var start = map.Find(name + "[0]");
                for (var i = 0; start is { } first && i <= text.Capacity; i++)
                    if (map.Find($"{name}[{i}]") is not { Type: "STRING", Bit: null } part || part.Byte != first.Byte + i)
                        return null;
                return start;
            }
            if (r.TryGetProperty("member", out var memberValue) && memberValue.ValueKind == JsonValueKind.String)
            {
                // D-091: a stored field inside a full block: member offset from the layout instance, position from the block
                if (!blocks.TryGetValue(cell, out var block))
                {
                    problems.Add($"export property {label}: no block {cell}");
                    continue;
                }

                var member = memberValue.GetString()!;
                var memberOffset = r.GetProperty("memberOffset").GetInt32();
                var element = r.TryGetProperty("element", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
                if (map.ExtentOf(block.Layout) is not { } layout || FindProperty(block.Layout + member) is not { } found)
                {
                    problems.Add($"export property {label}: member {block.Layout}{member} is not in the map");
                    continue;
                }

                if (found.Byte - layout.First != memberOffset || found.Bit != bit)
                    problems.Add($"export property {label}: member at byte {found.Byte - layout.First} bit {Text(found.Bit)} of {block.Type}, expected {memberOffset} bit {Text(bit)}");
                var expected = block.Offset + element * block.ElementSize + memberOffset;
                if (offset != expected) problems.Add($"export property {label}: data byte {offset}, the block gives {expected}");
                continue;
            }

            if (FindProperty(MapName(cell)) is not { } cellFound)
            {
                problems.Add($"export property {label}: {MapName(cell)} is not in the map");
                continue;
            }

            var at = cellFound.Byte - origin - segment.DataOffset;
            if (at != offset || cellFound.Bit != bit)
                problems.Add($"export property {label}: expected data byte {offset} bit {Text(bit)}, the map has {at} bit {Text(cellFound.Bit)}");
            else if (at < 0 || at > segment.DataLength - (text is null ? 1 : text.Capacity + 1))
                problems.Add($"export property {label}: byte {at} is outside the {segment.DataLength} data bytes of '{segment.Name}'");
        }

        return checks;
    }

    private static int VerifyCommands(JsonElement commands, MosaicMap map, List<string> problems)
    {
        var checks = 0;
        var root = commands.GetProperty("root").GetString()!.ToUpperInvariant();
        var size = commands.GetProperty("size").GetInt32();
        var mailboxSize = commands.GetProperty("mailboxSize").GetInt32();
        var boxes = commands.GetProperty("mailboxes").EnumerateArray().ToList();
        if (boxes.Count == 0 && size == 0) return 0;   // D-107: the clients write every command themselves
        if (boxes.Count == 0 || map.Find($"{root}~{boxes[0].GetProperty("client").GetString()}~ACK") is not { } first)
        {
            problems.Add($"commands: {root} is not in the map");
            return 1;
        }

        var origin = first.Byte - boxes[0].GetProperty("offset").GetInt32();
        checks++;
        if (map.ExtentOf(root) is not { } extent)
            problems.Add($"commands: the map has no extent of {root}");
        else if (extent.First != origin || extent.Last - extent.First + 1 != size)
            problems.Add($"commands: {root} occupies bytes {extent.First}..{extent.Last}, expected {origin}..{origin + size - 1}");

        for (var i = 0; i < boxes.Count; i++)
        {
            checks++;
            var client = boxes[i].GetProperty("client").GetString()!;
            var offset = boxes[i].GetProperty("offset").GetInt32();
            if (offset != i * mailboxSize) problems.Add($"commands {client}: mailbox at {offset}, expected {i * mailboxSize}");
            var members = boxes[i].GetProperty("members").EnumerateObject().ToList();
            if (members.Count == 0 || members[^1].Name != "seq") problems.Add($"commands {client}: seq is not the last member (the client writes it last)");
            foreach (var member in members)
            {
                checks++;
                if (map.Find($"{root}~{client}~{member.Name}") is not { } found)
                    problems.Add($"commands {client}: member {member.Name} is not in the map");
                else if (found.Byte - origin != offset + member.Value.GetInt32())
                    problems.Add($"commands {client}: {member.Name} at byte {found.Byte - origin}, expected {offset + member.Value.GetInt32()}");
            }
        }

        return checks;
    }

    private static int? Bit(JsonElement value) => value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    private static string Text(int? bit) => bit?.ToString() ?? "None";
}
