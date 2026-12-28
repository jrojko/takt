using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// R12-R14 and R17-R19: time traces over the IR. The traces T1-T7 and T11 are those of
/// docs/language-constructs/reactivity-rules.md.
/// </summary>
public class ReactiveTests : SemanticTestBase
{
    private const string Inputs = "bool a; bool b; bool c; bool u; int v;";

    /// <summary>Evaluates <c>output = expression;</c> of one instance at chosen times of the millisecond counter.</summary>
    private sealed class Probe
    {
        private readonly IReadOnlyDictionary<string, IrFunction> _functions;
        private readonly Dictionary<string, long> _fields = [];
        private readonly uint _start;

        public Probe(string statements, uint start = 0, string members = Inputs, OptimizationPasses passes = OptimizationPasses.None)
        {
            var compilation = Compile(Prog("probe.Check();", "Probe probe;",
                $"type Probe {{ {members} bool output; int ran; void Check() {{ {statements} }} }}"), options: new() { Optimizations = passes });
            Assert.Empty(compilation.Diagnostics);
            var result = XProBackend.Build(compilation, "Reactive", new XProOptions(Generator: "takt-test"));
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Function = result.Module!.Functions.Single(f => f.Name == "Probe.Check");
            _functions = result.Module.Functions.ToDictionary(f => f.Name);
            _start = start;
        }

        public IrFunction Function { get; }

        public int ClockReads { get; private set; }

        public long this[string field]
        {
            get => _fields.GetValueOrDefault(field);
            set => _fields[field] = value;
        }

        /// <summary>One evaluation at <paramref name="time"/>; the named inputs are true, the other bools false.</summary>
        public bool At(long time, string set = "")
        {
            foreach (var name in new[] { "a", "b", "c", "u" }) _fields[name] = set.Split(' ').Contains(name) ? 1 : 0;
            ClockReads = 0;
            Execute(Function, unchecked(_start + (uint)time), "", []);
            return _fields.GetValueOrDefault("output") != 0;
        }

        /// <summary>Runs a method; the fields of the instance (a timer of O16) are stored below <paramref name="path"/>.</summary>
        private long Execute(IrFunction function, uint clock, string path, long[] arguments)
        {
            var body = function.Body;
            var labels = body.Select((statement, index) => (statement, index)).Where(x => x.statement is IrLabel)
                .ToDictionary(x => ((IrLabel)x.statement).Id, x => x.index);
            var locals = arguments.Select((value, i) => (function.Locals[i].Name, value)).ToDictionary(x => x.Name, x => x.value);
            var steps = 0;
            for (var i = 0; i < body.Length; i++)
            {
                Assert.True(++steps < 10_000, "the body does not end");
                switch (body[i])
                {
                    case IrAssign { Target: IrLocalPlace local, Value: var value }:
                        locals[local.Name] = Eval(value);
                        break;
                    case IrAssign { Target: IrFieldPlace field, Value: var value }:
                        _fields[path + field.Field] = Eval(value);
                        break;
                    case IrJump jump:
                        i = labels[jump.Target];
                        break;
                    case IrJumpIfFalse jump:
                        if (Eval(jump.Condition) == 0) i = labels[jump.Target];
                        break;
                    case IrReturn { Value: { } value }:
                        return Eval(value);
                    case IrReturn:
                        i = body.Length;
                        break;
                    case IrLabel or IrSourceLine:
                        break;
                    default:
                        throw new InvalidOperationException(body[i].ToString());
                }
            }
            return 0;

            long Eval(IrExpr expression) => expression switch
            {
                IrConst { Value: long value } => value,
                IrConst { Value: bool flag } => flag ? 1 : 0,
                IrLoad { Place: IrExternPlace { PlcSymbol: "%SL52" } } => Count(),
                IrLoad { Place: IrLocalPlace local } => locals[local.Name],
                IrLoad { Place: IrFieldPlace field } => _fields.GetValueOrDefault(path + field.Field),
                IrConvert conversion => Eval(conversion.Operand),
                IrCall { Function: var name, Receiver: IrFieldPlace timer } call when _functions[name].StackArguments > 0 =>
                    Execute(_functions[name], clock, timer.Field + ".", [.. call.Arguments.Select(Eval)]),
                // the only other call of the traces is the source method: it counts itself and returns the input b
                IrCall => Source(),
                IrUnary { Op: IrUnaryOp.Not } not => Eval(not.Operand) == 0 ? 1 : 0,
                IrEdge edge => Edge(edge),
                IrBinary binary => Binary(binary.Op, Eval(binary.Left), Eval(binary.Right), binary),
                _ => throw new InvalidOperationException(expression.ToString()),
            };

            // LETX (D-066): the stored bit starts true, which the init routine of the instance would set; the result is the
            // operand without the stored bit, and the stored bit becomes the operand
            long Edge(IrEdge edge)
            {
                var value = Eval(edge.Operand);
                var before = _fields.GetValueOrDefault(edge.State.Field, 1);
                _fields[edge.State.Field] = value;
                return value != 0 && before == 0 ? 1 : 0;
            }

            long Source()
            {
                _fields["ran"] = _fields.GetValueOrDefault("ran") + 1;
                return _fields["b"];
            }

            long Count()
            {
                ClockReads++;
                return clock;
            }

            static long Binary(IrBinaryOp op, long left, long right, IrBinary node) => op switch
            {
                IrBinaryOp.Sub => unchecked((uint)(left - right)),
                IrBinaryOp.Add => left + right,
                IrBinaryOp.Rem => left % right,
                IrBinaryOp.And => left & right,
                IrBinaryOp.Or => left | right,
                IrBinaryOp.Eq => left == right ? 1 : 0,
                IrBinaryOp.Ne => left != right ? 1 : 0,
                IrBinaryOp.Ge => left >= right ? 1 : 0,
                IrBinaryOp.Gt => left > right ? 1 : 0,
                IrBinaryOp.Lt => left < right ? 1 : 0,
                _ => throw new InvalidOperationException(node.ToString()),
            };
        }

