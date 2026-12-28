using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class DoWhileTests : SemanticTestBase
{
    [Fact]
    public void Do_while_keeps_its_body_scope()
    {
        Ok(Prog("int Do = 0; do Do = Do + 1; while (false);"));
        Ok(Prog("Item item; while (false) { item.Value = 1; }", top: "struct Item { int Value; }"));
        Expect(Prog("do { } while (1);"), "TK2013", "1)");
        Expect(Prog("do bool local = true; while (local);"), "TK1002", "local)");
    }

    [Fact]
    public void Do_while_counts_only_reachable_exits_from_its_first_iteration()
    {
        Ok(Prog("", """
            int ReturnFirst() { do { return 1; break; } while (false); }
            int SkipDead(bool again) {
                do { if (false) continue; while (true) { break; } return 1; } while (again);
            }
            int Repeat() { do continue; while (true); }
            """));
        Expect(Prog("", "int Retry(bool again) { do continue; while (again); }"), "TK4001", "Retry(");
        Expect(Prog("", "int Stop() { do break; while (true); }"), "TK4001", "Stop(");
    }

    [Fact]
    public void Do_while_tests_after_the_body_and_jumps_within_the_innermost_loop()
    {
        var compilation = Ok(Prog("""
            do {
                do {
                    if (skip) continue;
                    break;
                } while (CheckInner());
                if (skip) continue;
                if (stop) break;
                mark = 1;
            } while (CheckOuter());
            mark = 2;
            do mark = 3; while (false);
            mark = 4;
            """, """
            bool skip;
            bool stop;
            int mark;
            bool CheckInner() { return skip; }
            bool CheckOuter() { return stop; }
            """));
        var result = XProBackend.Build(compilation, "DoWhile", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var inner = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.CheckInner" });
        var outer = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrCall { Function: "P.CheckOuter" });
        var innerTest = Assert.IsType<IrLabel>(body[body.IndexOf(inner) - 1]);
        var outerTest = Assert.IsType<IrLabel>(body[body.IndexOf(outer) - 1]);
        var innerRepeat = Assert.IsType<IrJump>(body[body.IndexOf(inner) + 1]);
        var outerRepeat = Assert.IsType<IrJump>(body[body.IndexOf(outer) + 1]);

        int LabelIndex(int id) => body.IndexOf(new IrLabel(id));
        int JumpIndex(int id) => body.IndexOf(Assert.Single(body.OfType<IrJump>(), s => s.Target == id));
        Assert.True(LabelIndex(outerRepeat.Target) < LabelIndex(innerRepeat.Target));
        Assert.True(LabelIndex(innerRepeat.Target) < JumpIndex(innerTest.Id)
            && JumpIndex(innerTest.Id) < JumpIndex(inner.Target) && JumpIndex(inner.Target) < body.IndexOf(inner));
        Assert.True(LabelIndex(inner.Target) < JumpIndex(outerTest.Id)
            && JumpIndex(outerTest.Id) < JumpIndex(outer.Target) && JumpIndex(outer.Target) < body.IndexOf(outer));

        var stores = body.OfType<IrAssign>().Where(s => s.Target is IrFieldPlace { Field: "mark" }).ToArray();
        Assert.Equal(new long[] { 1, 2, 3, 4 }, stores.Select(s => Assert.IsType<long>(Assert.IsType<IrConst>(s.Value).Value)));
        Assert.True(body.IndexOf(stores[0]) < body.IndexOf(outer) && LabelIndex(outer.Target) < body.IndexOf(stores[1]));
        Assert.DoesNotContain(body.Skip(body.IndexOf(stores[1]) + 1).Take(body.IndexOf(stores[3]) - body.IndexOf(stores[1]) - 1),
            s => s is IrJump or IrJumpIfFalse);
    }
}
