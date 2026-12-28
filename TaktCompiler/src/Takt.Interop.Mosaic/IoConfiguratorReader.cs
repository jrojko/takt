using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Takt.Compiler.Iec;

namespace Takt.Interop.Mosaic;

/// <summary>I/O symbol of the Mosaic project: an alias defined in the IOConfigurator.</summary>
/// <param name="Alias">Name given in the IOConfigurator; also the PLC symbol (CONFIG.ST declares it as <c>alias AT path</c>).</param>
/// <param name="Path">IEC variable the alias stands for, e.g. <c>r9_p0_OUT.DOs.DO11</c>.</param>
/// <param name="Type">IEC type of the aliased variable (BOOL, REAL, … or the name of a structure/array type).</param>
/// <param name="Device">Product name of the module (C-OR-0011M-800 …), for listings.</param>
public sealed record IoSymbol(string Alias, string Path, string Type, IecAccess Access, bool Public, bool PublicApi, string Device);

/// <summary>Symbols and problems found in an IOConfigurator configuration.</summary>
public sealed record IoConfiguration(string Source, IReadOnlyList<IoSymbol> Symbols, IReadOnlyList<string> Errors)
{
    /// <summary>The I/O part of an <see cref="IecCatalog"/>: <c>IO.&lt;alias&gt;</c> → PLC symbol = alias.</summary>
    public IecCatalog ToCatalog() =>
        new([], [], [.. Symbols.Select(s => new IecVariable(s.Alias, s.Type, s.Access, s.Alias, s.Public))], []);
}

/// <summary>
/// Reads the I/O symbols of a Mosaic project from the document the IOConfigurator saves (<c>IOConfigurator/config.xml</c>)
/// and the module descriptors (<c>*.tdd</c>) and dictionaries (<c>*.tod</c>) next to it (design: docs/io-import.md, D-037).
/// <c>CONFIG.ST</c> is derived from <c>config.xml</c> and can be older, so it is not read. No addresses are used.
/// </summary>
public static class IoConfiguratorReader
{
    private static readonly XNamespace Ns = "http://www.tecomat.com";
    private static readonly Regex Segment = new(@"^(\w+)(?:\[(\d+)\])?$", RegexOptions.CultureInvariant);
    private static readonly Regex InlineArray = new(@"^_?(\w+)\[(\d+)\]_?$", RegexOptions.CultureInvariant);

    private sealed record ObjectDef(string Type, int Index);

    private sealed record TypeDef(IReadOnlyList<(string Name, string Type)> Members, string? ElementType);

    /// <param name="path">The <c>IOConfigurator</c> folder or its <c>config.xml</c>.</param>
    public static IoConfiguration Read(string path)
    {
        var dir = Directory.Exists(path) ? path : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        var configFile = Directory.Exists(path) ? System.IO.Path.Combine(path, "config.xml") : path;
        var errors = new List<string>();
        if (!File.Exists(configFile))
        {
            return new IoConfiguration(configFile, [], [$"{configFile}: IOConfigurator configuration not found"]);
        }

        var types = new Dictionary<string, TypeDef>(StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<string, ObjectDef>(StringComparer.OrdinalIgnoreCase);
        foreach (var tod in Directory.GetFiles(dir, "*.tod").Order(StringComparer.OrdinalIgnoreCase))
        {
            var doc = LoadDescriptor(tod, errors);
            if (doc is null) continue;
            AddTypes(doc, types);
            AddObjects(doc, shared);
        }

        var descriptors = new Dictionary<string, Dictionary<string, ObjectDef>>(StringComparer.OrdinalIgnoreCase);
        var config = LoadConfig(configFile, errors);
        if (config is null) return new IoConfiguration(configFile, [], errors);

        var symbols = new List<IoSymbol>();
        var context = new Context(dir, types, shared, descriptors, symbols, errors);
        foreach (var device in config.Root!.Elements(Ns + "Configuration").Elements(Ns + "Device"))
        {
            Walk(context, device, rackOffset: 0, rack: null, position: null, ethernet: null);
        }

        var seen = new Dictionary<string, IoSymbol>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in symbols)
        {
            if (!seen.TryAdd(s.Alias, s))
            {
                errors.Add($"{configFile}: alias '{s.Alias}' is defined twice ({seen[s.Alias].Path}, {s.Path})");
            }
        }

        return new IoConfiguration(configFile, symbols, errors);
    }

