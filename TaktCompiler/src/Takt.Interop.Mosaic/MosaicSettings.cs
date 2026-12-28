namespace Takt.Interop.Mosaic;

/// <summary>
/// Settings of a Mosaic project that Takt relies on (D-058), read from the section <c>[filesystem]</c> of its
/// <c>&lt;project&gt;.PLC</c> (Windows-1250 INI file written by the Mosaic GUI, dialog of the project settings):
/// <list type="bullet">
/// <item><c>genpub=1</c> – "Assembler (soubor .pub)": the published symbols for Home Assistant and web pages;</item>
/// <item><c>genpuxver=3</c>, <c>puxutf8=1</c> – "XML (soubor .pux)", "Verze PUX souboru V3", "UTF-8": typed structures,
/// direction of <c>PUBLIC_OUT</c> variables, comments; <c>genpuxver=0</c> means no <c>.pux</c>;</item>
/// <item><c>geniecexp=1</c> – "IEC 1131 (soubor .exp)": IEC declarations of the published variables;</item>
/// <item><c>autofiletransfer=1</c>, <c>sendpub=1</c>, <c>sendpux=1</c>, <c>sendexp=1</c> – "Automaticky posílat novější soubory
/// do PLC" and the three files: web pages of the PLC read them from the PLC (<c>shortedsend</c>, e.g. <c>www\var</c>).</item>
/// <item><c>shortedsend</c> – the short name the files are sent under: every part of it at most 8 characters (8.3 names of
/// the PLC file system); with a longer one Ctrl+F9 stops with an error on <c>//&lt;name&gt;.exp</c> (D-092).</item>
/// </list>
/// Takt never writes into the Mosaic project; it only warns (TK0101).
/// </summary>
public sealed class MosaicSettings
{
    private readonly Dictionary<string, string> _fileSystem;

    private MosaicSettings(string plcFile, Dictionary<string, string> fileSystem)
    {
        PlcFile = plcFile;
        _fileSystem = fileSystem;
    }

    /// <summary>The <c>.PLC</c> file the settings come from.</summary>
    public string PlcFile { get; }

    /// <summary>Value of a key of <c>[filesystem]</c> (case-insensitive), or null when the key is missing.</summary>
    public string? FileSystem(string key) => _fileSystem.TryGetValue(key, out var value) ? value : null;

    /// <summary>The single <c>*.PLC</c> file of a Mosaic project folder, the file itself, or null.</summary>
    public static string? FindPlc(string folderOrFile)
    {
        if (File.Exists(folderOrFile))
        {
            return string.Equals(Path.GetExtension(folderOrFile), ".plc", StringComparison.OrdinalIgnoreCase) ? folderOrFile : null;
        }

        if (!Directory.Exists(folderOrFile)) return null;
        var files = Directory.GetFiles(folderOrFile)
            .Where(f => string.Equals(Path.GetExtension(f), ".plc", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return files.Count == 1 ? files[0] : null;
    }

    /// <summary>Reads the <c>[filesystem]</c> section of a <c>.PLC</c> file.</summary>
    public static MosaicSettings Read(string plcFile)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var raw in File.ReadAllLines(plcFile, MlbReader.FileEncoding))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0 || !string.Equals(section, "filesystem", StringComparison.OrdinalIgnoreCase)) continue;
            values[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }

        return new MosaicSettings(plcFile, values);
    }

    /// <summary>Settings Takt needs for published variables that are off or missing (one message per group).</summary>
    public IReadOnlyList<string> Problems()
    {
        var file = Path.GetFileName(PlcFile);
        var problems = new List<string>();
        bool On(string key, string value = "1") => FileSystem(key) == value;

        if (!On("genpub"))
        {
            problems.Add($"Mosaic project {file}: 'Assembler (soubor .pub)' is off (genpub={FileSystem("genpub") ?? "missing"}); Mosaic writes no .pub and Home Assistant and web pages find no published symbols (D-058)");
        }

        if (!On("genpuxver", "3") || !On("puxutf8"))
        {
            problems.Add($"Mosaic project {file}: 'XML (soubor .pux)' version V3 with UTF-8 is recommended (genpuxver={FileSystem("genpuxver") ?? "missing"}, puxutf8={FileSystem("puxutf8") ?? "missing"}); the .pux keeps typed structures, PUBLIC_OUT directions and comments (D-058)");
        }

        if (!On("geniecexp"))
        {
            problems.Add($"Mosaic project {file}: 'IEC 1131 (soubor .exp)' is off (geniecexp={FileSystem("geniecexp") ?? "missing"}); the .exp declares the published variables in IEC form (D-058)");
        }

        var send = new[] { "autofiletransfer", "sendpub", "sendpux", "sendexp" }.Where(k => !On(k)).ToList();
        if (send.Count > 0)
        {
            problems.Add($"Mosaic project {file}: files are not sent to the PLC ({string.Join(", ", send.Select(k => $"{k}={FileSystem(k) ?? "missing"}"))}); web pages of the PLC read .pub/.pux/.exp from the PLC ('Automaticky posílat novější soubory do PLC', D-058)");
        }

        var sends = On("autofiletransfer") && (On("sendpub") || On("sendpux") || On("sendexp"));
        if (sends && ShortNameProblem() is { } shortName) problems.Add(shortName);

        return problems;
    }

    /// <summary>Most characters of one part of <c>shortedsend</c>: the PLC file system has 8.3 names.</summary>
    public const int MaxShortName = 8;

    /// <summary>
    /// <c>shortedsend</c> (quotes removed, parts split at <c>\</c> or <c>/</c>) with a part longer than <see cref="MaxShortName"/>
    /// characters. A missing or empty value is not checked: what Mosaic sends then is not verified.
    /// </summary>
    private string? ShortNameProblem()
    {
        var given = FileSystem("shortedsend")?.Trim().Trim('"');
        if (string.IsNullOrEmpty(given)) return null;
        var long_ = given.Split('\\', '/', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length > MaxShortName).ToList();
        if (long_.Count == 0) return null;
        return $"Mosaic project {Path.GetFileName(PlcFile)}: the short name for sending files to the PLC (shortedsend=\"{given}\") has a part longer than {MaxShortName} characters ('{long_[0]}'); the PLC file system has 8.3 names and Ctrl+F9 stops sending .pub/.pux/.exp with an error (D-092)";
    }
}
