using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Takt.Compiler.Exports;
using Takt.Compiler.Project;

namespace Takt.Interop.Mosaic;

/// <summary>
/// The web of a Takt project packed for the PLC (D-111): <c>TKLIVE.HTM</c>, <c>TKLIVE.JS</c>, <c>TKLIVE.GZ</c>, <c>TKSTYLE.CSS</c>, the images
/// <c>A0000001.PNG</c>… and <c>INDEX.HTM</c>. <c>takt mosaic-verify</c> writes it after every Mosaic compile next to the bindings of the same
/// revision, so the uploaded web cannot be older than the program. The browser runtime is embedded; <c>TaktWeb/runtime/build-runtime.mjs</c>
/// prepares it and the build of this project fails when it does not match its sources. <c>pack-foxtrot-l.mjs</c> of the Web Designer packs the same way.
/// </summary>
public sealed partial class WebPackage
{
    public const string Page = "TKLIVE.HTM", Script = "TKLIVE.JS", CompressedScript = "TKLIVE.GZ", Style = "TKSTYLE.CSS", Index = "INDEX.HTM";

    private readonly string web, shared;
    private readonly List<(string Name, byte[] Content)> files = [];

    private WebPackage(string web, string shared) => (this.web, this.shared) = (web, shared);

    /// <summary>The files without <see cref="Index"/>; the page that loads the others is the last one.</summary>
    public IReadOnlyList<(string Name, byte[] Content)> Files => files;

    /// <summary>Packs the web of the project, or returns null when it has no web or no <c>webDirectory</c>.</summary>
    /// <exception cref="InvalidDataException">The web cannot be packed; the message names the file.</exception>
    public static WebPackage? Create(TaktProject project) =>
        project.WebPath is { } web && project.ExportWebDirectoryPath is not null && File.Exists(Path.Combine(web, "site.json"))
            ? Create(web, project.WebSharedPath ?? Path.Combine(web, "shared"))
            : null;

    public static WebPackage Create(string web, string shared)
    {
        var package = new WebPackage(web, shared);
        package.Pack();
        return package;
    }

    /// <summary>Writes the files. An <c>INDEX.HTM</c> of another web (WebMaker) stays.</summary>
    public IReadOnlyList<string> Write(string directory)
    {
        Directory.CreateDirectory(directory);
        var written = new List<string>();
        void Add(string name, byte[] content)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllBytes(path, content);
            written.Add(path);
        }

