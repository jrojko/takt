using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Takt.Compiler.Exports;

/// <summary>Item of a web view group: a symbol of the program or the Mosaic project plus pass-through UI data (D-041).</summary>
/// <param name="Field">commands: name of the item's own state field.</param>
/// <param name="State">commands: symbol whose value the state field shows.</param>
public sealed record WebItemSpec(string Symbol, string? Field, string? State, JsonElement? Ui);

/// <param name="Kind">bits | lights | commands | field.</param>
public sealed record WebGroupSpec(string Name, string Kind, int? CommandBase, string? CommandMember, string? Symbol, JsonElement? Ui,
    IReadOnlyList<WebItemSpec> Items);

/// <summary>
/// Description of one web page (<c>*.webview.json</c>, D-041): published state structure <see cref="Name"/>, command channel
/// <see cref="Command"/>, groups of items referring to symbols. UI data is not interpreted, only passed to <c>&lt;name&gt;.web.json</c>.
/// </summary>
public sealed record WebViewSpec(string File, string Name, string Command, JsonElement? Ui, IReadOnlyList<WebGroupSpec> Groups)
{
    public static readonly string[] Kinds = ["bits", "lights", "commands", "field"];

    public static WebViewSpec Load(string path)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(System.IO.File.ReadAllText(path, Encoding.UTF8),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path}: {ex.Message}");
        }

        var root = doc.RootElement.Clone();
        string Text(JsonElement e, string key, string where) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0
                ? v.GetString()!
                : throw new InvalidDataException($"{path}: {where} needs \"{key}\" (string)");
        string? Optional(JsonElement e, string key) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        JsonElement? Ui(JsonElement e) => e.TryGetProperty("ui", out var v) ? v.Clone() : null;

        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{path}: the root must be an object");
        var groups = new List<WebGroupSpec>();
        if (!root.TryGetProperty("groups", out var gs) || gs.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{path}: \"groups\" (array) is missing");
        }

        var gi = 0;
        foreach (var g in gs.EnumerateArray())
        {
            var where = $"groups[{gi++}]";
            var kind = Text(g, "kind", where);
            if (!Kinds.Contains(kind)) throw new InvalidDataException($"{path}: {where}: unknown kind '{kind}' (bits, lights, commands, field)");
            int? commandBase = null;
            if (g.TryGetProperty("commandBase", out var cb) && cb.ValueKind != JsonValueKind.Null)
            {
                if (cb.ValueKind != JsonValueKind.Number || !cb.TryGetInt32(out var number))
                    throw new InvalidDataException($"{path}: {where}: commandBase must be a 32-bit integer");
                commandBase = number;
            }
            var items = new List<WebItemSpec>();
            if (g.TryGetProperty("items", out var its) && its.ValueKind == JsonValueKind.Array)
            {
                var ii = 0;
                foreach (var it in its.EnumerateArray())
                {
                    items.Add(new WebItemSpec(Text(it, "symbol", $"{where}.items[{ii++}]"), Optional(it, "field"), Optional(it, "state"), Ui(it)));
                }
            }

            groups.Add(new WebGroupSpec(Text(g, "name", where), kind, commandBase, Optional(g, "commandMember"), Optional(g, "symbol"), Ui(g), items));
        }

        return new WebViewSpec(path, Text(root, "name", "the root"), Text(root, "command", "the root"), Ui(root), groups);
    }
}

/// <summary>Published field of a web view structure: <c>&lt;view&gt;.&lt;name&gt;</c>, IEC type.</summary>
public sealed record WebField(string Name, string Type);

/// <summary>Where an item ended up: field, bit, command codes (all derived from the order of the description).</summary>
public sealed record WebItemLayout(string Group, string Kind, string Symbol, string? Field, int? Bit, int? CommandOn, int? CommandOff,
    int? CommandFirst, JsonElement? Ui);

public sealed record WebViewLayout(WebViewSpec Spec, IReadOnlyList<WebField> Fields, IReadOnlyList<WebItemLayout> Items)
{
    /// <summary><c>&lt;name&gt;.web.json</c> for the page (UTF-8, LF, deterministic). No addresses: the page maps fields through .pub.</summary>
    public string Write(string revision)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions
               {
                   Indented = true,
                   NewLine = "\n",
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            w.WriteStartObject();
            w.WriteNumber("schema_version", 1);
            w.WriteString("revision", revision);
            w.WriteString("revision_symbol", "TaktRevision");
            w.WriteString("name", Spec.Name);
            w.WriteString("command", Spec.Command);
            if (Spec.Ui is { } ui)
            {
                w.WritePropertyName("ui");
                ui.WriteTo(w);
            }

            w.WriteStartArray("fields");
            foreach (var f in Fields)
            {
                w.WriteStartObject();
                w.WriteString("symbol", $"{Spec.Name}.{f.Name}");
                w.WriteString("type", f.Type);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("groups");
            foreach (var g in Spec.Groups)
            {
                w.WriteStartObject();
                w.WriteString("name", g.Name);
                w.WriteString("kind", g.Kind);
                if (g.CommandBase is { } cb) w.WriteNumber("command_base", cb);
                if (g.Ui is { } gui)
                {
                    w.WritePropertyName("ui");
                    gui.WriteTo(w);
                }

                w.WriteStartArray("items");
                foreach (var it in Items.Where(i => i.Group == g.Name))
                {
                    w.WriteStartObject();
                    w.WriteString("symbol", it.Symbol);
                    if (it.Field is { } field) w.WriteString("field", $"{Spec.Name}.{field}");
                    if (it.Bit is { } bit) w.WriteNumber("bit", bit);
                    if (it.CommandOn is { } on) w.WriteNumber("command_on", on);
                    if (it.CommandOff is { } off) w.WriteNumber("command_off", off);
                    if (it.CommandFirst is { } first) w.WriteNumber("command_first", first);
                    if (it.Ui is { } iui)
                    {
                        w.WritePropertyName("ui");
                        iui.WriteTo(w);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