        /// <summary>Checks a trace written as <c>(time, inputs, expected output)</c>.</summary>
        public void Trace(params (long Time, string Set, int Output)[] steps)
        {
            foreach (var (time, set, output) in steps)
                Assert.True(At(time, set) == (output != 0), $"t={time} [{set}]: expected {output}");
        }
    }

    // A rollover of the counter falls inside the traces.
    private const uint BeforeRollover = uint.MaxValue - 700;

    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void T1_a_new_trigger_restarts_a_running_pulse(uint start) =>
        new Probe("output = pulse(2s) triggered rising(a);", start).Trace(
            (0, "", 0), (10, "a", 1), (20, "", 1), (1500, "a", 1), (2010, "", 1), (3499, "", 1), (3500, "", 0),
            (3510, "", 0), (5000, "a", 1), (6999, "", 1), (7000, "", 0));

    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void T2_repeat_of_blink_keeps_the_last_impulse_and_drops_the_last_gap(uint start) =>
        new Probe("output = repeat(blink(300ms), 3) triggered rising(a);", start).Trace(
            (0, "", 0), (1, "a", 1), (301, "", 0), (601, "", 1), (901, "", 0), (1201, "", 1), (1501, "", 0),
            (1601, "", 0), (1801, "", 0), (2101, "", 0),
            // the next activation counts from zero again
            (3000, "a", 1), (3300, "", 0), (3600, "", 1));

    [Fact]
    public void T3_a_long_cycle_makes_only_one_change_of_phase() =>
        new Probe("output = blink(300ms);").Trace((0, "", 1), (1000, "", 0), (1100, "", 0), (1300, "", 1));

    [Fact]
    public void Blink_has_unequal_phases_which_start_at_the_observing_evaluation() =>
        new Probe("output = blink(200ms, 500ms);", BeforeRollover).Trace(
            (0, "", 1), (199, "", 1), (250, "", 0), (749, "", 0), (750, "", 1), (949, "", 1), (950, "", 0),
            (1449, "", 0), (1450, "", 1));

    [Fact]
    public void T4_a_pulse_which_is_not_evaluated_ends_at_the_next_evaluation()
    {
        var probe = new Probe("if (!c) output = pulse(2s) triggered rising(a);");
        probe.Trace((0, "", 0), (0, "a", 1), (100, "c", 1), (3000, "c", 1), (5000, "", 0));
    }

    [Fact]
    public void T5_until_wins_over_the_trigger_and_over_the_completion()
    {
        const string expression = "output = pulse(1s) triggered rising(a) until u;";
        new Probe(expression).Trace((0, "", 0), (0, "a", 1), (10, "", 1), (1000, "u a", 0), (1010, "a", 0), (1020, "", 0),
            (1030, "a", 1), (1040, "a u", 0), (1050, "a", 0));
        // without until the same evaluation restarts instead of completing
        new Probe(expression).Trace((0, "", 0), (0, "a", 1), (10, "", 1), (1000, "a", 1), (1999, "", 1), (2000, "", 0));
    }

