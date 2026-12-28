using System.Collections.Immutable;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// Shared web / Home Assistant export, strategy <c>split</c> (D-089, extension of D-034, variant C of X18): the readable properties of the
/// exported instances live in the cells of one ST global, <see cref="ExportLayout.Root"/>, one segment after another, each with an
/// 8-byte header. A property whose getter returns a stored field is that field: the field becomes indirect (the instance keeps a pointer to
/// its cell, as a [Public] field); the cells of instances that are not exported lie in <see cref="ExportLayout.PrivateRoot"/>, outside
/// the read range. Computed getters, ports and fields stored elsewhere are copied into their cells at the end of the cycle (P 64), then
/// every segment advances its change marker once per period. Without exported instances nothing of this exists.
/// Strategy <c>full</c> (D-091): the exported declaration itself (the instance, or the whole component array) moves into its segment
/// as one block, the member <see cref="FullBlockMember"/>; its owner keeps a pointer to it (D-034 for a whole instance), so the client
/// reads the stored data of the instance directly. Properties not stored in the block are materialized into cells right after it.
/// </summary>
public sealed partial class IrLowering
{
    /// <summary>Fields stored in an export cell (their instances hold a pointer); disjoint from the [Public] indirect fields.</summary>
    private readonly HashSet<FieldSymbol> _exportIndirect = [];

    /// <summary>Header and data cells of the export root, then the cells of the private root, in layout order.</summary>
    private readonly List<IrPublicCell> _exportCells = [];

    /// <summary>Pointer bindings of indirect export fields: instance path (from the program), field, cell.</summary>
    private readonly List<(ImmutableArray<PathSegment> Instance, FieldSymbol Field, IrPublicCell Cell)> _exportBindings = [];

    private sealed record ExportRead(IrExportProperty Property, ImmutableArray<PathSegment> Receiver, PropertySource? Source,
        MethodSymbol? Getter, SourceSpan Location);

    private readonly List<ExportRead> _exportProperties = [];
    private readonly List<(IrExportSegment Segment, IrGlobalPlace? Last)> _exportSegments = [];
    private readonly List<string> _cycleFinal = [];
    private IrExport? _export;

    /// <summary>D-091: name of the block of a <c>full</c> declaration below its path in the segment (no property is called so).</summary>
    internal const string FullBlockMember = "self";

    /// <summary>D-091: blocks of <c>full</c> declarations by declaration symbol, in layout order.</summary>
    private readonly Dictionary<string, (IrPublicCell Cell, string Segment, ImmutableArray<PathSegment> Owner, FieldSymbol Field, List<string> Elements)>
        _fullBlocks = new(StringComparer.Ordinal);

    private static ImmutableArray<PathSegment> ExportPath(params string[] names) => [.. names.Select(n => new PathSegment(n))];

    private static IrPublicPlace MarkPlace(string segment) =>
        new(ExportPath(ExportLayout.Root, segment, ExportLayout.MarkMember), new IrScalarType(IrScalar.UShort));

