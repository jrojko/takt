using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class OptionalArgumentTests : SemanticTestBase
{
    [Fact]
    public void Defaults_use_the_static_signature_and_preserve_argument_evaluation_order()
    {
        var compilation = Ok(Prog("""
            int concrete = sensor.Read(out _);
            int indirect = reader.Read();
            int ordered = Combine(last: Right(), first: Left());
            int forward = Echo();
            """, """
            Sensor sensor;
            Reader reader = { target = &sensor };
            int Left() { return 1; }
            int Right() { return 3; }
            """, """
            interface ISensor { int Read(out bool ok, int scale = 7); }
            type Sensor : ISensor { int Read(out bool ok, int scale = 9) { ok = true; return scale; } }
            type Reader {
                ref ISensor target;
                int Read() { return target.Read(out _); }
            }
            int Combine(int first, int middle = 2, int last = 3) { return first + middle + last; }
            int Echo(int n = Seed) { return n; }
            const int Seed = true ? 11 : Echo();
            """));
        var module = Build(compilation);
        var entry = module.Functions.Single(f => f.Name == "P.Takt").Body;
        var direct = Assert.IsType<IrCall>(Assert.Single(entry.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Sensor.Read" }).Value);
        Assert.Equal(new IrConst(IrTypes.Int, 9L), direct.Arguments[1]);
        var viaInterface = Assert.IsType<IrInterfaceCall>(
            Assert.Single(module.Functions.Single(f => f.Name == "Reader.Read").Body.OfType<IrReturn>()).Value);
        Assert.IsType<IrAddressOf>(viaInterface.Arguments[0]);
        Assert.Equal(new IrConst(IrTypes.Int, 7L), viaInterface.Arguments[1]);

        var right = Assert.Single(entry.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Right" });
        var left = Assert.Single(entry.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Left" });
        var combine = Assert.IsType<IrCall>(Assert.Single(entry.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Combine" }).Value);
        Assert.True(entry.IndexOf(right) < entry.IndexOf(left));
        Assert.Collection(combine.Arguments, value => Assert.Equal(new IrLoad(left.Target), value),
            value => Assert.Equal(new IrConst(IrTypes.Int, 2L), value), value => Assert.Equal(new IrLoad(right.Target), value));
        var echo = Assert.IsType<IrCall>(Assert.Single(entry.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Echo" }).Value);
        Assert.Equal(new IrConst(IrTypes.Int, 11L), Assert.Single(echo.Arguments));
    }

    [Theory]
    [InlineData("Use(x, last: y);")]
    [InlineData("Use(x, tail: y);")]
    [InlineData("Use(first: x, last: y, tail: x);")]
    public void An_omitted_default_does_not_copy_the_other_arguments(string call)
    {
        var body = Build(Ok(Prog(call, "int x; int y;", """
            void Use(int first, int middle = 2, int last = 3, string[8] text = "abc", int tail = 4) { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        // no temporary before the call: the arguments go straight into the parameter block
        Assert.Empty(body.OfType<IrAssign>());
        var arguments = Assert.IsType<IrCall>(Assert.Single(body.OfType<IrEval>()).Expression).Arguments;
        Assert.Equal(5, arguments.Length);
        Assert.IsType<IrConst>(arguments[1]);
    }

    [Fact]
    public void A_call_in_a_later_argument_still_runs_after_the_earlier_arguments_are_read()
    {
        var body = Build(Ok(Prog("Use(state, last: Change());", """
            int state;
            int Change() { state = 7; return 1; }
            """, """
            void Use(int first, int middle = 2, int last = 3) { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        var assignments = body.OfType<IrAssign>().ToArray();
        Assert.Equal(2, assignments.Length);
        Assert.IsType<IrLoad>(assignments[0].Value);                                   // state before Change()
        Assert.Equal("P.Change", Assert.IsType<IrCall>(assignments[1].Value).Function);
        var use = Assert.IsType<IrCall>(Assert.Single(body.OfType<IrEval>()).Expression);
        Assert.Collection(use.Arguments,
            value => Assert.Equal(new IrLoad(assignments[0].Target), value),
            value => Assert.Equal(new IrConst(IrTypes.Int, 2L), value),
            value => Assert.Equal(new IrLoad(assignments[1].Target), value));
    }

    [Theory]
    [InlineData("Use(last: y, first: x);")]
    [InlineData("Use(tail: x, last: -y, middle: x * y, first: x + 1);")]
    [InlineData("Use(tail: cells[x], last: cells[y], first: (byte)x);")]
    [InlineData("Use(last: text.Length, first: text.IndexOf(\"a\"), label: text);")]
    public void Reordered_arguments_without_side_effects_are_not_copied(string call)
    {
        var body = Build(Ok(Prog(call, "int x; int y; int[4] cells; string[8] text;", """
            void Use(int first, int middle = 2, int last = 3, int tail = 4, string[8] label = "abc") { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        Assert.Empty(body.OfType<IrAssign>());
        Assert.IsType<IrCall>(Assert.Single(body.OfType<IrEval>()).Expression);
    }

    [Fact]
    public void Reordered_arguments_are_read_before_a_call_written_after_them()
    {
        var body = Build(Ok(Prog("Use(tail: a, last: b, middle: Change(), first: c);", """
            int a; int b; int c;
            int Change() { a = 7; return 1; }
            """, """
            void Use(int first, int middle = 2, int last = 3, int tail = 4) { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        // a and b are written before the call, so they are copied in source order; c follows the call and stays inline
        var assignments = body.OfType<IrAssign>().ToArray();
        Assert.Equal(3, assignments.Length);
        Assert.Equal("a", GlobalOrMember(assignments[0].Value));
        Assert.Equal("b", GlobalOrMember(assignments[1].Value));
        Assert.Equal("P.Change", Assert.IsType<IrCall>(assignments[2].Value).Function);
        var use = Assert.IsType<IrCall>(Assert.Single(body.OfType<IrEval>()).Expression);
        Assert.Equal("c", GlobalOrMember(use.Arguments[0]));
        Assert.Equal(new IrLoad(assignments[2].Target), use.Arguments[1]);
        Assert.Equal(new IrLoad(assignments[1].Target), use.Arguments[2]);
        Assert.Equal(new IrLoad(assignments[0].Target), use.Arguments[3]);
    }

    [Fact]
    public void Reordered_calls_run_in_source_order()
    {
        var body = Build(Ok(Prog("Use(last: Right(), first: Left());", """
            int Left() { return 1; }
            int Right() { return 3; }
            """, """
            void Use(int first, int middle = 2, int last = 3) { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        Assert.Equal(["P.Right", "P.Left"],
            body.OfType<IrAssign>().Select(s => Assert.IsType<IrCall>(s.Value).Function));
    }

    [Fact]
    public void A_text_and_a_runtime_address_are_taken_before_a_later_call()
    {
        var body = Build(Ok(Prog("Use(ref cells[index], label: text, count: Change());", """
            int index; int[4] cells; string[8] text;
            int Change() { index = 1; text = "new"; return 1; }
            """, """
            void Use(ref int cell, int count = 0, string[8] label = "abc") { }
            """))).Functions.Single(f => f.Name == "P.Takt").Body;

        var assignments = body.OfType<IrAssign>().ToList();
        var change = assignments.FindIndex(s => s.Value is IrCall { Function: "P.Change" });
        var use = Assert.IsType<IrCall>(Assert.Single(body.OfType<IrEval>()).Expression);
        // the address of cells[index] and the old text are both held in temporaries assigned before the call
        foreach (var argument in new[] { use.Arguments[0], use.Arguments[2] })
        {
            var held = argument is IrAddressOf { Place: IrDerefPlace deref } ? deref.Pointer : argument;
            var position = assignments.FindIndex(s => s.Target == Assert.IsType<IrLoad>(held).Place);
            Assert.InRange(position, 0, change - 1);
        }
    }

    private static string GlobalOrMember(IrExpr value) => Assert.IsType<IrLoad>(value).Place switch
    {
        IrFieldPlace field => field.Field,
        IrGlobalPlace global => global.Name,
        var other => other.ToString()!,
    };

    [Fact]
    public void Discards_use_distinct_typed_storage_and_respect_a_declared_underscore()
    {
        var compilation = Ok(Prog("""
            Read(out _, out _, out _, out _);
            int _ = 5;
            ReadInt(out _);
            """, """
            void Read(out bool a, out bool b, out Reading data, out string[8] label) {
                a = true; b = false; data.level = 3; label = "ok";
            }
            void ReadInt(out int value) { value = 8; }
            """, "struct Reading { int level = 1; }"));
        var body = Build(compilation).Functions.Single(f => f.Name == "P.Takt").Body;
        var calls = body.OfType<IrEval>().Select(e => Assert.IsType<IrCall>(e.Expression)).ToArray();
        var slots = calls[0].Arguments.Select(a => Assert.IsType<IrLocalPlace>(Assert.IsType<IrAddressOf>(a).Place)).ToArray();
        Assert.Equal(4, slots.Distinct().Count());
        Assert.Equal(IrTypes.Bool, slots[0].Type);
        Assert.Equal(IrTypes.Bool, slots[1].Type);
        Assert.IsType<IrStructType>(slots[2].Type);
        Assert.Equal(new IrStringType(8), slots[3].Type);
        var declared = Assert.IsType<IrLocalPlace>(Assert.IsType<IrAddressOf>(Assert.Single(calls[1].Arguments)).Place);
        Assert.Equal("_", declared.Name);
    }

    [Fact]
    public void Invalid_defaults_and_missing_required_arguments_are_reported()
    {
        Expect(Prog("", "void Use(out int value = 1) {}"), "TK2058", "1)");
        Expect(Prog("", "void Use(int a = 1, int b) {}"), "TK2059", "b)");
        Expect(Prog("", "int source; void Use(int a = source) {}"), "TK3007", "source)");
        Expect(Prog("Use(b: 3);", "void Use(int a, int b = 2) {}"), "TK4019", "Use(b:");
        Expect(Prog("Use(ref _);", "void Use(ref int value) {}"), "TK1002", "_");
    }

    private static IrModule Build(Takt.Compiler.Compilation compilation)
    {
        var result = XProBackend.Build(compilation, "OptionalArguments", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!;
    }
}