    [Fact]
    public void Until_without_trigger_cancels_for_ever_even_at_the_first_evaluation()
    {
        new Probe("output = blink(1s) until u;").Trace((0, "", 1), (10, "u", 0), (20, "", 0), (5000, "", 0));
        new Probe("output = blink(1s) until u;").Trace((0, "u", 0), (10, "", 0), (1000, "", 0));
    }

    [Fact]
    public void T6_while_activates_by_its_level_and_cancels_when_it_falls() =>
        new Probe("output = pulse(1s) while c;").Trace((0, "c", 1), (999, "c", 1), (1000, "c", 0), (1200, "c", 0),
            (1500, "", 0), (2000, "c", 1), (2500, "", 0), (2600, "c", 1), (3599, "c", 1), (3600, "c", 0));

    [Fact]
    public void T7_after_until_a_new_rise_of_while_is_required() =>
        new Probe("output = blink(1s) until u while c;").Trace((0, "c", 1), (10, "c u", 0), (20, "c", 0), (30, "", 0),
            (40, "c", 1), (50, "u", 0), (60, "c u", 0), (70, "c", 0), (80, "", 0), (90, "c", 1));

    [Fact]
    public void Repeat_of_an_event_delivers_events_in_neighbouring_evaluations()
    {
        var probe = new Probe("output = repeat(changed(v), 2) triggered rising(a);", members: Inputs);
        probe.Trace((0, "", 0));
        // T11: a change which coincides with the activation is not counted
        probe["v"] = 1;
        probe.Trace((1, "a", 0));
        probe["v"] = 2;
        probe.Trace((2, "", 1));
        probe["v"] = 3;
        probe.Trace((3, "", 1));
        probe["v"] = 4;
        probe.Trace((4, "", 0));
    }

    [Fact]
    public void On_repeat_runs_once_per_event()
    {
        var probe = new Probe("on repeat(every(10ms), 3) ran = ran + 1;", BeforeRollover);
        foreach (var time in new long[] { 0, 9, 10, 11, 20, 55, 70, 80, 90 }) probe.At(time);
        Assert.Equal(3, probe["ran"]);
    }

    [Fact]
    public void Repeat_of_a_level_counts_a_level_which_is_true_at_the_first_sample() =>
        new Probe("output = repeat(b, 2);").Trace((0, "b", 1), (1, "b", 1), (2, "", 0), (3, "b", 1), (4, "b", 1),
            (5, "", 0), (6, "b", 0), (7, "", 0), (8, "b", 0));

    [Fact]
    public void T11_a_count_of_zero_never_evaluates_the_source()
    {
        var probe = new Probe("output = repeat(Source(), 0) triggered rising(a);",
            members: Inputs + " bool Source() { ran = ran + 1; return true; }");
        probe.Trace((0, "", 0), (1, "a", 0), (2, "", 0));
        Assert.Equal(0, probe["ran"]);
    }

    [Fact]
    public void A_source_is_evaluated_only_while_the_expression_is_active()
    {
        var probe = new Probe("output = repeat(Source(), 2) triggered rising(a);",
            members: Inputs + " bool Source() { ran = ran + 1; return b; }");
        probe.Trace((0, "b", 0), (1, "b", 0));
        Assert.Equal(0, probe["ran"]);
        probe.Trace((2, "a b", 1), (3, "", 0), (4, "b", 1), (5, "", 0), (6, "b", 0), (7, "b", 0));
        Assert.Equal(4, probe["ran"]);
    }

    [Fact]
    public void Control_conditions_run_at_every_evaluation_so_their_detectors_stay_armed() =>
        // b rises while u holds: the trigger is consumed and cannot fire later.
        new Probe("output = pulse(1s) triggered rising(a) until u;").Trace(
            (0, "", 0), (1, "a u", 0), (2, "a", 0), (3, "", 0), (4, "a", 1));

    [Fact]
    public void Activation_resets_the_detectors_and_timers_inside_the_operand()
    {
        // after() inside the operand measures from the activation, not from the first reach of the program.
        new Probe("output = after(b, 100ms) triggered rising(a);").Trace(
            (0, "b", 0), (500, "b", 0), (600, "a b", 0), (699, "b", 0), (700, "b", 1), (800, "b", 0),
            (900, "a b", 0), (1000, "b", 1));
        // every() restarts its period at a rise of while
        new Probe("output = every(100ms) while c;").Trace(
            (0, "c", 0), (100, "c", 1), (150, "", 0), (180, "c", 0), (279, "c", 0), (280, "c", 1));
        // rising() inside the operand sees no edge at the first sample after the activation
        new Probe("output = rising(b) while c;").Trace((0, "c", 0), (1, "", 0), (2, "c b", 0), (3, "c", 0), (4, "c b", 1));
    }

