using System.Collections.Immutable;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.IR;

public sealed partial class IrLowering
{
    private static ImmutableArray<PathSegment> ContractReceiver(ContractExposure instance, ContractEntityBinding entity) =>
        [.. instance.Path, .. entity.Path.Select(field => new PathSegment(field.Name))];

    private static ExportTargets ContractTargets(ContractEntityBinding entity) => entity.Targets;

    private IrPlace ExportGlobalPlace(GlobalSymbol global) =>
        _publics.Globals.TryGetValue(global, out var published)
            ? PublicRoot(published, MapType(global.Type, global.Location))
            : new IrGlobalPlace(global.FullName, MapType(global.Type, global.Location));

    private void PlanContractReads(ContractBindings bindings, ExportOptions options, Dictionary<string, List<IrPublicCell>> data,
        Dictionary<(string Instance, FieldSymbol Field), IrPublicCell> direct)
    {
        var old = _c.DeviceExports.Instances.Select(instance => instance.Declaration).ToHashSet();
        var copies = new Dictionary<(string Receiver, Symbol Source, string Segment), IrPublicCell>();
        var order = options.Segments.Select((s, i) => (s.Name, Rank: (s.Period, i))).ToDictionary(s => s.Name, s => s.Rank);
        var storageName = IecNameComparer.Instance.Equals(_c.Program!.Name, "TaktContractValues") ? "TaktContractValues2" : "TaktContractValues";
        foreach (var instance in bindings.Exposures)
        {
            if (instance.Declaration is FieldSymbol declared && old.Contains(declared))
            {
                Error(instance.Declaration.Location, "contract and profile export of the same instance");
                continue;
            }

            var strategy = EffectiveStrategy(instance.Strategy, options);
            var full = strategy == ExportStrategy.Full;
            var defaultSegment = instance.Segment ?? options.Segments[0].Name;
            var sourceMembers = instance.Entities.SelectMany(entity => entity.Properties.Select(property =>
                (Entity: entity, Key: property.Key, Binding: property.Value, Source: PropertyStorage(property.Value.Member)))).ToArray();
            var own = instance.Declaration as FieldSymbol;
            var block = full && own?.Type is ComponentTypeSymbol or ArrayTypeSymbol { Element: ComponentTypeSymbol } && sourceMembers.Length > 0
                ? PlanFullBlock(own!, [.. instance.Path], sourceMembers
                    .Where(p => p.Entity.Path.Count == 0 && p.Source is { Kind: PropertySourceKind.Field, Member: FieldSymbol field } && !IsIndirect(field))
                    .Select(p => p.Binding.Segment ?? defaultSegment).DefaultIfEmpty(defaultSegment).MinBy(segment => order[segment])!,
                    own!.Location, data, direct)
                : ((IrPublicCell Cell, string Segment, List<string> Elements)?)null;

            var symbol = ContractCatalog.InstanceTransport(instance.Id);
            block?.Elements.Add(symbol);
            if (instance.Inputs is { } inputs) PlanInputs(instance, inputs, defaultSegment, storageName, data, direct);
            foreach (var (entity, name, property, source) in sourceMembers)
            {
                var location = property.Member.Location;
                var getter = (property.Member as PropertySymbol)?.Getter;
                var segment = property.Segment ?? defaultSegment;
                var receiver = ReferenceEquals(property.Member, own) ? instance.Path.Take(instance.Path.Count - 1).ToImmutableArray()
                    : ContractReceiver(instance, entity);
                var receiverKey = PublicExports.Format(receiver);
                var key = ContractCatalog.MemberTransport(entity.Key, name);
                var type = MapType(property.Value.Type, location);
                var targets = ContractTargets(entity);

                if (block is { } stored && entity.Path.Count == 0 && source is { Kind: PropertySourceKind.Field, Member: FieldSymbol field }
                    && !IsIndirect(field))
                {
                    _exportProperties.Add(new ExportRead(new IrExportProperty(symbol, key, stored.Segment, stored.Cell.Path, type,
                        ExportStorage.Field, targets, Full: true, Element: instance.Path[^1].Index, Member: field.Name), receiver, source, getter, location));
                    continue;
                }

                var path = ExportPath(ExportLayout.Root, segment, storageName, "v" + _exportProperties.Count);
                var cell = new IrPublicCell(path, type, false, false, location);
                var storage = source?.Kind switch
                {
                    PropertySourceKind.Field => ExportStorage.FieldCopy,
                    PropertySourceKind.Port when source.Member is PortSymbol { CanBeComputed: false } => ExportStorage.Port,
                    _ => ExportStorage.Getter,
                };
                if (!full && source is { Member: FieldSymbol splitField } && CanSplitField(splitField))
                {
                    if (!direct.TryGetValue((receiverKey, splitField), out var shared))
                    {
                        direct.Add((receiverKey, splitField), cell);
                        _exportIndirect.Add(splitField);
                        storage = ExportStorage.Field;
                    }
                    else if (shared.Path[1].Name == segment)
                    {
                        cell = shared;
                        storage = ExportStorage.Field;
                    }
                }

                if (storage != ExportStorage.Field)
                {
                    var copyKey = (receiverKey, (Symbol?)source?.Member ?? getter ?? property.Member, segment);
                    if (!copies.TryAdd(copyKey, cell)) cell = copies[copyKey];
                }
                if (!data[segment].Contains(cell)) data[segment].Add(cell);
                _exportProperties.Add(new ExportRead(new IrExportProperty(symbol, key, segment, cell.Path, type, storage,
                    targets, Full: full), receiver, source, getter, location));
            }
        }
    }

    /// <summary>
    /// D-105: the cells of the inputs lie next to each other in declaration order, the mark after them, so that Home Assistant writes
    /// them with one request. The readable properties planned later use these cells.
    /// </summary>
    private void PlanInputs(ContractExposure instance, ContractInputBlock inputs, string segment, string storageName,
        Dictionary<string, List<IrPublicCell>> data, Dictionary<(string Instance, FieldSymbol Field), IrPublicCell> direct)
    {
        var receiver = instance.Path.ToImmutableArray();
        var key = PublicExports.Format(receiver);
        foreach (var field in inputs.Values.Select(v => v.Field).Append(inputs.Mark))
        {
            var cell = new IrPublicCell(ExportPath(ExportLayout.Root, segment, storageName, "i" + _inputCells++), MapType(field.Type, field.Location),
                false, false, field.Location);
            if (!CanSplitField(field) || !direct.TryAdd((key, field), cell))
            {
                Error(field.Location, "an [Input] field stored outside the export");
                return;
            }

            _exportIndirect.Add(field);
            data[segment].Add(cell);
            if (ReferenceEquals(field, inputs.Mark))
                _exportProperties.Add(new ExportRead(new IrExportProperty(ContractCatalog.InstanceTransport(instance.Id), ContractCatalog.InputMarkTransport,
                    segment, cell.Path, cell.Type, ExportStorage.Field, ExportTargets.HomeAssistant), receiver,
                    new PropertySource(PropertySourceKind.Field, field), null, field.Location));
        }
    }

    private int _inputCells;

    private bool CanSplitField(FieldSymbol field) => !_publics.IndirectFields.Contains(field)
        && !field.Owner.Attributes.Any(a => a.Name.FullName == Binding.SemanticAnalyzer.IecExportAttribute);

    private static PropertySource? PropertyStorage(Symbol member) => member switch
    {
        VariableSymbol variable => new PropertySource(PropertySourceKind.Field, variable),
        PropertySymbol { Getter.Owner: ComponentTypeSymbol owner } property => DeviceExports.SourceOf(owner, property),
        _ => null,
    };
}
