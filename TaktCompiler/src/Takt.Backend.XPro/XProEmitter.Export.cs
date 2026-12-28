using System.Collections.Immutable;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Syntax.Diagnostics;

namespace Takt.Backend.XPro;

/// <summary>
/// Export root of the shared web / Home Assistant export (D-089) in the ST mirror: one global <c>TaktExport</c> whose members are the
/// segments; each segment is a structure of the four UINT header members (marker, outer length, tag <c>01 02</c>, inner length) and
/// its data. The constant header members get ST initial values; the lengths come from the layout rule (D-075) over the cells, which
/// <c>layout_verify.py</c> checks after the Mosaic compile.
/// </summary>
public sealed partial class XProEmitter
{
    public static readonly DiagnosticDescriptor ExportLayoutError =
        new("TK5018", DiagnosticSeverity.Error, "export segment '{0}': {1}");

    public static readonly DiagnosticDescriptor ExportLayoutWarning =
        new("TK5019", DiagnosticSeverity.Warning, "export: {0}");

    public static readonly DiagnosticDescriptor ExportFullError =
        new("TK5020", DiagnosticSeverity.Error, "export strategy 'full' of '{0}': {1}");

    /// <summary>D-091: static instance per type of a full block, declared with the root; the layout gate checks it against the map.</summary>
    private readonly Dictionary<string, string> _layoutInstances = new(StringComparer.Ordinal);

    /// <summary>
    /// D-091: the first member of an instance type that has no verified layout (interface reference, reference array, tracked string,
    /// IEC block, [IecExport] type): the size of its block cannot be known before Mosaic, so the instance cannot be read as a whole.
    /// </summary>
    private string? WhyNoInstanceLayout(string structName)
    {
        if (!_structs.TryGetValue(structName, out var s)) return $"type '{structName}'";
        if (s.IecExportName is not null) return $"the [IecExport] type '{s.Name}' (its layout comes from the ST adapter)";
        foreach (var f in s.Fields)
        {
            var element = f.Type is IrArrayType a ? a.Element : f.Type;
            if (element is IrStructType { IsIec: false, IsData: false } child)
            {
                if (WhyNoInstanceLayout(child.Name) is { } inner) return inner;
                continue;
            }

            if (f.Type is IrScalarType { Kind: IrScalar.Bool }) continue;   // placed by the bit rule
            if (_layout.InstanceSizeOf(f.Type) is null) return $"member '{f.Name}' of '{s.Name}' ({f.Type})";
        }

        return null;
    }

    /// <summary>The web server returns at most 8 kB of variables of one page (Teco); a larger DATA block cannot be read by one page.</summary>
    private const int WebPageLimit = 8192;

    /// <summary>Initial values of the constant header members (length, tag, inner length) by mirror node.</summary>
    private readonly Dictionary<MirrorNode, int> _headerValues = [];

    private ExportLayout? _exportLayout;

    /// <summary>The build number published as <c>TaktRevision</c>: the option, or 0 with an export (the marker starts from it).</summary>
    private uint? EffectiveRevision => _options.Revision ?? (_m.Export is not null ? 0u : null);

