using System.Collections.Immutable;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// The memory layout of a Takt struct as Mosaic lays it out (D-075): members follow each other in declaration order without
/// any alignment; consecutive BOOL members share a byte (bit 0 first, the ninth opens the next byte); every other member, array,
/// string and nested struct starts on a fresh byte. Sizes: byte 1, short 2, int, float, time, tod 4, date, dt, double 8,
/// <c>string[n]</c> n + 1, <c>bool[n]</c> ceil(n / 8), a struct ends on its last used byte.
/// This is an observed rule, not a documented guarantee: ProbePublicLayout* (F2 and K, all cells) and the layout manifest checked
/// by <c>layout_verify.py</c> after every Mosaic compile (<c>constantOffsets</c> is only safe together with that check).
/// </summary>
public sealed class StructLayout
{
    private readonly IReadOnlyDictionary<string, IrStruct> _structs;
    private readonly Dictionary<string, Layout?> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Layout?> _instanceCache = new(StringComparer.Ordinal);

    public StructLayout(IReadOnlyDictionary<string, IrStruct> structs) => _structs = structs;

    /// <summary>Where a member lies: byte offset in the struct and, for a BOOL, the bit in that byte.</summary>
    public readonly record struct Member(int Byte, int? Bit);

    public sealed record Layout(int Size, ImmutableDictionary<string, Member> Members);

    /// <summary>Layout of a Takt data struct, or null when a member has no verified layout (reference, tracked string, IEC type ...).</summary>
    public Layout? Of(string structName) => Compute(structName, instance: false);

    /// <summary>
    /// D-091: layout of a component instance (<c>#defpou</c>) by the same rule, with references (pointers, ports) as 4 bytes and nested
    /// instances as members; null for interface references, reference arrays, tracked strings, IEC blocks and [IecExport] types.
    /// Checked after the Mosaic compile on the layout instance of the type (<c>layout_verify.py</c>).
    /// </summary>
    public Layout? OfInstance(string structName) => Compute(structName, instance: true);

    /// <summary>Size of a reference (pointer, port) in an instance: the map lists it as POINTER of 4 bytes (D-091).</summary>
    public const int PointerSize = 4;

    private Layout? Compute(string structName, bool instance)
    {
        var cache = instance ? _instanceCache : _cache;
        if (cache.TryGetValue(structName, out var known)) return known;
        cache[structName] = null;   // a struct containing itself has no layout
        if (!_structs.TryGetValue(structName, out var s) || s.IsData == instance || s.IecExportName is not null) return null;
        var members = ImmutableDictionary.CreateBuilder<string, Member>(StringComparer.Ordinal);
        // EmitLayout inserts a physical BOOL even for an empty type.
        var position = s.Fields.IsEmpty ? 1 : 0;
        int? bit = null;
        foreach (var f in s.Fields)
        {
            if (f.Port is not null && !instance) return null;
            if (f.Type is IrScalarType { Kind: IrScalar.Bool })
            {
                if (bit is null or 8)
                {
                    bit = 0;
                    position++;
                }

                members[f.Name] = new Member(position - 1, bit);
                bit++;
                continue;
            }

            bit = null;
            if ((instance ? InstanceSizeOf(f.Type) : SizeOf(f.Type)) is not { } size) return null;
            members[f.Name] = new Member(position, null);
            position += size;
        }

        return cache[structName] = new Layout(position, members.ToImmutable());
    }

    /// <summary>Size of a member of an instance (D-091): as <see cref="SizeOf"/>, plus references and nested instances.</summary>
    public int? InstanceSizeOf(IrType type) => type switch
    {
        IrPointerType => PointerSize,
        IrStructType { IsIec: false, IsData: false } st => OfInstance(st.Name)?.Size,
        IrArrayType { Element: IrStructType { IsIec: false, IsData: false } or IrPointerType } a => InstanceSizeOf(a.Element) is { } e ? e * a.Length : null,
        _ => SizeOf(type),
    };

