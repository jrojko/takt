using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class ComparisonTests : SemanticTestBase
{
    [Fact]
    public void Comparison_sequences_fold_and_use_relational_precedence()
    {
        Ok(Prog("", top: """
            enum Mode { Auto, Night, Holiday }
            static assert(0 <= 2 < 3 >= 3);
            static assert(!(0 < 2 < 2));
            static assert(18.0 in 18.0..24.0 && 24.0 in 18.0..24.0);
            static assert(@22:00 in @20:00..@23:59);
            static assert(Mode.Night in [Mode.Auto, Mode.Night, Mode.Night]);
            static assert(!(Mode.Holiday in []));
            static assert("auto" in ["ručně", "auto"]);
            """));
    }

    [Fact]
    public void Comparison_sequences_reject_invalid_types_and_reversed_constant_bounds()
    {
        Expect(Prog("bool match = 0 < true < 100;"), "TK2002", "0 <");
        Expect(Prog("bool match = 0 in 10..2;"), "TK2052", "10..2");
        Expect(Prog("bool match = 0 in true..false;"), "TK2051", "0 in");
        Expect(Prog("bool match = 0 in [1, true];"), "TK2002", "0 in");
    }

    [Fact]
    public void Comparison_sequences_capture_operands_and_guard_only_the_remaining_chain_or_list()
    {
        var compilation = Ok(Prog("""
            bool chain = Read() < Low() <= High();
            bool range = Read() in Low()..High();
            bool list = Read() in [Low(), High()];
            bool empty = Read() in [];
            bool text = label in [Label(), "manual"];
            bool aggregate = any(probes.value in 0..100);
            foreach (Probe probe in probes) { bool inside = probe.value in 0..100; }
            """, """
            int value;
            string[12] label;
            Probe[2] probes;
            int Read() { value = value + 1; return value; }
            int Low() { value = value + 2; return value; }
            int High() { value = value + 3; return value; }
            string[12] Label() { label = "auto"; return label; }
            """, "type Probe { int value; }"));
        var result = XProBackend.Build(compilation, "Comparison", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("SCMP", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var read = body.OfType<IrAssign>().Where(s => s.Value is IrCall { Function: "P.Read" }).ToArray();
        var low = body.OfType<IrAssign>().Where(s => s.Value is IrCall { Function: "P.Low" }).ToArray();
        var high = body.OfType<IrAssign>().Where(s => s.Value is IrCall { Function: "P.High" }).ToArray();
        Assert.Equal(4, read.Length);
        Assert.Equal(3, low.Length);
        Assert.Equal(3, high.Length);
        for (var i = 0; i < high.Length; i++)
        {
            Assert.True(body.IndexOf(read[i]) < body.IndexOf(low[i]));
            var between = body.Skip(body.IndexOf(low[i]) + 1).Take(body.IndexOf(high[i]) - body.IndexOf(low[i]) - 1);
            if (i == 1) Assert.DoesNotContain(between, s => s is IrJumpIfFalse);
            else
            {
                var guard = Assert.Single(between.OfType<IrJumpIfFalse>());
                Assert.Contains(body.Skip(body.IndexOf(high[i]) + 1), s => s is IrLabel label && label.Id == guard.Target);
                Assert.Equal(i == 2, guard.Condition is IrUnary { Op: IrUnaryOp.Not });
            }
        }

        var chainFirst = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrBinary { Op: IrBinaryOp.Lt } cmp
            && cmp.Left == new IrLoad(read[0].Target));
        var chainSecond = Assert.Single(body.OfType<IrAssign>(), s => s.Target == chainFirst.Target
            && s.Value is IrBinary { Op: IrBinaryOp.Le });
        Assert.Equal(new IrLoad(low[0].Target), ((IrBinary)chainFirst.Value).Right);
        Assert.Equal(new IrLoad(low[0].Target), ((IrBinary)chainSecond.Value).Left);
    }
}