        foreach (var (name, content) in files) Add(name, content);
        var index = Path.Combine(directory, Index);
        if (!File.Exists(index) || File.ReadAllText(index, Encoding.Latin1).Contains("url=" + Page, StringComparison.Ordinal))
            Add(Index, Resource("redirect.html"));
        return written;
    }

    private void Pack()
    {
        var site = Read("site.json");
        if (!site.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number || schema.GetDouble() != 1)
            throw Invalid("site.json", "unsupported schemaVersion of the web model");
        var pages = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var path in Items(site, "pages"))
        {
            var file = path.GetString() ?? "";
            var page = Read(file);
            if (!pages.TryAdd(Text(page, "id", file), page)) throw Invalid(file, $"duplicate page '{Text(page, "id", file)}'");
        }

        if (!pages.ContainsKey(Text(site, "defaultPage", "site.json"))) throw Invalid("site.json", "defaultPage does not exist");
        foreach (var item in Items(site, "navigation"))
            if (!pages.ContainsKey(Text(item, "page", "site.json"))) throw Invalid("site.json", $"navigation to the unknown page '{Text(item, "page", "site.json")}'");

        var widgets = Widgets(site, pages.Values);
        var assets = Assets(site);

        var json = new StringBuilder("{\"site\":");
        // The displays only serve the preview in the Designer.
        WriteObject(json, site.EnumerateObject().Where(p => p.Name is not ("displays" or "assets")).Select(p => (p.Name, (Action)(() => Write(json, p.Value))))
            .Append(("assets", () => WriteObject(json, assets.Select(a => (a.Key, (Action)(() => WriteString(json, a.File)))))))
            .OrderBy(p => Position(site, p.Item1)));
        json.Append(",\"pages\":");
        WriteEntries(json, pages);
        json.Append(",\"widgets\":");
        WriteEntries(json, widgets);
        json.Append('}');

        var script = Encoding.UTF8.GetBytes($"globalThis.TaktWebProject = {json};\n{Encoding.UTF8.GetString(Resource("runtime.js"))}");
        var version = Convert.ToHexStringLower(SHA256.HashData(script))[..12];
        // The texts of the runtime follow "language" of site.json; the page needs them before the script runs.
        var htmlName = site.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String && language.GetString() == "en" ? "page-en.html" : "page-cs.html";
        files.Add((Style, Resource("style.css")));
        files.Add((CompressedScript, WebExport.Gzip(script)));
        files.Add((Script, script));
        files.Add((Page, Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Resource(htmlName)).Replace("{{script}}", version, StringComparison.Ordinal))));
    }

    // {...site, assets}: assets keep their place in site.json, without one they come last.
    private static int Position(JsonElement site, string name) => site.EnumerateObject().TakeWhile(p => p.Name != name).Count();

    /// <summary>Widgets the pages use, directly or inside other widgets. "dum.lightRow" is <c>lightRow.json</c> in the library folder "dum".</summary>
    private SortedDictionary<string, JsonElement> Widgets(JsonElement site, IEnumerable<JsonElement> pages)
    {
        var libraries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in Items(site, "libraries"))
        {
            var path = item.GetString() ?? "";
            var name = path.StartsWith("shared:", StringComparison.Ordinal) ? path[7..] : path[(path.LastIndexOf('/') + 1)..];
            if (!libraries.TryAdd(name, path)) throw Invalid("site.json", $"duplicate widget library '{name}'");
        }

        var widgets = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var pending = new Queue<JsonElement>(pages);
        while (pending.TryDequeue(out var value))
        {
            foreach (var name in References(value))
            {
                var parts = name.Split('.');
                if (widgets.ContainsKey(name) || parts.Length != 2 || !libraries.TryGetValue(parts[0], out var library) || !WidgetName().IsMatch(parts[1])) continue;
                var definition = Read(library + "/" + parts[1] + ".json");
                widgets.Add(name, definition);
                if (definition.TryGetProperty("body", out var body)) pending.Enqueue(body);
            }
        }

        return widgets;
    }

    /// <summary>Widget names in a part of the model: instances and detail variants.</summary>
    private static IEnumerable<string> References(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().SelectMany(References);
        if (value.ValueKind != JsonValueKind.Object) return [];
        var type = value.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        IEnumerable<JsonElement> names =
            type == "widget" && value.TryGetProperty("widget", out var widget) ? [widget] :
            type == "detail" && value.TryGetProperty("variants", out var variants) && variants.ValueKind == JsonValueKind.Object
                ? variants.EnumerateObject().Select(p => p.Value) : [];
        return names.Where(n => n.ValueKind == JsonValueKind.String).Select(n => n.GetString()!)
            .Concat(value.EnumerateObject().SelectMany(p => References(p.Value)));
    }

    private List<(string Key, string File)> Assets(JsonElement site)
    {
        var assets = new List<(string Key, string File)>();
        if (!site.TryGetProperty("assets", out var declared) || declared.ValueKind != JsonValueKind.Object) return assets;
        foreach (var asset in Ordered(declared.EnumerateObject().Select(p => (p.Name, p.Value))))
        {
            var path = asset.Value.GetString() ?? "";
            var extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            if (extension == "JPEG") extension = "JPG";
            if (!Extension().IsMatch(extension)) throw Invalid("site.json", $"the file name of the image '{path}' needs an extension of 1 to 3 letters or digits");
            var name = string.Create(CultureInfo.InvariantCulture, $"A{assets.Count + 1:D7}.{extension}");
            try { files.Add((name, File.ReadAllBytes(Resolve(path)))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Invalid(path, e.Message); }
            assets.Add((asset.Name, name));
        }

        return assets;
    }

    // "shared:<namespace>/<file>" is a file of the widget library shared by projects; other paths are relative to the web.
    private string Resolve(string path)
    {
        var isShared = path.StartsWith("shared:", StringComparison.Ordinal);
        var parts = (isShared ? path[7..] : path).Split('/');
        if (parts.Any(p => p is "." or ".." || !PathPart().IsMatch(p))) throw Invalid("site.json", $"invalid path '{path}'");
        return Path.Combine([isShared ? shared : web, .. parts]);
    }

    private JsonElement Read(string path)
    {
        var file = Resolve(path);
        if (!File.Exists(file))
            throw Invalid(path, path.StartsWith("shared:", StringComparison.Ordinal)
                ? $"the file does not exist; set \"webShared\" in the .taktproj to the folder of the shared widget libraries (now {shared})"
                : "the file does not exist");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid(path, "a JSON object is expected");
            return document.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw Invalid(path, e.Message);
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"web: site.json: \"{name}\" must be a list");
        return items.EnumerateArray();
    }

    private static string Text(JsonElement value, string name, string file) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()!
            : throw Invalid(file, $"\"{name}\" must be a string");

    private static InvalidDataException Invalid(string file, string message) => new($"web: {file}: {message}");

    private static byte[] Resource(string name)
    {
        using var stream = typeof(WebPackage).Assembly.GetManifestResourceStream("WebRuntime." + name)
                           ?? throw new InvalidOperationException($"missing resource {name}");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    // The JSON is ASCII in the form of JSON.stringify, so that the same web gives the same script here and in the Web Designer.
    private static void Write(StringBuilder json, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(json, Ordered(value.EnumerateObject().Select(p => (p.Name, p.Value))).Select(p => (p.Name, (Action)(() => Write(json, p.Value)))));
                break;
            case JsonValueKind.Array:
                WriteList(json, '[', ']', value.EnumerateArray().Select(v => (Action)(() => Write(json, v))));
                break;
            case JsonValueKind.String:
                WriteString(json, value.GetString()!);
                break;
            default:
                json.Append(value.GetRawText());
                break;
        }
    }

    // JavaScript objects list whole-number keys first, in ascending order.
    private static IEnumerable<(string Name, JsonElement Value)> Ordered(IEnumerable<(string Name, JsonElement Value)> properties) =>
        properties.OrderBy(p => uint.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n != uint.MaxValue &&
                                n.ToString(CultureInfo.InvariantCulture) == p.Name ? n : long.MaxValue);

    private static void WriteEntries(StringBuilder json, IEnumerable<KeyValuePair<string, JsonElement>> entries) =>
        WriteList(json, '[', ']', entries.Select(e => (Action)(() =>
        {
            json.Append('[');
            WriteString(json, e.Key);
            json.Append(',');
            Write(json, e.Value);
            json.Append(']');
        })));

    private static void WriteObject(StringBuilder json, IEnumerable<(string Name, Action Value)> properties) =>
        WriteList(json, '{', '}', properties.Select(p => (Action)(() =>
        {
            WriteString(json, p.Name);
            json.Append(':');
            p.Value();
        })));

    private static void WriteList(StringBuilder json, char open, char close, IEnumerable<Action> items)
    {
        json.Append(open);
        var first = true;
        foreach (var item in items)
        {
            if (!first) json.Append(',');
            first = false;
            item();
        }

        json.Append(close);
    }

    private static void WriteString(StringBuilder json, string text)
    {
        json.Append('"');
        foreach (var c in text)
        {
            _ = c switch
            {
                '"' => json.Append("\\\""),
                '\\' => json.Append("\\\\"),
                '\b' => json.Append("\\b"),
                '\f' => json.Append("\\f"),
                '\n' => json.Append("\\n"),
                '\r' => json.Append("\\r"),
                '\t' => json.Append("\\t"),
                < ' ' or > '~' => json.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}"),
                _ => json.Append(c),
            };
        }

        json.Append('"');
    }

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]*\z")]
    private static partial Regex WidgetName();

    [GeneratedRegex(@"^[A-Z0-9]{1,3}\z")]
    private static partial Regex Extension();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+\z")]
    private static partial Regex PathPart();
}
