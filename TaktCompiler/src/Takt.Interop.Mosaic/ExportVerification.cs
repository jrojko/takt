using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Takt.Compiler.Exports;

namespace Takt.Interop.Mosaic;

/// <summary>
/// The step after the Mosaic compile (block 5, D-092), run by <c>takt mosaic-verify</c>: the layout gate of D-075 over
/// <c>&lt;name&gt;.layout.json</c> and the map, the identity of the catalog, and the addresses of this compile in the catalog, the web
/// templates and the Home Assistant slice. With any problem the step writes no resolved file (and removes those of an earlier run), so the
/// build fails and TaktAutomation refuses to deploy it.
/// <para>Checks of the identity:</para>
/// <list type="bullet">
/// <item>the catalog names the SHA-256 of the layout manifest it was written with: both come from the same <c>takt</c> run;</item>
/// <item>the map is not older than the layout manifest: the Mosaic compile happened after <c>takt</c> wrote the sources (not the
/// catalog, which this check rewrites, so that it can run again on the same build);</item>
/// <item>the listing of the compile (<c>Sysgen\&lt;PROJECT&gt;.lst</c>, when Mosaic writes one) loads the build number of the catalog into
/// <c>TaktRevision</c>; without a listing the same number is in the sources that Mosaic compiled (<c>Sysgen\*.mas</c>, D-125);</item>
/// <item>the map has <c>TaktRevision</c>, the export root and the command root of the catalog with the sizes of the catalog.</item>
/// </list>
/// The running PLC is not checked here: a client compares <c>TaktRevision</c> with the catalog and the PLC refuses a command of
/// another revision (D-090).
/// </summary>
public static class ExportVerification
{
    public sealed record Result(int Checks, IReadOnlyList<string> Problems, IReadOnlyList<string> Written, string? Note = null)
    {
        public bool Ok => Problems.Count == 0;
    }

    public static string CatalogPath(string outputDir, string name) => Path.Combine(outputDir, name + ".export.json");

    public static string LayoutPath(string outputDir, string name) => Path.Combine(outputDir, name + ".layout.json");

    public static string WebDir(string outputDir) => Path.Combine(outputDir, "www");

    /// <summary>Is there anything to verify after the Mosaic compile for this output (a catalog, or a layout manifest)?</summary>
    public static bool Needed(string outputDir, string name) =>
        File.Exists(CatalogPath(outputDir, name)) || File.Exists(LayoutPath(outputDir, name));

