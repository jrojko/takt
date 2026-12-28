using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class LocalInferenceTests : SemanticTestBase
{
    [Fact]
    public void Var_infers_values_and_keeps_a_visible_type_named_var()
    {
        var compilation = Ok(Prog("""
            var number = 42;
            var timeout = 30min;
            var mode = Mode.On;
            var total = sum(sensors.value);
            var text = "OK";
            var snapshot = reading;
            for (var i = 0; i < 2; i = i + 1) { number = number + i; }
            """, "Sensor[2] sensors; Reading reading;", """
            enum Mode : byte { Off, On }
            type Sensor { int value; }
            struct Reading { int count; }
            """));
        var locals = Build(compilation).Functions.Single(f => f.Name == "P.Takt").Locals.ToDictionary(loc => loc.Name);
        Assert.Equal(IrTypes.Int, locals["number"].Type);
        Assert.Equal(IrTypes.Time, locals["timeout"].Type);
        Assert.Equal(new IrScalarType(IrScalar.Byte), locals["mode"].Type);
        Assert.Equal(IrTypes.Int, locals["total"].Type);
        Assert.Equal(new IrStringType(2), locals["text"].Type);
        Assert.IsType<IrStructType>(locals["snapshot"].Type);
        Ok(Prog("var explicitType; explicitType = 3;", top: "alias var = int;"));
    }

    [Fact]
    public void Out_declarations_initialize_at_the_call_and_are_visible_after_it()
    {
        var compilation = Ok(Prog("""
            if (TryRead(out float temperature)) result = temperature;
            else result = temperature + 1.0;
            result = temperature;
            Read(out var count, out string[8] text);
            counter = count;
            label = text;
            if (false) Read(out var skipped, out _);
            """, """
            float result;
            int counter;
            string[8] label;
            bool TryRead(out float value) { value = 5.0; return false; }
            void Read(out int count, out string[8] text) { count = 3; text = "ok"; }
            """));
        var entry = Build(compilation).Functions.Single(f => f.Name == "P.Takt");
        var branch = Assert.Single(entry.Body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.TryRead" });
        var firstCall = Assert.IsType<IrCall>(branch.Condition);
        var temp = Assert.IsType<IrLocalPlace>(Assert.IsType<IrAddressOf>(Assert.Single(firstCall.Arguments)).Place);
        Assert.Equal(IrTypes.Float, temp.Type);
        var init = Assert.Single(entry.Body.OfType<IrAssign>(), s => s.Target == temp);
        Assert.True(entry.Body.IndexOf(init) < entry.Body.IndexOf(branch));
        Assert.Equal(3, entry.Body.OfType<IrAssign>().Count(s => s.Target is IrFieldPlace { Field: "result" }));

        var read = Assert.IsType<IrCall>(Assert.Single(entry.Body.OfType<IrEval>(), e => e.Expression is IrCall { Function: "P.Read" }).Expression);
        Assert.Collection(read.Arguments,
            value => Assert.Equal(IrTypes.Int, Assert.IsType<IrAddressOf>(value).Place.Type),
            value => Assert.Equal(new IrStringType(8), Assert.IsType<IrAddressOf>(value).Place.Type));
        Assert.DoesNotContain(entry.Locals, loc => loc.Name == "skipped");
    }

    [Fact]
    public void Var_and_out_declarations_check_type_and_scope()
    {
        Expect(Prog("var missing;"), "TK2060", "var");
        Expect(Prog("var values = [1, 2];"), "TK2060", "[1,");
        Expect(Prog("var count = 1; count = false;"), "TK2001", "false");
        Expect(Prog("Read(out float x);", "void Read(out int count) {}"), "TK2001", "float");
        Expect(Prog("int count; Read(out var count);", "void Read(out int value) {}"), "TK1011", "count)");
        Expect(Prog("Read(out var count, count);", "void Read(out int value, int input) {}"), "TK1002", "count);");
        Expect(Prog("if (ready || Read(out var count)) {}", "bool ready; bool Read(out int count) { return true; }"),
            "TK4020", "var count");
        Expect(Prog("if (false) Read(out var count); used = count;", "int used; void Read(out int value) {}"),
            "TK1002", "count;");
        Expect(Prog("Read(out var count);", "[Conditional(NEVER_DEFINED)] void Read(out int value) {}"),
            "TK4020", "var count");
    }

    private static IrModule Build(Takt.Compiler.Compilation compilation)
    {
        var result = XProBackend.Build(compilation, "LocalInference", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!;
    }
}
