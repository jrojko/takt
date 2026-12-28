using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class EnumFlagsTests : SemanticTestBase
{
    [Fact]
    public void Enum_initializers_and_flags_fold_with_declared_width_and_type()
    {
        var compilation = Ok(Prog("", top: """
            const int Shift = 7;
            const int Seed = (int)Ordinal.B;
            enum Ordinal : byte { A = Seed - 1, B = 6, C }
            [Flags] enum Bits : byte { None = 0, Both = Low | High, Low = 1, High = 1 << Shift, Next }
            [Flags] enum Signed : sbyte { None = 0, High = -128 }
            static assert(Ordinal.A < Ordinal.B && (int)Ordinal.C == 7);
            static assert((int)Bits.Both == 129 && (int)Bits.Next == 129);
            static assert((Bits.Low | Bits.High) == Bits.Both);
            static assert((Bits.Both ^ Bits.Low) == Bits.High);
            static assert((Bits.Both & Bits.Low) == Bits.Low);
            static assert((int)(~Bits.High) == 127 && (int)(~Signed.High) == 127 && (int)(~Signed.None) == -1);
            static assert(Bits.Both.HasAll(Bits.Both) && !Bits.Low.HasAll(Bits.Both));
            static assert(Bits.High.HasAny(Bits.Both) && !Bits.High.HasAny(Bits.Low));
            static assert(Bits.Low.HasAll(Bits.None) && !Bits.Low.HasAny(Bits.None));
            """));
        var bits = Assert.Single(compilation.Enums, e => e.Name == "Bits");
        Assert.Equal(["None", "Both", "Low", "High", "Next"], bits.Members.Select(m => m.Name));
    }

    [Fact]
    public void Enum_initializers_and_flags_enforce_range_constancy_and_identity()
    {
        Expect(Prog("", top: "enum E : byte { A = 1 << 8 }"), "TK2026", "A =");
        Expect(Prog("", top: "enum E { A = B, B = A }"), "TK2036", "A }");
        Expect(Prog("", top: "enum E { A = C } const int C = (int)E.A;"), "TK2036", "E.A");
        Expect(Prog("", top: "global int value; enum E { A = value }"), "TK2063", "value }");
        Expect(Prog("", top: "[Flags(1)] enum E { A }"), "TK5007", "1");
        Expect(Prog("var mask = E.A | F.A;", top: "[Flags] enum E { A } [Flags] enum F { A }"), "TK2002", "E.A |");
        Expect(Prog("var mask = E.A | 1;", top: "[Flags] enum E { A }"), "TK2002", "E.A |");
        Expect(Prog("var mask = ~E.A;", top: "enum E { A }"), "TK2003", "~E.A");
        Expect(Prog("bool any = E.A.HasAny(F.A);", top: "[Flags] enum E { A } [Flags] enum F { A }"), "TK2001", "F.A");
    }

    [Fact]
    public void Flag_tests_evaluate_receiver_and_mask_once_and_xpro_masks_unsigned_complement()
    {
        var compilation = Ok(Prog("""
            bool any = Receiver().HasAny(Mask());
            bool all = Receiver().HasAll(Mask());
            inverted = ~current;
            signed = ~signed;
            current = ((current ^ Bits.Low) | Bits.High) & Bits.Both;
            """, """
            Bits current = Bits.Low;
            Bits inverted;
            Signed signed = Signed.High;
            int reads;
            Bits Receiver() { reads = reads + 1; return current; }
            Bits Mask() { current = Bits.High; return Bits.Low; }
            """, """
            [Flags] enum Bits : byte { Low = 1, High = 0x80, Both = Low | High }
            [Flags] enum Signed : sbyte { High = -128 }
            """));
        var result = XProBackend.Build(compilation, "EnumFlags", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var entry = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var calls = entry.OfType<IrAssign>().Select(s => s.Value).OfType<IrCall>().Select(c => c.Function);
        Assert.Equal(["P.Receiver", "P.Mask", "P.Receiver", "P.Mask"], calls);
        Assert.Contains("udint $000000FF", result.Text);
        Assert.Contains("XOR", result.Text);
    }

    [Fact]
    public void Flag_updates_require_writable_storage_and_a_mask_of_the_same_enum()
    {
        const string enums = "[Flags] enum Bits { Low = 1 } [Flags] enum Other { Low = 1 } enum Plain { Low = 1 }";
        Expect(Prog("plain |= Plain.Low;", "Plain plain;", enums), "TK2002", "plain |=");
        Expect(Prog("bits &= Other.Low;", "Bits bits;", enums), "TK2001", "Other.Low;");
        Expect(Prog("bits.Set(1);", "Bits bits;", enums), "TK2001", "1);");
        Expect(Prog("bits ^= Bits.Low;", "readonly Bits bits = Bits.Low;", enums), "TK3014", "bits ^=");
        Expect(Prog("Bits.Low.Toggle(Bits.Low);", top: enums), "TK3015", "Bits.Low.Toggle");
        Expect(Prog("bits.Clear();", "Bits bits;", enums), "TK4006", "bits.Clear");
        Expect(Prog("bits.Clear(ref bits);", "Bits bits;", enums), "TK4007", "ref bits");
        Expect(Prog("Bits value = bits.Set(Bits.Low);", "Bits bits;", enums), "TK2015", "bits.Set");
    }

    [Fact]
    public void Flag_updates_use_the_enum_width_and_share_the_bitwise_operations()
    {
        var compilation = Ok(Prog("""
            bits |= Bits.High;
            bits &= Bits.High;
            bits ^= Bits.High;
            bits.Set(Bits.Low);
            bits.Clear(Bits.High);
            bits.Toggle(Bits.High);
            signed.Clear(Signed.High);
            """, "Bits bits; Signed signed;", """
            [Flags] enum Bits : byte { Low = 1, High = 0x80 }
            [Flags] enum Signed : sbyte { High = -128 }
            """));
        var result = XProBackend.Build(compilation, "FlagUpdates", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var stores = body.OfType<IrAssign>().Where(a => a.Target is IrFieldPlace).Select(a =>
        {
            var operation = Assert.IsType<IrBinary>(a.Value);
            Assert.Equal(new IrLoad(a.Target), operation.Left);
            return (operation.Op, Assert.IsType<long>(Assert.IsType<IrConst>(operation.Right).Value));
        });
        Assert.Equal(new[] { (IrBinaryOp.Or, 128L), (IrBinaryOp.And, 128L), (IrBinaryOp.Xor, 128L),
            (IrBinaryOp.Or, 1L), (IrBinaryOp.And, 127L), (IrBinaryOp.Xor, 128L), (IrBinaryOp.And, 127L) }, stores);
    }

    [Fact]
    public void Flag_update_captures_the_address_and_original_value_before_an_effectful_mask()
    {
        var compilation = Ok(Prog("values[Pick()].Clear(Mask());", """
            Bits[2] values;
            int index;
            int Pick() { return index; }
            Bits Mask() { values[0] = Bits.High; index = 1; return Bits.Low; }
            """, "[Flags] enum Bits : byte { Low = 1, High = 0x80 }"));
        var result = XProBackend.Build(compilation, "FlagUpdateOrder", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("udint $000000FF", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var pick = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Pick" });
        var address = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrAddressOf
            { Place: IrElementPlace { Index: IrLoad index } } && index.Place == pick.Target);
        var original = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad { Place: IrDerefPlace });
        var mask = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Mask" });
        var store = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrDerefPlace { Pointer: IrLoad pointer }
            && pointer.Place == address.Target);
        Assert.Equal(new IrLoad(store.Target), original.Value);
        Assert.True(body.IndexOf(pick) < body.IndexOf(address) && body.IndexOf(address) < body.IndexOf(original)
            && body.IndexOf(original) < body.IndexOf(mask) && body.IndexOf(mask) < body.IndexOf(store));
        Assert.True(store.Value is IrBinary { Op: IrBinaryOp.And, Left: IrConvert { Operand: IrLoad snapshot },
            Right: IrUnary { Op: IrUnaryOp.BitNot, Operand: IrLoad capturedMask } }
            && snapshot.Place == original.Target && capturedMask.Place == mask.Target);
    }
}