    private void PlanExportHeaders(MirrorNode roots)
    {
        if (_m.Export is not { } export) return;
        var root = roots.Children.FirstOrDefault(r => r.Name == ExportLayout.Root);
        if (root is null) return;
        var blocksOk = true;
        foreach (var block in export.Instances)
        {
            if (WhyNoInstanceLayout(block.TypeName) is { } why)
            {
                Error(ExportFullError, _m.Publics.First(c => c.Path.SequenceEqual(block.Cell)).Location, block.Instance,
                    $"{why} has no verified memory layout, so the block of the instance cannot be laid out (D-091); use Strategy = \"split\"");
                blocksOk = false;
                continue;
            }

            if (!_layoutInstances.ContainsKey(block.TypeName))
            {
                _layoutInstances[block.TypeName] = _names.OffsetCell($"L_{_names.Struct(block.TypeName)}");
            }
        }

        if (!blocksOk) return;
        if (MirrorSize(root) is not { } rootSize)
        {
            Error(ExportLayoutError, Location(root), "*", "a property of a type without a verified memory layout (D-075)");
            return;
        }

        var cells = new List<(string Name, int Byte, int? Bit)>();
        MirrorCells(root, "", 0, cells);
        var at = cells.ToDictionary(c => c.Name, c => (c.Byte, c.Bit), StringComparer.Ordinal);
        var segments = ImmutableArray.CreateBuilder<ExportSegmentLayout>();
        var total = 0;
        foreach (var segment in export.Segments)
        {
            var node = root.Children.Single(c => c.Name == segment.Name);
            var data = MirrorElementSize(node)!.Value - ExportLayout.HeaderSize;
            var layout = new ExportSegmentLayout(segment.Name, segment.Period, at[$"~{segment.Name}~{ExportLayout.MarkMember}"].Byte, data);
            if (layout.LengthField > ushort.MaxValue)
            {
                Error(ExportLayoutError, Location(node), segment.Name,
                    $"{data} bytes of data do not fit the 16-bit length of the header (at most {ushort.MaxValue - 4}); move properties to another segment");
            }
            else if (layout.Size > WebPageLimit)
            {
                Error(ExportLayoutWarning, Location(node),
                    $"segment '{segment.Name}' has {layout.Size} bytes (with the header); a web page reads at most {WebPageLimit} bytes of variables");
            }

            foreach (var child in node.Children)
            {
                switch (child.Leaf?.Header)
                {
                    case IrExportHeader.Length or IrExportHeader.InnerLength:
                        _headerValues[child] = layout.LengthField;
                        break;
                    case IrExportHeader.Tag:
                        _headerValues[child] = ExportLayout.HeaderTag;
                        break;
                }
            }

            total += layout.Size;
            segments.Add(layout);
        }

        if (export.Segments.Length > 1 && total > WebPageLimit)
        {
            Error(ExportLayoutWarning, Location(root),
                $"the segments have {total} bytes together; a web page that reads all of them exceeds {WebPageLimit} bytes of variables");
        }

        var properties = ImmutableArray.CreateBuilder<ExportPropertyLayout>();
        var blocks = export.Instances.ToDictionary(b => b.Cell, b => b, PathComparer.Instance);
        foreach (var property in export.Properties)
        {
            var segment = segments.First(s => s.Name == property.Segment);
            var (offset, bit) = at[MirrorName(property.Cell)];
            var strategy = property.Full ? ExportStrategy.Full : ExportStrategy.Split;
            if (property is { Full: true, Storage: ExportStorage.Field, Member: { } member })
            {
                // D-091: the stored field inside the block: block + element × instance size + member offset by the layout rule
                var type = blocks[property.Cell].TypeName;
                var layout = _layout.OfInstance(type)!;
                var m = layout.Members[member];
                properties.Add(new ExportPropertyLayout(property.Instance, property.Property, property.Segment, PublicExports.Format(property.Cell), ExportValueType(property.Type),
                    offset - segment.DataOffset + (property.Element ?? 0) * layout.Size + m.Byte, m.Bit, property.Storage, property.Targets)
                {
                    Strategy = strategy, Member = "~" + _names.Field(type, member), MemberOffset = m.Byte, Element = property.Element,
                });
                continue;
            }

            properties.Add(new ExportPropertyLayout(property.Instance, property.Property, property.Segment, PublicExports.Format(property.Cell),
                ExportValueType(property.Type), offset - segment.DataOffset, bit, property.Storage, property.Targets) { Strategy = strategy });
        }

        var instances = ImmutableArray.CreateBuilder<ExportInstanceLayout>();
        foreach (var block in export.Instances)
        {
            var segment = segments.First(s => s.Name == block.Segment);
            var layout = _layout.OfInstance(block.TypeName)!;
            var blockCells = new List<(string Name, string Type, int Byte, int? Bit)>();
            _layout.Flatten("", new IrStructType(block.TypeName), 0, blockCells, (s, f) => _names.Field(s, f));
            instances.Add(new ExportInstanceLayout(block.Instance, block.Segment, PublicExports.Format(block.Cell), block.TypeName,
                at[MirrorName(block.Cell)].Byte - segment.DataOffset, layout.Size, block.Type is IrArrayType a ? a.Length : 1, block.Elements,
                [.. blockCells.Where(c => c.Type == "Pointer").Select(c => c.Byte)], _layoutInstances[block.TypeName]));
        }

        _exportLayout = new ExportLayout(rootSize, segments.ToImmutable(), properties.ToImmutable()) { Instances = instances.ToImmutable() };
    }

    private string ExportValueType(IrType type) => type is IrStringType text
        ? $"STRING[{Num(text.Capacity)}]" : StType(type, default);

