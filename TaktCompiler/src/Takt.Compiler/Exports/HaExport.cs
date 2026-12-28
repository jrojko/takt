using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Takt.Compiler.Exports;

/// <summary>
/// The Home Assistant slice of the catalog (block 5, D-092): <c>entities.json</c> schema version 2, written by <c>takt mosaic-verify</c>
/// when the resolved catalog has a device for Home Assistant. Version 1 (D-034, <see cref="HaCatalog"/>) stays unchanged for programs
/// whose Home Assistant entities are only the attributes without a profile (<c>[HaLight]</c> on a <c>state</c> field, <c>[HaSensor]</c> …);
/// version 2 carries those entities unchanged in <c>entities</c> (symbols of <c>.pub</c>) and adds:
/// <list type="bullet">
/// <item><c>devices</c>: profile entities with their properties, the address of every property (register R), commands with their ids of this build;</item>
/// <item><c>segments</c> and <c>reads</c>: the read blocks over EPSNET, segments next to each other read together, every read frame at most
/// <see cref="ExportReport.EpsnetFrame"/> bytes and cut between properties (a client may send up to
/// <see cref="ExportReport.EpsnetFramesPerDatagram"/> frames in one UDP datagram);</item>
/// <item><c>mailbox</c>: the Home Assistant mailbox of the command channel (D-090) with the address of each member;</item>
/// <item><c>plc.revision</c>: the address of <c>TaktRevision</c>; a client sends no command while it differs from <c>revision</c>.</item>
/// </list>
/// Keys are snake_case as in version 1.
/// </summary>
public static class HaExport
{
    public const int SchemaVersion = 2;

    /// <summary>
    /// D-107: version 3 has commands without an id: the client writes their variables itself (<c>direct</c>) and the PLC does not know them.
    /// An integration for version 2 would send them through the mailbox, so it must refuse the file.
    /// </summary>
    public const int DirectVersion = 3;

    /// <summary>
    /// Integrations before 0.8.1 take version 3 for version 1, read <see cref="PlcPubName"/> and show its first invalid line as the error.
    /// </summary>
    public static readonly byte[] OldIntegrationNote = "Katalog PLC potrebuje integraci Takt 0.9.0 nebo novejsi (this catalog needs the integration Takt 0.9.0 or newer)\r\n"u8.ToArray();

    public static int Version(ExportCatalog catalog) =>
        catalog.Commands?.Table.Any(c => c.Direct is not null && c.Clients.Contains("ha")) == true ? DirectVersion : SchemaVersion;
    public const string FileName = "entities.json";

    /// <summary>D-095: name of <c>entities.json</c> in <c>"export": { "haDirectory" }</c>, i.e. <c>//TAKT/ENTITIES.JSN</c> in the PLC.</summary>
    public const string PlcFileName = "ENTITIES.JSN";

    /// <summary>D-095: name of the <c>.pub</c> of the compile next to <see cref="PlcFileName"/> (only with version-1 entities).</summary>
    public const string PlcPubName = "VAR.PUB";

    /// <summary>Does the catalog describe a device for Home Assistant (then <c>entities.json</c> becomes version 2)?</summary>
    public static bool Applies(ExportCatalog catalog) => catalog.Devices.Any(d => d.Ha is not null)
        || catalog.ContractCatalog?.Instances.Any(i => i.Input is not null || i.Entities.Any(e => e.ForHomeAssistant)) == true;

