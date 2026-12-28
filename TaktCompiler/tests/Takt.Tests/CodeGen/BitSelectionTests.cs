using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class BitSelectionTests : SemanticTestBase
{
    [Fact]
    public void Byte_masks_and_shifts_preserve_eight_bit_results_before_storage()
    {
        var compilation = Ok(Prog("""
            byte masked = a & b;
            byte bits = a | b;
            byte different = a ^ b;
            byte inverted = ~a;
            bool shifted = (a << count) == (a >> count);
            """, "byte a; byte b; int count;", """
            const byte Sample = 0x81;
            static assert((Sample & 0x80) == 0x80 && (Sample | 2) == 0x83 && (Sample ^ 1) == 0x80);
            static assert(~Sample == 0x7E);
            static assert((Sample << 0) == 0x81 && (Sample << 7) == 0x80 && (Sample << 8) == 0);
            static assert((Sample >> 1) == 0x40 && (Sample >> 7) == 1 && (Sample >> 31) == 0);
            """));
        var result = XProBackend.Build(compilation, "ByteOperators", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Contains(body.OfType<IrAssign>(), s => s.Value is IrBinary { Op: IrBinaryOp.Eq,
            Left: IrBinary { Op: IrBinaryOp.Shl, Type: IrScalarType { Kind: IrScalar.Byte } },
            Right: IrBinary { Op: IrBinaryOp.Shr, Type: IrScalarType { Kind: IrScalar.Byte } } });
        Assert.Matches(@"SHL[^\r\n]*\r?\n\s*LD\s+udint \$000000FF\b[^\r\n]*\r?\n\s*AND\b", result.Text!);
    }

    [Fact]
    public void Bit_selection_folds_including_register_edges_and_full_width()
    {
        Ok(Prog("", top: """
            const word Setup = (word)0x8011;
            const int High = 15;
            static assert(Setup[0] && Setup[High] && !Setup[1]);
            static assert(Setup[4..7] == 1);
            static assert(Setup[High..High] == 1);
            static assert(((dword)0x80000000)[31]);
            static assert(((dword)0xFFFFFFFF)[0..31] == 0xFFFFFFFF);
            """));
    }

    [Fact]
    public void Bit_selection_checks_bounds_writability_and_assignment_types()
    {
        Expect(Prog("bool bit = status[index];", "word status; bool index;"), "TK2055", "index]");
        Expect(Prog("uint bits = status[index..7];", "word status; int index;"), "TK2055", "index..");
        Expect(Prog("bool bit = status[16];", "word status;"), "TK2056", "16");
        Expect(Prog("uint bits = status[8..4];", "dword status;"), "TK2056", "8..4");
        Expect(Prog("uint bits = values[0..1];", "word[2] values;"), "TK2054", "values[");
        Expect(Prog("status[4..7] = 16;", "word status;"), "TK2057", "16");
        Expect(Prog("status[4..7] = true;", "word status;"), "TK2057", "true");
        Expect(Prog("status[0..31] = -1;", "dword status;"), "TK2057", "-1");
        Expect(Prog("status[1] = 1;", "word status;"), "TK2001", "1;");
        Expect(Prog("status[1] = true;", "readonly word status = (word)0;"), "TK3014", "status[");
    }

    [Fact]
    public void Byte_bit_selection_folds_and_checks_eight_bit_bounds()
    {
        Ok(Prog("""
            const byte Header = 0xA5;
            static assert(Header[7] && Header[0] && !Header[6]);
            static assert(Header[4..7] == 10);
            static assert(Header[0..7] == 165);
            """));
        Expect(Prog("bool bit = header[8];", "byte header;"), "TK2056", "8");
        Expect(Prog("uint bits = header[0..8];", "byte header;"), "TK2056", "0..8");
        Expect(Prog("header[0..7] = 256;", "byte header;"), "TK2057", "256");
    }

    [Fact]
    public void Byte_bit_selection_preserves_range_checks_and_supports_referenced_storage()
    {
        var compilation = Ok(Prog("""
            ref byte header = &packet[0];
            seen = header[index];
            header[index] = false;
            packet[1][2..5] = 5;
            header[0..7] = value;
            high = header[4..7];
            """, "byte[2] packet; int index; int value; bool seen; uint high;"));
        var result = XProBackend.Build(compilation, "ByteBitSelection", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("RCHK 7", result.Text);
        Assert.Contains("RCHK 0", result.Text);

        var assignments = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>().ToArray();
        Assert.Contains(assignments, a => a.Target is IrDerefPlace && a.Value is IrBinary
            { Op: IrBinaryOp.And, Right: IrUnary { Op: IrUnaryOp.BitNot } });
        Assert.Contains(assignments, a => a.Target is IrElementPlace && a.Value is IrBinary
            { Op: IrBinaryOp.Or, Left: IrBinary { Right: IrConst { Value: 0xC3L } }, Right: IrConst { Value: 0x14L } });
        Assert.Contains(assignments, a => a.Value is IrIndexCheck
            { Length: 1, Operand: IrBinary { Op: IrBinaryOp.Shr, Right: IrConst { Value: 8L } } });
        Assert.Contains(assignments, a => a.Target is IrFieldPlace { Field: "high" } && a.Value.Type == IrTypes.UInt);
    }

    [Fact]
    public void Bit_store_captures_index_before_rhs_and_keeps_other_bits()
    {
        var compilation = Ok(Prog("""
            values[Pick()][15] = Set();
            values[0][4..7] = 5;
            wide[0..31] = 0xFFFFFFFF;
            uint extracted = wide[15..31];
            bool set = values[0][15];
            """, """
            word[2] values;
            dword wide;
            int index;
            int Pick() { return index; }
            bool Set() { values[0] = (word)3; index = 1; return true; }
            """));
        var result = XProBackend.Build(compilation, "BitSelection", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("SHR", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var pick = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Pick" });
        var address = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrAddressOf
            { Place: IrElementPlace { Index: IrLoad index } } && index.Place == pick.Target);
        var rhs = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.Set" });
        var store = Assert.Single(body.OfType<IrAssign>(), s => s.Target is IrDerefPlace { Pointer: IrLoad pointer }
            && pointer.Place == address.Target);
        Assert.True(body.IndexOf(pick) < body.IndexOf(address) && body.IndexOf(address) < body.IndexOf(rhs)
            && body.IndexOf(rhs) < body.IndexOf(store));
        var bitUpdate = Assert.IsType<IrBinary>(store.Value);
        Assert.Equal(IrBinaryOp.Or, bitUpdate.Op);
        Assert.Equal(new IrBinary(IrBinaryOp.And, new IrLoad(store.Target), new IrConst(store.Target.Type, 0x7FFFL),
            store.Target.Type), bitUpdate.Left);
        Assert.Contains(body.OfType<IrAssign>(), s => s.Value is IrBinary { Op: IrBinaryOp.Or,
            Left: IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: 0xFF0FL } }, Right: IrConst { Value: 0x50L } });
        Assert.Contains(body.OfType<IrAssign>(), s => s.Target is IrFieldPlace { Field: "wide" }
            && s.Value is IrConst { Value: 0xFFFFFFFFL });
    }

    [Fact]
    public void Dynamic_bit_checks_index_and_captures_register_or_address_before_later_calls()
    {
        var compilation = Ok(Prog("""
            read = status[Pick()];
            values[outer][Pick()] = Set();
            read = read && wide[wideIndex];
            """, """
            word status;
            word[2] values;
            dword wide;
            uint wideIndex;
            int outer;
            bool read;
            int Pick() { status = (word)0; return 15; }
            bool Set() { outer = 1; return true; }
            """));
        var result = XProBackend.Build(compilation, "DynamicBitIndex", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("RCHK 15", result.Text);
        Assert.Contains("RCHK 31", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var calls = body.OfType<IrAssign>().Where(s => s.Value is IrCall { Function: "P.Pick" }).ToArray();
        Assert.Equal(2, calls.Length);
        var register = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad
            { Place: IrFieldPlace { Field: "status" } });
        var address = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrAddressOf { Place: IrElementPlace });
        var mask = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrBinary
            { Op: IrBinaryOp.Shl, Right: IrIndexCheck { Length: 16 } });
        var rhs = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.Set" });
        Assert.True(body.IndexOf(register) < body.IndexOf(calls[0]));
        Assert.True(body.IndexOf(address) < body.IndexOf(calls[1]) && body.IndexOf(calls[1]) < body.IndexOf(mask)
            && body.IndexOf(mask) < body.IndexOf(rhs));
        Assert.Contains(body.OfType<IrAssign>(), s => s.Target is IrDerefPlace && s.Value is IrBinary
            { Op: IrBinaryOp.Or, Left: IrBinary { Op: IrBinaryOp.And, Right: IrUnary { Op: IrUnaryOp.BitNot } } });
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrLoad);
        var guardedRead = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrBinary
            { Left: IrBinary { Right: IrBinary { Right: IrIndexCheck { Length: 32 } } } });
        Assert.True(body.IndexOf(guard) < body.IndexOf(guardedRead));
    }

    [Fact]
    public void Dynamic_range_checks_rhs_before_updating_and_accepts_full_width_unsigned_values()
    {
        var compilation = Ok(Prog("""
            status[4..7] = Read();
            wide[0..31] = signed;
            wide[0..31] = unsigned;
            """, """
            word status;
            dword wide;
            int signed;
            dword unsigned;
            int Read() { status = (word)3; return signed; }
            """));
        var result = XProBackend.Build(compilation, "DynamicBitRange", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("RCHK 0", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var rhs = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Read" });
        var checks = body.OfType<IrAssign>().Where(s => s.Value is IrIndexCheck { Length: 1 }).ToArray();
        Assert.Collection(checks,
            s => Assert.True(s.Value is IrIndexCheck { Operand: IrBinary { Op: IrBinaryOp.Shr, Right: IrConst { Value: 4L } } }),
            s => Assert.True(s.Value is IrIndexCheck { Operand: IrBinary { Op: IrBinaryOp.Shr, Right: IrConst { Value: 31L } } }));
        var store = Assert.Single(body.OfType<IrAssign>(), s => s.Target is IrFieldPlace { Field: "status" });
        Assert.True(body.IndexOf(rhs) < body.IndexOf(checks[0]) && body.IndexOf(checks[0]) < body.IndexOf(store));
        Assert.True(store.Value is IrBinary { Op: IrBinaryOp.Or,
            Left: IrBinary { Op: IrBinaryOp.And, Right: IrConst { Value: 0xFF0FL } },
            Right: IrBinary { Op: IrBinaryOp.Shl, Right: IrConst { Value: 4L } } });
        Assert.Equal(2, body.OfType<IrAssign>().Count(s => s.Target is IrFieldPlace { Field: "wide" }));
    }
}
