using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// Web views (D-041): packed state fields and one command channel for a web page, generated from a page description.
/// Every view becomes two methods of the program: the command dispatcher (called before <c>program.Takt()</c>) and the
/// packing of states (called after it). The fields are cells of the PUBLIC mirror (D-034).
/// </summary>
public sealed partial class IrLowering
{
    public static readonly DiagnosticDescriptor WebViewError =
        new("TK5012", DiagnosticSeverity.Error, "web view '{0}': {1}");

    private static readonly Regex Identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
    private static readonly Regex PathSegmentText = new(@"^([A-Za-z_][A-Za-z0-9_]*)(?:\[(\d+)\])?$", RegexOptions.CultureInvariant);

    private readonly List<IrPublicCell> _webCells = [];
    private readonly List<string> _cycleBefore = [];
    private readonly List<string> _cycleAfter = [];
    private readonly List<WebViewLayout> _webLayouts = [];

    /// <summary>A resolved symbol: where it is, its Takt type, whether it can be written, and the component it is.</summary>
    private sealed record WebTarget(IrPlace Place, TypeSymbol Type, bool Writable);

    private void LowerWebViews(IReadOnlyList<WebViewSpec> views, ComponentTypeSymbol program)
    {
        var roots = new HashSet<string>(IecNameComparer.Instance);
        foreach (var cell in _publics.Cells) roots.Add(cell.Path[0].Name);
        foreach (var cell in _exportCells) roots.Add(cell.Path[0].Name);   // D-089: TaktExport, TaktExportPrivate
        foreach (var cell in _commandCells) roots.Add(cell.Path[0].Name);   // D-090: TaktCommand
        foreach (var view in views)
        {
            var at = new SourceSpan(view.File, 1, 1, 1, 1, 0, 0);
            void Fail(string message) => _d.Add(WebViewError.Create(at, view.Name, message));
            foreach (var root in new[] { view.Name, view.Command })
            {
                if (!Identifier.IsMatch(root) || root.Contains("__", StringComparison.Ordinal)) Fail($"'{root}' is not a valid symbol name");
                else if (!roots.Add(root)) Fail($"the name '{root}' is already published");
            }

            LowerWebView(view, program, at, Fail);
        }
    }