    private sealed record Context(
        string Directory,
        Dictionary<string, TypeDef> Types,
        Dictionary<string, ObjectDef> SharedObjects,
        Dictionary<string, Dictionary<string, ObjectDef>> Descriptors,
        List<IoSymbol> Symbols,
        List<string> Errors);

    /// <summary>
    /// Device tree: CPU → Interfaces/Interface (rackOffset) → Peripheries/Device …; serial channels, Ethernet channels and
    /// piggybacks inherit rack and position of the device they belong to.
    /// </summary>
    private static void Walk(Context c, XElement device, int rackOffset, string? rack, string? position, string? ethernet)
    {
        if ((string?)device.Attribute("enabled") == "false") return;
        rack = (string?)device.Attribute("rack") ?? rack;
        position = (string?)device.Attribute("position") ?? position;
        var channel = (string?)device.Attribute("Name");
        if (device.Name == Ns + "Channel" && ethernet is not null && channel is not null) channel = $"{ethernet}_{channel}";

        var aliases = device.Element(Ns + "Objects")?.Element(Ns + "Aliases")?.Elements(Ns + "ObjectAlias").ToList() ?? [];
        if (aliases.Count > 0)
        {
            var descriptor = (string?)device.Element(Ns + "Info")?.Element(Ns + "Descriptor");
            var product = (string?)device.Element(Ns + "Info")?.Element(Ns + "ProductName") ?? descriptor ?? device.Name.LocalName;
            var objects = descriptor is null ? null : Descriptor(c, descriptor);
            if (descriptor is not null && objects is null) return;   // reported once: descriptor missing or unreadable
            foreach (var a in aliases)
            {
                AddAlias(c, a, objects, product, rackOffset, rack, position, channel);
            }
        }

        foreach (var child in device.Elements())
        {
            var name = child.Name.LocalName;
            if (name == "Interfaces")
            {
                foreach (var itf in child.Elements(Ns + "Interface"))
                {
                    var offset = int.TryParse((string?)itf.Attribute("rackOffset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var o) ? o : 0;
                    foreach (var d in itf.Elements(Ns + "Peripheries").Elements(Ns + "Device"))
                    {
                        Walk(c, d, offset, null, null, null);
                    }
                }
            }
            else if (name is "SerialChannels" or "Piggybacks")
            {
                foreach (var d in child.Elements()) Walk(c, d, rackOffset, rack, position, null);
            }
            else if (name == "Ethernets")
            {
                foreach (var eth in child.Elements(Ns + "Ethernet"))
                {
                    foreach (var ch in eth.Elements(Ns + "Channel")) Walk(c, ch, rackOffset, rack, position, (string?)eth.Attribute("Name"));
                }
            }
        }
    }

    private static void AddAlias(Context c, XElement a, Dictionary<string, ObjectDef>? objects, string product, int rackOffset,
        string? rack, string? position, string? channel)
    {
        var alias = a.Value.Trim();
        var template = (string?)a.Attribute("name") ?? "";
        var where = $"alias '{alias}' ({product})";
        if (alias.Length == 0 || template.Length == 0)
        {
            c.Errors.Add($"{where}: empty alias or target");
            return;
        }

        var rackNumber = (int.TryParse(rack, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : 0) + rackOffset;
        string Expand(string s) => s.Replace("{RACK}", rackNumber.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{POSITION}", position ?? "", StringComparison.Ordinal)
            .Replace("{CHANNEL}", channel ?? "", StringComparison.Ordinal);

        var segments = template.Split('.');
        ObjectDef? obj = null;
        if (objects is not null) objects.TryGetValue(segments[0], out obj);
        if (obj is null) c.SharedObjects.TryGetValue(segments[0], out obj);
        if (obj is null)
        {
            c.Errors.Add($"{where}: object '{segments[0]}' is not described in the module descriptor or the dictionaries");
            return;
        }

        var type = obj.Type;
        foreach (var seg in segments.Skip(1))
        {
            var m = Segment.Match(seg);
            if (!m.Success)
            {
                c.Errors.Add($"{where}: unsupported path segment '{seg}'");
                return;
            }

            var member = Member(c.Types, type, m.Groups[1].Value);
            if (member is null)
            {
                c.Errors.Add($"{where}: type '{type}' has no member '{m.Groups[1].Value}'");
                return;
            }

            type = member;
            if (m.Groups[2].Success)
            {
                if (ElementType(c.Types, member) is not { } element)
                {
                    c.Errors.Add($"{where}: cannot index '{seg}' of non-array type '{member}'");
                    return;
                }
                type = element;
            }
        }

        var access = obj.Index switch
        {
            >= 0x6000 and < 0x7000 => IecAccess.ReadOnly,   // inputs (VAR_GLOBAL_INPUT)
            _ => IecAccess.ReadWrite,                        // outputs #x7000-#x7FFF (VAR_GLOBAL_OUTPUT), other variables
        };
        c.Symbols.Add(new IoSymbol(alias, Expand(template), Expand(type), access,
            (string?)a.Attribute("public") == "true", (string?)a.Attribute("publicAPI") == "true", product));
    }

    private static string? Member(Dictionary<string, TypeDef> types, string type, string member) =>
        types.TryGetValue(type, out var def) ? def.Members.FirstOrDefault(x => x.Name.Equals(member, StringComparison.OrdinalIgnoreCase)).Type : null;

    private static string? ElementType(Dictionary<string, TypeDef> types, string arrayType)
    {
        if (types.TryGetValue(arrayType, out var def) && def.ElementType is { } element) return element;
        var m = InlineArray.Match(arrayType);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static Dictionary<string, ObjectDef>? Descriptor(Context c, string file)
    {
        if (c.Descriptors.TryGetValue(file, out var known)) return known;
        var path = System.IO.Path.Combine(c.Directory, file);
        Dictionary<string, ObjectDef>? objects = null;
        if (!File.Exists(path))
        {
            c.Errors.Add($"{path}: module descriptor not found");
        }
        else if (LoadDescriptor(path, c.Errors) is { } doc)
        {
            AddTypes(doc, c.Types);
            objects = new Dictionary<string, ObjectDef>(StringComparer.OrdinalIgnoreCase);
            AddObjects(doc, objects);
        }

        c.Descriptors[file] = objects!;
        return objects;
    }

    private static void AddTypes(XDocument doc, Dictionary<string, TypeDef> types)
    {
        foreach (var dt in doc.Descendants(Ns + "DataType"))
        {
            var name = (string?)dt.Element(Ns + "Name");
            if (name is null) continue;
            var members = dt.Element(Ns + "SubItems")?.Elements(Ns + "SubItem")
                .Select(s => ((string?)s.Element(Ns + "Name") ?? "", (string?)s.Element(Ns + "Type") ?? ""))
                .ToList() ?? [];
            var element = dt.Element(Ns + "ArrayInfo") is not null ? (string?)dt.Element(Ns + "BaseType") : null;
            types.TryAdd(name, new TypeDef(members, element));
        }
    }

    private static void AddObjects(XDocument doc, Dictionary<string, ObjectDef> objects)
    {
        foreach (var o in doc.Descendants(Ns + "Object"))
        {
            var name = (string?)o.Attribute("name");
            var type = (string?)o.Attribute("type");
            if (name is null || type is null) continue;
            var index = (string?)o.Attribute("index") is { } ix && ix.StartsWith("#x", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(ix[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var n) ? n : -1;
            objects.TryAdd(name, new ObjectDef(type, index));
        }
    }

    /// <summary>Descriptors and dictionaries are UTF-8 (BOM or declaration).</summary>
    private static XDocument? LoadDescriptor(string path, List<string> errors)
    {
        try
        {
            return XDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            errors.Add($"{path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>config.xml has no XML declaration and is written in the ANSI code page (Windows-1250).</summary>
    private static XDocument? LoadConfig(string path, List<string> errors)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));
            var utf8 = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) || head.Contains("encoding=\"utf-8\"", StringComparison.OrdinalIgnoreCase);
            var text = (utf8 ? Encoding.UTF8 : MlbReader.FileEncoding).GetString(bytes).TrimStart('﻿');
            return XDocument.Parse(text);
        }
        catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
        {
            errors.Add($"{path}: {ex.Message}");
            return null;
        }
    }
}
