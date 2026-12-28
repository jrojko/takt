using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class IntegerLimitTests : SemanticTestBase
{
    [Fact]
    public void Integer_limits_fold_at_the_edges_of_signed_and_unsigned_types()
    {
        Ok(Prog("", top: """
            const int MinInt = -2147483647 - 1;
            const int MaxInt = 2147483647;
            const uint MaxUInt = 0xFFFFFFFF;
            static assert(saturatingAdd(MaxInt, 1) == MaxInt);
            static assert(saturatingAdd(MinInt, -1) == MinInt);
            static assert(saturatingSub(MaxInt, MinInt) == MaxInt);
            static assert(saturatingSub(MinInt, MaxInt) == MinInt);
            static assert(saturatingAdd(MaxUInt, MaxUInt) == MaxUInt);
            static assert(saturatingSub((uint)0, MaxUInt) == 0);
            static assert(saturatingAdd((byte)250, 10) == 255);
            static assert(saturatingSub((sbyte)-120, 20) == -128);
            static assert(saturatingAdd((short)32760, 10) == 32767);
            static assert(saturatingSub((ushort)1, 2) == 0);
            static assert(saturatingSub(12, 5) == 7);
            static assert(clamp(1, 2, 4) == 2 && clamp(3, 2, 4) == 3 && clamp(5, 2, 4) == 4);
            static assert(clamp(MaxUInt, 0, MaxUInt) == MaxUInt && clamp(-7, 2, 2) == 2);
            """));
    }

    [Fact]
    public void Integer_limits_reject_invalid_types_and_bounds_and_respect_existing_names()
    {
        Expect(Prog("var x = saturatingAdd(1.0, 2.0);"), "TK2067", "1.0");
        Expect(Prog("var x = saturatingAdd(a, 256);", "byte a;"), "TK2004", "256");
        Expect(Prog("var x = saturatingSub(a, -1);", "uint a;"), "TK2004", "-1");
        Expect(Prog("var x = clamp(0, 0, 1.0);"), "TK2001", "1.0");
        Expect(Prog("var x = clamp(true, false, true);"), "TK2067", "true, false");
        Expect(Prog("var x = clamp(0.0, 2.5, -2.5);"), "TK2069", "2.5, -2.5");
        Expect(Prog("var x = clamp(0, 4, 2);"), "TK2069", "4, 2");
        Expect(Prog("var x = clamp(a, 0, 256);", "byte a;"), "TK2004", "256");
        Expect(Prog("var x = saturatingAdd(1);"), "TK4006", "saturatingAdd");
        Ok(Prog("int x = clamp(2);", "int clamp(int value) { return value; }"));
    }

    [Fact]
    public void Clamp_accepts_dynamic_bounds_and_real_values_with_defined_nan()
    {
        Ok(Prog("""
            i = clamp(i, low, high);
            f = clamp(f, 0.5, limit);
            d = clamp(d, (double)low, 10.0);
            """, """
            int i; int low; int high; float f; float limit; double d;
            static assert(clamp(2.5, 0.0, 1.0) == 1.0);
            static assert(clamp(-2.5, 0.0, 1.0) == 0.0);
            static assert(clamp(0.25, 0.0, 1.0) == 0.25);
            """));
        var compilation = Ok(Prog("f = clamp(ReadF(), low, high); i = clamp(i, 0, ReadI());", """
            float f; float low; float high; int i;
            float ReadF() { low = 1.0; return f; }
            int ReadI() { i = 5; return i; }
            """));
        var result = XProBackend.Build(compilation, "Clamp", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        // every non-constant float operand is tested for NaN before any ordered comparison
        var tests = body.OfType<IrJumpIfFalse>().Where(j => j.Condition is IrUnary { Op: IrUnaryOp.IsNaN }).ToArray();
        Assert.Equal(3, tests.Length);
        var firstCompare = body.IndexOf(body.First(s => s is IrJumpIfFalse { Condition: IrBinary { Op: IrBinaryOp.Lt } }));
        Assert.True(body.IndexOf(tests[^1]) < firstCompare);
    }

    [Fact]
    public void Runtime_limits_preserve_evaluation_order_and_narrow_only_after_range_checks()
    {
        var compilation = Ok(Prog("""
            signed = saturatingAdd(signed, ReadDelta());
            unsigned = saturatingSub(ReadUnsigned(), other);
            limited = clamp(ReadDelta(), -50, 100);
            """, """
            int signed;
            uint unsigned;
            uint other;
            int limited;
            int ReadDelta() { signed = 0; return 1; }
            uint ReadUnsigned() { return unsigned; }
            """));
        var result = XProBackend.Build(compilation, "IntegerLimits", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        foreach (var instruction in new[] { "ADDF", "SUDF", "ILDF", "ULDF", "LTDF", "GTDF", "IDFL", "UDFL" })
            Assert.Contains(instruction, result.Text);

        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var original = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad
            { Place: IrFieldPlace { Field: "signed" } });
        var deltaCalls = body.OfType<IrAssign>().Where(a => a.Value is IrCall { Function: "P.ReadDelta" }).ToArray();
        Assert.Equal(2, deltaCalls.Length);
        var sum = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary
            { Op: IrBinaryOp.Add, Left: IrConvert { Operand: IrLoad left }, Right: IrConvert { Operand: IrLoad right } }
            && left.Place == original.Target && right.Place == deltaCalls[0].Target);
        Assert.Equal(IrTypes.Double, sum.Target.Type);
        Assert.True(body.IndexOf(original) < body.IndexOf(deltaCalls[0]) && body.IndexOf(deltaCalls[0]) < body.IndexOf(sum));

        var upper = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition is IrBinary
            { Op: IrBinaryOp.Gt, Left: IrLoad wide, Right: IrConst { Value: 2147483647d } } && wide.Place == sum.Target);
        var convert = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrConvert
            { Explicit: true, Operand: IrLoad wide } && wide.Place == sum.Target);
        Assert.Equal(new IrLabel(upper.Target), body[body.IndexOf(convert) - 1]);
        Assert.Equal(IrTypes.Int, convert.Target.Type);

        var native = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition is IrBinary
            { Op: IrBinaryOp.Lt, Left: IrLoad value, Right: IrConst { Value: -50L } } && value.Place == deltaCalls[1].Target);
        Assert.True(body.IndexOf(deltaCalls[1]) < body.IndexOf(native));
    }
}