    private void LowerWebView(WebViewSpec view, ComponentTypeSymbol program, SourceSpan at, Action<string> fail)
    {
        var groupNames = new HashSet<string>(IecNameComparer.Instance);
        foreach (var group in view.Groups)
        {
            if (!groupNames.Add(group.Name))
            {
                fail($"group '{group.Name}' is defined more than once");
                return;
            }
        }

        var self = new IrThisPlace(new IrStructType(program.FullName));
        var fields = new List<WebField>();
        var fieldNames = new HashSet<string>(IecNameComparer.Instance);
        var items = new List<WebItemLayout>();
        var pack = ImmutableArray.CreateBuilder<IrStmt>();
        var dispatch = ImmutableArray.CreateBuilder<IrStmt>();
        var label = 0;
        var ranges = new List<(int From, int To, string Group)>();
        var bits = new IrLocalPlace("bits", IrTypes.UInt);
        var cmd = new IrLocalPlace("cmd", IrTypes.UInt);
        var commandType = new IrScalarType(IrScalar.UShort);   // web_cmd : UINT

        IrPublicPlace Cell(string field, IrType type)
        {
            if (!Identifier.IsMatch(field) || field.Contains("__", StringComparison.Ordinal)) fail($"'{field}' is not a valid field name");
            else if (!fieldNames.Add(field)) fail($"the field '{field}' is defined twice");
            fields.Add(new WebField(field, IecType(type)));
            var path = ImmutableArray.Create(new PathSegment(view.Name), new PathSegment(field));
            _webCells.Add(new IrPublicCell(path, type, Public: true, Api: false, at));
            return new IrPublicPlace(path, type);
        }

        IrExpr Code(int value) => new IrConst(IrTypes.UInt, (long)value);

        foreach (var group in view.Groups)
        {
            var where = $"group '{group.Name}'";
            switch (group.Kind)
            {
                case "bits" or "lights":
                {
                    if (group.Items.Count == 0) fail($"{where} has no items");
                    var commandBase = group.CommandBase;
                    if (group.Kind == "lights" && commandBase is null) fail($"{where} needs \"commandBase\"");
                    for (var chunk = 0; chunk * 32 < group.Items.Count; chunk++)
                    {
                        var field = chunk == 0 ? group.Name : $"{group.Name}{chunk + 1}";
                        pack.Add(new IrAssign(bits, Code(0)));
                        for (var k = chunk * 32; k < Math.Min(group.Items.Count, (chunk + 1) * 32); k++)
                        {
                            var item = group.Items[k];
                            var state = group.Kind == "lights" ? LightState(item.Symbol, program, self, fail, where) : Bool(item.Symbol, program, self, fail, where);
                            if (state is null) continue;
                            var bit = k % 32;
                            var skip = label++;
                            pack.Add(new IrJumpIfFalse(new IrLoad(state.Place), skip));
                            pack.Add(new IrAssign(bits, new IrBinary(IrBinaryOp.Add, new IrLoad(bits), new IrConst(IrTypes.UInt, 1L << bit), IrTypes.UInt)));
                            pack.Add(new IrLabel(skip));

                            int? on = null, off = null;
                            if (group.Kind == "lights" && commandBase is { } cb)
                            {
                                if (!state.Writable) fail($"{where}: '{item.Symbol}' cannot be written (commands)");
                                on = cb + (k + 1) * 16 + 1;
                                off = cb + (k + 1) * 16 + 2;
                                foreach (var (code, value) in new[] { (on.Value, true), (off.Value, false) })
                                {
                                    var next = label++;
                                    dispatch.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, new IrLoad(cmd), Code(code), IrTypes.Bool), next));
                                    dispatch.Add(new IrAssign(state.Place, new IrConst(IrTypes.Bool, value)));
                                    dispatch.Add(new IrLabel(next));
                                }
                            }

                            items.Add(new WebItemLayout(group.Name, group.Kind, item.Symbol, field, bit, on, off, null, item.Ui));
                        }

                        pack.Add(new IrAssign(Cell(field, IrTypes.UInt), new IrLoad(bits)));
                    }

                    if (group.Kind == "lights" && commandBase is { } b) ranges.Add((b + 16, b + (group.Items.Count + 1) * 16 - 1, group.Name));
                    break;
                }

                case "field":
                {
                    var symbol = group.Symbol ?? group.Items.FirstOrDefault()?.Symbol;
                    if (symbol is null)
                    {
                        fail($"{where} needs \"symbol\"");
                        break;
                    }

                    var target = Resolve(symbol, program, self, fail, where);
                    if (target is null) break;
                    var type = MapType(target.Type, at);
                    if (type is not IrScalarType)
                    {
                        fail($"{where}: '{symbol}' is not a scalar");
                        break;
                    }

                    pack.Add(new IrAssign(Cell(group.Name, type), new IrLoad(target.Place)));
                    items.Add(new WebItemLayout(group.Name, group.Kind, symbol, group.Name, null, null, null, null, group.Ui));
                    break;
                }