    /// <summary>Plans the export before any layout is lowered: which fields become indirect and where every cell lies.</summary>
    private void PlanExport()
    {
        var devices = _c.DeviceExports;
        if (_c.Program is not { } program) return;
        var options = _c.Options.Export;
        var contracts = _c.ContractBindings;
        // A field's representation belongs to its type. Work it out before resolving any Full block of that type.
        foreach (var instance in devices.Instances.Where(i => EffectiveStrategy(i.Device.Strategy, options) == ExportStrategy.Split))
        foreach (var property in instance.Device.States)
            if (property.Source?.Member is FieldSymbol field && !_publics.IndirectFields.Contains(field))
                _exportIndirect.Add(field);
        if (contracts is not null)
            foreach (var instance in contracts.Exposures.Where(i => EffectiveStrategy(i.Strategy, options) == ExportStrategy.Split))
            foreach (var property in instance.Entities.SelectMany(entity => entity.Properties.Values))
                if (PropertyStorage(property.Member)?.Member is FieldSymbol field && CanSplitField(field))
                    _exportIndirect.Add(field);
        var data = options.Segments.ToDictionary(s => s.Name, _ => new List<IrPublicCell>(), StringComparer.Ordinal);
        var direct = new Dictionary<(string Instance, FieldSymbol Field), IrPublicCell>();
        foreach (var instance in devices.Instances)
        {
            var device = instance.Device;
            var strategy = EffectiveStrategy(device.Strategy, options);
            if (strategy == ExportStrategy.Full)
            {
                PlanFull(instance, options, data, direct);
                continue;
            }

            foreach (var property in device.States)
            {
                var segment = instance.SegmentOf(property) ?? options.Segments[0].Name;
                var type = MapType(property.Type!, property.Location);
                var path = ExportPath(ExportLayout.Root, segment).AddRange(instance.Path).Add(new PathSegment(property.Name));
                var cell = new IrPublicCell(path, type, false, false, property.Location);
                ExportStorage storage;
                switch (property.Source)
                {
                    case { Kind: PropertySourceKind.Field, Member: FieldSymbol f } when !_publics.IndirectFields.Contains(f):
                        if (direct.TryGetValue((instance.Symbol, f), out var shared))
                        {
                            // a second property of the same field: the same cell when it is in the same segment, else a copy
                            if (shared.Path[1].Name == segment)
                            {
                                cell = shared;
                                storage = ExportStorage.Field;
                                break;
                            }

                            storage = ExportStorage.FieldCopy;
                            break;
                        }

                        direct[(instance.Symbol, f)] = cell;
                        _exportIndirect.Add(f);
                        storage = ExportStorage.Field;
                        break;
                    case { Kind: PropertySourceKind.Field }:
                        // D-034 keeps the cell of a [Public] / Home Assistant field and its .pub symbol: the export gets a copy
                        storage = ExportStorage.FieldCopy;
                        break;
                    case { Kind: PropertySourceKind.Port, Member: PortSymbol { CanBeComputed: false } }:
                        storage = ExportStorage.Port;
                        break;
                    default:
                        storage = ExportStorage.Getter;
                        break;
                }

                if (!data[segment].Contains(cell)) data[segment].Add(cell);   // a shared cell is there already

                _exportProperties.Add(new ExportRead(new IrExportProperty(instance.Symbol, property.Name, segment, cell.Path, type, storage,
                    instance.Targets), instance.Path, property.Source, property.Getter, property.Location));
            }
        }

        if (contracts is not null) PlanContractReads(contracts, options, data, direct);
        if (_exportProperties.Count == 0 && _fullBlocks.Count == 0)
        {
            if (contracts is null || !contracts.Exposures.Any(instance => instance.Entities.Any(entity => entity.Commands.Count > 0))) return;
            // Command-only exports still carry the revision and a minimal DATA block.
            data[options.Segments[0].Name].Add(new IrPublicCell(ExportPath(ExportLayout.Root, options.Segments[0].Name, "commands"),
                new IrScalarType(IrScalar.Byte), false, false));
        }

        foreach (var root in _publics.Cells.Select(c => c.Path[0].Name).Distinct(StringComparer.Ordinal))
        {
            if (IecNameComparer.Instance.Equals(root, ExportLayout.Root) || IecNameComparer.Instance.Equals(root, ExportLayout.PrivateRoot))
            {
                Error(_publics.Cells.First(c => c.Path[0].Name == root).Location, $"the published name '{root}', which is the export root (D-089)");
            }
        }

        var segments = ImmutableArray.CreateBuilder<IrExportSegment>();
        foreach (var options1 in options.Segments)
        {
            var cells = data[options1.Name];
            if (cells.Count == 0) continue;   // a segment without data does not exist
            var segment = new IrExportSegment(options1.Name, options1.Period);
            var ushortType = new IrScalarType(IrScalar.UShort);
            foreach (var (member, header) in new[]
                     {
                         (ExportLayout.MarkMember, IrExportHeader.Mark), (ExportLayout.LengthMember, IrExportHeader.Length),
                         (ExportLayout.TagMember, IrExportHeader.Tag), (ExportLayout.InnerLengthMember, IrExportHeader.InnerLength),
                     })
            {
                _exportCells.Add(new IrPublicCell(ExportPath(ExportLayout.Root, segment.Name, member), ushortType, false, false) { Header = header });
            }

            _exportCells.AddRange(cells);
            var last = segment.Period > 0 ? new IrGlobalPlace($"<export.{segment.Name}.last>", IrTypes.UInt) : null;
            _exportSegments.Add((segment, last));
            segments.Add(segment);
        }

        // Every instance of a type with an indirect export field needs a cell: its exported one, else one in the private root.
        PublicExports.Walk(program, [new PathSegment(program.PublicRootName)], [], (field, path) =>
        {
            if (!_exportIndirect.Contains(field)) return;
            var instance = path.RemoveAt(path.Length - 1);
            if (!direct.TryGetValue((PublicExports.Format(instance), field), out var cell))
            {
                cell = new IrPublicCell(ExportPath(ExportLayout.PrivateRoot).AddRange(path), MapType(field.Type, field.Location), false, false,
                    field.Location);
                _exportCells.Add(cell);
            }

            _exportBindings.Add((instance, field, cell));
        });

        _export = new IrExport(segments.ToImmutable(), [.. _exportProperties.Select(r => r.Property)])
        {
            Instances = [.. _fullBlocks.Select(b => new IrExportInstance(b.Key, b.Value.Segment, b.Value.Cell.Path, b.Value.Cell.Type,
                ElementType(b.Value.Field.Type).FullName, [.. b.Value.Elements]))],
        };
    }

