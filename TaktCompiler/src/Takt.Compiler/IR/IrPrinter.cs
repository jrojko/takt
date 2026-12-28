using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.IR;

/// <summary>Deterministic text form of the IR (<c>takt dump-ir</c>, golden tests). '\n' line endings.</summary>
public static class IrPrinter
{
    public static string Print(IrModule m)
    {
        var sb = new StringBuilder();
        sb.Append("module ").Append(m.Name).Append('\n');
        sb.Append("root ").Append(m.Root).Append(" entry ").Append(m.Entry ?? (m.IsLibrary ? "(library: none)" : "(no P0 method)"));
        if (m.RootInit is not null) sb.Append(" init ").Append(m.RootInit);
        if (m.Startup is not null) sb.Append(" startup ").Append(m.Startup);
        sb.Append('\n');
        foreach (var (process, methods) in m.Processes)
            foreach (var method in process == 0 ? methods.Skip(1) : methods)
                sb.Append("process P").Append(process.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(method).Append('\n');
        foreach (var f in m.CycleBefore) sb.Append("cycle before ").Append(f).Append('\n');
        if (m.CycleStart is { } start) sb.Append("cycle start ").Append(start).Append('\n');
        if (m.CycleEnd is { } end) sb.Append("cycle end ").Append(end).Append('\n');
        foreach (var f in m.CycleAfter) sb.Append("cycle after ").Append(f).Append('\n');
        foreach (var f in m.CycleFinal) sb.Append("cycle final ").Append(f).Append('\n');

        foreach (var g in m.Globals)
        {
            sb.Append('\n').Append(g.Retain ? "global retain " : "global ").Append(g.Type).Append(' ').Append(g.Name);
            if (g.Initial is not null) sb.Append(" = ").Append(Value(g.Initial));
        }

        if (m.Globals.Length > 0) sb.Append('\n');

        foreach (var c in m.Publics.IsDefault ? ImmutableArray<IrPublicCell>.Empty : m.Publics)
        {
            sb.Append("\npublic ").Append(c.Type).Append(' ').Append(Exports.PublicExports.Format(c.Path));
            if (c.Public) sb.Append(c.Out ? " [PublicOut]" : " [Public]");
            if (c.Api) sb.Append(" [PublicApi]");
            if (c.Header is { } header) sb.Append(" [header ").Append(header.ToString().ToLowerInvariant()).Append(']');
        }

        if (!m.Publics.IsDefaultOrEmpty) sb.Append('\n');

        if (m.Export is { } export)
        {
            foreach (var s in export.Segments)
                sb.Append("\nexport segment ").Append(s.Name).Append(" period ").Append(s.Period.ToString(CultureInfo.InvariantCulture)).Append("ms");
            foreach (var r in export.Properties)
            {
                sb.Append("\nexport property ").Append(r.Instance).Append(' ').Append(r.Property).Append(" : ").Append(r.Type).Append(' ')
                  .Append(r.Storage.ToString().ToLowerInvariant()).Append(' ').Append(Exports.PublicExports.Format(r.Cell))
                  .Append(" (").Append(r.Targets.ToString().ToLowerInvariant()).Append(')');
            }

            sb.Append('\n');
        }

        foreach (var i in m.Interfaces.IsDefault ? ImmutableArray<IrInterface>.Empty : m.Interfaces)
        {
            sb.Append("\ninterface ").Append(i.Name).Append('\n');
            for (var k = 0; k < i.Methods.Length; k++)
            {
                var im = i.Methods[k];
                sb.Append("  [").Append(k).Append("] ").Append(im.Name).Append('(')
                  .Append(string.Join(", ", im.Parameters.Select(p => $"{p.Type} {p.Name}"))).Append(") : ").Append(im.ReturnType).Append('\n');
            }
        }

        foreach (var s in m.Structs)
        {
            sb.Append(s.IsData ? "\ndata struct " : "\nstruct ").Append(s.Name).Append('\n');
            foreach (var f in s.Fields) sb.Append("  ").Append(f.Type).Append(' ').Append(f.Name).Append('\n');
        }

        foreach (var f in m.Functions)
        {
            sb.Append('\n').Append(f.Kind.ToString().ToLowerInvariant()).Append(f.IsVirtual ? " virtual " : " ").Append(f.Name).Append('(');
            sb.Append(string.Join(", ", f.Parameters.Select(p => $"{p.Type} {p.Name}")));
            sb.Append(") : ").Append(f.ReturnType);
            if (f.ParamBlock is { } block && block != f.Name) sb.Append(" params ").Append(block);
            sb.Append('\n');
            foreach (var l in f.Locals) sb.Append("  local ").Append(l.Type).Append(' ').Append(l.Name).Append('\n');
            foreach (var st in f.Body) sb.Append(Stmt(st)).Append('\n');
        }

        return sb.ToString();
    }

    private static string Stmt(IrStmt s) => s switch
    {
        IrAssign a => $"  {Place(a.Target)} = {Expr(a.Value)}",
        IrAppendStringLiteral a => $"  append {Expr(a.Suffix)} to {Place(a.Target)} at {Place(a.PrefixLength)}",
        IrAppendStringVariable a => $"  append {Place(a.Source)} to {Place(a.Target)} at {Place(a.PrefixLength)}",
        IrAppendStringValue a => $"  append {Expr(a.Value)} to {Place(a.Target)} at {Place(a.PrefixLength)}",
        IrEval e => $"  {Expr(e.Expression)}",
        IrLabel l => $" L{l.Id}:",
        IrJump j => $"  goto L{j.Target}",
        IrJumpIfFalse j => $"  ifnot {Expr(j.Condition)} goto L{j.Target}",
        IrReturn r => r.Value is null ? "  return" : $"  return {Expr(r.Value)}",
        IrInitArray { Values.IsEmpty: true } c => $"  clear {Place(c.Target)}",
        IrInitArray c => $"  {Place(c.Target)} = [{string.Join(", ", c.Values.Select(Expr))}]",
        IrSourceLine l => $"  # {l.Line}: {l.Text}",
        _ => s.ToString()!,
    };

    public static string Place(IrPlace p) => p switch
    {
        IrGlobalPlace g => g.Name,
        IrExternPlace x => $"extern:{x.PlcSymbol}",
        IrPublicPlace pp => $"public:{Exports.PublicExports.Format(pp.Path)}",
        IrPublicArrayPlace pa => $"public:{{{string.Join(", ", pa.Elements.Select(p => Exports.PublicExports.Format(p)))}}}" + (pa.Index is null ? "" : $"[{Expr(pa.Index)}]"),
        IrThisPlace => "this",
        IrRootPlace => "root",
        IrFieldPlace f => $"{Place(f.Base)}.{f.Field}",
        IrLocalPlace l => $"%{l.Name}",
        IrParamPlace pa => $"param:{pa.Name}",
        IrDerefPlace d => $"*{Expr(d.Pointer)}" + (d.BitPointer is { } bit ? $"[bit-base:{Expr(bit)}]" : ""),
        IrElementPlace e => $"{Place(e.Array)}[{Expr(e.Index)}]",
        IrStructZeroPlace z => $"zero:{z.Type}",
        IrConstArrayPlace c => $"const:{c.Name}",
        _ => p.ToString()!,
    };

    /// <summary>Arguments of a call; <c>rest</c> marks a default which the caller does not write (D-063).</summary>
    private static string Arguments(System.Collections.Immutable.ImmutableArray<IrExpr> arguments,
        System.Collections.Immutable.ImmutableArray<int> atRest) =>
        string.Join(", ", arguments.Select((a, i) => atRest.Contains(i) ? $"rest {Expr(a)}" : Expr(a)));

    public static string Expr(IrExpr e) => e switch
    {
        IrConst c => $"{Value(c.Value)}:{c.Type}",
        IrLoad l => Place(l.Place),
        IrAddressOf a => $"&{Place(a.Place)}",
        IrUnary u => $"({u.Op.ToString().ToLowerInvariant()} {Expr(u.Operand)})",
        IrBinary b => $"({b.Op.ToString().ToLowerInvariant()}.{b.Type} {Expr(b.Left)} {Expr(b.Right)})",
        IrConvert { Explicit: true } c => $"{c.Type}({Expr(c.Operand)})",
        IrStringConcat sc => $"concat({string.Join(", ", sc.Parts.Select(Expr))})",
        IrStringOp so => $"{so.Function.ToLowerInvariant()}{(so.ZeroBased ? "@0" : "")}({string.Join(", ", so.Arguments.Select(Expr))})",
        IrStringSuffix ss => $"suffix({Expr(ss.Source)}, {Expr(ss.Offset)})",
        IrConvert c => $"({c.Type})({Expr(c.Operand)})",
        IrIndexCheck ic => $"check({Expr(ic.Operand)} < {ic.Length})",
        IrEdge edge => $"edge({Expr(edge.Operand)}, {Place(edge.State)})",
        IrCall c => $"call {c.Function}({(c.Receiver is null ? "" : Place(c.Receiver) + (c.Arguments.Length > 0 ? "; " : ""))}{Arguments(c.Arguments, c.AtRest)})",
        IrIecFbCall f => $"iec {f.Pou} {Place(f.Instance)}{(f.InstanceAddress is { } address ? $" at {Expr(address)}" : "")}({string.Join(", ", f.Inputs.Select(i => $"{i.Input}: {Expr(i.Value)}"))})",
        IrIecInstanceInit i => $"iec-init {i.Pou} {Place(i.Instance)}",
        IrMethodLabel m => $"label({m.Function})",
        IrInterfaceCall c => $"icall {c.Method}[{c.Slot}]({Place(c.Reference)}{(c.Arguments.Length > 0 ? "; " : "")}{Arguments(c.Arguments, c.AtRest)})",
        IrIecFnCall f => $"iec {f.Pou}({string.Join(", ", f.Arguments.Select(i => $"{i.Input}: {Expr(i.Value)}"))})",
        _ => e.ToString()!,
    };

    private static string Value(object v) => v switch
    {
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        ByteString bytes => bytes.ToString(),
        string str => "\"" + str.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };
}