    [Fact]
    public void An_event_expression_can_trigger() =>
        new Probe("output = pulse(10ms) triggered (rising(a) || rising(b)) && c;").Trace(
            (0, "c", 0), (1, "a c", 1), (20, "c", 0), (30, "b c", 1), (50, "", 0), (60, "a", 0));

    [Fact]
    public void Repeat_of_an_event_triggers_another_expression() =>
        new Probe("output = pulse(5ms) triggered repeat(every(10ms), 2);").Trace(
            (0, "", 0), (10, "", 1), (16, "", 0), (20, "", 1), (26, "", 0), (30, "", 0), (40, "", 0));

    [Fact]
    public void The_second_call_in_a_cycle_does_not_see_the_edge_again() =>
        new Probe("output = pulse(1s) triggered rising(a);").Trace((0, "", 0), (5, "a", 1), (5, "a", 1), (1005, "a", 0));

    [Fact]
    public void A_skipped_operand_of_a_logical_operator_is_not_stepped()
    {
        var probe = new Probe("output = c && blink(1s);");
        probe.Trace((0, "", 0), (500, "c", 1), (1499, "c", 1), (1500, "c", 0));
    }

    [Fact]
    public void One_evaluation_reads_the_counter_once_for_the_whole_operand()
    {
        var probe = new Probe("output = repeat(every(10ms) && after(b, 20ms), 3) while c;");
        probe.At(0, "c b");
        Assert.Equal(1, probe.ClockReads);
        probe.At(30, "c b");
        Assert.Equal(1, probe.ClockReads);
        // an inactive expression does not read it at all
        probe.At(40);
        Assert.Equal(0, probe.ClockReads);
        Assert.Single(probe.Function.Locals, local => local.Type == IrTypes.UInt && local.Name.StartsWith("__t")
            && probe.Function.Body.OfType<IrAssign>().Any(assign => assign.Target is IrLocalPlace target
                && target.Name == local.Name && assign.Value is IrLoad { Place: IrExternPlace }));
    }

    [Fact]
    public void Nodes_inside_larger_expressions_keep_the_order_of_evaluation()
    {
        // The left operand is captured before the reactive node adds its statements.
        new Probe("output = rising(a) | (repeat(every(10ms) | every(20ms), 5) | blink(1s) & b);").Trace(
            (0, "", 0), (1, "a", 1), (10, "", 1), (11, "", 0), (20, "", 1), (21, "b", 1));
    }

