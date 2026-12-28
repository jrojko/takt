using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class SwitchTests : SemanticTestBase
{
    [Fact]
    public void Switch_checks_labels_scopes_and_explicit_section_exits()
    {
        Ok(Prog("int switch = 0; int case = 1; int default = 2; int nobreak = switch + case + default;"));
        Ok(Prog("""
            switch (selector) {
                case 0: const int value = 1; static assert(value == 1); break;
                case 1: int value = 2; break;
            }
            """, "int selector;"));
        Expect(Prog("switch (x) { case 1: break; case (byte)1: break; }", "byte x;"), "TK4023", "case (byte)1");
        Expect(Prog("switch (x) { case x: break; }", "int x;"), "TK4022", "x:");
        Expect(Prog("switch (x) { case 256: break; }", "byte x;"), "TK2004", "256");
        Expect(Prog("switch (x) { default: break; default: break; }", "int x;"), "TK4024", "default:", 2);
        Expect(Prog("switch (x) { case 0: if (flag) return; }", "int x; bool flag;"), "TK4025", "case");
        Expect(Prog("switch (x) { case 0: }", "int x;"), "TK4025", "case");
        Expect(Prog("switch (x) { case 0: int v = 1; nobreak; default: x = v; break; }", "int x;"), "TK1002", "v;");
        Expect(Prog("switch (x) { default: nobreak; }", "int x;"), "TK4026", "nobreak");
        Expect(Prog("switch (x) { case 0: if (flag) nobreak; break; default: break; }", "int x; bool flag;"), "TK4026", "nobreak");
        Expect(Prog("nobreak;"), "TK4026", "nobreak");
        Expect(Prog("switch (0) { case 0: continue; }"), "TK4003", "continue");
    }

    [Fact]
    public void Switch_return_analysis_follows_nobreak_and_accounts_for_no_match()
    {
        Ok(Prog("", """
            int Select(int x) {
                switch (x) {
                    case 0: nobreak;
                    case 1: nobreak;
                    default: return 2;
                }
            }
            int SelectBool(bool x) { switch (x) { case true: return 1; case false: return 2; } }
            int SelectConstant() { switch (1) { case 1: return 2; } }
            int Loop() { while (true) { switch (0) { case 0: break; } } }
            """));
        Expect(Prog("", "int Missing(int x) { switch (x) { case 0: return 1; } }"), "TK4001", "Missing(");
        Expect(Prog("", "int Missing() { do { switch (0) { case 0: continue; } } while (false); }"),
            "TK4001", "Missing(");
    }

    [Fact]
    public void Switch_dispatches_once_and_nobreak_enters_the_next_body_without_a_test()
    {
        var compilation = Ok(Prog("""
            switch (Read()) {
                case Mode.A:
                case Mode.B:
                    mark = 1;
                    nobreak;
                default:
                    mark = 2;
                    nobreak;
                case Mode.C:
                    mark = 3;
                    break;
            }
            mark = 4;
            """, """
            Mode mode;
            int mark;
            Mode Read() { return mode; }
            """, "enum Mode { A, B, C }"));
        var result = XProBackend.Build(compilation, "SwitchDispatch", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var selector = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Read" });
        var dispatch = body.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(3, dispatch.Length);
        Assert.All(dispatch, test => Assert.True(test.Condition is IrBinary { Op: IrBinaryOp.Ne } comparison
            && comparison.Left == new IrLoad(selector.Target)));
        Assert.Equal(dispatch[0].Target, dispatch[1].Target);
        var stores = body.OfType<IrAssign>().Where(s => s.Target is IrFieldPlace { Field: "mark" }).ToArray();
        Assert.Equal(new long[] { 1, 2, 3, 4 }, stores.Select(s => Assert.IsType<long>(Assert.IsType<IrConst>(s.Value).Value)));
        Assert.True(body.IndexOf(dispatch[^1]) < body.IndexOf(stores[0]));
        var fallback = Assert.IsType<IrJump>(body[body.IndexOf(dispatch[^1]) + 1]);
        Assert.True(body.IndexOf(stores[0]) < body.IndexOf(new IrLabel(fallback.Target))
            && body.IndexOf(new IrLabel(fallback.Target)) < body.IndexOf(stores[1]));
        var fallThroughBodies = body.Skip(body.IndexOf(stores[0]) + 1).Take(body.IndexOf(stores[2]) - body.IndexOf(stores[0]) - 1);
        Assert.DoesNotContain(fallThroughBodies, s => s is IrJump or IrJumpIfFalse);
        var mustBreak = Assert.Single(body.Skip(body.IndexOf(stores[2]) + 1)
            .Take(body.IndexOf(stores[3]) - body.IndexOf(stores[2]) - 1).OfType<IrJump>());
        Assert.Contains(new IrLabel(mustBreak.Target), body.Skip(body.IndexOf(mustBreak) + 1));
    }

    [Fact]
    public void Switch_break_and_continue_choose_their_own_enclosing_targets()
    {
        var compilation = Ok(Prog("""
            while (Again()) {
                switch (mode) {
                    case 0:
                        while (Inner()) { break; }
                        switch (mode) { case 1: break; }
                        continue;
                    default: break;
                }
                mark = 1;
                break;
            }
            mark = 2;
            """, """
            int mode;
            int mark;
            bool Again() { return true; }
            bool Inner() { return true; }
            """));
        var result = XProBackend.Build(compilation, "SwitchNesting", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var outer = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.Again" });
        var inner = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.Inner" });
        var outerTop = Assert.IsType<IrLabel>(body[body.IndexOf(outer) - 1]);
        var nestedSwitch = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Ne, Right: IrConst { Value: 1L } });
        var outerSwitch = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Ne, Right: IrConst { Value: 0L } });
        var innerExit = body.IndexOf(new IrLabel(inner.Target));
        Assert.Contains(new IrJump(inner.Target), body.Skip(body.IndexOf(inner) + 1).Take(innerExit - body.IndexOf(inner) - 1));
        var nestedEnd = Assert.IsType<IrJump>(body[body.IndexOf(nestedSwitch) + 1]).Target;
        var switchDefault = Assert.IsType<IrJump>(body[body.IndexOf(outerSwitch) + 1]).Target;
        var defaultIndex = body.IndexOf(new IrLabel(switchDefault));
        var continuePath = body.Skip(body.IndexOf(new IrLabel(nestedEnd)) + 1)
            .Take(defaultIndex - body.IndexOf(new IrLabel(nestedEnd)) - 1);
        Assert.Equal(new IrJump(outerTop.Id), Assert.Single(continuePath.OfType<IrJump>()));
        var switchBreak = Assert.IsType<IrJump>(body.Skip(defaultIndex + 1).First(s => s is not IrSourceLine));
        var firstStore = body.OfType<IrAssign>().First(s => s.Target is IrFieldPlace { Field: "mark" });
        Assert.True(defaultIndex < body.IndexOf(new IrLabel(switchBreak.Target))
            && body.IndexOf(new IrLabel(switchBreak.Target)) < body.IndexOf(firstStore));
        Assert.Contains(new IrJump(outer.Target), body.Skip(body.IndexOf(firstStore) + 1));
    }
}
