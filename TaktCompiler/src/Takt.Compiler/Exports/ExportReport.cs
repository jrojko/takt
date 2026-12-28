using System.Text;

namespace Takt.Compiler.Exports;

/// <summary>
/// The export report <c>&lt;name&gt;.export.txt</c> (block 5, D-092): what the export of a build costs, so that the strategy of a type
/// (<c>full</c> / <c>split</c>) and the segments can be chosen from the resulting layout instead of from the number of properties.
/// Computed from the catalog only; sizes are bytes by the layout rule of D-075. A value marked <c>~</c> estimates the strategy that
/// was not chosen.
/// </summary>
public static class ExportReport
{
    /// <summary>Web page limits of the Foxtrot web server (Teco): variables per page and bytes of variables per page.</summary>
    public const int WebVariables = 128, WebBytes = 8192;

    /// <summary>EPSNET: bytes of one read frame and frames in one UDP datagram (EpsnetLib 5.3 and 6.3, measured in TaktHA).</summary>
    public const int EpsnetFrame = 246, EpsnetFramesPerDatagram = 5;

    /// <summary>Figures of one device, used by the report and the tests.</summary>
    public sealed record DeviceCost(string Device, string Type, string Strategy, string Segments, int Transferred, int Values, int Helper,
        int References, int Materialized, int MaterializedBytes, int? Other);

    public static IReadOnlyList<DeviceCost> Costs(ExportCatalog catalog) =>
        [.. catalog.Devices.Select(d => Cost(catalog, d))];

    private static DeviceCost Cost(ExportCatalog catalog, CatalogDevice device)
    {
        var placements = catalog.PlacementsOf(device.Path).ToList();
        var block = catalog.Layout.Blocks.FirstOrDefault(b => b.Devices.Contains(device.Path));
        var stored = placements.Where(p => p.Storage == "field").ToList();
        var copied = placements.Where(p => p.Storage != "field").ToList();
        var copiedBytes = Bytes(copied);
        var segments = string.Join(",", placements.Select(p => p.Segment).Concat(block is null ? [] : [block.Segment]).Distinct());
        var type = catalog.Types.First(t => t.Type == device.Type);
        if (block is not null)
        {
            var values = Bytes(stored);
            var references = block.Addresses.Count * 4;
            var transferred = block.ElementSize + copiedBytes;
            // ~split: the value cells alone (bools of one instance share a byte)
            var other = SplitEstimate(placements);
            return new DeviceCost(device.Path, device.Type, "full", segments, transferred, values + copiedBytes,
                Math.Max(0, block.ElementSize - values - references), references, copied.Count, copiedBytes, other);
        }

        var all = Bytes(placements);
        // ~full: the stored instance, with the value of a split field instead of its pointer, plus the materialized cells
        int? full = type.InstanceSize is { } size ? size - 4 * stored.Count + Bytes(stored) + copiedBytes : null;
        return new DeviceCost(device.Path, device.Type, "split", segments, all, all, 0, 0, copied.Count, copiedBytes, full);
    }

    /// <summary>Bytes the cells occupy: bools of one byte count once.</summary>
    private static int Bytes(IReadOnlyCollection<CatalogPlacement> cells) =>
        cells.Where(c => c.Bit is not null).Select(c => (c.Segment, c.Offset)).Distinct().Count() + cells.Where(c => c.Bit is null).Sum(c => c.Size);

    /// <summary>Split layout of the same properties: every instance starts at a whole byte, consecutive bools share a byte.</summary>
    private static int SplitEstimate(IEnumerable<CatalogPlacement> properties)
    {
        var bytes = 0;
        var bits = 8;
        foreach (var r in properties)
        {
            if (r.Type == "BOOL")
            {
                if (bits == 8) { bytes++; bits = 0; }
                bits++;
                continue;
            }

            bits = 8;
            bytes += r.Size;
        }

        return bytes;
    }

    public static int Base64(int bytes) => (bytes + 2) / 3 * 4;

