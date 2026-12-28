using Takt.Compiler.Exports;

namespace Takt.Interop.Mosaic;

/// <summary>
/// D-106, D-107: the addresses of the commands the clients write themselves. Variables of the program are in the map; the I/O aliases
/// are only in the <c>.pub</c>, and only when they are declared <c>{PUBLIC}</c>. The dispatcher has no code for these commands, so a
/// target without a writable address, or with another type or place than the compiler expects, is a problem and the build fails.
/// </summary>
public static class DirectWrites
{
    /// <summary>The command table with register, address and bit of every direct command.</summary>
    public static IReadOnlyList<CatalogCommand> Resolve(CatalogCommands commands, MosaicMap map, IReadOnlyDictionary<string, MosaicMap.Cell> pub,
        ref int checks, List<string> problems)
    {
        const string Way = "mark the command [Checked] to send it through the dispatcher";
        var table = new List<CatalogCommand>();
        foreach (var command in commands.Table)
        {
            if (command.Direct is not { } direct)
            {
                table.Add(command);
                continue;
            }

            checks++;
            var at = new List<MosaicMap.Cell>();
            string? missing = null;
            foreach (var target in direct.Values)
            {
                var found = map.Find(target.Symbol) ?? (target.Offset is null ? null : map.Find(target.Symbol + "[0]"));
                if (found is null && pub.TryGetValue(target.Symbol.Replace('~', '.'), out var published)) found = published;
                if (found is not { } cell)
                {
                    missing = $"{target.Symbol} is neither in the map nor in the .pub of this compile: declare the I/O symbol {{PUBLIC}}, or {Way}";
                    break;
                }

                // Inside a full block the map knows only the block; the layout gate has checked its members (D-091).
                if (target.Offset is { } offset) cell = new MosaicMap.Cell(target.Type, cell.Byte + offset, target.Bit, cell.Register);
                if (cell.Type != target.Type && !(cell.Type, target.Type).Equals(("DT", "DATE_AND_TIME")) && !(cell.Type, target.Type).Equals(("TOD", "TIME_OF_DAY"))
                    || (cell.Bit is null) != (target.Type != "BOOL"))
                    problems.Add($"the direct target {target.Symbol} of {command.Device}.{command.Name} is {cell.Type} in the map, the compiler expects {target.Type}");
                at.Add(cell);
            }

            if (missing is null && at[0].Register is not ("R" or "Y")) missing = $"{direct.Values[0].Symbol} is in register {at[0].Register}, which clients cannot write: {Way}";
            if (missing is null && at[0] is { Register: "Y", Bit: null }) missing = $"{direct.Values[0].Symbol} is not a bit, and only bits of register Y can be written: {Way}";
            if (missing is not null)
            {
                problems.Add($"the command {command.Device}.{command.Name} has no address: {missing}");
                continue;
            }

            for (var i = 1; i < at.Count; i++)
            {
                if (at[i].Register != at[0].Register || at[i].Byte != at[i - 1].Byte + ExportCatalog.SizeOf(direct.Values[i - 1].Type))
                    problems.Add($"the direct targets of {command.Device}.{command.Name} are not contiguous: {direct.Values[i].Symbol} is at " +
                        $"{at[i].Register}{at[i].Byte}, after {direct.Values[i - 1].Symbol} at {at[i - 1].Register}{at[i - 1].Byte}");
            }

            table.Add(command with { Direct = direct with { Register = at[0].Register, Address = at[0].Byte, Bit = at[0].Bit } });
        }

        return table;
    }

    /// <summary>Simple values of a <c>.pub</c>: <c>NAME REGISTER STORAGE ADDRESS [.BIT] TYPE DIRECTION</c>.</summary>
    public static IReadOnlyDictionary<string, MosaicMap.Cell> ReadPub(string path)
    {
        var cells = new Dictionary<string, MosaicMap.Cell>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path, MlbReader.FileEncoding))
        {
            var fields = line.Split(';', 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 5 || !int.TryParse(fields[3], out var address)) continue;
            int? bit = fields[4] is ['.', >= '0' and <= '7'] ? fields[4][1] - '0' : null;
            if (bit is not null && fields.Length < 6) continue;
            cells[fields[0]] = new MosaicMap.Cell(fields[bit is null ? 4 : 5].ToUpperInvariant(), address, bit, fields[1]);
        }

        return cells;
    }
}