    /// <summary>Size in bytes of a type that has a verified layout, else null.</summary>
    public int? SizeOf(IrType type) => type switch
    {
        IrScalarType t => ScalarSize(t.Kind),
        IrStringType { IsTracked: false } s => s.Capacity + 1,
        IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } } a => (a.Length + 7) / 8,
        IrArrayType a => SizeOf(a.Element) is { } e ? e * a.Length : null,
        IrStructType { IsIec: false, IsData: true } st => Of(st.Name)?.Size,
        _ => null,
    };

    private static int? ScalarSize(IrScalar kind) => kind switch
    {
        IrScalar.Byte or IrScalar.SByte => 1,
        IrScalar.Short or IrScalar.UShort => 2,
        IrScalar.Int or IrScalar.UInt or IrScalar.Float or IrScalar.Time or IrScalar.TimeOfDay => 4,
        IrScalar.Date or IrScalar.DateAndTime or IrScalar.Double => 8,
        _ => null,   // Bool has no size of its own; Word and DWord have not been measured
    };

    /// <summary>
    /// Offset of a place below a struct base: member and constant element indexes. Returns (byte offset, bit or null), or null when
    /// some step has no verified layout. The element of a bool array is addressed by its bit.
    /// </summary>
    public (int Byte, int? Bit)? OffsetOf(IrPlace place, out IrPlace? root)
    {
        root = null;
        var steps = new List<IrPlace>();
        var q = place;
        while (q is IrFieldPlace or IrElementPlace)
        {
            steps.Add(q);
            q = q is IrFieldPlace f ? f.Base : ((IrElementPlace)q).Array;
        }

        root = q;
        steps.Reverse();
        var offset = 0;
        int? bit = null;
        foreach (var step in steps)
        {
            switch (step)
            {
                case IrFieldPlace { Base.Type: IrStructType { IsIec: false, IsData: true } st } field:
                {
                    if (Of(st.Name) is not { } layout || !layout.Members.TryGetValue(field.Field, out var m)) return null;
                    offset += m.Byte;
                    bit = m.Bit;
                    break;
                }
                case IrElementPlace { Index: IrConst { Value: long i }, Array.Type: IrArrayType array } when i >= 0 && i < array.Length:
                    if (array.Element is IrScalarType { Kind: IrScalar.Bool })
                    {
                        offset += (int)i / 8;
                        bit = (int)i % 8;
                    }
                    else if (SizeOf(array.Element) is { } size)
                    {
                        offset += (int)i * size;
                        bit = null;
                    }
                    else
                    {
                        return null;
                    }

                    break;
                default:
                    return null;
            }
        }

        return (offset, bit);
    }

    /// <summary>All leaf cells of a type under a map name: (relative map name, kind, byte, bit) for the layout manifest; <paramref name="fieldName"/> spells a member in the map.</summary>
    public bool Flatten(string prefix, IrType type, int baseByte, List<(string Name, string Type, int Byte, int? Bit)> cells,
        Func<string, string, string> fieldName)
    {
        switch (type)
        {
            case IrScalarType { Kind: IrScalar.Bool }:
                return false;   // a bool is placed by its struct (it needs the bit)
            case IrScalarType t:
                cells.Add((prefix, t.Kind.ToString(), baseByte, null));
                return true;
            case IrStringType { IsTracked: false }:
                cells.Add((prefix, "String", baseByte, null));
                return true;
            case IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } } a:
                for (var i = 0; i < a.Length; i++) cells.Add(($"{prefix}[{i}]", "Bool", baseByte + i / 8, i % 8));
                return true;
            case IrArrayType { Element: IrStructType { IsIec: false, IsData: false } or IrPointerType } a:
                if (InstanceSizeOf(a.Element) is not { } stride) return false;
                for (var i = 0; i < a.Length; i++)
                {
                    if (!Flatten($"{prefix}[{i}]", a.Element, baseByte + i * stride, cells, fieldName)) return false;
                }

                return true;
            case IrArrayType a:
                if (SizeOf(a.Element) is not { } size) return false;
                for (var i = 0; i < a.Length; i++)
                {
                    if (!Flatten($"{prefix}[{i}]", a.Element, baseByte + i * size, cells, fieldName)) return false;
                }

                return true;
            case IrPointerType:
                cells.Add((prefix, "Pointer", baseByte, null));   // D-091: a reference inside an instance
                return true;
            case IrStructType { IsIec: false } st:
            {
                if ((st.IsData ? Of(st.Name) : OfInstance(st.Name)) is not { } layout) return false;
                if (_structs[st.Name].Fields.IsEmpty) cells.Add(($"{prefix}~__empty", "Bool", baseByte, 0));
                foreach (var f in _structs[st.Name].Fields)
                {
                    var m = layout.Members[f.Name];
                    var name = fieldName(st.Name, f.Name);
                    if (f.Type is IrScalarType { Kind: IrScalar.Bool })
                    {
                        cells.Add(($"{prefix}~{name}", "Bool", baseByte + m.Byte, m.Bit));
                    }
                    else if (!Flatten($"{prefix}~{name}", f.Type, baseByte + m.Byte, cells, fieldName))
                    {
                        return false;
                    }
                }

                return true;
            }
            default:
                return false;
        }
    }
}
