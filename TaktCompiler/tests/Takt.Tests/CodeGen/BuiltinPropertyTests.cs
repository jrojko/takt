using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class BuiltinPropertyTests : SemanticTestBase
{
    [Fact]
    public void Fixed_array_and_scalar_properties_are_typed_constants()
    {
        Ok(Prog("", top: """
            global int[-5..10] values;
            global string[8][2, -3..-1] matrix;
            alias Octet = byte;
            typedef Octet Register;
            typedef float Temperature;
            const Register Maximum = Register.MaxValue;
            static assert(values.Length == 16 && values.Rank == 1);
            static assert(values.LowerBound == -5 && values.UpperBound == 10);
            static assert(matrix.Length == 6 && matrix.Rank == 2);
            static assert(matrix.GetLength(1) == 3 && matrix.GetLowerBound(1) == -3);
            static assert(matrix.GetUpperBound(0) == 1);
            static assert(Octet.MinValue == 0 && (byte)Maximum == 255);
            static assert(sbyte.MinValue == -128 && int.MinValue == -2147483648);
            static assert(Register.BitCount == 8 && word.BitCount == 16 && dword.BitCount == 32);
            static assert(uint.MaxValue == 0xFFFFFFFF);
            static assert(Temperature.MinValue < (Temperature)0 && float.MaxValue.IsFinite);
            static assert(double.MinValue == -double.MaxValue && double.MaxValue.IsFinite);
            """));
    }

    [Fact]
    public void Inferred_array_bounds_read_the_slice_count()
    {
        var compilation = Ok(Prog("""
            size = full.Size();
            last = blank.values.UpperBound;
            """, """
            int[3] data;
            Group full = { values = [&data[0], &data[1], &data[2]] };
            Group blank = { values = [] };
            int size;
            int last;
            """, """
            type Group {
                ref int[] values;
                int Size() { return values.GetLength(0); }
            }
            """));
        var result = XProBackend.Build(compilation, "ArrayProperties", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var size = result.Module!.Functions.Single(f => f.Name == "Group.Size").Body;
        Assert.Contains(size, s => s is IrReturn { Value: IrLoad { Place: IrFieldPlace { Field: "count" } } });
        var body = result.Module.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Contains(body.OfType<IrAssign>(), s => s.Value is IrBinary
            { Op: IrBinaryOp.Sub, Left: IrLoad { Place: IrFieldPlace { Field: "count" } }, Right: IrConst { Value: 1L } });
        Expect(Prog("int n = matrix.GetLength(d);", "int[2, 3] matrix; int d;"), "TK2070", "d)");
    }

    [Fact]
    public void Real_properties_fold_and_emit_classification_of_one_runtime_sample()
    {
        var compilation = Ok(Prog("""
            float special = float.NaN;
            double infinite = double.NegativeInfinity;
            nan = Read().IsNaN;
            finite = infinite.IsFinite;
            infinity = special.IsInfinity;
            """, """
            bool nan;
            bool finite;
            bool infinity;
            Voltage input;
            Voltage Read() { return input; }
            """, """
            typedef double Voltage;
            static assert(float.NaN.IsNaN && !float.NaN.IsInfinity && !float.NaN.IsFinite);
            static assert(double.PositiveInfinity.IsInfinity && !double.NegativeInfinity.IsFinite);
            static assert(!Voltage.NegativeInfinity.IsNaN && Voltage.NaN.IsNaN);
            static assert((-0.0).IsFinite && 1e-40.IsFinite && 1e-300.IsFinite);
            static assert(((float)double.PositiveInfinity).IsInfinity && ((double)float.NaN).IsNaN);
            """));
        var result = XProBackend.Build(compilation, "RealProperties", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var read = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Read" });
        Assert.Contains(body.OfType<IrAssign>(), s => s.Value is IrUnary
            { Op: IrUnaryOp.IsNaN, Operand: IrLoad load } && load.Place == read.Target);
        Assert.Contains("$7FF00000", result.Text);
        Assert.Contains("$7F800000", result.Text);
    }
}