    /// <summary>
    /// Writes version 2. <paramref name="legacyEntities"/> holds the symbolic entries of this build, not an earlier publication.
    /// </summary>
    public static string Write(ExportCatalog catalog, JsonArray? legacyEntities)
    {
        if (!catalog.Resolved) throw new InvalidOperationException("the Home Assistant slice needs the addresses of the Mosaic compile");
        var devices = catalog.Devices.Where(d => d.Ha is not null).ToList();
        var contractEntities = catalog.ContractCatalog?.Instances.SelectMany(i => i.Entities.Where(e => e.ForHomeAssistant)
            .Select(e => (Instance: i, Entity: e))).ToArray() ?? [];
        var inputs = catalog.ContractCatalog?.Instances.Where(i => i.Input is not null).ToArray() ?? [];
        var o = new JsonObject
        {
            ["schema_version"] = Version(catalog),
            ["revision"] = catalog.Revision,
            ["controller_id"] = catalog.HomeAssistant.ControllerId,
            ["name"] = catalog.HomeAssistant.Name,
            ["plc"] = new JsonObject
            {
                ["revision"] = new JsonObject { ["symbol"] = catalog.Plc.Revision.Symbol, ["register"] = "R", ["address"] = catalog.Plc.Revision.Address, ["type"] = "UDINT" },
            },
        };

        var segments = catalog.Segments.Where(s => devices.Any(d => catalog.PlacementsOf(d.Path).Any(p => p.Segment == s.Name))
            || contractEntities.Any(c => c.Entity.Properties.Values.Any(p => p.Placement?.Segment == s.Name))).ToList();
        if (segments.Count == 0 && contractEntities.Length + inputs.Length > 0) segments.Add(catalog.Segments[0]);
        o["segments"] = new JsonArray([.. segments.Select(s => (JsonNode)new JsonObject
        {
            ["name"] = s.Name,
            ["period"] = s.Period,
            ["address"] = s.Address,
            ["size"] = s.Size,
            ["mark_address"] = s.Address,
            ["data_address"] = s.DataAddress,
            ["data_length"] = s.DataLength,
        })]);
        o["reads"] = new JsonArray([.. Reads(catalog, segments).Select(r => (JsonNode)new JsonObject
        {
            ["register"] = "R",
            ["address"] = r.Address,
            ["length"] = r.Length,
            ["segments"] = new JsonArray([.. r.Segments.Select(n => (JsonNode)n!)]),
        })]);
        o["max_read"] = ExportReport.EpsnetFrame;
        o["max_frames_per_datagram"] = ExportReport.EpsnetFramesPerDatagram;

        o["devices"] = new JsonArray([.. devices.Select(d =>
        {
            var properties = new JsonObject();
            var commands = new JsonObject();
            foreach (var r in d.Members)
            {
                var command = catalog.Command(d.Path, r.Name);
                var id = command is not null && command.Clients.Contains("ha") ? (int?)command.Id : null;
                var parameters = r.Parameters is null ? null : new JsonArray([.. r.Parameters.Select(p => (JsonNode)new JsonObject
                {
                    ["name"] = p.Name, ["type"] = p.Type, ["value"] = p.Value, ["min"] = p.Min, ["max"] = p.Max,
                })]);
                if (r.Kind == "command")
                {
                    commands[r.Name] = new JsonObject { ["command"] = id, ["parameters"] = parameters };
                    continue;
                }

                var p = catalog.Placement(d.Path, r.Name)!;
                properties[r.Name] = new JsonObject
                {
                    ["type"] = r.Type,
                    ["value"] = r.Value,
                    ["segment"] = p.Segment,
                    ["address"] = p.Address,
                    ["bit"] = p.Bit,
                    ["size"] = p.Size,
                    ["read"] = r.Read,
                    ["write"] = r.Write,
                    ["unit"] = r.Unit,
                    ["min"] = r.Min,
                    ["max"] = r.Max,
                    ["command"] = id,
                    ["parameters"] = parameters,
                };
            }

            return (JsonNode)new JsonObject
            {
                ["id"] = d.Ha!.Id,
                ["name"] = d.Ha.Name,
                ["platform"] = d.Ha.Platform,
                ["device_class"] = d.Ha.DeviceClass,
                ["path"] = d.Path,
                ["profile"] = d.Profile,
                ["properties"] = properties,
                ["commands"] = commands,
            };
        })]);

        // D-105: an additional key; an integration that does not know it reads the rest of the file as before.
        if (inputs.Length > 0) o["input_blocks"] = new JsonArray([.. inputs.Select(i => (JsonNode)WriteInput(i))]);

        if (contractEntities.Length > 0)
        {
            o["string_encoding"] = catalog.ContractCatalog!.StringEncoding;
            o["string_bytes"] = catalog.ContractCatalog.StringBytes is { } bytes
                ? new JsonArray([.. bytes.Select(value => (JsonNode?)value)]) : null;
            o["plc_time_zone"] = catalog.HomeAssistant.PlcTimeZone;
            var direct = catalog.Commands?.Table.Where(c => c.Clients.Contains("ha") && c.Direct?.Address is not null)
                .ToDictionary(c => c.Id, c => c.Direct!) ?? [];
            foreach (var (instance, entity) in contractEntities)
                o["devices"]!.AsArray().Add(WriteContractEntity(instance, entity, direct));
        }

        if (catalog.Commands?.Mailbox(CommandMailbox.HomeAssistant) is { } box)
        {
            o["mailbox"] = new JsonObject
            {
                ["register"] = "R",
                ["address"] = box.Address,
                ["size"] = catalog.Commands.MailboxSize,
                ["arguments"] = catalog.Commands.Arguments,
                ["members"] = new JsonObject([.. box.Members.Select(m => new KeyValuePair<string, JsonNode?>(m.Name,
                    new JsonObject { ["address"] = m.Address, ["type"] = m.Type }))]),
            };
            o["results"] = new JsonObject([.. catalog.Commands.Results.Select(r => new KeyValuePair<string, JsonNode?>(r.Key, r.Value))]);
            o["mailbox"]!["protocol"] = CommandMailbox.Protocol;
        }
        else
        {
            o["mailbox"] = null;
        }

        o["entities"] = legacyEntities?.DeepClone() ?? new JsonArray();
        return o.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            IndentSize = 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
    }