    private static ExportStrategy EffectiveStrategy(ExportStrategy strategy, ExportOptions options) =>
        strategy == ExportStrategy.ProjectDefault ? options.Strategy : strategy;

    private static ComponentTypeSymbol ElementType(TypeSymbol type) =>
        type as ComponentTypeSymbol ?? (ComponentTypeSymbol)((ArrayTypeSymbol)type).Element;

    /// <summary>
    /// D-091, strategy <c>full</c>: the first instance of a declaration moves the declaration (the instance, or the whole component
    /// array, so that the elements keep their stride) into its segment as the block <c>TaktExport.segment.path.self</c>; the field
    /// becomes indirect and its owner binds the pointer in P 58. A property read from a stored field of the instance is that field inside
    /// the block (no copy, no cell). A property that has no storage in the block – a computed getter, a port, a [Public] / Home Assistant
    /// field whose value lives in the mirror (D-034, the block holds only its pointer) – is materialized into a cell right after the
    /// block at the end of the cycle, as with <c>split</c>; the layout reports it by its storage, never silently.
    /// </summary>
    private void PlanFull(DeviceInstance instance, ExportOptions options, Dictionary<string, List<IrPublicCell>> data,
        Dictionary<(string Instance, FieldSymbol Field), IrPublicCell> direct)
    {
        var declaration = instance.Declaration;
        var element = instance.Path[^1].Index;
        var container = FullContainer(instance.Path, declaration);
        var block = PlanFullBlock(declaration, instance.Path, instance.Segment ?? instance.Device.Segment ?? options.Segments[0].Name,
            instance.Location, data, direct);
        block.Elements.Add(instance.Symbol);
        foreach (var property in instance.Device.States)
        {
            var type = MapType(property.Type!, property.Location);
            if (property.Name == FullBlockMember) Error(property.Location, $"a property called '{FullBlockMember}' with export strategy 'full' (D-091)");
            if (property.Source is { Kind: PropertySourceKind.Field, Member: FieldSymbol f } && !IsIndirect(f))
            {
                _exportProperties.Add(new ExportRead(new IrExportProperty(instance.Symbol, property.Name, block.Segment, block.Cell.Path, type,
                    ExportStorage.Field, instance.Targets, Full: true, Element: element, Member: f.Name), instance.Path, property.Source,
                    property.Getter, property.Location));
                continue;
            }

            var storage = property.Source switch
            {
                { Kind: PropertySourceKind.Field } => ExportStorage.FieldCopy,
                { Kind: PropertySourceKind.Port, Member: PortSymbol { CanBeComputed: false } } => ExportStorage.Port,
                _ => ExportStorage.Getter,
            };
            var path = ExportPath(ExportLayout.Root, block.Segment).AddRange(container).Add(new PathSegment(property.Name, element));
            var copy = new IrPublicCell(path, type, false, false, property.Location);
            data[block.Segment].Add(copy);
            _exportProperties.Add(new ExportRead(new IrExportProperty(instance.Symbol, property.Name, block.Segment, path, type, storage,
                instance.Targets, Full: true, Element: element), instance.Path, property.Source, property.Getter, property.Location));
        }
    }