    /// <summary>D-090: offsets of the mailboxes in <see cref="CommandMailbox.Root"/> and the command table, added to the export layout.</summary>
    private void PlanCommandLayout(MirrorNode roots)
    {
        if (_m.Commands is not { } commands || _exportLayout is null) return;
        if (commands.Mailboxes.IsEmpty)
        {
            _exportLayout = _exportLayout with { Commands = new CommandLayout(0, 0, 0, [], commands.Commands) };
            PlanDirectTargets(roots);
            return;
        }

        var root = roots.Children.FirstOrDefault(r => r.Name == CommandMailbox.Root);
        if (root is null || MirrorSize(root) is not { } size) return;
        var cells = new List<(string Name, int Byte, int? Bit)>();
        MirrorCells(root, "", 0, cells);
        var at = cells.ToDictionary(c => c.Name, c => c.Byte, StringComparer.Ordinal);
        var mailboxes = ImmutableArray.CreateBuilder<MailboxLayout>();
        foreach (var name in commands.Mailboxes)
        {
            var node = root.Children.Single(c => c.Name == name);
            var offset = at[$"~{name}~{CommandMailbox.Ack}"];
            var members = node.Children.ToImmutableDictionary(c => c.Name, c => at[$"~{name}~{c.Name}"] - offset, StringComparer.Ordinal);
            mailboxes.Add(new MailboxLayout(name, offset, members));
        }

        _exportLayout = _exportLayout with
        {
            Commands = new CommandLayout(size, MirrorElementSize(root.Children[0])!.Value, commands.Arguments, mailboxes.ToImmutable(), commands.Commands),
        };
        PlanDirectTargets(roots);
    }

    /// <summary>
    /// D-106: map symbols of the values the clients write themselves. Several values need one contiguous range by the layout rule;
    /// otherwise the command needs the dispatcher and <see cref="XProBackend"/> lowers the program again. <c>takt mosaic-verify</c> checks both against the map.
    /// </summary>
    private void PlanDirectTargets(MirrorNode roots)
    {
        var layout = _exportLayout!.Commands!;
        var cells = new List<(string Name, int Byte, int? Bit)>();
        foreach (var root in roots.Children.Where(r => MirrorSize(r) is not null)) MirrorCells(root, root.Name, 0, cells);
        var mirror = cells.ToDictionary(c => c.Name, c => (c.Byte, c.Bit), StringComparer.Ordinal);
        var direct = ImmutableDictionary.CreateBuilder<int, ImmutableArray<DirectTarget>>();
        var table = layout.Commands.ToBuilder();
        for (var i = 0; i < table.Count; i++)
        {
            if (table[i].Direct is not { IsDefault: false } values) continue;
            if (DirectTargets(values, mirror) is { } targets) direct.Add(table[i].Id, targets);
            else table[i] = table[i] with { Direct = default, DispatchReason = CommandEntry.Scattered };
        }

        _exportLayout = _exportLayout with { Commands = layout with { Commands = table.ToImmutable(), Direct = direct.ToImmutable() } };
    }

    private ImmutableArray<DirectTarget>? DirectTargets(ImmutableArray<IrDirectValue> values, Dictionary<string, (int Byte, int? Bit)> mirror)
    {
        var targets = new List<(DirectTarget Target, string? Area, int Byte)>();
        foreach (var value in values)
        {
            if (MapPlace(value.Place) is not { } at) return null;
            var (area, position) = Position(value.Place, mirror);
            targets.Add((new DirectTarget(at.Symbol, StType(value.Place.Type, default), at.Offset, at.Bit, value.Parameter,
                value.Constant is bool flag ? flag ? 1 : 0 : value.Constant is { } constant ? System.Convert.ToDouble(constant, System.Globalization.CultureInfo.InvariantCulture) : null),
                area, position));
        }

        if (targets.Count == 1) return [targets[0].Target];
        targets = [.. targets.OrderBy(t => t.Byte)];
        for (var i = 0; i < targets.Count; i++)
        {
            if (targets[i].Area is null || targets[i].Area != targets[0].Area
                || i > 0 && targets[i].Byte != targets[i - 1].Byte + ExportCatalog.SizeOf(targets[i - 1].Target.Type)) return null;
        }

        var size = targets[^1].Byte + ExportCatalog.SizeOf(targets[^1].Target.Type) - targets[0].Byte;
        return size <= ExportReport.EpsnetFrame ? [.. targets.Select(t => t.Target)] : null;
    }