    /// <param name="listingPath">Listing of the compile, or null to look next to the map.</param>
    /// <param name="webCopyDir">
    /// <c>"export": { "webDirectory" }</c> of the project, or null: the web files are also copied there (e.g. <c>SendRoot\WWW</c> of the Mosaic
    /// project, from where Mosaic sends them to the PLC); a failed check removes them there too.
    /// </param>
    /// <param name="haCopyDir">
    /// <c>"export": { "haDirectory" }</c> of the project, or null (D-095): <c>entities.json</c> version 2 is also written there as
    /// <see cref="HaExport.PlcFileName"/> and, when it has version-1 entities, the <c>.pub</c> of the compile as
    /// <see cref="HaExport.PlcPubName"/>, otherwise a version-3 file gets a note for older integrations there (e.g. <c>SendRoot\TAKT</c>, which Mosaic sends to <c>//TAKT</c>); a failed check removes them.
    /// </param>
    public static Result Run(string outputDir, string name, string? mapPath, string? listingPath = null, string? webCopyDir = null,
        string? haCopyDir = null, bool requireCatalog = false, bool requireLayout = false, WebBindings webBindings = WebBindings.Compact)
    {
        var catalogPath = CatalogPath(outputDir, name);
        var layoutPath = LayoutPath(outputDir, name);
        var hasCatalog = File.Exists(catalogPath);
        var problems = new List<string>();
        if (listingPath is not null && !File.Exists(listingPath))
            problems.Add($"the explicitly requested listing was not found: {listingPath}");
        // The report is emitted only for a physical export. It also detects a manual retry after both JSON files were lost.
        if (!hasCatalog && (requireCatalog || File.Exists(Path.ChangeExtension(catalogPath, ".txt"))))
            problems.Add($"{Path.GetFileName(catalogPath)} is missing: rebuild the project before verification");
        if (!hasCatalog && !File.Exists(layoutPath) && !requireLayout && problems.Count == 0)
            return new Result(0, [], [], "nothing to verify (no layout manifest, no export catalog)");
        ExportCatalog? catalog = null;
        if (hasCatalog)
        {
            try
            {
                catalog = ExportCatalog.Parse(File.ReadAllText(catalogPath, Encoding.UTF8));
                if (catalog.IsLogicalOnly)
                {
                    if (!File.Exists(layoutPath) && !requireLayout && problems.Count == 0) return new Result(0, [], [], "logical catalog has no PLC layout");
                    catalog = null;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                problems.Add($"{Path.GetFileName(catalogPath)}: {e.Message}");
            }
        }

        if (!File.Exists(layoutPath)) problems.Add($"{Path.GetFileName(layoutPath)} is missing: the layout of this build cannot be verified");
        if (mapPath is null || !File.Exists(mapPath))
            problems.Add($"the map of the Mosaic compile was not found{(mapPath is null ? "" : $" ({mapPath})")}: the layout cannot be verified");
        if (problems.Count > 0) return Fail(outputDir, name, catalog, 0, problems, webCopyDir, haCopyDir);

        string layoutText;
        MosaicMap map;
        LayoutVerifier.Result gate;
        try
        {
            layoutText = File.ReadAllText(layoutPath, Encoding.UTF8);
            map = MosaicMap.Load(mapPath!);
            gate = LayoutVerifier.Verify(layoutText, map, requireLayout);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                                  or KeyNotFoundException or FormatException or OverflowException or ArgumentException or InvalidDataException)
        {
            problems.Add($"cannot verify {Path.GetFileName(layoutPath)} against {Path.GetFileName(mapPath)}: {e.Message}");
            return Fail(outputDir, name, catalog, 0, problems, webCopyDir, haCopyDir);
        }
        problems.AddRange(gate.Problems);
        var checks = gate.Checks;
        if (catalog is null && gate.RequiresCatalog)
            problems.Add($"{Path.GetFileName(catalogPath)} is missing or has no PLC layout: the manifest requires an export catalog, rebuild the project");
        if (catalog is null)
            return problems.Count > 0 ? Fail(outputDir, name, null, checks, problems, webCopyDir, haCopyDir) : new Result(checks, [], []);

        checks++;
        if (catalog.LayoutHash != ExportCatalog.Hash(layoutText))
            problems.Add($"{Path.GetFileName(catalogPath)} and {Path.GetFileName(layoutPath)} come from different takt builds (layout hash differs)");
        checks++;
        if (File.GetLastWriteTimeUtc(mapPath!) < File.GetLastWriteTimeUtc(layoutPath))   // the catalog itself is rewritten by this check
            problems.Add($"the map {Path.GetFileName(mapPath)} is older than the takt build: Mosaic has not compiled revision {catalog.Revision}");
        listingPath ??= Path.ChangeExtension(mapPath!, ".lst");
        string? revisionNote = null;
        if (File.Exists(listingPath))
        {
            checks++;
            uint? number;
            try { number = MosaicMap.ListingRevision(listingPath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add($"cannot read {listingPath}: {e.Message}");
                return Fail(outputDir, name, catalog, checks, problems, webCopyDir, haCopyDir);
            }
            if (number is null)
                problems.Add($"the listing {Path.GetFileName(listingPath)} loads no build number into {ExportCatalog.RevisionSymbol}");
            else if (HaCatalog.Revision(number.Value) != catalog.Revision)
                problems.Add($"the compiled program has revision {HaCatalog.Revision(number.Value)}, the catalog {catalog.Revision}");
        }
        else
        {
            try
            {
                revisionNote = VerifySources(mapPath!, File.GetLastWriteTimeUtc(layoutPath), catalog, ref checks, problems);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add($"cannot read the revision of the compiled program: {e.Message}");
            }
        }

        int? Root(CatalogSymbol? symbol)
        {
            if (symbol is null) return null;
            checks++;
            if (map.ExtentOf(symbol.Symbol) is not { } extent)
            {
                problems.Add($"{symbol.Symbol} of the catalog is not in the map");
                return null;
            }

            if (extent.Last - extent.First + 1 != symbol.Size)
                problems.Add($"{symbol.Symbol} has {extent.Last - extent.First + 1} bytes in the map, the catalog {symbol.Size}");
            return extent.First;
        }

        var exportBase = Root(catalog.Plc.Export);
        var commandBase = Root(catalog.Plc.Commands);
        checks++;
        var revision = map.Find(catalog.Plc.Revision.Symbol);
        if (revision is not { Type: "UDINT", Register: "R", Bit: null })
            problems.Add($"{catalog.Plc.Revision.Symbol} (UDINT) is not in the map");
        // D-095: entities.json for the PLC needs the .pub of this compile when it has version-1 entities
        var entities = Path.Combine(outputDir, HaExport.FileName);
        var legacy = catalog.SymbolicEntities;
        if (HaExport.Applies(catalog) && legacy is null)
            problems.Add($"{Path.GetFileName(catalogPath)} lacks symbolicEntities: rebuild the project before verification");
        byte[]? pubBytes = null;
        if (haCopyDir is not null && HaExport.Applies(catalog) && legacy is { Count: > 0 })
        {
            checks++;
            var pub = PubOf(mapPath!);
            if (pub is null)
                problems.Add($"the .pub of the compile ({Path.GetFileNameWithoutExtension(mapPath)}.pub) was not found: entities.json has version-1 entities");
            else if (File.GetLastWriteTimeUtc(pub) < File.GetLastWriteTimeUtc(layoutPath))
                problems.Add($"{Path.GetFileName(pub)} is older than the takt build: it is not the .pub of revision {catalog.Revision}");
            else
            {
                try
                {
                    // Publish the exact bytes that passed validation, even if Mosaic replaces the file afterwards.
                    pubBytes = File.ReadAllBytes(pub);
                    checks += VerifyPub(pubBytes, legacy, map, problems);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    problems.Add($"{Path.GetFileName(pub)}: {e.Message}");
                }
            }
        }

        // D-106: the I/O symbols among the direct targets are only in the .pub
        IReadOnlyList<CatalogCommand>? table = null;
        if (catalog.Commands is { } commands && commands.Table.Any(c => c.Direct is not null))
        {
            IReadOnlyDictionary<string, MosaicMap.Cell> cells = new Dictionary<string, MosaicMap.Cell>();
            try
            {
                // A .pub of an earlier compile could name other addresses.
                if (PubOf(mapPath!) is { } pub && File.GetLastWriteTimeUtc(pub) >= File.GetLastWriteTimeUtc(layoutPath))
                    cells = DirectWrites.ReadPub(pub);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add($"cannot read the .pub of the compile: {e.Message}");
            }

            table = DirectWrites.Resolve(commands, map, cells, ref checks, problems);
        }

        if (problems.Count > 0 || exportBase is null || revision is null) return Fail(outputDir, name, catalog, checks, problems, webCopyDir, haCopyDir);

        var resolved = catalog.Resolve(exportBase.Value, commandBase, revision.Value.Byte);
        var notes = new List<string>();
        if (revisionNote is not null) notes.Add(revisionNote);
        var written = new List<string>();
        if (table is not null)
        {
            resolved = resolved with { Commands = resolved.Commands! with { Table = table } };
            var report = Path.ChangeExtension(catalogPath, ".txt");
            File.WriteAllText(report, ExportReport.Write(resolved), new UTF8Encoding(false));
        }

        File.WriteAllText(catalogPath, resolved.Write(), new UTF8Encoding(false));
        written.Add(catalogPath);
        written.AddRange(WriteWeb(outputDir, resolved, webBindings));
        if (webCopyDir is not null) written.AddRange(CopyWeb(outputDir, webCopyDir));
        if (HaExport.Applies(resolved))
        {
            File.WriteAllText(entities, HaExport.Write(resolved, legacy), new UTF8Encoding(false));
            written.Add(entities);
            if (haCopyDir is not null)
                written.AddRange(CopyHa(entities, pubBytes ?? (HaExport.Version(resolved) == HaExport.DirectVersion ? HaExport.OldIntegrationNote : null), haCopyDir));
        }
        else if (haCopyDir is not null)
        {
            RemoveHa(haCopyDir);
        }

        return new Result(checks, [], written, notes.Count == 0 ? null : string.Join(Environment.NewLine + "mosaic-verify: ", notes));
    }

    /// <summary>
    /// The revision without a listing (K and L, D-125): the sources that Mosaic compiled must load the build number of the catalog. The
    /// program file is only an additional check and gives a note, because its format is not documented. Returns the note, or null.
    /// </summary>
    private static string? VerifySources(string mapPath, DateTime builtUtc, ExportCatalog catalog, ref int checks, List<string> problems)
    {
        var sysgen = Path.GetDirectoryName(Path.GetFullPath(mapPath))!;
        if (MosaicMap.SourceRevision(sysgen) is not { } revision)
            return "no listing and no compiled source (.mas) with a build number found; the program revision was not checked";
        checks++;
        if (HaCatalog.Revision(revision) != catalog.Revision)
        {
            problems.Add($"the compiled program has revision {HaCatalog.Revision(revision)}, the catalog {catalog.Revision}: " +
                "Mosaic kept an older compiled source, build the whole project in Mosaic (Build all)");
            return null;
        }

        var program = Path.Combine(sysgen, "..", Path.GetFileNameWithoutExtension(mapPath) + ".prg");
        if (!File.Exists(program) || File.GetLastWriteTimeUtc(program) < builtUtc) return null;
        checks++;
        return MosaicMap.ProgramContains(program, revision)
            ? null
            : $"revision {catalog.Revision} was not found in {Path.GetFileName(program)}; only the compiled source was checked";
    }

    // Mosaic's PUB uses dots between members; the map uses '~' and annotates array indexes with {...}.
    // Check exactly the rows used by HA. Other symbols (including vendor types) need not be decodable by Takt.
    private static int VerifyPub(byte[] bytes, JsonArray entries, MosaicMap map, List<string> problems)
    {
        var required = new HashSet<string>(StringComparer.Ordinal) { ExportCatalog.RevisionSymbol };
        foreach (var e in entries)
        {
            if (e?["symbol"]?.GetValue<string>() is { Length: > 0 } symbol) required.Add(symbol);
            else problems.Add("missing symbol in symbolicEntities");
            if (e?["command_symbol"]?.GetValue<string>() is { } command) required.Add(command);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var reader = new StreamReader(new MemoryStream(bytes), MlbReader.FileEncoding, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split(';', 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || !required.Contains(fields[0])) continue;
            var name = fields[0];
            if (!seen.Add(name)) problems.Add($"duplicate .pub symbol: {name}");
            var mapName = name.Replace('.', '~');
            if (map.FindOrFirst(mapName) is not { } cell)
            {
                problems.Add($".pub symbol {name} is missing in the map");
                continue;
            }

            var type = cell.Type;
            var storage = type switch
            {
                "BOOL" or "USINT" or "SINT" or "BYTE" or "STRING" => "B",
                "INT" or "UINT" or "WORD" => "W",
                "DINT" or "UDINT" or "DWORD" => "L",
                "REAL" => "F",
                "DATE" or "LREAL" => "D",
                _ => null,
            };
            if (type == "STRING")
            {
                // Mosaic lists a STRING[N] as N + 1 consecutive STRING cells, including the terminator.
                var size = 0;
                while (size <= 255 && map.Find($"{mapName}[{size}]") == cell with { Byte = cell.Byte + size }) size++;
                if (size < 2) problems.Add($"cannot verify STRING capacity of {name} in the map");
                type = $"STRING[{size - 1}]";
            }

            var typeIndex = cell.Bit is null ? 4 : 5;
            if (fields.Length <= typeIndex || fields.Length > typeIndex + 2 || fields[1] != cell.Register || fields[2] != storage ||
                !int.TryParse(fields[3], out var address) || address != cell.Byte ||
                (cell.Bit is { } bit && fields[4] != $".{bit}") || fields[typeIndex] != type)
                problems.Add($".pub symbol {name} disagrees with the map: expected {cell.Register} {storage} {cell.Byte}" +
                    (cell.Bit is null ? "" : $" .{cell.Bit}") + $" {type}, got {string.Join(" ", fields.Skip(1))}");
        }
        foreach (var name in required.Except(seen)) problems.Add($"the .pub has no symbol {name}");
        return required.Count;
    }

    /// <summary>Writes the web files of a resolved catalog into <c>www</c> (the generated files of an older build are removed first).</summary>
    public static IReadOnlyList<string> WriteWeb(string outputDir, ExportCatalog catalog, WebBindings webBindings = WebBindings.Compact)
    {
        RemoveWeb(outputDir);
        var files = WebExport.Files(catalog, webBindings);
        if (files.Count == 0) return [];
        var dir = WebDir(outputDir);
        Directory.CreateDirectory(dir);
        var written = new List<string>();
        foreach (var (file, content) in files)
        {
            var path = Path.Combine(dir, file);
            File.WriteAllBytes(path, content);
            written.Add(path);
        }

        return written;
    }

    /// <summary>
    /// Copies the generated web files of <c>www</c> into <paramref name="targetDir"/> (block 6: <c>"export": { "webDirectory" }</c>). Generated
    /// files of an older build there are removed first; other files of the folder (the hand-written page) stay.
    /// </summary>
    public static IReadOnlyList<string> CopyWeb(string outputDir, string targetDir)
    {
        var source = Path.GetFullPath(WebDir(outputDir));
        var target = Path.GetFullPath(targetDir);
        if (string.Equals(source.TrimEnd(Path.DirectorySeparatorChar), target.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            return [];
        RemoveGenerated(target);
        if (!Directory.Exists(source)) return [];
        var written = new List<string>();
        foreach (var file in Directory.GetFiles(source).Where(f => WebExport.IsGenerated(Path.GetFileName(f))).Order(StringComparer.Ordinal))
        {
            Directory.CreateDirectory(target);
            var path = Path.Combine(target, Path.GetFileName(file));
            File.Copy(file, path, overwrite: true);
            written.Add(path);
        }

        return written;
    }

    /// <summary>
    /// D-095: the <c>.pub</c> Mosaic wrote with the map: <c>&lt;project&gt;\&lt;NAME&gt;.pub</c> for the map <c>&lt;project&gt;\Sysgen\&lt;NAME&gt;.map</c>,
    /// or next to the map. Null when there is none.
    /// </summary>
    public static string? PubOf(string mapPath)
    {
        var name = Path.GetFileNameWithoutExtension(mapPath) + ".pub";
        var mapDir = Path.GetDirectoryName(Path.GetFullPath(mapPath));
        foreach (var dir in new[] { mapDir is null ? null : Path.GetDirectoryName(mapDir), mapDir })
        {
            if (dir is null || !Directory.Exists(dir)) continue;
            var found = Directory.GetFiles(dir).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }

        return null;
    }

    /// <summary>
    /// D-095: writes <c>entities.json</c> as <see cref="HaExport.PlcFileName"/> into <paramref name="targetDir"/> and, when given, the
    /// <c>.pub</c> as <see cref="HaExport.PlcPubName"/>; both names of an older build are removed first.
    /// </summary>
    private static IReadOnlyList<string> CopyHa(string entities, byte[]? pub, string targetDir)
    {
        RemoveHa(targetDir);
        Directory.CreateDirectory(targetDir);
        var written = new List<string>();
        var path = Path.Combine(targetDir, HaExport.PlcFileName);
        File.Copy(entities, path, overwrite: true);
        written.Add(path);
        if (pub is not null)
        {
            path = Path.Combine(targetDir, HaExport.PlcPubName);
            File.WriteAllBytes(path, pub);
            written.Add(path);
        }

        return written;
    }

    /// <summary>D-095: removes <see cref="HaExport.PlcFileName"/> and <see cref="HaExport.PlcPubName"/> from a folder.</summary>
    public static void RemoveHa(string dir)
    {
        foreach (var file in new[] { HaExport.PlcFileName, HaExport.PlcPubName })
        {
            var path = Path.Combine(dir, file);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>Removes the generated web files (only the names <see cref="WebExport"/> writes).</summary>
    public static void RemoveWeb(string outputDir) => RemoveGenerated(WebDir(outputDir));

    /// <summary>Removes the generated web files from a folder (only the names <see cref="WebExport"/> writes).</summary>
    public static void RemoveGenerated(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.GetFiles(dir).Where(f => WebExport.IsGenerated(Path.GetFileName(f)))) File.Delete(file);
    }

    /// <summary>Remove the resolved HA slice. A fresh build also retires its previous symbolic catalog.</summary>
    public static void RemoveHaSlice(string outputDir, string? rebuildingController = null)
    {
        var entities = Path.Combine(outputDir, HaExport.FileName);
        if (!File.Exists(entities)) return;
        try
        {
            var doc = JsonNode.Parse(File.ReadAllText(entities, Encoding.UTF8));
            var version = doc?["schema_version"]?.GetValue<int>();
            if (version is HaExport.SchemaVersion or HaExport.DirectVersion ||
                (version == HaCatalog.SchemaVersion && rebuildingController is not null &&
                 doc?["controller_id"]?.GetValue<string>() == rebuildingController && doc["revision"] is not null && doc["entities"] is JsonArray))
                File.Delete(entities);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            // not ours to remove
        }
    }

    /// <summary>A failed verification leaves no resolved output behind: the catalog loses its addresses, web files and the v2 slice go.</summary>
    private static Result Fail(string outputDir, string name, ExportCatalog? catalog, int checks, List<string> problems, string? webCopyDir,
        string? haCopyDir)
    {
        if (catalog is { Resolved: true })
            File.WriteAllText(CatalogPath(outputDir, name), catalog.Unresolve().Write(), new UTF8Encoding(false));
        RemoveWeb(outputDir);
        if (webCopyDir is not null) RemoveGenerated(webCopyDir);
        if (haCopyDir is not null) RemoveHa(haCopyDir);
        RemoveHaSlice(outputDir);
        return new Result(checks, problems, []);
    }
}
