using Takt.Compiler;
using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Regression checks for reachability, expression simplification, loops, inlining, static references, specialization and frames.</summary>
public class OptimizationTests : SemanticTestBase
{
    private static XProBackend.Result Build(string source, OptimizationPasses optimizations = OptimizationPasses.None)
    {
        var compilation = Compile(source, options: new() { Optimizations = optimizations });
        Assert.Empty(compilation.Diagnostics);
        var result = XProBackend.Build(compilation, "Optimization", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    /// <summary>The members of the frame of one POU, as declared.</summary>
    private static string[] Frame(XProBackend.Result result, string pou)
    {
        var match = Regex.Match(result.Text!, $@"#struct [PT]_{pou}__temp__[^\r\n]*\r\n((?:  [^\r\n]*\r\n)+)");
        Assert.True(match.Success, result.Text);
        return match.Groups[1].Value.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().TrimEnd(',')).ToArray();
    }

    /// <summary>The xPRO text of one method or function, from its label to RET.</summary>
    private static string Code(XProBackend.Result result, string label)
    {
        var start = result.Text!.IndexOf($"\r\n{label}:", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{label} not emitted");
        return result.Text[start..result.Text.IndexOf("\r\nRET", start, StringComparison.Ordinal)];
    }

    // --- O03 --------------------------------------------------------------------------------------

    [Fact]
    public void Uncalled_methods_and_functions_are_left_out_with_their_frames_and_parameter_blocks()
    {
        var result = Build(Prog("used.Takt(1); value = Free(Twice(value));", """
            Meter used;
            int value;
            int Twice(int v) { return v * 2; }
            """, """
            int DeadFunction(int deadParameter) { return DeadHelper(deadParameter); }
            int DeadHelper(int v) { return v; }
            int Free(int v) { return v + 1; }
            type Meter
            {
                int total;
                int unusedState = 7;
                void Takt(int by) { total = total + by; }
                void Trace(int level) { int[4] history; history[level] = Cycle(level); }
                int Cycle(int x) { return x; }
            }
            """));
        var text = result.Text!;
        Assert.Contains("M_Meter_Takt:", text);
        Assert.Contains("M_P_Twice:", text);
        Assert.Contains("F_Free", text);
        Assert.DoesNotContain("Trace", Regex.Replace(text, ";[^\r\n]*", ""));
        Assert.DoesNotContain("M_Meter_Cycle", text);
        Assert.DoesNotContain("A_Meter_Trace", text);
        Assert.DoesNotContain("__Init___Meter_Trace", text);
        Assert.DoesNotContain("F_DeadFunction", text);
        Assert.DoesNotContain("F_DeadHelper", text);
        // data stay, and so does the IR which dump-ir and the dependency graph show
        Assert.Contains("unusedState", text);
        Assert.Contains(result.Module!.Functions, f => f.Name == "Meter.Trace");
    }

    [Fact]
    public void Hooks_and_everything_they_call_are_roots()
    {
        var result = Build("""
            program P
            {
                int value;
                [Startup] void Setup() { FromSetup(); }
                [CycleStart] void Begin() { FromBegin(); }
                [CycleEnd] void Finish() { FromFinish(); }
                void FromSetup() { value = 1; }
                void FromBegin() { value = 2; }
                void FromFinish() { value = 3; }
                void Takt() {}
            }
            """);
        foreach (var method in new[] { "Setup", "Begin", "Finish", "FromSetup", "FromBegin", "FromFinish", "Takt" })
            Assert.Contains($"M_P_{method}:", result.Text);
    }

    [Fact]
    public void Interface_implementations_stay_when_an_instance_is_bound_to_a_reference()
    {
        var result = Build(Prog("device.Set(true);", """
            Lamp bound;
            Fan unbound;
            ref ISwitch device = &bound;
            """, """
            interface ISwitch { void Set(bool on); bool IsOn(); }
            type Lamp : ISwitch { bool on; void Set(bool value) { on = value; } bool IsOn() { return on; } }
            type Fan : ISwitch { bool on; void Set(bool value) { on = value; } bool IsOn() { return on; } }
            """));
        // IsOn is not called, but its label is part of the stored reference
        Assert.Contains("V_Lamp_Set:", result.Text);
        Assert.Contains("V_Lamp_IsOn:", result.Text);
        // nothing stores a reference to the fan, so no call can reach it
        Assert.DoesNotContain("V_Fan_Set:", result.Text);
        Assert.DoesNotContain("M_Fan_IsOn:", result.Text);
        Assert.Contains("#reg A_ISwitch_Set", result.Text);
    }

    [Fact]
    public void Every_method_of_an_exported_type_stays_in_its_adapter()
    {
        var result = Build("""
            [IecExport]
            type Counter
            {
                in int step;
                out int total;
                void Takt() { total = total + step; }
                void Unused() { Helper(); }
                void Helper() { total = 0; }
            }
            """);
        Assert.Contains("M_Counter_Unused:", result.IecAdapters);
        Assert.Contains("M_Counter_Helper:", result.IecAdapters);
    }

    // --- O04 --------------------------------------------------------------------------------------

    private static IrAssign[] Assignments(string body, string members) =>
        Build(Prog(body, members)).Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>().ToArray();

    [Fact]
    public void Boolean_identities_leave_the_other_operand()
    {
        var assignments = Assignments("""
            r = a == true;
            r = true == a;
            r = a != false;
            r = a && true;
            r = true && a;
            r = a || false;
            r = false || a;
            r = !!a;
            """, "bool a; bool r;");
        Assert.Equal(8, assignments.Length);
        Assert.All(assignments, x => Assert.Equal("a", Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(x.Value).Place).Field));
    }

    [Fact]
    public void Comparison_with_false_is_a_negation_and_two_negations_cancel()
    {
        var assignments = Assignments("r = a == false; r = false == a; r = !a == false;", "bool a; bool r;");
        Assert.All(assignments.Take(2), x => Assert.IsType<IrLoad>(Assert.IsType<IrUnary>(x.Value).Operand));
        Assert.IsType<IrLoad>(assignments[2].Value);
    }

    [Fact]
    public void Rules_which_would_drop_an_operand_are_not_applied()
    {
        var assignments = Assignments("r = a && false; r = a || true; r = a != true; i = i * 0; f = f + 0.0; f = f * 1.0;",
            "bool a; bool r; int i; float f;");
        Assert.All(assignments, x => Assert.IsType<IrBinary>(x.Value));
    }

    [Fact]
    public void A_call_stays_when_the_operator_beside_it_is_removed()
    {
        var result = Build(Prog("r = Read() == true; r = Read() && true;", "bool r; int n; bool Read() { n = n + 1; return true; }"));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Equal(2, body.OfType<IrAssign>().Count(a => a.Value is IrCall { Function: "P.Read" }));
        Assert.DoesNotContain(body.OfType<IrAssign>(), a => a.Value is IrBinary);
    }

    [Fact]
    public void Unsigned_bit_operations_with_zero_are_removed()
    {
        var assignments = Assignments("""
            u = u | (uint)0;
            u = (uint)0 | u;
            u = u ^ (uint)0;
            u = u << 0;
            u = u >> 0;
            """, "uint u;");
        Assert.All(assignments, x => Assert.IsType<IrLoad>(x.Value));
    }

    // A fixed array's compiler-generated loop already checks its private index.
    [Theory]
    [InlineData("lamps.Takt();")]
    [InlineData("foreach (Lamp lamp in lamps) { lamp.Takt(); }")]
    [InlineData("foreach (Lamp lamp in lamps) { lamp.on = true; }")]
    public void Fixed_array_iteration_needs_no_repeated_range_check(string body)
    {
        var result = Build(Prog(body, "Lamp[61] lamps;", """
            type Lamp { bool on; void Takt() { on = !on; } }
            """));
        Assert.DoesNotContain("RCHK", Code(result, "M_P_Takt"));
    }

    [Fact]
    public void User_index_is_still_checked_inside_fixed_array_iteration()
    {
        var result = Build(Prog("foreach (Lamp lamp in lamps) { lamp.on = flags[index]; }",
            "Lamp[61] lamps; bool[3] flags; int index;", "type Lamp { bool on; }"));
        var code = Code(result, "M_P_Takt");
        Assert.Contains("RCHK 2", code);
        Assert.DoesNotContain("RCHK 60", code);
    }

    // --- O05 --------------------------------------------------------------------------------------

    [Fact]
    public void Scalar_conversion_wrapper_is_inlined()
    {
        var result = Build(Prog("result = Milliseconds(300ms);", "float result;",
            "float Milliseconds(time value) { return (float)((uint)value); }"), OptimizationPasses.InlineScalarReturns);
        Assert.DoesNotContain("CAL  F_Milliseconds", result.Text);
        Assert.DoesNotContain("F_Milliseconds_L0:", result.Text);
    }

    [Fact]
    public void A_direct_scalar_getter_is_inlined_on_the_correct_instance()
    {
        var result = Build(Prog("result = lamp.Read();", "Lamp lamp; bool result;",
            "type Lamp { bool value; bool Read() { return value; } }"), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("lamp~value", code);
        Assert.DoesNotContain("CAL", code);
    }

    private static XProBackend.Result BuildExport(string source, OptimizationPasses optimizations)
    {
        var compilation = Compile(source, options: new()
        {
            Optimizations = optimizations,
            Export = Takt.Compiler.Exports.ExportOptions.Default with { Strategy = Takt.Compiler.Exports.ExportStrategy.Split },
        });
        Assert.False(compilation.HasErrors, string.Join("\n", compilation.Diagnostics));
        var result = XProBackend.Build(compilation, "Optimization", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private const string ExportedMeters = """
        struct Plan { bool enabled; double total; }
        global bool wet;
        type Meter
        {
            in bool alarm;
            ref bool relay;
            ref Plan plan;
            float pos; int n; int[3] samples;
            [Sensor(Name = "closed")] bool Closed => !relay;
            [Sensor(Name = "position")] byte Position => (byte)(pos * 100.0);
            [Sensor(Name = "total")] double Total => plan.total;
            [Sensor(Name = "alarm")] bool Alarm => alarm;
            [Sensor(Name = "sample")] int Sample => samples[n];
            [Sensor(Name = "busy")] bool Busy => relay && n > 3;
            [Sensor(Name = "edge")] bool Edge => rising(relay);
        }
        program P
        {
            bool r0; bool r1; Plan plan0; Plan plan1;
            [Expose] Meter first = { alarm = wet, relay = r0, plan = plan0 };
            [Expose] Meter second = { alarm = wet & r0, relay = r1, plan = plan1 };
            void Takt() { }
        }
        """;

    [Fact]
    public void Exported_getters_are_inlined_on_their_instance()
    {
        var code = Code(BuildExport(ExportedMeters, OptimizationPasses.InlineScalarReturns), "M_P_export");
        foreach (var getter in new[] { "Closed", "Position", "Total", "Alarm", "Sample" })
            Assert.DoesNotContain($"M_Meter_{getter} ", code);
        foreach (var instance in new[] { "first", "second" })
        {
            Assert.Contains($"LDX  {instance}~relay", code);
            Assert.Contains($"LDX  {instance}~plan", code);
            Assert.Contains($"{instance}~alarm", code);
        }
        // The narrowing of the byte result and the check of the run-time index stay.
        Assert.Equal(2, Regex.Matches(code, "low 8 bits").Count);
        Assert.Equal(2, Regex.Matches(code, "RCHK 2").Count);
        // Labels of the inlined computed inputs and of the change markers are unique.
        var labels = Regex.Matches(code, @"(?m)^(M_P_export_L\d+):").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(labels.Distinct(), labels);
        Assert.True(labels.Length > 4);
    }

    [Fact]
    public void Exported_getters_with_branches_or_state_are_called()
    {
        var code = Code(BuildExport(ExportedMeters, OptimizationPasses.InlineScalarReturns), "M_P_export");
        Assert.Equal(2, Regex.Matches(code, "CAL  M_Meter_Busy ").Count);
        Assert.Equal(2, Regex.Matches(code, "CAL  M_Meter_Edge ").Count);
    }

    [Fact]
    public void Exported_getters_are_called_without_the_pass()
    {
        var code = Code(BuildExport(ExportedMeters, OptimizationPasses.None), "M_P_export");
        Assert.Equal(14, Regex.Matches(code, "CAL  M_Meter_").Count);
    }

    [Fact]
    public void Inlined_index_still_checks_the_range_of_a_constant_argument()
    {
        var result = Build(Prog("result = Read(3);", "int result;", """
            global int[3] samples;
            int Read(int index) { return samples[index]; }
            """), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("RCHK 2", code);
        Assert.DoesNotContain("CAL  F_Read", code);
    }

    [Fact]
    public void A_proven_constant_index_in_an_inlined_function_is_direct()
    {
        var result = Build(Prog("result = Read(1);", "int result;", """
            global int[3] samples;
            int Read(int index) { return samples[index]; }
            """), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("G_samples[1]", code);
        Assert.DoesNotContain("RCHK", code);
        Assert.DoesNotContain("CAL  F_Read", code);
    }

    [Fact]
    public void Stateful_and_multiple_use_wrappers_are_left_as_calls()
    {
        var result = Build(Prog("result = Twice(Next()); on = lamp.Read();", """
            int result; bool on; Lamp lamp; int n;
            int Next() { n = n + 1; return n; }
            int Twice(int value) { return value + value; }
            """, "type Lamp { bool input; bool Read() { return rising(input); } }"), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("CAL  M_P_Next", code);
        Assert.Contains("CAL  M_P_Twice", code);
        Assert.Contains("CAL  M_Lamp_Read", code);
    }

    [Fact]
    public void Same_instance_void_helper_is_inlined_without_leaving_its_caller_on_return()
    {
        var result = Build(Prog("blind.Takt();", "Blind blind;", """
            type Blind
            {
                bool blocked; bool active; bool published;
                void Takt() { Move(); published = true; }
                void Move() { if (blocked) return; active = true; }
            }
            """), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_Blind_Takt");
        Assert.DoesNotContain("CAL  M_Blind_Move", code);
        Assert.DoesNotContain("M_Blind_Move:", result.Text);
        Assert.Contains("WRX  published", code);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body;
        Assert.DoesNotContain(body, s => s is IrReturn);
        Assert.Contains(body, s => s is IrJump);
    }

    [Fact]
    public void Inlined_setter_snapshots_values_before_changing_receiver_fields()
    {
        var result = Build(Prog("blind.Takt();", "Blind blind;", """
            type Blind
            {
                float pos; float angle; byte mode;
                void Takt() { Set(angle, pos, 3); }
                void Set(float p, float a, byte m) { pos = p; angle = a; mode = m; }
            }
            """), OptimizationPasses.InlineScalarReturns);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body.OfType<IrAssign>().ToArray();
        Assert.Equal(5, body.Length);
        Assert.All(body.Take(2), a => Assert.IsType<IrLocalPlace>(a.Target));
        Assert.Equal("angle", Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(body[0].Value).Place).Field);
        Assert.Equal("pos", Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(body[1].Value).Place).Field);
        Assert.Equal("pos", Assert.IsType<IrFieldPlace>(body[2].Target).Field);
        Assert.Equal("angle", Assert.IsType<IrFieldPlace>(body[3].Target).Field);
        Assert.Equal("mode", Assert.IsType<IrFieldPlace>(body[4].Target).Field);
    }

    [Fact]
    public void Getter_inlining_keeps_computed_port_read_on_the_same_instance()
    {
        var result = Build(Prog("blind.Takt();", """
            bool a; bool b; Blind blind = { window = a | b };
            """, """
            type Blind
            {
                in bool window;
                bool result;
                bool Rain() { return window; }
                void Takt() { result = Rain(); }
            }
            """), OptimizationPasses.InlineScalarReturns);
        var code = Code(result, "M_Blind_Takt");
        Assert.DoesNotContain("CAL  M_Blind_Rain", code);
        Assert.Contains("CAI", code);
    }

    // --- O08 --------------------------------------------------------------------------------------

    [Fact]
    public void Known_scalar_port_uses_its_bound_storage_directly()
    {
        var result = Build(Prog("lamp.output = true; result = lamp.input;", """
            bool source; bool sink; bool result;
            Lamp lamp = { input = source, output = sink };
            """, "type Lamp { in bool input; out bool output; }"), OptimizationPasses.StaticReferences);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("WRX  sink", code);
        Assert.Contains("LDX  source", code);
        Assert.DoesNotContain("lamp~input", code);
        Assert.DoesNotContain("lamp~output", code);
    }

    [Fact]
    public void Static_reference_optimization_preserves_dynamic_and_computed_bindings()
    {
        var result = Build(Prog("result = lamps[index].input;", """
            bool first; bool second; bool result; int index;
            Lamp[2] lamps = [{ input = first }, { input = first | second }];
            """, "type Lamp { in bool input; }"), OptimizationPasses.StaticReferences);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("RCHK 1", code);
        Assert.Contains("CAI", code);
    }

    [Fact]
    public void Repeated_boolean_members_share_one_bit_address_for_a_fixed_struct_port()
    {
        var result = Build(Prog("blind.Publish();", "State state; Blind blind = { status = state };", """
            struct State { bool a; bool b; bool c; bool d; bool e; }
            type Blind
            {
                ref State status;
                void Publish() { status.a = true; status.b = true; status.c = true; status.d = true; status.e = true; }
            }
            """), OptimizationPasses.StaticReferences);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Publish").Body.OfType<IrAssign>().ToArray();
        var prologue = Assert.IsType<IrLocalPlace>(body[0].Target);
        Assert.IsType<IrBinary>(body[0].Value);
        var cached = body.Skip(1).Select(a => Assert.IsType<IrDerefPlace>(Assert.IsType<IrFieldPlace>(a.Target).Base)).ToArray();
        Assert.Null(cached[0].BitPointer);
        Assert.Null(cached[1].BitPointer);
        Assert.All(cached.Skip(2), d => Assert.Equal(prologue, Assert.IsType<IrLoad>(d.BitPointer).Place));
        Assert.Equal(2, Regex.Matches(Code(result, "M_Blind_Publish"), "instance address -> bit address").Count);
    }

    [Fact]
    public void Static_references_accept_reference_arrays_without_a_length()
    {
        // TaktFuzz run 162: O08 reported TK9001 for ref IVal[] that the build without it accepts.
        var source = Prog("foreach (ref IVal q in none) { result += q.Get(); } foreach (ref IVal q in some) { result += q.Get(); }",
            """
            Acc a = { v = 5 }; int result;
            ref IVal[] none = [];
            ref IVal[] some = [&a, &a];
            """, """
            interface IVal { int Get(); }
            type Acc : IVal { int v; int Get() { return v; } }
            """);
        Assert.Equal(Build(source).Text, Build(source, OptimizationPasses.StaticReferences).Text);
    }

    // --- O09 --------------------------------------------------------------------------------------

    private const string ConfigurableLamp = """
        type Lamp
        {
            readonly bool automatic = false;
            bool on;
            void Takt() { if (automatic) { on = true; } else { on = false; } }
        }
        """;

    [Fact]
    public void Direct_instances_share_specializations_of_their_configuration_branch()
    {
        var result = Build(Prog("a.Takt(); b.Takt(); c.Takt();", """
            Lamp a;
            Lamp b = { automatic = true };
            Lamp c;
            """, ConfigurableLamp), OptimizationPasses.InstanceSpecialization);
        var module = result.Module!;
        var calls = module.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrEval>()
            .Select(s => Assert.IsType<IrCall>(s.Expression)).ToArray();
        Assert.Equal(calls[0].Function, calls[2].Function);
        Assert.NotEqual(calls[0].Function, calls[1].Function);
        Assert.DoesNotContain("M_Lamp_Takt:", result.Text);
        foreach (var call in calls)
            Assert.DoesNotContain(module.Functions.Single(f => f.Name == call.Function).Body, s => s is IrJumpIfFalse);
    }

    [Fact]
    public void Mixed_array_configuration_preserves_the_original_call_order()
    {
        var result = Build(Prog("lamps.Takt();", """
            Lamp[4] lamps = [{ automatic = true }, {}, {}, { automatic = true }];
            """, ConfigurableLamp), OptimizationPasses.InstanceSpecialization);
        var calls = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrEval>()
            .Select(s => Assert.IsType<IrCall>(s.Expression)).ToArray();
        Assert.Equal(4, calls.Length);
        Assert.Equal(calls[0].Function, calls[3].Function);
        Assert.Equal(calls[1].Function, calls[2].Function);
        Assert.NotEqual(calls[0].Function, calls[1].Function);
        Assert.Equal(new long[] { 0, 1, 2, 3 }, calls.Select(c =>
            Assert.IsType<long>(Assert.IsType<IrConst>(Assert.IsType<IrElementPlace>(c.Receiver).Index).Value)));
    }

    [Fact]
    public void Specialization_also_uses_the_statically_known_input_representation()
    {
        var result = Build(Prog("lamps.Takt();", """
            bool a; bool b;
            Lamp[2] lamps = [{ input = a }, { input = a | b }];
            """, """
            type Lamp
            {
                readonly bool enabled = true;
                in bool input;
                bool on;
                void Takt() { if (enabled) on = input; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        var functions = result.Module!.Functions.Where(f => f.Name.Contains("<_spec_")).ToArray();
        Assert.Equal(2, functions.Length);
        Assert.All(functions, f => Assert.DoesNotContain(f.Body, s => s is IrJumpIfFalse));
        Assert.Single(functions, f => f.Body.OfType<IrAssign>().Any(a => a.Value is IrInterfaceCall));
        Assert.Single(functions, f => f.Body.OfType<IrAssign>().Any(a => a.Value is IrLoad { Place: IrDerefPlace }));
    }

    [Fact]
    public void Dynamic_receiver_or_mutable_configuration_keeps_generic_method()
    {
        var result = Build(Prog("lamps[index].Takt(); worker.Takt();",
            "Lamp[2] lamps; int index; Worker worker;", ConfigurableLamp + """
            type Worker { bool automatic; bool output; void Takt() { if (automatic) output = true; } }
            """), OptimizationPasses.InstanceSpecialization);
        Assert.Contains("M_Lamp_Takt:", result.Text);
        Assert.Contains("M_Worker_Takt:", result.Text);
    }

    [Fact]
    public void Identical_constant_computed_inputs_need_no_indirect_call_but_keep_the_reference_branch()
    {
        var result = Build(Prog("blinds.Takt();", """
            bool open;
            Blind[3] blinds = [{ window = false }, { window = open }, { window = false }];
            """, """
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        var code = Code(result, "M_Blind_Takt");
        Assert.DoesNotContain("CAI", code);
        Assert.Contains("LDIB", code);
        Assert.Single(result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body.OfType<IrJumpIfFalse>());
        var labels = result.Module!.Functions.Where(f => f.Kind == IrFunctionKind.Init)
            .SelectMany(f => f.Body.OfType<IrAssign>())
            .Select(a => a.Value).OfType<IrBinary>()
            .Select(b => b.Left).OfType<IrMethodLabel>().Select(l => l.Function).ToArray();
        Assert.Equal(2, labels.Length);
        Assert.Single(labels.Distinct());
    }

    [Fact]
    public void Different_computed_values_are_not_replaced_by_one_constant()
    {
        var result = Build(Prog("blinds.Takt();", "Blind[2] blinds = [{ window = false }, { window = true }];", """
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        Assert.Contains("CAI", Code(result, "M_Blind_Takt"));
    }

    [Fact]
    public void Eager_boolean_expression_can_skip_a_proven_pure_input_read()
    {
        var result = Build(Prog("blinds.Takt();", """
            bool open;
            Blind[2] blinds = [{ window = open }, { window = false }];
            """, """
            global bool rain;
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = rain & window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body;
        Assert.Equal(2, body.OfType<IrJumpIfFalse>().Count());
        Assert.DoesNotContain("CAI", Code(result, "M_Blind_Takt"));
    }

    [Fact]
    public void Eager_input_with_an_effectful_computed_binding_is_still_evaluated()
    {
        var result = Build(Prog("blinds.Takt();", """
            bool open; int n;
            bool Report() { n = n + 1; return true; }
            Blind[2] blinds = [{ window = open }, { window = Report() }];
            """, """
            global bool rain;
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = rain & window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body;
        Assert.Single(body.OfType<IrJumpIfFalse>());
        Assert.Contains("CAI", Code(result, "M_Blind_Takt"));
    }

    [Fact]
    public void Eager_external_input_keeps_the_read_even_if_other_bindings_are_constant()
    {
        var result = Build(Prog("blinds.Takt();", """
            Blind[2] blinds = [{ window = IO.Pracovna.TlacitkoHlavni }, { window = false }];
            """, """
            global bool rain;
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = rain & window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        var body = result.Module!.Functions.Single(f => f.Name == "Blind.Takt").Body;
        Assert.Single(body.OfType<IrJumpIfFalse>());
        Assert.DoesNotContain("CAI", Code(result, "M_Blind_Takt"));
    }

    [Fact]
    public void Larger_void_helper_with_multiple_call_sites_is_not_duplicated()
    {
        var result = Build(Prog("blind.Takt();", "Blind blind;", """
            type Blind
            {
                bool active;
                void Takt() { Move(); Move(); }
                void Move() { if (active) return; active = true; }
            }
            """), OptimizationPasses.InlineScalarReturns);
        Assert.Equal(2, Regex.Matches(Code(result, "M_Blind_Takt"), "CAL  M_Blind_Move").Count);
    }

    // --- O10 --------------------------------------------------------------------------------------

    [Fact]
    public void Methods_of_a_type_share_frame_members_of_the_same_kind()
    {
        var result = Build(Prog("worker.First(); worker.Second();", "Worker worker;", """
            type Worker
            {
                int sum;
                float ratio;
                void First() { int a = sum; int b = a + 1; sum = a + b; string[10] s = "x"; label = s; }
                void Second() { int c = sum + 2; float r = (float)c; ratio = r; string[40] t = "y"; label = t; }
                string[40] label;
            }
            """));
        var frame = Frame(result, "Worker");
        Assert.Equal(2, frame.Count(m => m.StartsWith("dint ", StringComparison.Ordinal)));
        Assert.Single(frame, m => m.StartsWith("real ", StringComparison.Ordinal));
        // the shared string member takes the larger capacity (with its terminator)
        Assert.Equal("string[41] Worker_First_s", Assert.Single(frame, m => m.StartsWith("string", StringComparison.Ordinal)));
        Assert.Contains("LDY  Worker_First_a", Code(result, "M_Worker_First"));
        Assert.Contains("WRY  Worker_First_a", Code(result, "M_Worker_Second"));
    }

    [Fact]
    public void User_locals_of_one_method_keep_members_of_their_own()
    {
        var result = Build(Prog("{ int first = value; value = first; } { int second = value; value = second; }", "int value;"));
        Assert.Equal(["dint P_Takt_first", "dint P_Takt_second"], Frame(result, "P"));
    }

    [Fact]
    public void Temporaries_with_separate_lifetimes_share_a_member()
    {
        var result = Build(Prog("""
            r = a && Next();
            r = b && Next();
            r = a || Next();
            """, "bool a; bool b; bool r; bool Next() { return true; }"));
        var module = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Equal(3, module.Locals.Length);   // the IR keeps them apart
        Assert.Equal(["bool P_Takt___t0"], Frame(result, "P"));
    }

    [Fact]
    public void A_sum_which_reads_itself_does_not_share_with_the_value_added_to_it()
    {
        // The lowering uses one place object for the target and the load in sum = sum + part.
        var result = Build(Prog("total = sum(cells.Read());", """
            Cell[3] cells;
            float total;
            """, "type Cell { float value; float Read() { return value; } }"));
        var code = Code(result, "M_P_Takt");
        var add = Regex.Match(code, @" LDY  (\S+)\r\n LDY  (\S+)\r\n ADF\r\n WRY  (\S+)");
        Assert.True(add.Success, code);
        Assert.NotEqual(add.Groups[1].Value, add.Groups[2].Value);
        Assert.Equal(add.Groups[1].Value, add.Groups[3].Value);
    }

    [Fact]
    public void Operands_which_wait_for_a_later_call_keep_their_own_members()
    {
        // every earlier result is live while the following calls run
        var result = Build(Prog("result = Next() + (Next() + (Next() + Next()));", """
            int n;
            int result;
            int Next() { n = n + 1; return n; }
            """));
        Assert.Equal(4, Frame(result, "P").Length);
    }

    [Fact]
    public void A_loop_keeps_its_counter_apart_from_the_temporaries_of_its_body()
    {
        var result = Build(Prog("""
            foreach (int v in values) { total = total + Twice(v) + Twice(v + 1); }
            """, "int[4] values; int total; int Twice(int v) { return v * 2; }"));
        var code = Code(result, "M_P_Takt");
        var counter = Regex.Match(code, @" LD   dint 0\r\n WRY  (\S+)").Groups[1].Value;
        // the counter is written only at the start and by its increment
        Assert.Equal(2, Regex.Matches(code, $@" WRY  {Regex.Escape(counter)}\r\n").Count);
    }

    // --- O02, O06 and O11 -----------------------------------------------------------------------

    [Fact]
    public void Constant_propagation_merges_equal_branches_and_folds_local_arithmetic()
    {
        var result = Build(Prog("int x; if (flag) x = 5; else x = 5; int y = x + 1; value = y;", "bool flag; int value;"),
            OptimizationPasses.ConstantPropagation);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrFieldPlace, Value: IrConst { Value: 6L } });
        Assert.DoesNotContain(function.Body, s => s is IrAssign { Target: IrLocalPlace });
    }

    /// <summary>Found by TaktFuzz: the backend tests the bits of a local, but the pass replaced the local by its constant (TK9001).</summary>
    [Theory]
    [InlineData("float k = 1e3; nan = k.IsNaN; finite = k.IsFinite; infinite = k.IsInfinity;", false, true, false)]
    [InlineData("float k = 1e3; nan = (k + input).IsNaN; k = 2.0; finite = k.IsFinite; infinite = !k.IsFinite;", null, true, false)]
    public void Constant_propagation_folds_the_tests_of_a_known_real(string body, bool? nan, bool? finite, bool? infinite)
    {
        var result = Build(Prog(body, "float input; bool nan; bool finite; bool infinite;"), OptimizationPasses.ConstantPropagation);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        foreach (var (field, expected) in new[] { ("nan", nan), ("finite", finite), ("infinite", infinite) })
        {
            var value = Assert.Single(function.Body.OfType<IrAssign>(), s => s.Target is IrFieldPlace place && place.Field == field).Value;
            if (expected is { } known) Assert.Equal(known, Assert.IsType<IrConst>(value).Value);
            else Assert.IsType<IrUnary>(value);
        }
    }

    /// <summary>The NaN tests which clamp needs stay only for the operands whose value is not known.</summary>
    [Theory]
    [InlineData("float k = 1e3; value = clamp(k, low, k);", 1)]
    [InlineData("float k = 1e3; value = clamp(input, k, 2e3);", 1)]
    [InlineData("float k = 1e3; float j = 5.0; value = clamp(j, 1.0, k);", 0)]
    public void Constant_propagation_keeps_clamp_of_a_known_real(string body, int tests)
    {
        var result = Build(Prog(body, "float input; float low; float value;"), OptimizationPasses.ConstantPropagation);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Equal(tests, function.Body.Count(s => s is IrJumpIfFalse { Condition: IrUnary { Op: IrUnaryOp.IsNaN } }));
    }

    [Fact]
    public void Constant_propagation_preserves_address_taken_local()
    {
        var result = Build(Prog("int x = 5; Change(ref x); value = x;", "int value; void Change(ref int x) { x = 7; }"),
            OptimizationPasses.ConstantPropagation);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrFieldPlace, Value: IrLoad { Place: IrLocalPlace } });
    }

    [Fact]
    public void Constant_propagation_preserves_loop_carried_value()
    {
        var result = Build(Prog("int x = 5; while (flag) { x = x + 1; } value = x;", "bool flag; int value;"),
            OptimizationPasses.ConstantPropagation);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrLocalPlace, Value: IrBinary });
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrFieldPlace, Value: IrLoad { Place: IrLocalPlace } });
    }

    [Fact]
    public void Fixed_bulk_calls_are_unrolled_with_constant_indices()
    {
        var result = Build(Prog("cells.Takt();", "Cell[4] cells;", "type Cell { int n; void Takt() { n = n + 1; } }"),
            OptimizationPasses.LoopUnrolling);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Equal(4, function.Body.Count(s => s is IrEval { Expression: IrCall { Receiver: IrElementPlace { Index: IrConst } } }));
        Assert.DoesNotContain(function.Body, s => s is IrJumpIfFalse);
    }

    [Fact]
    public void Large_bulk_calls_keep_loop()
    {
        var result = Build(Prog("cells.Takt();", "Cell[65] cells;", "type Cell { int n; void Takt() { n = n + 1; } }"),
            OptimizationPasses.LoopUnrolling);
        Assert.Contains(result.Module!.Functions.Single(f => f.Name == "P.Takt").Body, s => s is IrJumpIfFalse);
    }

    [Fact]
    public void Common_subexpression_in_one_statement_is_materialized_once()
    {
        var result = Build(Prog("int x = input; int y = other; value = (x + y) * (x + y);", "int input; int other; int value;"),
            OptimizationPasses.CommonSubexpressions);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Single(function.Body, s => s is IrAssign { Value: IrBinary { Op: IrBinaryOp.Add } });
        Assert.Contains(function.Body, s => s is IrAssign { Value: IrBinary { Op: IrBinaryOp.Mul, Left: IrLoad, Right: IrLoad } });
    }

    [Fact]
    public void Common_subexpression_is_invalidated_after_operand_write()
    {
        var result = Build(Prog("int x = input; int y = other; int first = x + y; x = input + 1; value = first + (x + y);", "int input; int other; int value;"),
            OptimizationPasses.CommonSubexpressions);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrFieldPlace, Value: IrBinary { Right: IrBinary { Op: IrBinaryOp.Add } } });
    }

    [Fact]
    public void Unrolled_bulk_call_evaluates_argument_once()
    {
        var result = Build(Prog("cells.Set(Next());", "Cell[4] cells; int n; int Next() { n = n + 1; return n; }",
            "type Cell { int n; void Set(int v) { n = v; } }"), OptimizationPasses.LoopUnrolling);
        var code = Code(result, "M_P_Takt");
        Assert.Single(Regex.Matches(code, "CAL  M_P_Next"));
        Assert.Equal(4, Regex.Matches(code, "CAL  M_Cell_Set").Count);
    }

    [Fact]
    public void Unrolled_foreach_has_constant_elements_and_correct_jump_targets()
    {
        var result = Build(Prog("foreach (int v in values) { if (v == 0) continue; if (v < 0) break; total = total + v; }",
            "int[3] values; int total;"), OptimizationPasses.LoopUnrolling);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.DoesNotContain(function.Locals, l => l.Name.StartsWith("__i", StringComparison.Ordinal));
        var jumps = function.Body.OfType<IrJump>().ToArray();
        Assert.Equal(6, jumps.Length);
        Assert.Single(jumps.GroupBy(j => j.Target), g => g.Count() == 3); // common break target
        Assert.Equal(4, jumps.Select(j => j.Target).Distinct().Count()); // three continue targets
    }

    [Fact]
    public void Constant_propagation_does_not_remove_checked_user_index()
    {
        var result = Build(Prog("int i = 5; value = values[i];", "int[3] values; int value;"),
            OptimizationPasses.ConstantPropagation);
        Assert.Contains("RCHK 2", Code(result, "M_P_Takt"));
    }

    [Fact]
    public void Common_subexpression_reuses_a_preceding_local_result()
    {
        var result = Build(Prog("int x = input; int y = other; int first = x + y; int second = x + y; value = first + second;",
            "int input; int other; int value;"), OptimizationPasses.CommonSubexpressions);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Contains(function.Body, s => s is IrAssign { Target: IrLocalPlace { Name: "second" }, Value: IrLoad { Place: IrLocalPlace { Name: "first" } } });
    }

    private const string Counter = "type Cell { int n; void Takt() { n = n + 1; } int Get() { return n; } bool Big() { return n > 9; } }";

    [Fact]
    public void Foreach_over_a_component_array_advances_a_pointer_instead_of_indexing()
    {
        var source = Prog("foreach (Cell c in cells) { c.n = c.n + 2; c.Takt(); total = total + c.n; }",
            "Cell[12] cells; int total;", Counter);
        var plain = Code(Build(source), "M_P_Takt");
        Assert.Contains("MUL  __sizeof(T_Cell)", plain);

        var result = Build(source, OptimizationPasses.LoopUnrolling);
        var code = Code(result, "M_P_Takt");
        Assert.DoesNotContain("MUL  __sizeof(T_Cell)", code);
        Assert.Contains("LEAX cells[0]", code);
        Assert.Contains("LEAX cells[11]", code);
        Assert.Single(Regex.Matches(code, @"ADD  __sizeof\(T_Cell\)"));
        Assert.Matches(@"LDY  P_Takt___p\d+\s+CAL  M_Cell_Takt", code);
        var function = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.DoesNotContain(function.Locals, l => l.Name.StartsWith("__i", StringComparison.Ordinal));
        Assert.Single(function.Locals, l => l.Name.StartsWith("__p", StringComparison.Ordinal));
        Assert.Equal(1, Count(result, "O06", "incremental-loops"));
    }

    [Fact]
    public void Incremental_loop_keeps_continue_before_the_advance_and_break_after_the_loop()
    {
        var result = Build(Prog("foreach (Cell c in cells) { if (c.n == 0) continue; if (c.n < 0) break; c.Takt(); }",
            "Cell[12] cells;", Counter), OptimizationPasses.LoopUnrolling);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var advance = Assert.Single(body.Select((s, i) => (s, i)), x => x.s is IrAssign
        {
            Target: IrLocalPlace,
            Value: IrAddressOf { Place: IrElementPlace { Array: IrDerefPlace, Index: IrConst { Value: 1L } } },
        }).i;
        var next = Assert.IsType<IrLabel>(body[advance - 1]).Id;
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition is IrUnary { Operand: IrBinary { Op: IrBinaryOp.Gt } });
        Assert.Equal(guard.Target, Assert.IsType<IrLabel>(body[advance + 2]).Id);
        var jumps = body.OfType<IrJump>().Select(j => j.Target).ToArray();
        Assert.Contains(next, jumps);           // continue
        Assert.Contains(guard.Target, jumps);   // break
    }

    [Fact]
    public void Large_bulk_call_and_boolean_aggregate_use_incremental_addressing()
    {
        var result = Build(Prog("cells.Takt(); flag = any(cells.Big()); total = sum(cells.Get());",
            "Cell[65] cells; bool flag; int total;", Counter), OptimizationPasses.LoopUnrolling);
        Assert.Equal(2, Count(result, "O06", "incremental-loops"));     // sum needs its index
        Assert.Single(result.Module!.Functions.Single(f => f.Name == "P.Takt").Locals, l => l.Name.StartsWith("__i", StringComparison.Ordinal));
        Assert.Matches(@"LDY  P_Takt___p\d+\s+CAL  M_Cell_Takt", Code(result, "M_P_Takt"));
    }

    [Fact]
    public void Data_structure_array_uses_incremental_addressing_and_scalar_arrays_do_not()
    {
        var result = Build(Prog("foreach (D d in data) { if (d.f) total = total + d.a; } foreach (int v in values) { total = total + v; }",
            "D[10] data; int[10] values; int total;", "struct D { int a; bool f; }"), OptimizationPasses.LoopUnrolling);
        Assert.Equal(1, Count(result, "O06", "incremental-loops"));
        Assert.Contains("ADD  __sizeof(T_D)", Code(result, "M_P_Takt"));
    }

    [Fact]
    public void Incremental_loop_adds_a_run_time_index_to_a_member_behind_the_pointer()
    {
        var source = Prog("foreach (Cell c in cells) { c.ds[j].f = !c.ds[j].f; c.ds[j].a = c.ds[j].a + 1; }",
            "Cell[12] cells; int j;", "struct D { int a; bool f; } type Cell { int n; D[3] ds; }");
        Assert.Contains("MUL  __sizeof(T_Cell)", Code(Build(source), "M_P_Takt"));

        var result = Build(source, OptimizationPasses.LoopUnrolling);
        var code = Code(result, "M_P_Takt");
        Assert.Equal(1, Count(result, "O06", "incremental-loops"));
        Assert.DoesNotContain("MUL  __sizeof(T_Cell)", code);
        // pointer as a bit address + offset of ds[0]~f, then j × size of D in bits
        Assert.Equal(2, Regex.Matches(code, @"LDY  P_Takt___p\d+\s+MUL  8 [^\n]*\s+LD   O_T_Cell\S*\s[^\n]*\s+ADD\s+LDX  j\s+RCHK 2[^\n]*\s+MUL  __sizeof\(T_D\)[^\n]*\s+MUL  8 ").Count);
        Assert.Matches(@"LDY  P_Takt___p\d+\s+LD   O_T_Cell\S*\s[^\n]*\s+ADD\s+LDX  j\s+RCHK 2[^\n]*\s+MUL  __sizeof\(T_D\)[^\n]*\s+ADD\s", code);
    }

    [Fact]
    public void Incremental_loop_writes_inputs_of_an_iec_fb_array_in_the_element()
    {
        var source = Prog("foreach (Room r in rooms) { r.t[j](IN: true, PT: 1s); r.q = r.t[j].Q; }", "Room[12] rooms; int j;",
            "type Room { TON[3] t; bool q; }");
        foreach (var passes in new[] { OptimizationPasses.None, OptimizationPasses.LoopUnrolling })
        {
            var result = Build(source, passes);
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            Assert.Contains("CAL  TON_L0", Code(result, "M_P_Takt"));
        }

        var code = Code(Build(source, OptimizationPasses.LoopUnrolling), "M_P_Takt");
        // the element behind the pointer; the input offsets come from the instance in element 0
        Assert.Matches(@"LDY  P_Takt___p\d+\s+LD   O_T_Room[^\n]*\s+ADD\s+LDX  j\s+RCHK 2[^\n]*\s+MUL  __sizeof\(TON\)", code);
        Assert.Matches(@"LEA  __root~rooms\[0\]~t\[0\]~IN\s+LDY  P_Takt___t\d+\s+LEA  __root~rooms\[0\]~t\[0\]\s+SUB", code);
    }

    private const string GroupTypes = """
        interface IV
        {
            void Low();
            [Aggregate(any)] bool Some();
            [Aggregate(all)] bool Every();
            [Aggregate(sum)] int Total();
        }
        type L : IV
        {
            int n = 3;
            void Low() { n = n + 1; }
            bool Some() { return n > 4; }
            bool Every() { return n > 1; }
            int Total() { return n; }
        }
        """;

    // TaktFuzz N-012: the storage of a group is this itself; its elements with a constant index had no address.
    [Theory]
    [InlineData("L[3] ls; ref IV grp = &ls;", "<group.IV.L.3>")]
    [InlineData("L[1] ls; ref IV grp = &ls;", "<group.IV.L.1>")]
    [InlineData("L[70] ls; ref IV grp = &ls;", "<group.IV.L.70>")]
    [InlineData("L a; L b; ref IV[2] rs = [&a, &b]; ref IV grp = &rs;", "<group.IV.IV.ref.2>")]
    public void Group_with_a_void_method_or_any_and_all_builds_with_every_pass(string fields, string adapter)
    {
        var source = Prog("grp.Low(); flag = grp.Some(); other = grp.Every(); total = grp.Total();",
            fields + " bool flag; bool other; int total;", GroupTypes);
        var all = Enum.GetValues<OptimizationPasses>().Aggregate((a, b) => a | b);
        foreach (var passes in new[] { OptimizationPasses.None, OptimizationPasses.LoopUnrolling, all })
        {
            var result = Build(source, passes);
            Assert.Contains(result.Module!.Functions, f => f.Name.StartsWith(adapter, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Unrolled_group_addresses_its_elements_from_this()
    {
        var result = Build(Prog("grp.Low();", "L[3] ls; ref IV grp = &ls;", GroupTypes), OptimizationPasses.LoopUnrolling);
        var code = Code(result, "M_group_IV_L_3_Low");
        Assert.Equal(3, Regex.Matches(code, "LEAX byte %X0").Count);
        Assert.Equal(3, Regex.Matches(code, "CAL  M_L_Low").Count);
        Assert.Matches(@"LEAX byte %X0[^\n]*\s+CAL  M_L_Low", code);                                         // element 0
        Assert.Matches(@"LEAX byte %X0[^\n]*\s+ADD  __sizeof\(T_L\)[^\n]*\s+CAL  M_L_Low", code);           // element 1
        Assert.Matches(@"LD   \S+ 2\s[^\n]*\s*MUL  __sizeof\(T_L\)[^\n]*\s+ADD\s+CAL  M_L_Low", code);           // element 2
    }

    // --- O07 --------------------------------------------------------------------------------------

    [Fact]
    public void Immutable_interface_port_and_local_use_the_known_implementation()
    {
        var result = Build(Prog("device.Set(true); ref ISwitch local = &fan; local.Set(false);", """
            Lamp lamp; Fan fan; ref ISwitch device = &lamp;
            """, """
            interface ISwitch { void Set(bool on); }
            type Lamp : ISwitch { bool on; void Set(bool value) { on = value; } }
            type Fan : ISwitch { bool on; void Set(bool value) { on = value; } }
            """), OptimizationPasses.Devirtualization);
        var code = Code(result, "M_P_Takt");
        Assert.DoesNotContain("CAI", code);
        Assert.Contains("CAL  M_Lamp_Set", code);
        Assert.Contains("CAL  M_Fan_Set", code);
        Assert.Contains("V_Lamp_Set:", result.Text); // the reference ABI remains usable
    }

    [Fact]
    public void Shared_interface_port_with_different_concrete_bindings_remains_virtual()
    {
        var result = Build(Prog("first.Takt(); second.Takt();", """
            Lamp lamp; Fan fan; Controller first = { device = &lamp }; Controller second = { device = &fan };
            """, """
            interface ISwitch { void Set(bool on); }
            type Lamp : ISwitch { bool on; void Set(bool value) { on = value; } }
            type Fan : ISwitch { bool on; void Set(bool value) { on = value; } }
            type Controller { ref ISwitch device; void Takt() { device.Set(true); } }
            """), OptimizationPasses.Devirtualization);
        Assert.Contains("CAI", Code(result, "M_Controller_Takt"));
    }

    [Fact]
    public void Shared_interface_port_with_uniform_bindings_uses_direct_call()
    {
        var result = Build(Prog("first.Takt(); second.Takt();", """
            Lamp a; Lamp b; Fan unused; Controller first = { device = &a }; Controller second = { device = &b };
            """, """
            interface ISwitch { void Set(bool on); }
            type Lamp : ISwitch { bool on; void Set(bool value) { on = value; } }
            type Fan : ISwitch { bool on; void Set(bool value) { on = value; } }
            type Controller { ref ISwitch device; void Takt() { device.Set(true); } }
            """), OptimizationPasses.Devirtualization);
        Assert.DoesNotContain("CAI", Code(result, "M_Controller_Takt"));
        Assert.Contains("CAL  M_Lamp_Set", Code(result, "M_Controller_Takt"));
    }

    [Fact]
    public void Single_computed_getter_is_direct_even_with_address_bound_instances()
    {
        var result = Build(Prog("one.Takt(); two.Takt();", """
            bool a; bool b; Cell one = { input = a | b }; Cell two = { input = a };
            """, "type Cell { in bool input; bool output; void Takt() { output = input; } }"),
            OptimizationPasses.Devirtualization);
        var function = result.Module!.Functions.Single(f => f.Name == "Cell.Takt");
        Assert.Contains(function.Body, s => s is IrJumpIfFalse);
        Assert.Contains(function.Body, s => s is IrAssign { Value: IrCall });
        Assert.DoesNotContain("CAI", Code(result, "M_Cell_Takt"));
    }

    [Fact]
    public void Multiple_computed_getters_remain_virtual()
    {
        var result = Build(Prog("one.Takt(); two.Takt();", """
            bool a; bool b; Cell one = { input = a | b }; Cell two = { input = a & b };
            """, "type Cell { in bool input; bool output; void Takt() { output = input; } }"),
            OptimizationPasses.Devirtualization);
        Assert.Contains("CAI", Code(result, "M_Cell_Takt"));
    }

    // --- O12 --------------------------------------------------------------------------------------

    [Fact]
    public void Peephole_fuses_integer_literal_into_immediate_arithmetic()
    {
        var result = Build(Prog("value = value + 7; count = count * (uint)3; if (value > 8) value = value - 2;", "int value; uint count;"),
            OptimizationPasses.Peephole);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("ADD  7", code);
        Assert.Contains("MUL  3", code);
        Assert.Contains("GTS  8", code);
        Assert.Contains("SUB  2", code);
        Assert.DoesNotContain("LD   dint 7", code);
    }

    [Fact]
    public void Peephole_keeps_out_of_range_immediates_and_real_operations()
    {
        var result = Build(Prog("value = value + 100000; real = real + 3.0;", "int value; float real;"),
            OptimizationPasses.Peephole);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("LD   dint 100000", code);
        Assert.Contains("ADF", code);
    }

    [Fact]
    public void Peephole_removes_jump_to_the_following_return_label()
    {
        var result = Build(Prog("return;", ""), OptimizationPasses.Peephole);
        var code = Code(result, "M_P_Takt");
        Assert.DoesNotContain("JMP", code);
        Assert.DoesNotContain("M_P_Takt_end:", code);
        Assert.Contains("ULNK", code);
    }

    [Fact]
    public void Peephole_inverts_branch_around_unconditional_return()
    {
        var result = Build(Prog("if (flag) return; value = 1;", "bool flag; int value;"),
            OptimizationPasses.Peephole);
        var code = Code(result, "M_P_Takt");
        Assert.Contains("JMD  M_P_Takt_end", code);
        Assert.DoesNotContain("JMP", code);
        Assert.Contains("WRX  value", code);
        Assert.DoesNotContain("M_P_Takt_L0:", code);
        Assert.Contains("M_P_Takt_end:", code);
    }

    [Fact]
    public void Peephole_keeps_one_label_at_a_position_and_redirects_the_jumps()
    {
        var result = Build(Prog("if (a) { if (b) value = 1; else value = 2; } if (value > 1) value = 3;", "bool a; bool b; int value;"),
            OptimizationPasses.Peephole);
        var code = Code(result, "M_P_Takt");
        var labels = Regex.Matches(code, @"\r\n(M_P_Takt_\w+):").Select(m => m.Groups[1].Value).ToArray();
        Assert.All(labels, l => Assert.Matches($@"JM[PCD]  {l}\b", code));
        Assert.All(Regex.Matches(code, @"JM[PCD]  (\w+)").Select(m => m.Groups[1].Value), l => Assert.Contains(l, labels));
        Assert.DoesNotMatch(@":\r\n(;[^\r]*\r\n|\r\n)*M_P_Takt_", code);
        Assert.True(Count(result, "O12", "removed-labels") > 0);
    }

    [Fact]
    public void Peephole_does_not_reload_the_value_on_the_stack()
    {
        var result = Build(Prog("a = 5; b = 5; x = 0.0; c = 0; a = b + c; d = a;", "int a; int b; int c; int d; float x;"), OptimizationPasses.Peephole);
        var code = Regex.Replace(Code(result, "M_P_Takt"), @"\s*;[^\r]*|\r\n(?=\r\n)", "");
        Assert.Matches(@"LD   dint 5\r\n WRX  a\r\n WRX  b\r\n LD   real 0.0\r\n WRX  x\r\n WRX  c\r\n LDX  b\r\n LDX  c\r\n ADD\r\n WRX  a\r\n WRX  d", code);
        Assert.Equal(3, Count(result, "O12", "kept-values"));
    }

    [Theory]
    [InlineData("mode = 70000; if (mode == 70000) hit = 1;")]
    [InlineData("mode = 70000; int copy = mode; hit = copy - 70000;")]
    [InlineData("mode = 70000; other = mode; hit = other ^ 70000;")]
    public void Peephole_pushes_both_operands_when_the_kept_value_is_the_same_constant(string body)
    {
        // TaktFuzz: the variable just stored and the constant compared with it are two operands
        var code = Code(Build(Prog(body, "int mode; int other; int hit;"), OptimizationPasses.Peephole), "M_P_Takt");
        Assert.Equal(2, Regex.Matches(code, @"\r\n LD   dint 70000").Count);
    }

    [Fact]
    public void Peephole_reloads_a_narrowed_value_and_a_constant_needed_twice()
    {
        var narrow = Code(Build(Prog("small = (byte)value; value = small;", "byte small; int value;"), OptimizationPasses.Peephole), "M_P_Takt");
        Assert.Contains("LDX  small", narrow);
        var wide = Code(Build(Prog("total = 0; F(0, 0);", "int total; int Last; void F(int a, int b) { Last = a - b; }"), OptimizationPasses.Peephole), "M_P_Takt");
        Assert.True(Regex.Matches(wide, @"\r\n WR ").Count >= 2);
    }

    [Fact]
    public void Peephole_retains_dynamic_user_index_check()
    {
        var result = Build(Prog("value = values[i + 1];", "int[3] values; int i; int value;"),
            OptimizationPasses.Peephole);
        Assert.Contains("RCHK 2", Code(result, "M_P_Takt"));
    }

    [Fact]
    public void Equivalent_computed_bindings_share_target_and_skip_representation_test()
    {
        var result = Build(Prog("one.Takt(); two.Takt();", """
            bool a; bool b; bool both => a | b;
            Cell one = { input = both }; Cell two = { input = both };
            """, "type Cell { in bool input; bool output; void Takt() { output = input; } }"),
            OptimizationPasses.Devirtualization);
        var function = result.Module!.Functions.Single(f => f.Name == "Cell.Takt");
        Assert.DoesNotContain(function.Body, s => s is IrJumpIfFalse);
        Assert.DoesNotContain("CAI", Code(result, "M_Cell_Takt"));
        Assert.Single(Regex.Matches(result.Text!, @"(?m)^V_P_input_\d+:"));
    }

    [Fact]
    public void Heterogeneous_computed_only_input_skips_representation_test_but_keeps_dispatch()
    {
        var result = Build(Prog("one.Takt(); two.Takt();", """
            bool a; bool b; Cell one = { input = a | b }; Cell two = { input = a & b };
            """, "type Cell { in bool input; bool output; void Takt() { output = input; } }"),
            OptimizationPasses.Devirtualization);
        var function = result.Module!.Functions.Single(f => f.Name == "Cell.Takt");
        Assert.DoesNotContain(function.Body, s => s is IrJumpIfFalse);
        Assert.Contains("CAI", Code(result, "M_Cell_Takt"));
    }

    [Fact]
    public void Existing_specialized_branches_call_their_uniform_known_getters_directly()
    {
        var result = Build(Prog("cells.Takt();", """
            bool a; bool b;
            Cell[2] cells = [{ simple = true, input = a | b }, { simple = false, input = a & b }];
            """, """
            type Cell {
                readonly bool simple; in bool input; bool output;
                void Takt() { if (simple) { output = input; } else { output = !input; } }
            }
            """), OptimizationPasses.Devirtualization | OptimizationPasses.InstanceSpecialization);
        var variants = result.Module!.Functions.Where(f => f.Name.StartsWith("Cell.Takt<_spec_", StringComparison.Ordinal)
            && f.Name.EndsWith("_computed_g>", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, variants.Length);
        Assert.All(variants, f => Assert.Contains(f.Body, s => s is IrAssign { Value: IrCall }));
        Assert.Empty(Regex.Matches(result.Text!, @"(?m)^ CAI\b"));
    }

    [Fact]
    public void Specialization_does_not_duplicate_a_branch_for_different_getters()
    {
        var result = Build(Prog("cells.Takt();", """
            bool a; bool b;
            Cell[2] cells = [{ simple = true, input = a | b }, { simple = true, input = a & b }];
            """, """
            type Cell {
                readonly bool simple; in bool input; bool output;
                void Takt() { if (simple) { output = input; } else { output = !input; } }
            }
            """), OptimizationPasses.Devirtualization | OptimizationPasses.InstanceSpecialization);
        var variant = Assert.Single(result.Module!.Functions, f => f.Name.StartsWith("Cell.Takt<_spec_", StringComparison.Ordinal));
        Assert.Equal("Cell.Takt<_spec_true_computed>", variant.Name);
        Assert.Contains("CAI", Code(result, "M_Cell_Takt_spec_true_computed"));
    }

    // --- O13 --------------------------------------------------------------------------------------

    private static int Count(XProBackend.Result result, string pass, string rule) => result.Optimization!.Count(pass, rule);

    [Fact]
    public void Report_without_optional_passes_lists_no_rules()
    {
        var result = Build(Prog("value = value + 7;", "int value;"));
        Assert.Empty(result.Optimization!.Rules);
        Assert.Empty(result.Optimization.EnabledPasses);
        Assert.Null(result.Optimization.InstructionsBeforePeephole);
        Assert.Contains("no optional passes enabled", result.Optimization.ToText());
    }

    [Fact]
    public void Report_lists_every_rule_of_an_enabled_pass_also_without_applications()
    {
        var result = Build(Prog("value = value + 7;", "int value;"),
            OptimizationPasses.ConstantPropagation | OptimizationPasses.Peephole);
        Assert.Equal(["O02", "O12"], result.Optimization!.EnabledPasses);
        Assert.Equal(["O02", "O02", "O02", .. Enumerable.Repeat("O12", 7)], result.Optimization.Rules.Select(r => r.Pass));
        Assert.All(result.Optimization.Rules.Where(r => r.Pass == "O02"), r => Assert.Equal(0, r.Count));
        Assert.Equal(1, Count(result, "O12", "immediate-operands"));
    }

    [Fact]
    public void Report_counts_constant_propagation()
    {
        var result = Build(Prog("int x; if (flag) x = 5; else x = 5; int y = x + 1; value = y;", "bool flag; int value;"),
            OptimizationPasses.ConstantPropagation);
        Assert.True(Count(result, "O02", "propagated-reads") >= 2);
        Assert.True(Count(result, "O02", "removed-stores") >= 1);
    }

    [Fact]
    public void Report_counts_inlining_of_returns_and_helpers()
    {
        var result = Build(Prog("result = Milliseconds(300ms); blind.Takt();", "float result; Blind blind;", """
            float Milliseconds(time value) { return (float)((uint)value); }
            type Blind
            {
                bool blocked; bool active; bool published;
                void Takt() { Move(); published = true; }
                void Move() { if (blocked) return; active = true; }
            }
            """), OptimizationPasses.InlineScalarReturns);
        Assert.Equal(1, Count(result, "O05", "inlined-returns"));
        Assert.Equal(1, Count(result, "O05", "inlined-methods"));
    }

    [Fact]
    public void Report_counts_unrolled_loops_and_their_iterations()
    {
        var result = Build(Prog("cells.Takt(); foreach (int v in values) total = total + v;",
            "Cell[4] cells; int[3] values; int total;", "type Cell { int n; void Takt() { n = n + 1; } }"),
            OptimizationPasses.LoopUnrolling);
        Assert.Equal(2, Count(result, "O06", "unrolled-loops"));
        Assert.Equal(7, Count(result, "O06", "unrolled-iterations"));
    }

    [Fact]
    public void Report_counts_computed_inputs_and_shared_getters()
    {
        var result = Build(Prog("one.Takt(); two.Takt();", """
            bool a; bool b; bool both => a | b;
            Cell one = { input = both }; Cell two = { input = both };
            """, "type Cell { in bool input; bool output; void Takt() { output = input; } }"),
            OptimizationPasses.Devirtualization);
        Assert.Equal(1, Count(result, "O07", "computed-inputs"));
        Assert.Equal(1, Count(result, "O07", "direct-calls"));
    }

    [Fact]
    public void Report_counts_direct_references()
    {
        var result = Build(Prog("lamp.output = true; result = lamp.input;", """
            bool source; bool sink; bool result;
            Lamp lamp = { input = source, output = sink };
            """, "type Lamp { in bool input; out bool output; }"), OptimizationPasses.StaticReferences);
        Assert.Equal(2, Count(result, "O08", "direct-references"));
    }

    [Fact]
    public void Report_counts_specialized_variants_and_their_calls()
    {
        var result = Build(Prog("cells.Takt();", """
            bool a; bool b;
            Cell[2] cells = [{ simple = true, input = a | b }, { simple = false, input = a & b }];
            """, """
            type Cell {
                readonly bool simple; in bool input; bool output;
                void Takt() { if (simple) { output = input; } else { output = !input; } }
            }
            """), OptimizationPasses.InstanceSpecialization);
        Assert.Equal(2, Count(result, "O09", "specialized-variants"));
        Assert.Equal(2, Count(result, "O09", "specialized-calls"));
    }

    [Fact]
    public void Report_counts_lazy_conditions()
    {
        var result = Build(Prog("blinds.Takt();", """
            bool open;
            Blind[2] blinds = [{ window = open }, { window = false }];
            """, """
            global bool rain;
            type Blind
            {
                in bool window; bool opened;
                void Takt() { opened = rain & window; }
            }
            """), OptimizationPasses.InstanceSpecialization);
        Assert.Equal(1, Count(result, "O09", "lazy-conditions"));
        Assert.Equal(1, Count(result, "O09", "constant-inputs"));
    }

    [Fact]
    public void Report_counts_common_subexpressions()
    {
        var result = Build(Prog("int x = input; int y = other; value = (x + y) * (x + y);", "int input; int other; int value;"),
            OptimizationPasses.CommonSubexpressions);
        Assert.Equal(1, Count(result, "O11", "shared-subexpressions"));
        Assert.Equal(1, Count(result, "O11", "reused-subexpressions"));
    }

    [Fact]
    public void Report_counts_peephole_rules_and_instructions()
    {
        var result = Build(Prog("value = value + 7; count = count * (uint)3; if (value > 8) value = value - 2; if (flag) return; value = 1;",
            "int value; uint count; bool flag;"), OptimizationPasses.Peephole);
        var report = result.Optimization!;
        Assert.Equal(4, Count(result, "O12", "immediate-operands"));
        Assert.Equal(1, Count(result, "O12", "inverted-branches"));
        var removed = report.Rules.Where(r => r.Rule is "immediate-operands" or "removed-jumps" or "inverted-branches").Sum(r => r.Count);
        Assert.Equal(report.InstructionsBeforePeephole - removed, report.InstructionsAfterPeephole);
        Assert.Contains("Function body instructions after O12", report.ToText());
    }

    [Fact]
    public void Report_is_deterministic_for_the_same_source()
    {
        const OptimizationPasses all = OptimizationPasses.ConstantPropagation | OptimizationPasses.InlineScalarReturns
            | OptimizationPasses.LoopUnrolling | OptimizationPasses.Devirtualization | OptimizationPasses.StaticReferences
            | OptimizationPasses.InstanceSpecialization | OptimizationPasses.CommonSubexpressions | OptimizationPasses.Peephole;
        var source = Prog("cells.Takt(); value = value + 7;", "Cell[4] cells; int value;", "type Cell { int n; void Takt() { n = n + 1; } }");
        var first = Build(source, all);
        var second = Build(source, all);
        Assert.Equal(first.Text, second.Text);
        Assert.Equal(first.Optimization!.Rules, second.Optimization!.Rules);
    }

    // --- O15 --------------------------------------------------------------------------------------

    private const string Lamps = """
        type Lamp
        {
            in bool input; ref bool light; readonly uint zone = 1; readonly uint delay = 5; readonly bool night; bool on;
            void Takt() { light = input & zone > (uint)0 & delay > (uint)0 & !night; }
        }
        """;

    private static string LampArray(int count, Func<int, string> element, string before = "") =>
        Prog("lamps.Takt();", $"bool[{count}] keys; bool[{count}] lights; {before} Lamp[{count}] lamps = [{string.Join(", ", Enumerable.Range(0, count).Select(element))}];", Lamps);

    [Fact]
    public void Like_instances_share_one_init_routine_and_leave_their_values_on_the_stack()
    {
        var source = LampArray(12, i => $"{{ light = lights[{i}], input = keys[{i}], zone = {i + 2}, delay = {(i == 4 ? 9 : 7)}{(i == 5 ? ", night = true" : "")} }}");
        var result = Build(source, OptimizationPasses.SharedInitializers);
        Assert.Equal(1, Count(result, "O15", "shared-initializers"));
        Assert.Equal(12, Count(result, "O15", "shared-instances"));

        var routine = Code(result, "I_Lamp_c1");
        // three values, the last one on top; the type's own defaults come before the values of the declaration
        Assert.Equal(3, Regex.Matches(routine, @"\r\n WRY ").Count);
        Assert.Equal(2, Regex.Matches(routine, @"\r\n POP  1").Count);
        Assert.True(routine.IndexOf("WRX  light", StringComparison.Ordinal) < routine.IndexOf("CAL  I_Lamp ", StringComparison.Ordinal));
        Assert.True(routine.IndexOf("CAL  I_Lamp ", StringComparison.Ordinal) < routine.IndexOf("WRX  zone", StringComparison.Ordinal));
        Assert.Matches(@"LD   udint 7\r\n WRX  delay", routine);

        var program = Code(result, "I_P");
        Assert.Equal(12, Regex.Matches(program, @"CAL  I_Lamp_c1").Count);
        Assert.DoesNotContain("CAL  I_Lamp ", program);
        // exceptions stay behind the call of their instance
        Assert.Single(Regex.Matches(program, @"WRX  lamps\[4\]~delay"));
        Assert.Single(Regex.Matches(program, @"~delay"));
        Assert.Single(Regex.Matches(program, @"WRX  lamps\[5\]~night"));
        Assert.True(program.IndexOf("lamps[4]~delay", StringComparison.Ordinal) > program.IndexOf("LEAX lamps[4]\r\n CAL", StringComparison.Ordinal));
        Assert.True(program.Length < Code(Build(source), "I_P").Length);
    }

    [Fact]
    public void Shared_initialization_is_optional_and_needs_a_saving()
    {
        var many = LampArray(12, i => $"{{ light = lights[{i}], input = keys[{i}], zone = {i + 2} }}");
        Assert.DoesNotContain("I_Lamp_c1", Build(many).Text);
        var few = Build(LampArray(2, i => $"{{ light = lights[{i}], input = keys[{i}], zone = {i + 2} }}"), OptimizationPasses.SharedInitializers);
        Assert.DoesNotContain("I_Lamp_c1", few.Text);
        Assert.Equal(0, Count(few, "O15", "shared-initializers"));
    }

    [Fact]
    public void Shared_initialization_uses_at_most_seven_stack_values()
    {
        const int count = 12;
        var names = Enumerable.Range(0, 9).Select(i => $"v{i}").ToArray();
        var type = $"type Cell {{ {string.Join(" ", names.Select(n => $"readonly uint {n};"))} uint sum; void Takt() {{ sum = {string.Join(" + ", names)}; }} }}";
        var values = Enumerable.Range(0, count).Select(i => $"{{ {string.Join(", ", names.Select((n, k) => $"{n} = {100 * i + k + 1}"))} }}");
        var result = Build(Prog("cells.Takt();", $"Cell[{count}] cells = [{string.Join(", ", values)}];", type), OptimizationPasses.SharedInitializers);
        Assert.Equal(7, Regex.Matches(Code(result, "I_Cell"), @"\r\n WRY ").Count);
        var program = Code(result, "I_P");
        for (var i = 0; i < count; i++)
        {
            Assert.Contains($"LD   udint {100 * i + 7}\r\n LEAX cells[{i}]\r\n CAL  I_Cell", program);
            Assert.Matches($@"LD   udint {100 * i + 9}\r\n WRX  cells\[{i}\]~v8", program);
        }
    }

    [Fact]
    public void Shared_initialization_forwards_values_reached_through_references()
    {
        // the address of an array element behind a reference as the seventh value: the deepest expression on a full stack
        var ports = string.Join(" ", Enumerable.Range(0, 7).Select(i => $"ref bool r{i};"));
        var types = $$"""
            struct Bits { bool a; bool[56] b; }
            type Cell { {{ports}} void Takt() { r0 = r1 & r2 & r3 & r4 & r5 & r6; } }
            type Group
            {
                ref Bits bits;
                Cell[12] cells = [{{string.Join(", ", Enumerable.Range(0, 12).Select(i => $"{{ {string.Join(", ", Enumerable.Range(0, 7).Select(k => $"r{k} = bits.b[{i * 4 + k}]"))} }}"))}}];
                void Takt() { cells.Takt(); }
            }
            """;
        var result = Build(Prog("group.Takt();", "Bits bits; Group group = { bits = bits };", types), OptimizationPasses.SharedInitializers);
        Assert.Equal(1, Count(result, "O15", "shared-initializers"));
        Assert.Equal(12, Regex.Matches(Code(result, "I_Group"), "CAL  I_Cell").Count);
    }

    // --- O16 --------------------------------------------------------------------------------------

    private const string Valve = "type Valve { bool input; bool output; time age; void Takt() { output = hold(input, 2s); age = duration(input); } }";

    [Fact]
    public void Repeated_timers_call_one_routine_with_their_own_state()
    {
        var source = Prog("valve.Takt(); fan = hold(on, 5s) | duration(on) > 3s;", "Valve valve; bool on; bool fan;", Valve);
        var result = Build(source, OptimizationPasses.SharedTimers);
        Assert.Equal(2, Count(result, "O16", "timer-routines"));
        Assert.Equal(4, Count(result, "O16", "timer-calls"));
        var code = Code(result, "M_Valve_Takt");
        Assert.Matches(@"LDX  input\r\n WRY  (\w+)\r\n LDY  \1\r\n LD   udint 2000\r\n LEAX timer0\r\n CAL  M_timer_hold ", code);
        Assert.DoesNotContain("%SL52", code);
        Assert.DoesNotContain("M_timer_", Build(source).Text);
        Assert.True(result.Text!.Length < Build(source).Text!.Length);
    }

    [Theory]
    [InlineData("valve.Takt();", "Valve valve;")]              // each timer once: the call would be longer
    [InlineData("valves.Takt();", "Valve[17] valves;")]        // many instances: the call would lengthen the cycle
    public void Timers_stay_in_place_when_a_routine_does_not_pay(string body, string members) =>
        Assert.Equal(0, Count(Build(Prog(body, members, Valve), OptimizationPasses.SharedTimers), "O16", "timer-routines"));

    [Fact]
    public void Timers_stay_in_place_near_the_limit_of_nested_calls()
    {
        string Chain(int depth) => string.Join(" ", Enumerable.Range(0, depth).Select(i =>
            $"void M{i}() {{ {(i == depth - 1 ? "x = hold(a, 1s); y = hold(b, 1s);" : $"M{i + 1}();")} }}"));
        string Program(int depth) => Prog("M0();", $"bool a; bool b; bool x; bool y; {Chain(depth)}");
        Assert.Equal(1, Count(Build(Program(4), OptimizationPasses.SharedTimers), "O16", "timer-routines"));
        Assert.Equal(0, Count(Build(Program(15), OptimizationPasses.SharedTimers), "O16", "timer-routines"));
    }
}