    /// <summary>The map symbol of a fixed place; a member of a full block (D-091) is the block with the place inside it.</summary>
    private (string Symbol, int? Offset, int? Bit)? MapPlace(IrPlace place)
    {
        switch (place)
        {
            case IrRootPlace:
                return (XProNames.RootInstance, null, null);
            case IrGlobalPlace global:
                return (_names.Global(global.Name), null, null);
            case IrExternPlace external:
                return (external.PlcSymbol, null, null);
            // The block is one array of bytes, so an element of it is an offset, not an index.
            case IrPublicPlace { Type: IrStructType { IsData: false } instance, Path: [.., { Index: { } element }] } block:
                return _layout.OfInstance(instance.Name) is { } one
                    ? (PublicOperand(block.Path.SetItem(block.Path.Length - 1, new PathSegment(block.Path[^1].Name))), element * one.Size, null) : null;
            case IrPublicPlace { Type: IrStructType { IsData: false } or IrArrayType { Element: IrStructType { IsData: false } } } block:
                return (PublicOperand(block.Path), 0, null);
            case IrPublicPlace cell:
                return (PublicOperand(cell.Path), null, null);
            case IrFieldPlace field when MapPlace(field.Base) is { } owner:
                if (owner.Offset is not { } start) return ($"{owner.Symbol}~{MemberName(field)}", null, null);
                if (field.Base.Type is not IrStructType { IsIec: false } type
                    || (type.IsData ? _layout.Of(type.Name) : _layout.OfInstance(type.Name))?.Members.TryGetValue(field.Field, out var member) != true)
                    return null;
                return (owner.Symbol, start + member.Byte, member.Bit);
            case IrElementPlace { Index: IrConst { Value: long index }, Array.Type: IrArrayType array } element when MapPlace(element.Array) is { } owner:
                if (owner.Offset is not { } first) return ($"{owner.Symbol}[{Num(index)}]", null, null);
                if (array.Element is IrScalarType { Kind: IrScalar.Bool }) return (owner.Symbol, first + (int)index / 8, (int)index % 8);
                return _layout.InstanceSizeOf(array.Element) is { } stride ? (owner.Symbol, first + (int)index * stride, null) : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Where a value lies relative to its neighbours: values of the same area have comparable positions. A run of members between two
    /// members of unknown size (or bools) is an area of its own, so the rest of the instance needs no verified layout.
    /// </summary>
    private (string? Area, int Byte) Position(IrPlace place, Dictionary<string, (int Byte, int? Bit)> mirror)
    {
        if (MapPlace(place) is not { } at) return (null, 0);
        if (at.Offset is { } offset) return (at.Symbol, offset);
        if (place is IrPublicPlace cell)
            return mirror.TryGetValue(cell.Path[0].Name + MirrorName(cell.Path), out var position) ? (cell.Path[0].Name, position.Byte) : (null, 0);
        if (place is not IrFieldPlace { Base.Type: IrStructType { IsIec: false } type } member || !_structs.TryGetValue(type.Name, out var owner))
            return (null, 0);
        var (run, sum) = (0, 0);
        foreach (var field in owner.Fields)
        {
            var size = field.Type is IrScalarType { Kind: IrScalar.Bool } ? null : _layout.InstanceSizeOf(field.Type);
            if (field.Name == member.Field) return size is null ? (null, 0) : ($"{MapPlace(member.Base)?.Symbol}#{run}", sum);
            (run, sum) = size is { } bytes ? (run, sum + bytes) : (run + 1, 0);
        }

        return (null, 0);
    }

    private sealed class PathComparer : IEqualityComparer<ImmutableArray<PathSegment>>
    {
        public static readonly PathComparer Instance = new();

        public bool Equals(ImmutableArray<PathSegment> x, ImmutableArray<PathSegment> y) => x.SequenceEqual(y);

        public int GetHashCode(ImmutableArray<PathSegment> p) => p.Length == 0 ? 0 : HashCode.Combine(p.Length, p[^1].Name);
    }

    /// <summary>D-091: declarations of the layout instances of full blocks (with the root, after the instance layouts).</summary>
    private string LayoutInstanceDeclarations() => string.Concat(_layoutInstances.Select(p =>
        $"\n#reg {_names.Struct(p.Key)} {p.Value}   ; layout instance of {p.Key}: checked against the map, never used (D-091)"));

    /// <summary>Name of a cell below its root as <see cref="MirrorCells"/> spells it (<c>~fast~House~lights[1]~on</c>).</summary>
    private static string MirrorName(ImmutableArray<PathSegment> path) =>
        string.Concat(path.Skip(1).Select(s => s.Index is { } i ? $"~{s.Name}[{Num(i)}]" : $"~{s.Name}"));
}