                case "commands":
                {
                    if (group.CommandBase is not { } cb || group.CommandMember is not { } memberName)
                    {
                        fail($"{where} needs \"commandBase\" and \"commandMember\"");
                        break;
                    }

                    for (var k = 0; k < group.Items.Count; k++)
                    {
                        var item = group.Items[k];
                        var target = Resolve($"{item.Symbol}.{memberName}", program, self, fail, where);
                        if (target is null) continue;
                        if (!target.Writable || MapType(target.Type, at) is not IrScalarType { Kind: not IrScalar.Bool and not IrScalar.Float and not IrScalar.Double and not IrScalar.Time } memberType)
                        {
                            fail($"{where}: '{item.Symbol}.{memberName}' must be a writable integer member");
                            continue;
                        }

                        var first = cb + (k + 1) * 16;
                        var next = label++;
                        dispatch.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.And,
                            new IrBinary(IrBinaryOp.Ge, new IrLoad(cmd), Code(first), IrTypes.Bool),
                            new IrBinary(IrBinaryOp.Lt, new IrLoad(cmd), Code(first + 16), IrTypes.Bool), IrTypes.Bool), next));
                        IrExpr value = new IrBinary(IrBinaryOp.Sub, new IrLoad(cmd), Code(first), IrTypes.UInt);
                        if (memberType != IrTypes.UInt) value = new IrConvert(value, memberType);
                        dispatch.Add(new IrAssign(target.Place, value));
                        dispatch.Add(new IrLabel(next));

                        string? field = null;
                        if (item.State is { } stateSymbol)
                        {
                            field = item.Field ?? $"{group.Name}{k + 1}";
                            var state = Resolve(stateSymbol, program, self, fail, where);
                            if (state is not null && MapType(state.Type, at) is IrScalarType stateType)
                            {
                                pack.Add(new IrAssign(Cell(field, stateType), new IrLoad(state.Place)));
                            }
                            else if (state is not null)
                            {
                                fail($"{where}: state '{stateSymbol}' is not a scalar");
                            }
                        }

                        items.Add(new WebItemLayout(group.Name, group.Kind, item.Symbol, field, null, null, null, first, item.Ui));
                    }

                    ranges.Add((cb + 16, cb + (group.Items.Count + 1) * 16 - 1, group.Name));
                    break;
                }
            }
        }

        // command codes: inside UINT, ranges of the groups must not overlap
        foreach (var r in ranges)
        {
            if (r.From < 1 || r.To > ushort.MaxValue) fail($"command codes of group '{r.Group}' ({r.From}..{r.To}) do not fit into UINT");
            foreach (var o in ranges.Where(o => o.Group != r.Group && o.From <= r.To && r.From <= o.To && string.CompareOrdinal(o.Group, r.Group) > 0))
            {
                fail($"command codes of groups '{r.Group}' and '{o.Group}' overlap");
            }
        }

        var functionBase = $"{program.FullName}.{view.Name}";
        foreach (var suffix in new[] { "_dispatch", "_pack" })
        {
            if (program.LookupMember(view.Name + suffix) is not null) fail($"the program already has a member '{view.Name}{suffix}'");
        }
        var location = SourceSpan.None;
        if (dispatch.Count > 0)
        {
            var channel = new IrPublicPlace(ImmutableArray.Create(new PathSegment(view.Command)), commandType);
            _webCells.Add(new IrPublicCell(channel.Path, commandType, Public: true, Api: false, at));
            var end = label++;
            var body = ImmutableArray.CreateBuilder<IrStmt>();
            body.Add(new IrAssign(cmd, new IrConvert(new IrLoad(channel), IrTypes.UInt)));
            body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, new IrLoad(cmd), Code(0), IrTypes.Bool), end));
            body.AddRange(dispatch);
            body.Add(new IrAssign(channel, new IrConst(commandType, 0L)));   // executed: the channel is free again
            body.Add(new IrLabel(end));
            var name = functionBase + "_dispatch";
            _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.Void, [], [new IrVariable("cmd", IrTypes.UInt)],
                body.ToImmutable(), location));
            _cycleBefore.Add(name);
        }

        if (pack.Count > 0)
        {
            var name = functionBase + "_pack";
            _functions.Add(new IrFunction(name, IrFunctionKind.Method, program.FullName, IrTypes.Void, [], [new IrVariable("bits", IrTypes.UInt)],
                pack.ToImmutable(), location));
            _cycleAfter.Add(name);
        }

        _webLayouts.Add(new WebViewLayout(view, fields, items));
    }

    private WebTarget? Bool(string symbol, ComponentTypeSymbol program, IrThisPlace self, Action<string> fail, string where)
    {
        var target = Resolve(symbol, program, self, fail, where);
        if (target is not null && target.Type is not BuiltinTypeSymbol { Kind: BuiltinKind.Bool })
        {
            fail($"{where}: '{symbol}' is not a bool");
            return null;
        }

        return target;
    }

    /// <summary>State of a light: the <c>state</c> member of a light instance (data member or output port, D-038), or a bool.</summary>
    private WebTarget? LightState(string symbol, ComponentTypeSymbol program, IrThisPlace self, Action<string> fail, string where)
    {
        var target = Resolve(symbol, program, self, fail, where);
        if (target?.Type is ComponentTypeSymbol light)
        {
            if (PublicExports.StateField(light) is null && PublicExports.StatePort(light) is null)
            {
                fail($"{where}: '{symbol}' has no 'state' (bool data member or out bool port)");
                return null;
            }

            return Resolve($"{symbol}.{PublicExports.LightStateField}", program, self, fail, where);
        }

        if (target is not null && target.Type is not BuiltinTypeSymbol { Kind: BuiltinKind.Bool })
        {
            fail($"{where}: '{symbol}' is neither a light nor a bool");
            return null;
        }

        return target;
    }

    /// <summary>
    /// A symbol of the description: <c>IO.&lt;alias&gt;</c>, a Takt global (qualified name), an IEC global, or a path from the
    /// program: <c>&lt;Program&gt;.member.member[2].member</c> (fields, ports, constant indices).
    /// </summary>
    private WebTarget? Resolve(string text, ComponentTypeSymbol program, IrThisPlace self, Action<string> fail, string where)
    {
        var segments = text.Split('.');
        var at = SourceSpan.None;
        if (segments[0] == Binding.IecScope.IoRootName && segments.Length >= 2)
        {
            Symbol? current = _c.Iec.Io;
            foreach (var s in segments.Skip(1))
            {
                current = current is IecContainerSymbol c ? c.Lookup(s).FirstOrDefault() : null;
            }

            if (current is IecVariableSymbol io)
            {
                return new WebTarget(new IrExternPlace(io.Variable.PlcSymbol, MapType(io.Type, at)), io.Type, io.IsWritable);
            }

            fail($"{where}: unknown I/O symbol '{text}'");
            return null;
        }

        if (segments[0] == program.PublicRootName)
        {
            IrPlace place = self;
            TypeSymbol type = program;
            var writable = true;
            foreach (var s in segments.Skip(1))
            {
                var m = PathSegmentText.Match(s);
                if (!m.Success || type is not ComponentTypeSymbol component)
                {
                    fail($"{where}: '{text}' is not a member path");
                    return null;
                }

                switch (component.LookupMember(m.Groups[1].Value))
                {
                    case FieldSymbol f:
                        place = FieldPlace(place, f, at);
                        type = f.Type;
                        writable = writable && f.IsWritable;
                        break;
                    case PortSymbol p:
                    {
                        if (p.CanBeComputed)
                        {
                            fail($"{where}: '{text}': a potentially computed input has no storage path");
                            return null;
                        }
                        var slot = new IrFieldPlace(place, p.Name, PortType(p));
                        place = slot.Type is IrPointerType ptr ? new IrDerefPlace(new IrLoad(slot), ptr.Target) : slot;
                        type = p.Type;
                        writable = writable && p.IsWritable;
                        break;
                    }

                    default:
                        fail($"{where}: '{text}': '{component.Name}' has no member '{m.Groups[1].Value}'");
                        return null;
                }

                if (m.Groups[2].Success)
                {
                    var index = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                    // D-054: the index as written in Takt (an array with bounds keeps them); several dimensions are not supported here
                    if (type is not ArrayTypeSymbol { Length: { } length, Rank: 1 } array || index < array.Lower || index - array.Lower >= length)
                    {
                        fail($"{where}: '{text}': index {index} is not inside the array");
                        return null;
                    }

                    type = array.Element;
                    place = Element(place, index - array.Lower, MapType(type, at));
                }
            }

            return new WebTarget(place, type, writable);
        }

        // A global, or a member path of a struct or array global (D-074): ezs.ok, zal[2].cmd, status.history[1]
        for (var k = segments.Length; k >= 1; k--)
        {
            var first = PathSegmentText.Match(segments[k - 1]);
            if (!first.Success) continue;
            var name = string.Join('.', segments.Take(k - 1).Append(first.Groups[1].Value));
            var global = _c.Globals.FirstOrDefault(g => g.FullName == name);
            if (global is null) continue;
            if (k < segments.Length && global.Type is not (StructTypeSymbol { IsIec: false } or ArrayTypeSymbol)) break;
            IrPlace place = global switch
            {
                { IsExtern: true } => new IrExternPlace(global.ExternTarget!.Variable.PlcSymbol, MapType(global.Type, at)),
                _ when _publics.Globals.TryGetValue(global, out var published) => PublicRoot(published, MapType(global.Type, at)),
                _ => new IrGlobalPlace(global.FullName, MapType(global.Type, at)),
            };
            TypeSymbol type = global.Type;
            for (var i = k - 1; i < segments.Length; i++)
            {
                var m = PathSegmentText.Match(segments[i]);
                if (!m.Success)
                {
                    fail($"{where}: '{text}' is not a member path");
                    return null;
                }

                if (i >= k)
                {
                    var field = (type as StructTypeSymbol)?.Fields.FirstOrDefault(f => f.Name == m.Groups[1].Value);
                    if (field is null)
                    {
                        fail($"{where}: '{text}': '{type.DisplayName}' has no member '{m.Groups[1].Value}'");
                        return null;
                    }

                    place = FieldOf(place, field.Name, MapType(field.Type, at));
                    type = field.Type;
                }

                if (m.Groups[2].Success)
                {
                    var index = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (type is not ArrayTypeSymbol { Length: { } length, Rank: 1 } array || index < array.Lower || index - array.Lower >= length)
                    {
                        fail($"{where}: '{text}': index {index} is not inside the array");
                        return null;
                    }

                    type = array.Element;
                    place = Element(place, index - array.Lower, MapType(type, at));
                }
            }

            return new WebTarget(place, type, global.IsWritable);
        }

        var iec = _c.Iec.Globals.FirstOrDefault(g => IecNameComparer.Instance.Equals(g.Name, text));
        if (iec is not null)
        {
            return new WebTarget(new IrExternPlace(iec.Variable.PlcSymbol, MapType(iec.Type, at)), iec.Type, iec.IsWritable);
        }

        fail($"{where}: unknown symbol '{text}'");
        return null;
    }

    private static string IecType(IrType type) => type switch
    {
        IrScalarType { Kind: IrScalar.Bool } => "BOOL",
        IrScalarType { Kind: IrScalar.Byte } => "USINT",
        IrScalarType { Kind: IrScalar.SByte } => "SINT",
        IrScalarType { Kind: IrScalar.Short } => "INT",
        IrScalarType { Kind: IrScalar.UShort } => "UINT",
        IrScalarType { Kind: IrScalar.Int } => "DINT",
        IrScalarType { Kind: IrScalar.UInt } => "UDINT",
        IrScalarType { Kind: IrScalar.Float } => "REAL",
        IrScalarType { Kind: IrScalar.Double } => "LREAL",
        IrScalarType { Kind: IrScalar.Time } => "TIME",
        IrScalarType { Kind: IrScalar.Word } => "WORD",
        IrScalarType { Kind: IrScalar.DWord } => "DWORD",
        IrScalarType { Kind: IrScalar.Date } => "DATE",
        IrScalarType { Kind: IrScalar.TimeOfDay } => "TIME_OF_DAY",
        IrScalarType { Kind: IrScalar.DateAndTime } => "DATE_AND_TIME",
        _ => type.ToString(),
    };
}
