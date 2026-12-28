using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class TimingTests : SemanticTestBase
{
    [Fact]
    public void Timers_handle_counter_rollover_rearming_saturation_and_missed_periods()
    {
        var compilation = Ok(Prog("probe.Check();", "Probe probe;", """
            type Probe {
                bool input;
                time age;
                int fired;
                int pulses;
                void Check() {
                    age = duration(input);
                    on after(input, 8ms) fired = fired + 1;
                    on every(10ms) pulses = pulses + 1;
                }
            }
            """));
        var result = XProBackend.Build(compilation, "Timing", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("%SL52", result.Text!);
        var body = result.Module!.Functions.Single(f => f.Name == "Probe.Check").Body;
        var labels = body.Select((statement, index) => (statement, index)).Where(x => x.statement is IrLabel)
            .ToDictionary(x => ((IrLabel)x.statement).Id, x => x.index);
        var fields = new Dictionary<string, long>();
        const uint start = uint.MaxValue - 5;

        Observe(0, false, 0, 0, 0);
        Observe(3, true, 0, 0, 0);
        Observe(8, true, 5, 0, 0);
        Observe(11, true, 8, 1, 1);
        Observe(11, true, 8, 1, 1);
        Observe(37, true, 34, 1, 2);
        Observe(39, false, 0, 1, 2);
        Observe(40, true, 0, 1, 3);
        Observe(48, true, 8, 2, 3);
        Observe(48 + (uint)int.MaxValue + 3, true, int.MaxValue, 2, 4);

        void Observe(uint offset, bool input, long age, long fired, long pulses)
        {
            var clock = unchecked(start + offset);
            var locals = new Dictionary<string, long>();
            fields["input"] = input ? 1 : 0;
            for (var i = 0; i < body.Length; i++)
            {
                switch (body[i])
                {
                    case IrAssign { Target: IrLocalPlace local, Value: var value }:
                        locals[local.Name] = Eval(value);
                        break;
                    case IrAssign { Target: IrFieldPlace field, Value: var value }:
                        fields[field.Field] = Eval(value);
                        break;
                    case IrJump jump:
                        i = labels[jump.Target];
                        break;
                    case IrJumpIfFalse jump:
                        if (Eval(jump.Condition) == 0) i = labels[jump.Target];
                        break;
                    case IrLabel or IrSourceLine or IrReturn:
                        break;
                    default:
                        throw new InvalidOperationException(body[i].ToString());
                }
            }

            Assert.Equal(age, fields.GetValueOrDefault("age"));
            Assert.Equal(fired, fields.GetValueOrDefault("fired"));
            Assert.Equal(pulses, fields.GetValueOrDefault("pulses"));

            long Eval(IrExpr expression) => expression switch
            {
                IrConst { Value: long value } => value,
                IrConst { Value: bool flag } => flag ? 1 : 0,
                IrLoad { Place: IrExternPlace { PlcSymbol: "%SL52" } } => clock,
                IrLoad { Place: IrLocalPlace local } => locals[local.Name],
                IrLoad { Place: IrFieldPlace field } => fields.GetValueOrDefault(field.Field),
                IrConvert c => Eval(c.Operand),
                IrBinary { Op: IrBinaryOp.Sub } b => unchecked((uint)(Eval(b.Left) - Eval(b.Right))),
                IrBinary { Op: IrBinaryOp.Add } b => Eval(b.Left) + Eval(b.Right),
                IrBinary { Op: IrBinaryOp.Ge } b => Eval(b.Left) >= Eval(b.Right) ? 1 : 0,
                IrBinary { Op: IrBinaryOp.Lt } b => Eval(b.Left) < Eval(b.Right) ? 1 : 0,
                IrBinary { Op: IrBinaryOp.Rem } b => Eval(b.Left) % Eval(b.Right),
                _ => throw new InvalidOperationException(expression.ToString()),
            };
        }
    }

    [Theory]
    [InlineData("on after(input, 0ms) { }", "TK2049", "0ms")]
    [InlineData("on every(period) { }", "TK2049", "period)", 1)]
    [InlineData("age = duration(period);", "TK2013", "period)", 1)]
    public void Timing_validates_condition_and_interval(string statement, string code, string marker, int occurrence = 1)
    {
        Expect(Prog(statement, "bool input; time age; time period = 1s;"), code, marker, occurrence);
    }
}
