using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class SwitchExpressionTests : SemanticTestBase
{
    [Fact]
    public void Switch_expression_folds_and_binds_as_an_operand()
    {
        Ok(Prog("int switch = 0; switch = switch switch { 0 => 1, _ => 2 };", top: """
            enum Mode { Off, On }
            const int _ = 2;
            static assert(2 * Mode.On switch { Mode.On => 7, _ => 0, } == 14);
            static assert(((1 + 2) switch { 3 => 1 switch { 1 => 8, _ => 0 }, _ => 0 }) == 8);
            static assert((2 switch { (_) => "match", _ => "other" }) in ["match"]);
            static assert((1 switch { 2 => 5, _ => 9 }) == 9);
            """));
    }

    [Fact]
    public void Switch_expression_checks_patterns_default_and_all_result_types()
    {
        Expect(Prog("var x = 0 switch { 0 => 1 };"), "TK2065", "0 switch");
        Expect(Prog("var x = 0 switch { _ => 1, 0 => 2, _ => 3 };"), "TK2065", "_ => 1");
        Expect(Prog("var x = (byte)0 switch { 1 => 1, (byte)1 => 2, _ => 3 };"), "TK4023", "(byte)1");
        Expect(Prog("var x = 0 switch { item => 1, _ => 2 };", "int item;"), "TK4022", "item =>");
        Expect(Prog("var x = \"text\" switch { _ => 0 };"), "TK4021", "\"text\"");
        Expect(Prog("var x = 0 switch { 0 => 1, _ => false };"), "TK2066", "0 switch");
        Expect(Prog("var x = 0 switch { 0 => (short)1, _ => (ushort)2 };"), "TK2066", "0 switch");
        Expect(Prog("var x = 0 switch { 0 => 1, _ => missing };"), "TK1002", "missing");
    }

    [Fact]
    public void Switch_expression_uses_one_join_for_lazy_arms_and_infers_result_types_from_all_arms()
    {
        var compilation = Ok(Prog("""
            output = enabled && Pick() switch { Mode.On => OnValue(), _ => OffValue() };
            var text = mode switch { Mode.On => shortText, _ => longText };
            var first = mode switch { Mode.On => level, Mode.Off => 3, _ => (short)4 };
            var second = mode switch { Mode.On => (short)4, Mode.Off => level, _ => 3 };
            """, """
            bool enabled;
            bool output;
            Mode mode;
            short level;
            string[4] shortText;
            string[20] longText;
            Mode Pick() { return mode; }
            bool OnValue() { return true; }
            bool OffValue() { return false; }
            """, "enum Mode { Off, On }"));
        var result = XProBackend.Build(compilation, "SwitchExpression", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Equal(new IrStringType(20), Assert.Single(function.Locals, l => l.Name == "text").Type);
        var shortType = new IrScalarType(IrScalar.Short);
        Assert.Equal(shortType, Assert.Single(function.Locals, l => l.Name == "first").Type);
        Assert.Equal(shortType, Assert.Single(function.Locals, l => l.Name == "second").Type);

        var body = function.Body;
        var selector = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Pick" });
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition is IrLoad);
        var dispatch = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition is IrBinary { Op: IrBinaryOp.Ne } compare
            && compare.Left == new IrLoad(selector.Target));
        var whenOn = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.OnValue" });
        var whenOff = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.OffValue" });
        Assert.True(body.IndexOf(guard) < body.IndexOf(selector) && body.IndexOf(selector) < body.IndexOf(dispatch));
        Assert.Equal(new IrLabel(dispatch.Target), body[body.IndexOf(whenOn) - 1]);
        var onExit = Assert.IsType<IrJump>(body[body.IndexOf(whenOn) + 1]);
        var defaultEntry = Assert.IsType<IrJump>(body[body.IndexOf(dispatch) + 1]);
        Assert.Equal(new IrLabel(defaultEntry.Target), body[body.IndexOf(whenOff) - 1]);
        Assert.Equal(new IrLabel(onExit.Target), body[body.IndexOf(whenOff) + 1]);
        Assert.Equal(whenOn.Target, whenOff.Target);
    }

    [Fact]
    public void Switch_expression_lowers_only_the_selected_arm_when_known_and_still_evaluates_a_dynamic_selector()
    {
        var compilation = Ok(Prog("""
            sample = 0 switch { 0 => Selected(), _ => Skipped() };
            sample = Pick() switch { _ => 10 };
            """, """
            int sample;
            int Pick() { return sample; }
            int Selected() { return 2; }
            int Skipped() { return 3; }
            """));
        var result = XProBackend.Build(compilation, "SwitchExpressionConstant", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var calls = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>()
            .Select(a => a.Value).OfType<IrCall>().Select(c => c.Function);
        Assert.Equal(new[] { "P.Selected", "P.Pick" }, calls);
    }

    [Fact]
    public void Switch_patterns_fold_the_first_match_and_prove_exhaustiveness_at_type_edges()
    {
        var compilation = Ok(Prog("""
            boolMatch = enabled switch { false => 0, true => 1 };
            intMatch = input switch { > 0 => 1, 0 => 2, < 0 => 3 };
            """, "bool enabled; int input; int boolMatch; int intMatch;", """
            enum Level : byte { Low = 0, High = 200 }
            const int MinInt = -2147483647 - 1;
            const uint MaxUInt = 0xFFFFFFFF;
            static assert((20.0 switch { <= 20.0 => 1, < 25.0 => 2, 20.0 => 3, _ => 4 }) == 1);
            static assert((25.0 switch { < 25.0 => 1, >= 25.0 => 2, _ => 3 }) == 2);
            static assert((MinInt switch { > MinInt => 0, MinInt => 1 }) == 1);
            static assert((MaxUInt switch { < MaxUInt => 0, MaxUInt => 1 }) == 1);
            static assert(((Level)255 switch { <= Level.Low => 0, > Level.Low => 1 }) == 1);
            """));
        var result = XProBackend.Build(compilation, "ExhaustiveSwitch", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Equal(3, body.OfType<IrJumpIfFalse>().Count());
    }

    [Fact]
    public void Switch_patterns_require_constants_and_an_explicit_default_when_coverage_has_a_gap()
    {
        Expect(Prog("var x = current switch { < threshold => 0, _ => 1 };", "int current; int threshold;"), "TK4022", "threshold =>");
        Expect(Prog("var x = current switch { < true => 0, _ => 1 };", "bool current;"), "TK2002", "< true");
        Expect(Prog("var x = current switch { < 0 => 0, > 0 => 1 };", "int current;"), "TK2065", "current switch");
        Expect(Prog("var x = current switch { Level.Low => 0, Level.High => 1 };",
            "Level current;", "enum Level : byte { Low = 0, High = 1 }"), "TK2065", "current switch");
        Expect(Prog("var x = current switch { < 0.0 => 0, >= 0.0 => 1 };", "float current;"), "TK2065", "current switch");
        Expect(Prog("var x = (current + current) switch { <= 255 => 0 };", "byte current;"), "TK2065", "current +");
    }

    [Fact]
    public void Runtime_switch_evaluates_relations_in_source_order_using_one_selector()
    {
        var compilation = Ok(Prog("""
            output = Read() switch { <= 20.0 => Low(), < 25.0 => Middle(), >= 25.0 => High(), _ => Fallback() };
            """, """
            double temperature;
            double Read() { return temperature; }
            int output;
            int Low() { return 1; }
            int Middle() { return 2; }
            int High() { return 3; }
            int Fallback() { return 4; }
            """));
        var result = XProBackend.Build(compilation, "OrderedSwitch", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var selector = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var value = new IrLoad(selector.Target);
        var dispatch = body.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(3, dispatch.Length);
        IrExpr Compare(IrBinaryOp op, double bound) => new IrBinary(op, value, new IrConst(IrTypes.Double, bound), IrTypes.Bool);
        IrExpr Not(IrExpr match) => new IrUnary(IrUnaryOp.Not, match, IrTypes.Bool);
        // D-062: '>= 25.0' is the mirrored '25.0 <= value', which is false for NaN (on F2 by the equality flag)
        IrExpr Mirrored(IrBinaryOp op, double bound) => new IrBinary(op, new IrConst(IrTypes.Double, bound), value, IrTypes.Bool);
        Assert.Equal(Not(Compare(IrBinaryOp.LeByEqualFlag, 20.0)), dispatch[0].Condition);
        Assert.Equal(Not(Compare(IrBinaryOp.Lt, 25.0)), dispatch[1].Condition);
        Assert.Equal(Not(Mirrored(IrBinaryOp.LeByEqualFlag, 25.0)), dispatch[2].Condition);
        var firstResult = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Low" });
        Assert.Equal(new IrLabel(dispatch[0].Target), body[body.IndexOf(firstResult) - 1]);
        var fallbackJump = Assert.IsType<IrJump>(body[body.IndexOf(dispatch[^1]) + 1]);
        var fallbackResult = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Fallback" });
        Assert.Equal(new IrLabel(fallbackJump.Target), body[body.IndexOf(fallbackResult) - 1]);
    }
}
