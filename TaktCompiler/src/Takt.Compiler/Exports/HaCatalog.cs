using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Takt.Compiler.Exports;

/// <summary>
/// <c>entities.json</c> for the Foxtrot Home Assistant integration (catalog schema version 1): semantic names and PLC
/// symbols as Mosaic writes them into <c>.pub</c> – never addresses; the integration maps symbols through the <c>.pub</c>
/// of the same build (spec § 8, D-034).
/// </summary>
public static class HaCatalog
{
    public const int SchemaVersion = 1;

    /// <summary>Default controller id: the project name in lowercase letters, digits and '_'.</summary>
    public static string DefaultControllerId(string projectName)
    {
        var sb = new StringBuilder();
        foreach (var ch in projectName.ToLowerInvariant())
        {
            sb.Append(ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') ? ch : '_');
        }

        var id = sb.ToString().Trim('_');
        return id.Length == 0 ? "takt" : id;
    }

    /// <summary>
    /// Build number (D-039): the first 32 bits of SHA-256 over the generated sources in inclusion order, generated with
    /// build number 0 (the number itself is part of the generated code). Published in the PLC as <c>TaktRevision</c>.
    /// </summary>
    public static uint BuildNumber(IEnumerable<string> generatedSources)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var s in generatedSources)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(s));
            sha.AppendData([0]);
        }

        var hash = sha.GetHashAndReset();
        return (uint)(hash[0] << 24 | hash[1] << 16 | hash[2] << 8 | hash[3]);
    }

    /// <summary>The <c>revision</c> of entities.json: the build number as 8 lowercase hex digits.</summary>
    public static string Revision(uint buildNumber) => buildNumber.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);

    public static string Platform(HaPlatform p) => p switch
    {
        HaPlatform.Light => "light",
        HaPlatform.Switch => "switch",
        HaPlatform.BinarySensor => "binary_sensor",
        HaPlatform.Button => "button",
        HaPlatform.Cover => "cover",
        _ => "sensor",
    };

    /// <summary>Writes the catalog (UTF-8, two-space indentation, LF): deterministic for the same input.</summary>
    public static string Write(IEnumerable<HaEntity> entities, string controllerId, string name, string revision)
    {
        var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions
               {
                   Indented = true,
                   NewLine = "\n",
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Czech names stay readable; the file is not HTML
               }))
        {
            w.WriteStartObject();
            w.WriteNumber("schema_version", SchemaVersion);
            w.WriteString("revision", revision);
            w.WriteString("controller_id", controllerId);
            w.WriteString("name", name);
            w.WriteStartArray("entities");
            foreach (var e in entities)
            {
                w.WriteStartObject();
                w.WriteString("id", e.Id);
                w.WriteString("name", e.Name);
                w.WriteString("platform", Platform(e.Platform));
                w.WriteString("symbol", e.Symbol);
                if (e.Unit is not null) w.WriteString("unit", e.Unit);
                if (e.DeviceClass is not null) w.WriteString("device_class", e.DeviceClass);
                if (e.StateClass is not null) w.WriteString("state_class", e.StateClass);
                if (e.Platform is HaPlatform.Light or HaPlatform.Switch or HaPlatform.Button)
                {
                    // The integration writes the published state bit itself (light/switch) or sets a request bit (button).
                    w.WriteString("command_symbol", e.Symbol);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