    private static JsonObject WriteInput(CatalogExposure instance)
    {
        var input = instance.Input!;
        var mark = input.Mark?.Address ?? throw new InvalidOperationException($"missing PLC placement of the input block of {instance.Id}");
        var start = input.Values[0].Placement!.Address!.Value;
        return new JsonObject
        {
            ["id"] = instance.Id,
            ["name"] = instance.Name ?? instance.Id,
            ["register"] = "R",
            ["address"] = start,
            ["size"] = mark + 1 - start,
            ["mark_address"] = mark,
            ["values"] = new JsonArray([.. input.Values.Select(v =>
            {
                var row = WriteValue(v.Value, v.Key);
                row["address"] = v.Placement!.Address;
                return (JsonNode)row;
            })]),
        };
    }

    private static JsonObject WriteContractEntity(CatalogExposure instance, CatalogContractEntity entity,
        Dictionary<int, CatalogDirectWrite> direct)
    {
        var properties = new JsonObject();
        foreach (var (key, property) in entity.Properties)
        {
            var placement = property.Placement ?? throw new InvalidOperationException($"missing PLC placement of {instance.Id}.{entity.Key}.{key}");
            var row = WriteValue(property.Value, key);
            row["segment"] = placement.Segment;
            row["address"] = placement.Address;
            row["bit"] = placement.Bit;
            row["size"] = placement.Size;
            row["read"] = true;
            row["write"] = property.WriteCommand is not null;
            row["command"] = CommandId(property.WriteCommand);
            row["parameters"] = property.WriteCommand is null ? null : new JsonArray(WriteValue(property.Value, "value"));
            WriteDirect(row, property.WriteCommand);
            properties[key] = row;
        }

        int? CommandId(int? command) => command is { } id && direct.ContainsKey(id) ? null : command;

        void WriteDirect(JsonObject row, int? command)
        {
            if (command is not { } id || !direct.TryGetValue(id, out var write)) return;
            var target = new JsonObject { ["register"] = write.Register, ["address"] = write.Address };
            if (write.Bit is { } bit) target["bit"] = bit;
            target["values"] = new JsonArray([.. write.Values.Select(v =>
            {
                var value = new JsonObject { ["type"] = v.Type };
                if (v.Parameter is { } parameter) value["parameter"] = parameter;
                else value["constant"] = v.Constant;
                return (JsonNode)value;
            })]);
            row["direct"] = target;
        }

        var commands = new JsonObject([.. entity.Commands.Select(command =>
        {
            var row = new JsonObject
            {
                ["command"] = CommandId(command.Value.CommandId),
                ["binding"] = command.Value.Binding,
                ["parameters"] = new JsonArray([.. command.Value.Parameters.Select(p => (JsonNode)WriteValue(p, p.Name!))]),
            };
            WriteDirect(row, command.Value.CommandId);
            return new KeyValuePair<string, JsonNode?>(command.Key, row);
        })]);
        return new JsonObject
        {
            ["id"] = "contract:" + Uri.EscapeDataString(instance.Id) + ":" + entity.Key,
            ["name"] = entity.Name,
            ["platform"] = entity.HaDomain,
            ["device_class"] = entity.DeviceClass,
            ["state_class"] = entity.StateClass,
            ["device_id"] = instance.DeviceId,
            ["device_name"] = instance.Name ?? instance.Id,
            ["area"] = instance.Area,
            ["path"] = instance.Path,
            ["profile"] = entity.ContractId,
            ["contract_id"] = entity.ContractId,
            ["features"] = new JsonArray([.. entity.Features.Select(feature => (JsonNode)feature)]),
            ["properties"] = properties,
            ["commands"] = commands,
        };
    }