    public static string Write(ExportCatalog catalog)
    {
        var costs = Costs(catalog);
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append('\n');

        Line($"Takt export {catalog.Project}, revision {catalog.Revision}, target {catalog.Target}, project strategy {catalog.Strategy}");
        Line("Bytes by the layout rule (D-075). '~' = estimate of the strategy that was not chosen. Web sizes are the binary DATA");
        Line("before Base64; XML, HTTP and EPSNET framing are not counted.");
        Line();

        Line("Segments");
        var segmentRows = new List<string[]> { new[] { "segment", "period", "header", "data", "read", "devices", "properties", "Base64", "per second" } };
        foreach (var s in catalog.Segments)
        {
            var properties = catalog.Layout.Properties.Count(r => r.Segment == s.Name);
            segmentRows.Add([s.Name, s.Period == 0 ? "cycle" : $"{s.Period} ms", $"{s.HeaderSize}", $"{s.DataLength}", $"{s.Size}", $"{s.Instances}",
                $"{properties}", $"{Base64(s.Size)}", s.Period == 0 ? "every cycle" : $"{s.Size * 1000 / s.Period} B/s"]);
        }

        segmentRows.Add(["total", "", $"{catalog.Segments.Sum(s => s.HeaderSize)}", $"{catalog.Segments.Sum(s => s.DataLength)}",
            $"{catalog.Plc.Export.Size}", "", $"{catalog.Layout.Properties.Count}", $"{Base64(catalog.Plc.Export.Size)}", ""]);
        Table(sb, segmentRows, rightFrom: 2);
        var total = catalog.Plc.Export.Size;
        Line($"  web: one DATA element per segment ({catalog.Segments.Count} of {WebVariables} variables); all segments in one page " +
             $"{total} of {WebBytes} B{(total > WebBytes ? " - exceeds the limit, the templates read the segments separately" : "")}");
        var frames = (total + EpsnetFrame - 1) / EpsnetFrame;
        Line($"  EPSNET: the whole export root in {frames} read frame(s) of at most {EpsnetFrame} B, " +
             $"{(frames + EpsnetFramesPerDatagram - 1) / EpsnetFramesPerDatagram} UDP exchange(s)");
        Line("  'per second': bytes a client reads when it reads the segment once per marker period");
        Line();

        Line("Types");
        var typeRows = new List<string[]> { new[] { "type", "profile", "strategy", "from", "instances", "instance", "references", "transferred", "~other" } };
        foreach (var t in catalog.Types)
        {
            var of = costs.Where(c => c.Type == t.Type).ToList();
            var other = of.All(c => c.Other is not null) ? $"~{of.Sum(c => c.Other!.Value)}" : "-";
            typeRows.Add([t.Type, t.Profile, t.Strategy, t.StrategySource, $"{t.Instances}", t.InstanceSize?.ToString() ?? "?", $"{t.AddressBytes}",
                $"{of.Sum(c => c.Transferred)}", other]);
        }

        Table(sb, typeRows, rightFrom: 4);
        Line("  instance: stored data of one instance; references: its pointer bytes (in split the pointers to the exported cells stay");
        Line("  outside the read range, in full they are read with the block); transferred and ~other: all instances of the type");
        Line();

        Line("Devices");
        var deviceRows = new List<string[]> { new[] { "device", "type", "strategy", "segment", "transferred", "values", "helper", "references", "copies", "~other" } };
        foreach (var c in costs)
        {
            deviceRows.Add([c.Device, c.Type, c.Strategy, c.Segments, $"{c.Transferred}", $"{c.Values}", $"{c.Helper}", $"{c.References}",
                c.Materialized == 0 ? "0" : $"{c.Materialized} ({c.MaterializedBytes} B)", c.Other is { } o ? $"~{o}" : "-"]);
        }

        Table(sb, deviceRows, rightFrom: 4);
        Line("  values: bytes of the property values; helper: other fields read with a full block; copies: properties materialized at the end of the");
        Line("  cycle (computed getter, port, a field stored elsewhere) - cost in the PLC once per cycle, not saved bytes");
        Line();

        if (catalog.Commands is { } commands)
        {
            Line($"Commands: {commands.Table.Count} id(s) of this revision, " + (commands.Mailboxes.Count == 0 ? "no mailbox"
                : $"mailboxes {string.Join(", ", commands.Mailboxes.Select(m => m.Client))} of {commands.MailboxSize} B ({commands.Arguments} argument(s) each)"));
            foreach (var (client, title) in new[] { (CommandMailbox.HomeAssistant, "Home Assistant"), (CommandMailbox.Web, "web") })
            {
                var own = commands.Table.Where(c => c.Clients.Contains(client)).ToList();
                var direct = own.Count(c => c.Direct is not null);
                Line($"  {title}: {direct} written directly, {own.Count - direct} through the dispatcher");
            }

            var reasons = commands.Table.Where(c => c.DispatchReason is not null).GroupBy(c => c.DispatchReason!, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal);
            foreach (var reason in reasons) Line($"  {reason.Count(),6}  {reason.Key}");
            Line();
            var commandRows = new List<string[]> { new[] { "id", "command", "clients", "path" } };
            foreach (var c in commands.Table)
                commandRows.Add([$"{c.Id}", $"{c.Device} {c.Name}", string.Join(",", c.Clients), Path(c)]);
            Table(sb, commandRows, rightFrom: 4);
        }
        else
        {
            Line("Commands: none");
        }

        return sb.ToString();
    }

    /// <summary>D-106: the targets of a direct command, or why it needs the dispatcher.</summary>
    private static string Path(CatalogCommand command)
    {
        if (command.Direct is not { } direct) return $"dispatcher: {command.DispatchReason}";
        var values = string.Join(", ", direct.Values.Select(v => $"{v.Symbol}{(v.Offset is { } offset ? $"+{offset}" : "")} {v.Type} := " +
            (v.Parameter ?? v.Constant!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        return $"direct: {values}{(direct.Address is { } address ? $" at {direct.Register}{address}{(direct.Bit is { } bit ? $".{bit}" : "")}" : "")}";
    }

    private static void Table(StringBuilder sb, List<string[]> rows, int rightFrom)
    {
        var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => r[i].Length)).ToArray();
        foreach (var row in rows)
        {
            var cells = row.Select((cell, i) => i >= rightFrom ? cell.PadLeft(widths[i]) : cell.PadRight(widths[i]));
            sb.Append("  ").Append(string.Join("  ", cells).TrimEnd()).Append('\n');
        }
    }
}