    private static ImmutableArray<PathSegment> FullContainer(ImmutableArray<PathSegment> path, FieldSymbol declaration) =>
        declaration.Type is ArrayTypeSymbol ? path.SetItem(path.Length - 1, new PathSegment(path[^1].Name)) : path;

    private (IrPublicCell Cell, string Segment, List<string> Elements) PlanFullBlock(FieldSymbol declaration,
        ImmutableArray<PathSegment> path, string segment, SourceSpan location, Dictionary<string, List<IrPublicCell>> data,
        Dictionary<(string Instance, FieldSymbol Field), IrPublicCell> direct)
    {
        var container = FullContainer(path, declaration);
        var key = PublicExports.Format(container);
        if (!_fullBlocks.TryGetValue(key, out var block))
        {
            var cell = new IrPublicCell(ExportPath(ExportLayout.Root, segment).AddRange(container).Add(new PathSegment(FullBlockMember)),
                MapType(declaration.Type, declaration.Location), false, false, location);
            var owner = container.RemoveAt(container.Length - 1);
            block = (cell, segment, owner, declaration, []);
            _fullBlocks.Add(key, block);
            data[segment].Add(cell);
            _exportIndirect.Add(declaration);
            direct[(PublicExports.Format(owner), declaration)] = cell;
        }

        return (block.Cell, block.Segment, block.Elements);
    }

    /// <summary>The place of a static instance from the program: <c>this</c> of the program, then its members and elements.</summary>
    private (IrPlace Place, ComponentTypeSymbol Type) InstancePlace(ComponentTypeSymbol program, ImmutableArray<PathSegment> path) =>
        InstancePlace(new IrThisPlace(new IrStructType(program.FullName)), program, path.Skip(1));

    private (IrPlace Place, ComponentTypeSymbol Type) InstancePlace(IrPlace place, ComponentTypeSymbol owner, IEnumerable<PathSegment> path)
    {
        foreach (var segment in path)
        {
            var field = owner.Fields.Single(f => f.Name == segment.Name);
            switch (field.Type)
            {
                // through FieldPlace: an instance of strategy full lies in its export block, its owner holds a pointer (D-091)
                case ComponentTypeSymbol child:
                    place = FieldPlace(place, field, field.Location);
                    owner = child;
                    break;
                case ArrayTypeSymbol { Element: ComponentTypeSymbol child }:
                    place = Element(FieldPlace(place, field, field.Location), segment.Index ?? 0, new IrStructType(child.FullName));
                    owner = child;
                    break;
                default:
                    throw new InvalidOperationException($"'{PublicExports.Format([.. path])}' is not a static instance path");
            }
        }

        return (place, owner);
    }