    private static JsonObject WriteValue(CatalogContractValue value, string name) => new()
    {
        ["name"] = name,
        ["type"] = value.IecType,
        ["value"] = value.Type.ToString().ToLowerInvariant(),
        ["unit"] = value.Unit,
        ["min"] = value.Min,
        ["max"] = value.Max,
        ["step"] = value.Step,
        ["options"] = new JsonObject([.. value.Options.Select(option => new KeyValuePair<string, JsonNode?>(option.Code, JsonValue.Create(option.Value)))]),
    };

    /// <summary>The symbolic entries of the version-1 JSON just generated by the compiler.</summary>
    public static JsonArray? LegacyEntities(string? entitiesJson)
    {
        if (entitiesJson is null) return null;
        return JsonNode.Parse(entitiesJson)?["entities"]?.DeepClone() as JsonArray;
    }

    /// <summary>A read of the plan: a range of register R and the segments it covers.</summary>
    public sealed record Read(int Address, int Length, IReadOnlyList<string> Segments);

    /// <summary>
    /// The EPSNET read plan of the segments with Home Assistant data: segments next to each other form one range (the client skips
    /// the inner header), every range is cut into frames of at most <see cref="ExportReport.EpsnetFrame"/> bytes. Keep each UINT marker
    /// and each property that fits a frame in a single read.
    /// </summary>
    public static IReadOnlyList<Read> Reads(ExportCatalog catalog, IReadOnlyList<CatalogSegment> segments)
    {
        var ranges = new List<(int Start, int End, List<string> Segments)>();
        foreach (var s in segments.OrderBy(s => s.Address))
        {
            var start = s.Address!.Value;
            if (ranges.Count > 0 && ranges[^1].End == start)
            {
                ranges[^1] = (ranges[^1].Start, start + s.Size, [.. ranges[^1].Segments, s.Name]);
                continue;
            }

            ranges.Add((start, start + s.Size, [s.Name]));
        }

        var cells = catalog.Layout.Properties.Select(r => (Start: r.Address!.Value, End: r.Address!.Value + r.Size)).ToList();
        cells.AddRange(segments.Select(s => (s.Address!.Value, s.Address!.Value + sizeof(ushort))));
        bool Inside(int at) => cells.Any(c => c.End - c.Start <= ExportReport.EpsnetFrame && c.Start < at && at < c.End);
        var reads = new List<Read>();
        foreach (var (start, end, names) in ranges)
        {
            for (var from = start; from < end;)
            {
                var to = Math.Min(from + ExportReport.EpsnetFrame, end);
                while (to < end && to > from + 1 && Inside(to)) to--;
                var covered = segments.Where(s => s.Address < to && from < s.Address + s.Size).Select(s => s.Name).ToList();
                reads.Add(new Read(from, to - from, covered));
                from = to;
            }
        }

        return reads;
    }
}