    [Fact]
    public void Every_occurrence_and_instance_has_its_own_state()
    {
        var compilation = Ok(Prog("one.Check(); two.Check();", "Probe one; Probe two;", """
            type Probe { bool a; bool x; bool y; void Check() { x = pulse(1s) triggered rising(a); y = pulse(1s) triggered rising(a); } }
            """));
        var result = XProBackend.Build(compilation, "Reactive", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var state = result.Module!.Structs.Single(s => s.Name == "Probe").Fields.Count(f => f.Name.StartsWith('<'));
        // per occurrence: rising (1, D-066), wrapper active (1), pulse (3)
        Assert.Equal(10, state);
    }

    [Theory]
    [InlineData("output = pulse(1s) triggered a;", "TK2089", "a;", 2)]
    [InlineData("output = pulse(1s) triggered !rising(a);", "TK2089", "!rising(a)", 1)]
    [InlineData("output = pulse(1s) triggered firstCycle();", "TK2089", "firstCycle()", 1)]
    [InlineData("output = pulse(1s) triggered (every(1s) while c);", "TK2089", "every(1s)", 1)]
    [InlineData("output = pulse(1s) triggered repeat(b, 2);", "TK2089", "repeat(b, 2)", 1)]
    [InlineData("output = a until u;", "TK2090", "a until", 1)]
    [InlineData("output = (blink(1s) && c) while u;", "TK2090", "blink(1s) && c", 1)]
    [InlineData("output = (pulse(1s) triggered rising(a)) until u;", "TK2091", "pulse(1s) triggered rising(a)", 1)]
    [InlineData("output = repeat(every(1s) while c, 2);", "TK2091", "every(1s) while c", 1)]
    [InlineData("output = repeat(b && (every(1s) until u), 2);", "TK2091", "every(1s) until u", 1)]
    [InlineData("output = pulse(1s) triggered rising(a) while c;", "TK2092", "pulse(1s)", 1)]
    [InlineData("output = pulse(1s) until u triggered rising(a);", "TK2093", "triggered rising(a)", 1)]
    [InlineData("output = pulse(1s) while c until u;", "TK2093", "until u", 1)]
    [InlineData("output = pulse(1s) until a until u;", "TK2093", "until u", 1)]
    [InlineData("output = repeat(pulse(1s), 2);", "TK2094", "pulse(1s)", 1)]
    [InlineData("output = repeat(repeat(b, 2), 2);", "TK2094", "repeat(b, 2)", 1)]
    [InlineData("output = repeat(b, v);", "TK2095", "v)", 1)]
    [InlineData("output = repeat(b, -1);", "TK2095", "-1", 1)]
    [InlineData("output = repeat(b, 1s);", "TK2095", "1s", 1)]
    [InlineData("on repeat(b, 2) ran = 1;", "TK2096", "repeat(b, 2)", 1)]
    [InlineData("output = pulse(0ms);", "TK2049", "0ms", 1)]
    [InlineData("output = blink(1s, 0ms);", "TK2049", "0ms", 1)]
    [InlineData("output = pulse(1s, 2s);", "TK2049", "pulse(1s, 2s)", 1)]
    [InlineData("output = repeat(v, 2);", "TK2013", "v, 2", 1)]
    [InlineData("pulse(1s);", "TK4004", "pulse(1s)", 1)]
    public void Reactive_expressions_are_validated(string statement, string code, string marker, int occurrence) =>
        Expect(Prog("", "Probe probe;", $"type Probe {{ {Inputs} bool output; int ran; void Check() {{ {statement} }} }}"),
            code, marker, occurrence);

    [Theory]
    [InlineData("if (c) output = pulse(1s);", "TK2097", "pulse(1s)")]
    [InlineData("output = c && repeat(b, 2);", "TK2097", "repeat(b, 2)")]
    [InlineData("if (c) output = pulse(1s) until u;", "TK2097", "pulse(1s) until u")]
    [InlineData("for (int i = 0; i < 2; i = i + 1) output = blink(1s);", "TK2098", "blink(1s)")]
    [InlineData("while (c) output = pulse(1s) triggered rising(a);", "TK2098", "pulse(1s) triggered")]
    [InlineData("while (blink(1s)) output = c;", "TK2098", "blink(1s)")]
    [InlineData("do output = c; while (blink(1s));", "TK2098", "blink(1s)")]
    [InlineData("for (; blink(1s); ) output = c;", "TK2098", "blink(1s)")]
    public void Doubtful_use_is_a_warning(string statement, string code, string marker)
    {
        var diagnostic = Expect(Prog("", "Probe probe;",
            $"type Probe {{ {Inputs} bool output; void Check() {{ {statement} }} }}"), code, marker);
        Assert.Equal(Takt.Syntax.Diagnostics.DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData("output = pulse(1s);")]
    [InlineData("output = blink(1s);")]
    [InlineData("if (c) output = pulse(1s) triggered rising(a);")]
    [InlineData("if (c) output = pulse(1s) while u;")]
    [InlineData("if (c) output = blink(1s) until u;")]
    [InlineData("output = (pulse(1s) triggered rising(a));")]
    public void Ordinary_use_has_no_warning(string statement)
    {
        var compilation = Ok(Prog("", "Probe probe;",
            $"type Probe {{ {Inputs} bool output; void Check() {{ {statement} }} }}"));
        Assert.DoesNotContain(compilation.Diagnostics, d => d.Code is "TK2097" or "TK2098");
    }

    [Fact]
    public void Generators_need_an_instance_and_user_names_hide_them()
    {
        Expect(Prog("", top: "bool Free() { return blink(1s); }"), "TK2041", "blink(1s)");
        Ok(Prog("", "Probe probe;", """
            type Probe {
                int triggered; bool until; int then;
                bool pulse(int x) { return x > 0; }
                bool blink() { return true; }
                bool repeat(bool x, int n) { return x; }
                void Check() { until = pulse(triggered) && blink() && repeat(until, then); triggered = then; }
            }
            """));
    }

    [Fact]
    public void A_forgotten_semicolon_before_a_while_statement_is_explained()
    {
        var (_, diagnostics) = Takt.Compiler.Compilation.FromSources([new Takt.Syntax.Text.SourceText("test.takt", """
            type Probe { int i; void Check() {
                i = 1
                while (i < 3) { i = i + 1; }
            } }
            """)], Catalog);
        Assert.Contains(diagnostics, d => d.ToString().Contains("'while' continues the expression of line 2"));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void T8_then_shows_the_last_event_and_switches_at_the_next_evaluation(uint start)
    {
        var probe = new Probe("output = repeat(every(1s), 2) then pulse(500ms);", start);
        probe.Trace((0, "", 0), (1000, "", 1), (1010, "", 0), (2000, "", 1), (2010, "", 1), (2500, "", 1),
            (2510, "", 0), (2520, "", 0));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void T9_the_seam_of_two_pulses_is_one_false_evaluation(uint start) =>
        new Probe("output = pulse(1s) then pulse(1s);", start).Trace((0, "", 1), (990, "", 1), (1000, "", 0),
            (1010, "", 1), (2000, "", 1), (2010, "", 0), (2020, "", 0));

    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void T10_hold_measures_its_tail_from_the_evaluation_which_sees_false(uint start) =>
        new Probe("output = hold(a, 1s);", start).Trace((0, "a", 1), (100, "", 1), (600, "a", 1), (700, "", 1),
            (1690, "", 1), (1700, "", 0), (1800, "", 0), (1900, "a", 1), (1910, "", 1));

    /// <summary>O16: the routines take the same steps as the code generated in place, with any lengths of the cycle.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(BeforeRollover)]
    public void Shared_timer_routines_behave_like_the_code_in_place(uint start)
    {
        const string statements = "output = hold(a, 1s); tail = hold(b & !c, 20ms); age = duration(c); other = duration(a | u); if (u) best = duration(b);";
        const string members = Inputs + " bool tail; time age; time other; time best;";
        var inline = new Probe(statements, start, members);
        var shared = new Probe(statements, start, members, OptimizationPasses.SharedTimers);
        Assert.Equal(5, shared.Function.Body.Count(s => s is IrAssign { Value: IrCall }));
        Assert.DoesNotContain(inline.Function.Body, s => s is IrAssign { Value: IrCall });

        var random = new Random(16);
        long time = 0;
        var inputs = new[] { "a", "b", "c", "u" };
        var seen = new HashSet<string>();
        for (var step = 0; step < 5000; step++)
        {
            time += random.Next(10) switch { 0 => 0, 1 => 1000, 2 => 20, 3 => random.Next(3000), 4 when step % 50 == 0 => int.MaxValue, _ => random.Next(1, 60) };
            if (random.Next(3) == 0) inputs = [.. new[] { "a", "b", "c", "u" }.Where(_ => random.Next(2) == 0)];
            var set = string.Join(' ', inputs);
            inline.At(time, set);
            shared.At(time, set);
            foreach (var field in new[] { "output", "tail", "age", "other", "best" })
                Assert.True(inline[field] == shared[field], $"step {step}, t={time} [{set}]: {field} {inline[field]} and {shared[field]}");
            seen.Add($"{inline["output"]}{inline["tail"]}{(inline["age"] == int.MaxValue ? "max" : "")}");
        }

        Assert.Contains("00", seen);
        Assert.Contains("11", seen);
        Assert.Contains(seen, s => s.EndsWith("max", StringComparison.Ordinal));
    }

    [Fact]
    public void Delay_is_false_and_only_its_completion_starts_the_next_phase() =>
        new Probe("output = (delay(1s) then delay(500ms) then pulse(200ms)) triggered rising(a);").Trace((0, "", 0),
            (10, "a", 0), (1000, "", 0), (1010, "", 0), (1020, "", 0), (1510, "", 0), (1520, "", 0), (1530, "", 1),
            (1720, "", 1), (1730, "", 0));

    [Fact]
    public void A_restart_and_until_act_on_the_whole_sequence() =>
        new Probe("output = (pulse(1s) then delay(1s) then blink(1s)) triggered rising(a) until u;").Trace((0, "", 0),
            (10, "a", 1), (1010, "", 0), (1020, "", 0), (1030, "a", 1), (1040, "", 1), (2030, "", 0), (2040, "", 0),
            (3040, "", 0), (3050, "", 1), (3060, "u", 0), (3070, "", 0), (3080, "a", 1));

    [Fact]
    public void Nested_sequences_and_a_repetition_of_nothing_are_phases() =>
        new Probe("output = (repeat(b, 0) then (pulse(1s) then delay(1s))) then blink(1s);").Trace((0, "", 0),
            (10, "", 1), (1010, "", 0), (1020, "", 0), (2020, "", 0), (2030, "", 1), (3030, "", 0));

    [Fact]
    public void Hold_restarts_with_its_input_state_cleared() =>
        new Probe("output = hold(rising(a), 1s) triggered rising(b) until u;").Trace((0, "", 0), (10, "b", 0),
            (20, "a", 1), (30, "", 1), (500, "b", 0), (510, "a", 1), (520, "u", 0), (530, "", 0));

    [Theory]
    [InlineData("output = pulse(1s) then;", null, null)]
    [InlineData("output = blink(1s) then pulse(1s);", "TK2099", "blink(1s)")]
    [InlineData("output = hold(b, 1s) then pulse(1s);", "TK2099", "hold(b, 1s)")]
    [InlineData("output = (pulse(1s) then blink(1s)) then pulse(1s);", "TK2099", "pulse(1s) then blink(1s)")]
    [InlineData("output = c then pulse(1s);", "TK2090", "c then")]
    [InlineData("output = pulse(1s) then c;", "TK2090", "c; }")]
    [InlineData("output = (pulse(1s) until u) then pulse(1s);", "TK2091", "pulse(1s) until u")]
    [InlineData("output = hold(every(1s) while c, 1s);", "TK2091", "every(1s) while c")]
    [InlineData("output = (delay(1s) then pulse(1s)) triggered (pulse(1s) then rising(a));", "TK2089", "pulse(1s) then rising(a)")]
    [InlineData("output = repeat(delay(1s), 2);", "TK2094", "delay(1s)")]
    [InlineData("output = repeat(delay(1s) then pulse(1s), 2);", "TK2094", "delay(1s) then")]
    [InlineData("output = delay(0ms);", "TK2049", "0ms")]
    [InlineData("output = hold(b, 0ms);", "TK2049", "0ms")]
    public void Sequence_diagnostics(string statement, string? code, string? marker)
    {
        var source = Prog("", "Probe probe;", $"type Probe {{ {Inputs} bool output; void Check() {{ {statement} }} }}");
        if (code is null)
        {
            // 'then' is contextual: without a right operand the text is a syntax error, not a member called 'then'
            var (_, diagnostics) = Takt.Compiler.Compilation.FromSources([new Takt.Syntax.Text.SourceText("test.takt", source)], Catalog);
            Assert.NotEmpty(diagnostics);
            return;
        }
        Expect(source, code, marker!);
    }

    [Theory]
    [InlineData("output = repeat(pulse(1s) && c, 3);")]
    [InlineData("output = repeat(pulse(1s) then blink(1s), 3);")]
    [InlineData("output = hold(pulse(1s), 1s);")]
    public void Composite_and_infinite_sources_are_levels(string statement) =>
        Ok(Prog("", "Probe probe;", $"type Probe {{ {Inputs} bool output; void Check() {{ {statement} }} }}"));

    /// <summary>A probe of <c>signal w = expression;</c>: the result is "value active completed" as digits.</summary>
    private static Func<long, string, string> Signal(string expression)
    {
        var probe = new Probe($"signal w = {expression}; output = w; busy = w.Active; done = w.Completed;",
            members: Inputs + " bool busy; bool done;");
        return (time, set) => $"{(probe.At(time, set) ? 1 : 0)}{probe["busy"]}{probe["done"]}";
    }

    private static void States(Func<long, string, string> signal, params (long Time, string Set, string State)[] steps)
    {
        foreach (var (time, set, state) in steps) Assert.Equal($"t={time}: {state}", $"t={time}: {signal(time, set)}");
    }

    [Fact]
    public void A_gap_and_a_delay_are_active_and_a_cancelled_activity_is_not_completed() =>
        States(Signal("blink(1s) triggered rising(a) until u"), (0, "", "000"), (10, "a", "110"),
            (1010, "", "010"), (1020, "u", "000"), (1030, "", "000"));

    [Fact]
    public void Completion_stays_until_the_next_activation_also_under_until_and_a_falling_while()
    {
        States(Signal("(delay(1s) then pulse(1s)) triggered rising(a) until u"), (0, "", "000"), (10, "a", "010"),
            (1010, "", "010"), (1020, "", "110"), (2020, "", "001"), (2030, "", "001"), (2040, "u", "001"),
            (2050, "a", "010"));
        States(Signal("pulse(1s) while c"), (0, "c", "110"), (1000, "c", "001"), (1100, "", "001"), (1200, "c", "110"),
            (1300, "", "000"));
    }

    [Fact]
    public void The_value_of_the_last_event_comes_with_the_completion() =>
        States(Signal("repeat(every(1s), 2)"), (0, "", "010"), (1000, "", "110"), (1010, "", "010"),
            (2000, "", "101"), (2010, "", "001"));

    [Theory]
    [InlineData("(pulse(1s) then repeat(b, 0)) triggered rising(a)")]
    [InlineData("pulse(1s) then repeat(b, 0)")]
    public void A_sequence_does_not_finish_before_its_last_phase_is_stepped(string expression)
    {
        var signal = Signal(expression);
        if (expression.Contains("triggered"))
        {
            signal(0, "");
            States(signal, (10, "a", "110"));
        }
        else
        {
            States(signal, (10, "", "110"));
        }
        States(signal, (1010, "", "010"), (1020, "", "001"), (1030, "", "001"));
    }

    [Fact]
    public void A_trigger_together_with_the_completion_restarts_without_completing() =>
        States(Signal("pulse(1s) triggered rising(a)"), (0, "", "000"), (10, "a", "110"), (500, "", "110"),
            (1010, "a", "110"), (2010, "", "001"));

    [Fact]
    public void Infinite_nodes_never_complete_and_a_count_of_zero_completes_at_once()
    {
        States(Signal("hold(a, 1s)"), (0, "", "010"), (10, "a", "110"), (20, "", "110"), (1020, "", "010"));
        States(Signal("blink(1s)"), (0, "", "110"), (1000, "", "010"));
        States(Signal("repeat(blink(1s), 0)"), (0, "", "001"), (10, "", "001"));
    }

    [Fact]
    public void Reading_a_signal_does_not_step_it() =>
        new Probe("signal w = repeat(every(1s), 2); ran = 0; if (w) ran = ran + 1; if (w) ran = ran + 1; output = ran == 2 && w;")
            .Trace((0, "", 0), (1000, "", 1), (1010, "", 0), (2000, "", 1), (2010, "", 0));

    [Theory]
    [InlineData("signal w = c; output = w;", "TK2100", "c; output")]
    [InlineData("signal w = rising(a); output = w;", "TK2100", "rising(a)")]
    [InlineData("signal w = !blink(1s); output = w;", "TK2100", "!blink(1s)")]
    [InlineData("signal w; output = c;", "TK2100", "w;")]
    [InlineData("for (signal w = blink(1s); c; ) output = w;", "TK2100", "signal w")]
    [InlineData("signal[2] w; output = c;", "TK2100", "signal[2]")]
    public void Signal_diagnostics(string statements, string code, string marker) =>
        Expect(Prog("", "Probe probe;", $"type Probe {{ {Inputs} bool output; void Check() {{ {statements} }} }}"), code, marker);

    [Theory]
    [InlineData("signal member; void Check() {}")]
    [InlineData("void Check(signal w) {}")]
    [InlineData("signal Check() { return true; }")]
    public void A_signal_is_only_a_local_variable(string body)
    {
        var c = Compile(Prog("", top: $"type Probe {{ {body} }}"));
        Assert.Contains(c.Diagnostics, d => d.Code == "TK2100");
    }

    [Theory]
    [InlineData("w = c;")]
    [InlineData("w.Active = c;")]
    [InlineData("Take(ref w);")]
    [InlineData("ref bool alias = w;")]
    [InlineData("output = w.Value;")]
    [InlineData("output = w;")]
    public void A_signal_and_its_members_are_read_only_and_end_with_their_block(string statement)
    {
        var use = statement == "output = w;"
            ? "if (c) { signal w = blink(1s); output = w; } " + statement
            : "signal w = blink(1s); " + statement;
        var c = Compile(Prog("", "Probe probe;",
            $"type Probe {{ {Inputs} bool output; void Take(ref bool x) {{ }} void Check() {{ {use} }} }}"));
        Assert.Contains(c.Diagnostics, d => d.Severity == Takt.Syntax.Diagnostics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void A_user_type_and_user_names_hide_the_contextual_words() =>
        Ok(Prog("", "Probe probe;", """
            struct signal { bool Active; }
            type Probe {
                int then; bool delay; signal own;
                bool hold(bool x) { return x; }
                void Check() { signal copy = own; delay = hold(copy.Active) && then > 0; then = 1; }
            }
            """));

    [Fact]
    public void The_editor_offers_and_describes_the_members_of_a_signal()
    {
        const string typed = "type P { bool o; void C() { signal w = blink(1s); o = w. } }";
        var completion = Takt.Cli.EditorMembers.Analyze(null, typed, null, typed.IndexOf("w.", StringComparison.Ordinal) + 2);
        Assert.Equal("signal", completion.ReceiverType);
        Assert.Equal(["Active", "Completed"], completion.Members.Select(m => m.Name));

        var uses = Takt.Cli.EditorMembers.Analyze(null, typed.Replace("w. }", "w.Active; }"), null, null).Uses;
        Assert.Equal("Active", Assert.Single(uses).Member.Name);
    }

    [Fact]
    public void While_statements_keep_their_meaning()
    {
        Ok(Prog("", "Probe probe;", """
            type Probe {
                bool c; int i; bool output;
                void Check() {
                    on every(1s) while (i > 0) i = i - 1;
                    if (c) while (i < 3) i = i + 1;
                    do { i = i - 1; } while (i > 0);
                    do i = i + 1; while (i < 3);
                    output = blink(1s) while c;
                }
            }
            """));
    }
}