    /// <summary>
    /// P 58 (program init, after the [Public] bindings): pointers of indirect export fields to their cells, then the first value of
    /// every change marker. The marker starts at its clock value, the number of its periods since a fixed origin of the real-time
    /// clock modulo 65 536: while the program runs the marker stays locked to that value (P 64, <see cref="LowerExportEnd"/>), so after
    /// a restart (warm or cold, any build) taking at least a period the new start lies after every marker issued before it, and a
    /// client or the cache of the web server that saw a marker before the restart is not given the same marker with other data
    /// (D-089). The millisecond counter is no source for it: after a cold start it is almost the same every time.
    /// </summary>
    private void BindExportCells(ImmutableArray<IrStmt>.Builder body, ComponentTypeSymbol program)
    {
        if (_export is null) return;
        var bindings = _exportBindings.Where(b => !IsFullBlock(b.Field)).Select(b => (InstancePlace(program, b.Instance).Place, b.Field, b.Cell)).ToList();
        for (var i = 0; i < bindings.Count;)
        {
            // O15: a run of instances of one type
            var type = bindings[i].Field.Owner;
            var instances = new List<(IrPlace, ImmutableArray<IrStmt>)>();
            while (i < bindings.Count && ReferenceEquals(bindings[i].Field.Owner, type))
            {
                var place = bindings[i].Place;
                var statements = ImmutableArray.CreateBuilder<IrStmt>();
                for (; i < bindings.Count && ReferenceEquals(bindings[i].Field.Owner, type) && bindings[i].Place.Equals(place); i++)
                {
                    var (_, field, cell) = bindings[i];
                    statements.Add(new IrAssign(new IrFieldPlace(place, field.Name, new IrPointerType(cell.Type)), new IrAddressOf(new IrPublicPlace(cell.Path, cell.Type))));
                }

                instances.Add((place, statements.ToImmutable()));
            }

            if (type is ComponentTypeSymbol component) AddInstances(body, component, instances);
            else foreach (var (_, statements) in instances) body.AddRange(statements);
        }

        var now = new IrLoad(new IrExternPlace(FunctionLowering.Counter1Ms, IrTypes.UInt));
        foreach (var (segment, last) in _exportSegments)
        {
            var mark = MarkPlace(segment.Name);
            body.Add(new IrAssign(mark, ClockMark(program, segment.Period, mark.Type)));
            if (last is not null) body.Add(new IrAssign(last, now));
        }

        // D-090: the arguments of every mailbox start empty (NaN), as after a served command, so that an argument the first command
        // after a restart does not write is refused (result 4) instead of being taken as 0 (block 7: they were 0 after a restart)
        foreach (var client in _mailboxes)
        {
            body.Add(new IrAssign(MailboxPlace(client, CommandMailbox.Boot, IrTypes.UInt),
                new IrBinary(IrBinaryOp.Add, Clock(program, 1, int.MaxValue), new IrConst(IrTypes.UInt, 1L), IrTypes.UInt)));
            body.Add(new IrAssign(MailboxPlace(client, CommandMailbox.Ticket, IrTypes.UInt), new IrConst(IrTypes.UInt, 1L)));
            for (var i = 0; i < _commandArguments; i++)
            {
                body.Add(new IrAssign(MailboxPlace(client, CommandMailbox.Argument(i), IrTypes.Double), D(double.NaN)));
            }
        }
    }

    private bool IsFullBlock(FieldSymbol field) => field.Type is ComponentTypeSymbol or ArrayTypeSymbol { Element: ComponentTypeSymbol };

    /// <summary>
    /// D-091, P 58 before every other binding: the owners of <c>full</c> declarations point to their blocks, outer before inner
    /// (the walk is preorder), so every later path through such an instance – [Public] cells, split cells, initializers – reaches it.
    /// </summary>
    private void BindFullBlocks(ImmutableArray<IrStmt>.Builder body, ComponentTypeSymbol program)
    {
        if (_export is null) return;
        foreach (var (instance, field, cell) in _exportBindings.Where(b => IsFullBlock(b.Field)))
        {
            var (place, _) = InstancePlace(program, instance);
            body.Add(new IrAssign(new IrFieldPlace(place, field.Name, new IrPointerType(cell.Type)), new IrAddressOf(new IrPublicPlace(cell.Path, cell.Type))));
        }
    }

    private static IrExpr D(double value) => new IrConst(IrTypes.Double, value);

    /// <summary>The clock value of a marker: whole periods (1 ms for period 0) of the real-time clock since its fixed origin, modulo 65 536.</summary>
    private static IrExpr ClockMark(ComponentTypeSymbol program, int period, IrType type) =>
        new IrConvert(Clock(program, Math.Max(period, 1), 65536), type, Explicit: true);

    private static string ClockName(ComponentTypeSymbol program) => $"{program.FullName}.<clock>";

    private static IrCall Clock(ComponentTypeSymbol program, long unit, long modulus) => new(ClockName(program),
        new IrThisPlace(new IrStructType(program.FullName)), [new IrConst(IrTypes.UInt, unit), new IrConst(IrTypes.UInt, modulus)], IrTypes.UInt);

    /// <summary>
    /// Whole units (in ms) of the real-time clock since its fixed origin, modulo <c>modulus</c> (at most 2^31 − 1). One routine for every
    /// marker and mailbox; it reads the clock once, so the remainder is always in range.
    /// </summary>
    private void LowerClock(ComponentTypeSymbol program)
    {
        if (_export is null) return;
        var name = ClockName(program);
        var units = new IrLocalPlace("units", IrTypes.Double);
        IrExpr Parameter(string parameter) => new IrConvert(new IrLoad(new IrParamPlace(name, parameter, IrTypes.UInt)), IrTypes.Double);
        IrExpr Whole(IrExpr a, IrExpr b) => new IrUnary(IrUnaryOp.FloorDouble, new IrBinary(IrBinaryOp.Div, a, b, IrTypes.Double), IrTypes.Double);
        _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.UInt,
            [new IrVariable("unit", IrTypes.UInt), new IrVariable("modulus", IrTypes.UInt)], [new IrVariable(units.Name, units.Type)],
            [
                new IrAssign(units, Whole(ClockMilliseconds(), Parameter("unit"))),
                new IrReturn(new IrConvert(new IrBinary(IrBinaryOp.Sub, new IrLoad(units),
                    new IrBinary(IrBinaryOp.Mul, Whole(new IrLoad(units), Parameter("modulus")), Parameter("modulus"), IrTypes.Double), IrTypes.Double),
                    IrTypes.UInt, Explicit: true)),
            ], SourceSpan.None));
    }

    /// <summary>
    /// Milliseconds of the real-time clock of the PLC (system registers %S6 … %S12, binary, and %SW78) since a fixed origin, as LREAL
    /// (exact below 2^53). Days count as year × 372 + month × 31 + day: increasing, with gaps, which is all the marker needs.
    /// </summary>
    private static IrExpr ClockMilliseconds()
    {
        IrExpr S(string register) => new IrConvert(new IrLoad(new IrExternPlace(register, new IrScalarType(IrScalar.Byte))), IrTypes.Double);
        IrExpr Mul(IrExpr a, double b) => new IrBinary(IrBinaryOp.Mul, a, D(b), IrTypes.Double);
        IrExpr Add(IrExpr a, IrExpr b) => new IrBinary(IrBinaryOp.Add, a, b, IrTypes.Double);
        var days = Add(Add(Mul(S(ClockYear), 372), Mul(S(ClockMonth), 31)), S(ClockDay));
        var hours = Add(Mul(days, 24), S(ClockHour));
        var minutes = Add(Mul(hours, 60), S(ClockMinute));
        var seconds = Add(Mul(minutes, 60), S(ClockSecond));
        var milliseconds = new IrConvert(new IrLoad(new IrExternPlace(ClockMillisecond, new IrScalarType(IrScalar.UShort))), IrTypes.Double);
        return Add(Mul(seconds, 1000), milliseconds);
    }

    /// <summary>System registers of the real-time clock (SysLib TSYSTEM_S, binary on F2; verified by tests/Integration/test_exportsplit.py).</summary>
    internal const string ClockSecond = "%S6", ClockMinute = "%S7", ClockHour = "%S8", ClockDay = "%S10", ClockMonth = "%S11",
        ClockYear = "%S12", ClockMillisecond = "%SW78";

    /// <summary>Name of the build number the generated code publishes (D-039); the backend declares it with an export.</summary>
    internal const string RevisionSymbol = "TaktRevision";

    /// <summary>
    /// The end of the cycle (P 64): per segment the copies of its properties, then its marker – once per period, after the data it covers
    /// (X19: data first, marker second). The marker is a 16-bit value that wraps; it does not watch writes. On every step it moves by
    /// one, or up to its clock value when that lies ahead (within half the circle): so it changes on every step and stays locked to the
    /// real-time clock instead of falling behind it by the slip of the period timer, and the start after a restart (the clock value,
    /// <see cref="BindExportCells"/>) lies after every marker issued before it, however long the program ran (D-089).
    /// </summary>
    private void LowerExportEnd(ComponentTypeSymbol program)
    {
        if (_export is null) return;
        LowerClock(program);
        var body = ImmutableArray.CreateBuilder<IrStmt>();
        var now = new IrLocalPlace("now", IrTypes.UInt);
        var locals = ImmutableArray.CreateBuilder<IrVariable>();
        if (_exportSegments.Any(s => s.Last is not null))
        {
            locals.Add(new IrVariable(now.Name, now.Type));
            body.Add(new IrAssign(now, new IrLoad(new IrExternPlace(FunctionLowering.Counter1Ms, IrTypes.UInt))));
        }

        var label = 0;
        var clock = new IrLocalPlace("clock", new IrScalarType(IrScalar.UShort));
        locals.Add(new IrVariable(clock.Name, clock.Type));
        // O05: two labels per segment are used below.
        var getters = _c.Options.Optimizations.HasFlag(OptimizationPasses.InlineScalarReturns)
            && _exportProperties.Select(r => r.Getter).FirstOrDefault(g => g is not null) is { } any
                ? new FunctionLowering.ExportReads(this, any, program, 2 * _exportSegments.Count) : null;
        foreach (var (segment, last) in _exportSegments)
        {
            foreach (var read in _exportProperties.Where(r => r.Property.Segment == segment.Name && r.Property.Storage != ExportStorage.Field)
                         .DistinctBy(r => PublicExports.Format(r.Property.Cell)))
            {
                var property = read.Property;
                var cell = new IrPublicPlace(property.Cell, property.Type);
                IrExpr value = read.Source?.Member is GlobalSymbol global
                    ? new IrLoad(ExportGlobalPlace(global))
                    : CopyInstanceValue();

                IrExpr CopyInstanceValue()
                {
                    var (place, _) = InstancePlace(program, read.Receiver);
                    _exported = FindExportedInstance(program, read.Receiver);
                    try
                    {
                        return property.Storage switch
                        {
                            ExportStorage.FieldCopy => new IrLoad(ExportedCell((FieldSymbol)read.Source!.Member!)
                                ?? FieldPlace(place, (FieldSymbol)read.Source!.Member!, read.Location)),
                            ExportStorage.Port => new IrLoad(ExportedPort((PortSymbol)read.Source!.Member!)
                                ?? PortValue(place, (PortSymbol)read.Source!.Member!)),
                            _ => getters?.TryInline(read.Getter!, place, property.Type, body)
                                ?? new IrCall(MethodName(read.Getter!), place, [], property.Type),
                        };
                    }
                    finally
                    {
                        _exported = null;
                    }
                }
                body.Add(new IrAssign(cell, value));
            }

            var mark = MarkPlace(segment.Name);
            IrExpr Wide(IrPlace place) => new IrConvert(new IrLoad(place), IrTypes.UInt);
            var behind = label++;
            IrStmt[] step =
            [
                new IrAssign(mark, new IrConvert(new IrBinary(IrBinaryOp.Add, Wide(mark), new IrConst(IrTypes.UInt, 1L), IrTypes.UInt),
                    mark.Type, Explicit: true)),
                new IrAssign(clock, ClockMark(program, segment.Period, clock.Type)),
                new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt,
                    new IrConvert(new IrConvert(new IrBinary(IrBinaryOp.Sub, Wide(clock), Wide(mark), IrTypes.UInt), mark.Type, Explicit: true),
                        IrTypes.UInt),
                    new IrConst(IrTypes.UInt, 32768L), IrTypes.Bool), behind),
                new IrAssign(mark, new IrLoad(clock)),
                new IrLabel(behind),
            ];
            if (last is null)
            {
                body.AddRange(step);
                continue;
            }

            var skip = label++;
            body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ge,
                new IrBinary(IrBinaryOp.Sub, new IrLoad(now), new IrLoad(last), IrTypes.UInt),
                new IrConst(IrTypes.UInt, (long)segment.Period), IrTypes.Bool), skip));
            body.AddRange(step);
            body.Add(new IrAssign(last, new IrLoad(now)));
            body.Add(new IrLabel(skip));
        }

        if (getters is not null) locals.AddRange(getters.Locals);
        var name = $"{program.FullName}.<export>";
        _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.Void, [], locals.ToImmutable(), body.ToImmutable(),
            SourceSpan.None));
        if (_cycleFinal.Count == 0 && _c.Options.OccupiedIecProcesses.Contains(64))
            _d.Add(SemanticErrors.ProcessAssignment.Create(program.Location, "P64 is already occupied by IEC code (generated export)"));
        _cycleFinal.Add(name);
    }

    /// <summary>The value a (data) port of an instance designates.</summary>
    private IrPlace PortValue(IrPlace instance, PortSymbol port)
    {
        var slot = new IrFieldPlace(instance, port.Name, PortType(port));
        return slot.Type is IrPointerType pointer ? new IrDerefPlace(new IrLoad(slot), pointer.Target) : slot;
    }

    /// <summary>Globals of the export: the time of the last marker increment of every segment with a period.</summary>
    private IEnumerable<IrGlobal> ExportGlobals() =>
        _exportSegments.Where(s => s.Last is not null).Select(s => new IrGlobal(s.Last!.Name, s.Last.Type, false, null, SourceSpan.None));
}
