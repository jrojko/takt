using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

// Regression tests for resolved findings and characterizations for the open ones.
public sealed class CompilerReviewTests : SemanticTestBase
{
    private static string Source(string name) =>
        System.IO.File.ReadAllText(RepoPath("tests", "review", name + ".takt"));

    private static XProBackend.Result BuildCase(string name) =>
        XProBackend.Build(Ok(Source(name)), "Review");

    private static XProBackend.Result EmittedCase(string name)
    {
        var result = BuildCase(name);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    [Fact] // TKT-01
    public void Left_operand_is_read_before_the_call_on_the_right()
    {
        var module = EmittedCase("01-left-before-call").Module!;
        var body = module.Functions.Single(f => f.Name == "Audit.Takt").Body;
        var left = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrFieldPlace { Field: "state" } });
        var right = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Audit.Change" });
        var sum = Assert.IsType<IrBinary>(Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrBinary).Value);
        Assert.True(body.IndexOf(left) < body.IndexOf(right));
        Assert.Equal(new IrLoad(left.Target), sum.Left);
    }

    [Fact] // TKT-02
    public void Named_arguments_are_evaluated_in_source_order_and_passed_in_parameter_order()
    {
        var module = EmittedCase("02-named-order").Module!;
        var assignments = module.Functions.Single(f => f.Name == "Audit.Takt").Body.OfType<IrAssign>()
            .Select(s => $"{IrPrinter.Place(s.Target)} = {IrPrinter.Expr(s.Value)}").ToArray();
        Assert.Equal("%__t0 = call Audit.Next(this)", assignments[0]);
        Assert.Equal("%__t1 = call Audit.Next(this)", assignments[1]);
        Assert.Equal("*this.observed = call Audit.Pair(this; %__t1, %__t0)", assignments[2]);
    }

    [Fact] // TKT-03
    public void Instance_values_override_child_defaults()
    {
        var module = EmittedCase("03-instance-init").Module!;
        var body = module.Functions.Single(f => f.Name == "Audit.<init>").Body;
        Assert.Equal("this.observed", IrPrinter.Place(Assert.IsType<IrAssign>(body[0]).Target));
        Assert.Equal("call Meter.<init>(this.meter)", IrPrinter.Expr(Assert.IsType<IrEval>(body[1]).Expression));
        var overrides = body.Skip(2).Select(s => IrPrinter.Expr(Assert.IsType<IrAssign>(s).Value));
        Assert.Equal(["42:int", "8:int", "9:int"], overrides);
    }

    [Fact] // TKT-03
    public void Port_binding_precedes_child_init_and_published_data_overrides_follow_it()
    {
        var compilation = Ok("""
            type Sensor { in int signal; int Read() { return signal; } }
            type Meter
            {
                in int signal;
                Sensor nested = { signal = signal };
                [Public] int value = 7;
                int Read() { return nested.Read(); }
            }
            program Audit
            {
                int input = 9;
                Meter meter = { value = 42, signal = input };
                void Takt() { meter.Read(); }
            }
            """);
        var result = XProBackend.Build(compilation, "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "Audit.<init>").Body;
        Assert.Collection(body,
            s => Assert.Equal("this.meter.value", IrPrinter.Place(Assert.IsType<IrAssign>(s).Target)),
            s => Assert.Equal("this.input", IrPrinter.Place(Assert.IsType<IrAssign>(s).Target)),
            s => Assert.Equal("this.meter.signal", IrPrinter.Place(Assert.IsType<IrAssign>(s).Target)),
            s => Assert.Equal("call Meter.<init>(this.meter)", IrPrinter.Expr(Assert.IsType<IrEval>(s).Expression)),
            s => Assert.Equal("*this.meter.value", IrPrinter.Place(Assert.IsType<IrAssign>(s).Target)));
    }

    [Fact] // TKT-04
    public void Both_slice_index_forms_check_count_and_use_the_data_pointer()
    {
        var mos = EmittedCase("04-slice-index").Text!;
        Assert.Equal(2, mos.Split("LDX  members~data").Length - 1);
        Assert.Equal(2, mos.Split("LDX  members~count").Length - 1);
        Assert.Equal(2, mos.Split("RCHK 0").Length - 1);
        Assert.DoesNotContain("LDX  members[0]", mos);
    }

    [Fact] // TKT-04
    public void A_constant_slice_index_on_the_right_of_and_is_short_circuited()
    {
        var compilation = Ok("""
            global bool enabled;
            type Group { ref bool[] values; bool Any() { return enabled && values[0]; } }
            program Audit { Group group = { values = [] }; bool found; void Takt() { found = group.Any(); } }
            """);
        var result = XProBackend.Build(compilation, "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Any").Body;
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>());
        var loadIndex = Assert.Single(body.OfType<IrAssign>(), s => IrPrinter.Expr(s.Value).Contains("values[0:int]"));
        Assert.True(body.IndexOf(guard) < body.IndexOf(loadIndex));
        Assert.Contains("RCHK 0", result.Text);
    }

    [Fact]
    public void Effectful_index_of_iec_receiver_is_evaluated_once()
    {
        var module = EmittedCase("05-iec-dynamic-receiver").Module!;
        var body = module.Functions.Single(f => f.Name == "Audit.Takt").Body;
        Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Audit.Pick" });
        var call = Assert.IsType<IrIecFbCall>(Assert.Single(body.OfType<IrEval>()).Expression);
        var element = Assert.IsType<IrElementPlace>(call.Instance);
        Assert.IsType<IrLoad>(element.Index);
        var address = Assert.IsType<IrLoad>(call.InstanceAddress).Place;
        Assert.Single(body.OfType<IrAssign>(), s => s.Target == address && s.Value is IrAddressOf);
    }

    [Fact] // TKT-05
    public void Exported_array_initial_values_are_shared_with_st_instances()
    {
        var st = EmittedCase("06-iec-export-init").IecAdapters!;
        Assert.Contains("samples : ARRAY[0..1] OF DINT := [4, 5];", st);
        Assert.Contains("WRX  samples[0]", st);
        Assert.Contains("I_Meter:", st);
        Assert.DoesNotContain("CAL  I_Meter", st);
    }

    [Fact] // TKT-06
    public void Real_folding_uses_single_precision_and_small_literals_stay_nonzero()
    {
        var result = EmittedCase("07-real-constant");
        Assert.Contains("*this.folded = true:bool", IrPrinter.Print(result.Module!));
        Assert.Matches(@"LD\s+real 1\.0E-20[^\r\n]*\r?\n\s*LDX\s+tiny", result.Text!);
        Assert.Contains("ADF", result.Text!);
    }

    [Fact] // O-01
    public void Explicit_narrow_casts_materialize_width_without_narrowing_arithmetic()
    {
        var result = XProBackend.Build(Ok("""
            program Audit
            {
                byte a = 255;
                byte b = 1;
                sbyte signedByte;
                short signedWord;
                ushort unsignedWord;
                bool direct;
                bool cast;
                bool returned;
                bool passed;
                bool widenedCast;
                bool signedByteCast;
                bool signedWordCast;
                bool unsignedWordCast;
                byte stored;

                byte Sum() { return a + b; }
                bool IsZero(byte value) { return value == 0; }

                void Takt()
                {
                    direct = (a + b) == 0;
                    cast = (byte)(a + b) == 0;
                    stored = a + b;
                    returned = Sum() == 0;
                    passed = IsZero(a + b);
                    widenedCast = (ushort)(a + b) == 0;
                    signedByteCast = (sbyte)(signedByte + signedByte) == 0;
                    signedWordCast = (short)(signedWord + signedWord) == 0;
                    unsignedWordCast = (ushort)(unsignedWord + unsignedWord) == 0;
                }
            }
            """), "Review");

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        const string add = @" ADD[^\r\n]*\r?\n";
        const string load = @" LD +[^\r\n]*\r?\n";
        const string compare = load + @" EQ\b";
        const string mask = @" LD +udint \$000000";
        const string and = @" AND[^\r\n]*\r?\n";
        Assert.Matches(add + compare, mos);
        Assert.Matches(add + mask + "FF" + @"[^\r\n]*\r?\n" + and + compare, mos);
        Assert.Matches(add + @" WRX +stored\b", mos);
        Assert.Matches(add + @" JMP +\S+", mos);
        Assert.Matches(add + @" WR +[^\r\n]*~[^\r\n]*value", mos);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(mos,
            add + @" LD +udint \$0000FFFF[^\r\n]*\r?\n" + and + compare).Count);
        Assert.Matches(add + @" EXTB\b", mos);
        Assert.Matches(add + @" EXTW\b", mos);
    }

    [Fact] // O-01
    public void Dynamic_assignment_checks_and_captures_the_address_before_the_rhs_call()
    {
        var mos = EmittedCase("08-dynamic-assignment").Text!;
        Assert.True(mos.IndexOf("RCHK 1", StringComparison.Ordinal) < mos.IndexOf("CAL  M_Audit_Change", StringComparison.Ordinal));
        Assert.Matches(@"CAL\s+M_Audit_Change[^\r\n]*\r?\n\s*LDY[^\r\n]*\r?\n\s*WRIL", mos);
    }

    [Theory]
    [InlineData("observed = values[index] + Change();", "RCHK 1")]
    [InlineData("observed = 20 / divisor + Change();", "DIVS")]
    [InlineData("observed = rows[index].values[Change()];", "RCHK 1")]
    public void A_runtime_check_on_the_left_precedes_a_later_call(string statement, string check)
    {
        var compilation = Ok(Prog(statement,
            "int[2] values; Row[2] rows; int index; int divisor; int observed; int Change() { index = 1; return 0; }",
            "type Row { int[2] values; }"));
        var result = XProBackend.Build(compilation, "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        var rangeOrDivision = mos.IndexOf(check, StringComparison.Ordinal);
        Assert.True(rangeOrDivision >= 0 && rangeOrDivision < mos.IndexOf("CAL  M_P_Change", StringComparison.Ordinal));
    }

    [Fact]
    public void Iec_arguments_keep_source_order_and_dynamic_receiver_is_fixed_before_inputs()
    {
        var result = EmittedCase("22-iec-call-order");
        var body = result.Module!.Functions.Single(f => f.Name == "Audit.Takt").Body;
        var oldDuration = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrFieldPlace { Field: "duration" } });
        var changeDuration = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Audit.ChangeDuration" });
        var addTime = Assert.IsType<IrIecFnCall>(Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrIecFnCall).Value);
        Assert.True(body.IndexOf(oldDuration) < body.IndexOf(changeDuration));
        Assert.Equal(("IN2", (IrExpr)new IrLoad(oldDuration.Target)), addTime.Arguments[1]);

        var call = Assert.IsType<IrIecFbCall>(Assert.Single(body.OfType<IrEval>()).Expression);
        var address = Assert.IsType<IrLoad>(call.InstanceAddress).Place;
        var captured = Assert.Single(body.OfType<IrAssign>(), s => s.Target == address && s.Value is IrAddressOf);
        var oldInput = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrFieldPlace { Field: "CU" } }
            && call.Inputs.Any(i => i.Input == "R" && i.Value is IrLoad l && l.Place == s.Target));
        var change = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "Audit.ChangeIndex" });
        Assert.True(body.IndexOf(captured) < body.IndexOf(oldInput));
        Assert.True(body.IndexOf(oldInput) < body.IndexOf(change));
        Assert.Contains("WRIB", result.Text);
    }

    [Fact]
    public void Foreach_uses_the_array_selected_before_the_loop()
    {
        var result = EmittedCase("21-call-order");
        var body = result.Module!.Functions.Single(f => f.Name == "Audit.Takt").Body;
        var array = Assert.Single(body.OfType<IrAssign>(), s =>
            s.Value is IrAddressOf { Place: IrFieldPlace { Field: "values", Base: IrElementPlace } });
        var iteration = Assert.Single(body.OfType<IrAssign>(), s =>
            s.Value is IrBinary { Right: IrLoad { Place: IrElementPlace { Array: IrDerefPlace d } } }
            && d.Pointer == new IrLoad(array.Target));
        Assert.True(body.IndexOf(array) < body.IndexOf(iteration));
    }

    [Fact] // TKT-09
    public void Member_of_a_concrete_ref_is_written_through_an_offset_computed_in_p58()
    {
        var mos = EmittedCase("09-ref-member").Text!;
        // the offset cell is declared before the methods; P 58 (after #reg __root) fills it from a sample instance
        Assert.True(mos.IndexOf("#reg udint O_T_Meter", StringComparison.Ordinal) < mos.IndexOf("#pou", StringComparison.Ordinal));
        Assert.Matches(@"P\s+58[\s\S]*LEA\s+__root~meter~value\s+LEA\s+__root~meter\s+SUB\s+WR\s+O_T_Meter", mos);
        // the method: value, instance address from the reference + offset, indirect write
        Assert.Matches(@"LD\s+dint 42\s+LDX\s+meter\s+LD\s+O_T_Meter[^\r\n]*\s+ADD\s+WRIL", mos);
    }

    [Fact] // TKT-09
    public void Bool_members_nested_members_and_constant_elements_through_a_ref_use_bit_or_byte_offsets()
    {
        var result = XProBackend.Build(Ok("""
            type Meter { bool a; bool flag; int value; }
            type Outer { Meter inner; int[3] vals; }
            type Relay
            {
                ref Meter m;
                ref Outer o;
                bool seen;
                void Takt() { m.flag = true; seen = m.flag; o.inner.value = 5; o.vals[2] = 9; }
            }
            program Audit { Meter first; Meter second; Outer p; Relay r = { m = &second, o = &p }; void Takt() { r.Takt(); } }
            """), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        Assert.Matches(@"LEA\s+__root~first~flag\s+LEA\s+__root~first\s+MUL\s+8[^\r\n]*\s+SUB\s+WR\s+O_T_Meter", mos);   // bits
        Assert.Matches(@"LDX\s+m\s+MUL\s+8[^\r\n]*\s+LD\s+O_T_Meter[^\r\n]*\s+ADD\s+WRIB", mos);
        Assert.Contains("LEA  __root~p~inner~value", mos);           // nested member, sample instance of Outer = p
        Assert.Contains("LEA  __root~p~vals[2]", mos);
        Assert.Equal(1, mos.Split("LEA  __root~first~flag").Length - 1);   // one cell per member, reused by write and read
    }

    [Fact] // TKT-09: an array member behind a reference takes one run-time index (bit address for bool arrays)
    public void Run_time_index_of_an_array_member_behind_a_ref_adds_to_its_address()
    {
        var result = XProBackend.Build(Ok("""
            type Outer { int[3] vals; bool[10] bits; }
            type Relay { ref Outer o; void Takt(int i) { o.vals[i] = 1; o.bits[i] = true; } }
            program Audit { Outer p; Relay r = { o = &p }; void Takt() { r.Takt(1); } }
            """), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        // a value which only reads is computed first and the address after it, without a temporary (D-068; O-01 for calls)
        Assert.Matches(@"LD\s+dint 1\s+LDX\s+o\s+LD\s+O_T_Outer\s[^
]*\s+ADD\s+LD[^
]*\s+RCHK 2[^
]*\s+MUL\s+4[^
]*\s+ADD\s+WRIL", mos);
        Assert.Matches(@"LD\s+bool -1[^
]*\s+LDX\s+o\s+MUL\s+8[^
]*\s+LD\s+O_T_Outer_c1[^
]*\s+ADD\s+LD[^
]*\s+RCHK 9[^
]*\s+ADD\s+WRIB", mos);
        Assert.Matches(@"LEA\s+__root~p~bits\s+LEA\s+__root~p\s+MUL\s+8", mos);
    }

    [Fact] // TKT-09: run-time indices before a member behind a reference add to the member in element 0 over the reference
    public void Run_time_indices_before_a_member_behind_a_ref_add_to_the_member_in_element_zero()
    {
        var result = XProBackend.Build(Ok("""
            type Leaf { int v; bool on; }
            type Row { Leaf[3] leaves; int x; bool f; int[3] vals; }
            type Grid { Row[2] rows; }
            type Relay { ref Grid g; void Takt(int i, int j) { g.rows[i].x = 1; g.rows[i].f = true; g.rows[i].leaves[j].on = true; g.rows[i].vals[j] = 2; } }
            program Audit { Grid p; Relay r = { g = &p }; void Takt() { r.Takt(1, 2); } }
            """), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        // offset of rows[0]~x over the reference, then i × row size
        Assert.Matches(@"LD\s+dint 1\s+LDX\s+g\s+LD\s+O_T_Grid\S*\s[^\n]*\s+ADD\s+LD[^\n]*\s+RCHK 1[^\n]*\s+MUL\s+__sizeof\(T_Row\)[^\n]*\s+ADD\s+WRIL", mos);
        // bool member: bit address of the instance, offset in bits, the element offset × 8
        Assert.Matches(@"LD\s+bool -1[^\n]*\s+LDX\s+g\s+MUL\s+8[^\n]*\s+LD\s+O_T_Grid\S*\s[^\n]*\s+ADD\s+LD[^\n]*\s+RCHK 1[^\n]*\s+MUL\s+__sizeof\(T_Row\)[^\n]*\s+MUL\s+8[^\n]*\s+ADD\s+WRIB", mos);
        // two run-time indices: both offsets in path order, in bits
        Assert.Matches(@"LDX\s+g\s+MUL\s+8[^\n]*\s+LD\s+O_T_Grid\S*\s[^\n]*\s+ADD\s+LD[^\n]*\s+RCHK 1[^\n]*\s+MUL\s+__sizeof\(T_Row\)[^\n]*\s+MUL\s+8[^\n]*\s+ADD\s+" +
            @"LD[^\n]*\s+RCHK 2[^\n]*\s+MUL\s+__sizeof\(T_Leaf\)[^\n]*\s+MUL\s+8[^\n]*\s+ADD\s+WRIB", mos);
        // a scalar element after the run-time index of the row: rows[i].vals as the base, + j × 4
        Assert.Matches(@"MUL\s+__sizeof\(T_Row\)[^\n]*\s+ADD\s+LD[^\n]*\s+RCHK 2[^\n]*\s+MUL\s+4[^\n]*\s+ADD\s+WRIL", mos);
    }

    [Fact] // TKT-08
    public void Iec_function_input_given_twice_is_an_error_in_check()
    {
        var d = Expect(Prog("value = ADD_TIME(IN1: 5s, in1: 2s, IN2: 1s);", "time value;"), "TK4015", "in1");
        Assert.Equal("IEC function 'ADD_TIME': input 'IN1' is given more than once", d.Message);
    }

    [Fact] // TKT-08
    public void Omitted_named_iec_function_input_is_an_error_in_check()
    {
        var d = Expect(Prog("value = ADD_TIME(IN1: 5s);", "time value;"), "TK4015", "ADD_TIME");
        Assert.Equal("IEC function 'ADD_TIME': missing input 'IN2' (library inputs have no default in Takt 0.2)", d.Message);
    }

    [Fact] // TKT-08
    public void Named_iec_function_inputs_in_any_order_and_case_are_passed_to_their_inputs()
    {
        var result = XProBackend.Build(Ok(Prog("value = ADD_TIME(in2: 1s, IN1: 5s);", "time value;")), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Matches(@"LD\s+time 5000\s+WR\s+__Instance__ADD_TIME~IN1", result.Text!);
        Assert.Matches(@"LD\s+time 1000\s+WR\s+__Instance__ADD_TIME~IN2", result.Text!);
    }

    [Fact] // TKT-07
    public void Interface_slots_differing_only_in_case_get_distinct_xpro_members()
    {
        var mos = EmittedCase("11-interface-case").Text!;
        Assert.Contains("udint m_next,", mos);
        Assert.Contains("udint m_Next_c1", mos);
        Assert.Contains("~m_Next_c1", mos);                                         // slot written at binding and read at the call
        Assert.DoesNotContain("udint m_Next\r", mos);
    }

    [Fact] // TKT-07
    public void Parameters_and_interface_blocks_differing_only_in_case_get_distinct_xpro_names()
    {
        var result = XProBackend.Build(Ok("""
            interface IPair { void set(int v, int V); void Set(int v); }
            type Pair : IPair
            {
                int sum;
                void set(int v, int V) { sum = v + V; }
                void Set(int v) { sum = v; }
                int add(int a, int A) { return a + A; }
            }
            int twice(int x, int X) { return x + X; }
            type User { ref IPair any; void Takt() { any.set(1, 2); any.Set(3); } }
            program Audit
            {
                Pair pair;
                User user = { any = pair };
                int observed;
                void Takt() { user.Takt(); observed = pair.add(4, 5) + twice(6, 7); }
            }
            """), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var mos = result.Text!;
        Assert.Contains("#defpou A_IPair_set", mos);
        Assert.Contains("#defpou A_IPair_Set_c1", mos);                            // second interface block of the same name
        Assert.Contains("dint V_c1", mos);                                          // set(int v, int V)
        Assert.Contains("dint A_c1", mos);                                          // add(int a, int A)
        Assert.Contains("dint X_c1", mos);                                          // twice(int x, int X)
        Assert.Contains("WR   B_IPair_set~V_c1", mos);
        Assert.Contains("WR   B_Pair_add~A_c1", mos);
        Assert.Contains("WR   B_twice~X_c1", mos);
    }

    [Fact] // TKT-06
    public void An_integer_constant_can_convert_to_real_only_when_exact()
    {
        Expect(Prog("value = 16777217;", "float value;"), "TK2001", "16777217");
        var result = XProBackend.Build(Ok(Prog("value = 16777218;", "float value;")), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("real 16777218.0", result.Text);
    }

    [Fact] // TKT-06
    public void Real_literals_round_directly_and_preserve_bits_at_the_edge_of_the_range()
    {
        var compilation = Ok("""
            program Audit
            {
                float aboveMidpoint = 1.00000005960464477539062500000000001;
                float tiny = 0.0000000000000000000000000000000000000000000014;
                float negativeZero = -0.0;
                float max = 340282346638528859811704183484516925440.0;
                void Takt() { }
            }
            """);
        var result = XProBackend.Build(compilation, "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var values = result.Module!.Functions.Single(f => f.Kind == IrFunctionKind.Init).Body.OfType<IrAssign>().ToArray();
        Assert.Equal((double)MathF.BitIncrement(1.0f), Assert.IsType<IrConst>(values[0].Value).Value);
        Assert.Contains("LD   udint $00000001", result.Text);
        Assert.Contains("LD   udint $80000000", result.Text);
        Assert.Contains("LD   real 3.40282346E+38", result.Text);
    }

    [Fact] // TKT-06
    public void Iec_adapters_reject_lossy_scalar_real_initializers_but_can_emit_them_in_arrays()
    {
        const string value = "1.0000001192092896";
        var scalar = XProBackend.Build(Ok(Prog("", top:
            $"[IecExport] type Meter {{ float value = {value}; void Takt() {{ }} }}")), "Review");
        Assert.False(scalar.Success);
        Assert.Contains(scalar.Diagnostics, d => d.Code == "TK9001" && d.Message.Contains("REAL initializer"));

        var array = XProBackend.Build(Ok(Prog("", top:
            $"[IecExport] type Meter {{ float[1] values = [{value}]; void Takt() {{ }} }}")), "Review");
        Assert.True(array.Success, string.Join("\n", array.Diagnostics));
        Assert.Contains("values : ARRAY[0..0] OF REAL := [1.0000001];", array.IecAdapters);
    }

    [Fact] // TKT-10
    public void Duplicate_web_groups_are_rejected_before_emitting_commands()
    {
        var spec = WebViewSpec.Load(RepoPath("tests", "review", "15-web-duplicate.webview.json"));
        var compilation = Ok(Source("15-web-duplicate"));
        var result = XProBackend.Build(compilation, "Review", new XProOptions(WebViews: [spec], Revision: 0));
        Assert.False(result.Success);
        Assert.Null(result.Text);
        Assert.Contains(result.Diagnostics, d => d.Code == "TK5012" && d.Message.Contains("group 'devices' is defined more than once"));
    }

    [Fact] // O-05: nested library FB types with an init at any depth (the former recursion stopped at 16)
    public void Library_fb_with_an_init_20_levels_down_still_gets_its_init_called()
    {
        // F01 has an initial value, F02 contains an F01, …, F20 contains an F19
        var pous = Enumerable.Range(1, 20).Select(i => new Takt.Compiler.Iec.IecPou(
            $"F{i:00}", Takt.Compiler.Iec.IecPouKind.FunctionBlock, "DeepLib", null, [], i == 1, i == 1 ? [] : [$"F{i - 1:00}"])).ToList();
        var catalog = new Takt.Compiler.Iec.IecCatalog(pous, [], [], ["DeepLib"]);
        var result = XProBackend.Build(Ok("program Audit { F20 deep; F02 shallow; void Takt() { } }", catalog), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("CAL  F20__InstanceInit__", result.Text);
        Assert.Contains("CAL  F02__InstanceInit__", result.Text);
    }

    /// <summary>value + (value + (… )) with <paramref name="reads"/> reads: needs as many stack levels.</summary>
    private static string Nested(string operand, int reads) =>
        string.Concat(Enumerable.Repeat($"{operand} + (", reads - 1)) + operand + new string(')', reads - 1);

    [Fact] // TKT-16, D-056: the review case – ten levels in the argument of a call statement – is split, not rejected
    public void Argument_of_a_call_statement_deeper_than_8_levels_is_split_into_a_y_temporary()
    {
        var result = EmittedCase("23-argument-stack-depth");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "TK9002");
        // eight reads summed into a temporary of the Y frame in the current bank, then value + (value + temporary)
        Assert.Contains("dint Audit_Takt___d1", result.Text);
        Assert.Matches(@"(?s)( LDX  value\r\n){8}( ADD\r\n){7} WRY  Audit_Takt___d1\r\n LDX  value\r\n LDX  value\r\n LDY  Audit_Takt___d1\r\n ADD\r\n ADD\r\n WR   B_Audit_Set~total", result.Text);
    }

    [Theory] // TKT-16, D-056: expressions of every kind of statement and call are split to fit the 8-level stack
    [InlineData("Set({0});", 8, 0)]                                               // fits: nothing is split
    [InlineData("Set({0});", 9, 1)]                                               // method, call statement
    [InlineData("Set({0});", 30, 1)]                                              // a chain of four parts shares one member (O10)
    [InlineData("observed = Twice({0});", 9, 1)]                                  // function result assigned
    [InlineData("any.Put({0});", 9, 1)]                                           // interface method
    [InlineData("any.Put({0});", 8, 0)]
    [InlineData("observed = {0};", 12, 1)]                                        // right side of an assignment
    [InlineData("if ({0} > 3) observed = 1;", 9, 1)]                             // condition
    [InlineData("values[{0} - 9] = 5;", 9, 1)]                                    // run-time index of the target
    [InlineData("observed = values[({0}) % 3];", 9, 1)]                            // run-time index of a load
    [InlineData("timer(IN: {0} > 0, PT: 1s);", 9, 1)]                             // input of an IEC function block
    [InlineData("text = text.Substring({0}, 2);", 9, 0)]                     // bounded argument is lowered through method temporaries
    [InlineData("text = (string)({0});", 9, 1)]                                     // string conversion
    [InlineData("Set({0}); observed = {0};", 9, 1)]                              // later statements reuse the temporary
    public void Deep_expressions_of_all_statements_and_calls_are_split_to_fit_the_stack(string statement, int reads, int temporaries)
    {
        var result = XProBackend.Build(Ok(StackUser(string.Format(statement, Nested("value", reads)))), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(temporaries, System.Text.RegularExpressions.Regex.Matches(result.Text!, @"\bUser_Takt___d\d+\b").Select(m => m.Value).Distinct().Count());
    }

    [Fact] // D-056: IEC function argument (time) split as well
    public void Deep_argument_of_an_iec_function_is_split()
    {
        var result = XProBackend.Build(Ok(StackUser("span = ADD_TIME((time)(value + (value + (value + (value + (value + (value + (value + (value + value)))))))), t);")), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("User_Takt___d1", result.Text);
    }

    [Fact] // D-056, D-030: a narrow part keeps its 32-bit intermediate (as the captures of the lowering)
    public void A_split_part_of_narrow_type_keeps_the_32_bit_intermediate()
    {
        var result = XProBackend.Build(Ok(StackUser($"small = (byte)({Nested("narrow", 10)} - 2000);")), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("udint User_Takt___d1", result.Text);
        Assert.DoesNotContain("usint User_Takt___d", result.Text);
    }

    [Theory] // TaktFuzz N-005: the address of a string operand counts; len(names[...]) above two LREAL operands needed 9
    [InlineData("real = (float)(2.75 / ((half - whole) - names[((short1 ^ shorts[((-small) & 3)]) & 3)].Length));", 1)]
    [InlineData("observed = value + names[((short1 ^ shorts[((-small) & 3)]) & 3)].IndexOf(text);", 0)]
    [InlineData("observed = Nest(names[(value ^ shorts[(value + (value + (value + (value + value)))) & 3]) & 3].Length);", 0)]   // 8: fits
    [InlineData("observed = Nest(names[(value ^ shorts[(value + (value + (value + (value + (value + value))))) & 3]) & 3].Length);", 1)]
    public void The_address_of_a_string_operand_counts_in_the_stack_depth(string statement, int temporaries)
    {
        var result = XProBackend.Build(Ok(StackUser(statement)), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(temporaries, System.Text.RegularExpressions.Regex.Matches(result.Text!, @"\bUser_Takt___d\d+\b").Select(m => m.Value).Distinct().Count());
    }

    [Fact] // D-056: programs that fit are emitted unchanged (no temporaries, no extra locals)
    public void Expressions_within_8_levels_get_no_temporaries()
    {
        var result = XProBackend.Build(Ok(StackUser($"observed = {Nested("value", 8)};")), "Review");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain("___d", result.Text);
    }

    private static string StackUser(string statement) => $$"""
        interface ISink { void Put(int v); }
        type Sink : ISink { int last; void Put(int v) { last = v; } }
        int Twice(int v) { return v * 2; }
        type User
        {
            ref ISink any;
            int value = 1;
            byte narrow = 200;
            byte small;
            int observed;
            int[3] values;
            time t = 1s;
            time span;
            string[20] text = "abcdef";
            string[8][4] names = ["-", "lo", "xy z", "-"];
            short[4] shorts = [11935, 1, 32767, 11285];
            short short1 = -31289;
            float half = 1.5;
            double whole = 2.5;
            float real;
            int Nest(int v) { return v; }
            TON timer;
            void Set(int v) { observed = v; }
            void Takt() { {{statement}} }
        }
        program Audit { Sink sink; User user = { any = sink }; void Takt() { user.Takt(); } }
        """;

    /// <summary>Program init + <paramref name="nested"/> nested inits (one initial value at the bottom).</summary>
    private static string InitChain(int nested) =>
        string.Concat(Enumerable.Range(1, nested).Select(i =>
            i == 1 ? "type N01 { int value = 1; }\n" : $"type N{i:00} {{ N{i - 1:00} child; }}\n"))
        + $"program Audit {{ N{nested:00} tree; void Takt() {{ }} }}";

    [Fact] // TKT-11: the review case (19 levels) runs on F2 (review 2) and is within the measured F2 limit 24 (X12)
    public void The_review_init_chain_of_19_levels_builds_for_f2_and_is_rejected_for_k()
    {
        // 18 nested types: P 58 -> Audit.<init> -> L18.<init> -> ... -> L01.<init> = 19 levels.
        Assert.True(BuildCase("14-init-depth").Success);
        var k = XProBackend.Build(Compile(Source("14-init-depth"), options: new CompilationOptions(TargetPlatform.K)), "Review");
        Assert.False(k.Success);
        var error = Assert.Single(k.Diagnostics, d => d.Code == "TK4010");
        Assert.StartsWith("call depth 19 exceeds the limit 16 of target K: P 58 -> Audit.<init> -> L18.<init>", error.Message);
        Assert.EndsWith("L01.<init>", error.Message);
        Assert.Equal(20, error.Span.StartLine);                                    // program Audit
    }

    [Theory] // TKT-11: init chain limit F2 and L 24 (X12: 24 runs, 25 overflows), K 16 (not measured, cyclic limit)
    [InlineData(TargetPlatform.F2, 23, true)]                                     // 24 levels
    [InlineData(TargetPlatform.F2, 24, false)]                                    // 25 levels
    [InlineData(TargetPlatform.K, 15, true)]                                      // 16 levels
    [InlineData(TargetPlatform.K, 16, false)]                                     // 17 levels
    [InlineData(TargetPlatform.L, 23, true)]                                      // 24 levels
    [InlineData(TargetPlatform.L, 24, false)]                                     // 25 levels
    public void Init_chain_depth_limit_follows_the_measurement(TargetPlatform target, int nested, bool fits)
    {
        var compilation = Compile(InitChain(nested), options: new CompilationOptions(target));
        Assert.False(compilation.HasErrors, string.Join("\n", compilation.Diagnostics));

        var result = XProBackend.Build(compilation, "Review");

        Assert.Equal(fits, result.Success);
        if (!fits)
        {
            var limit = target == TargetPlatform.K ? 16 : 24;
            Assert.Contains(result.Diagnostics, d => d.Code == "TK4010"
                && d.Message.StartsWith($"call depth {nested + 1} exceeds the limit {limit} of target {target}: P 58 -> "));
        }
    }

    [Fact] // TKT-13
    public void A_user_method_named_init_does_not_collide_with_the_generated_init_function()
    {
        var result = EmittedCase("17-generated-name-collision");
        var module = result.Module!;
        var user = Assert.Single(module.Functions, f => f.Name == "Audit.__init");
        Assert.Equal(IrFunctionKind.Method, user.Kind);
        var init = Assert.Single(module.Functions, f => f.Kind == IrFunctionKind.Init);
        Assert.Equal("Audit.<init>", init.Name);
        Assert.Equal(init.Name, module.RootInit);
        Assert.Contains("M_Audit___init:", result.Text);                     // the user method keeps its own label
        Assert.Contains("CAL  M_Audit___init", result.Text);                 // and Takt() calls it
        Assert.Contains("I_Audit:", result.Text);                            // the init routine keeps the I_ label
        Assert.Matches(@"P\s+58[\s\S]*CAL\s+I_Audit", result.Text);
    }

    private static XProBackend.Result BuildMixed(string takt, string st, params string[] programs) =>
        XProBackend.Build(Ok(takt), "Review", new XProOptions(IecPrograms: programs) { IecSourceTexts = [st] });

    [Fact] // TKT-14
    public void Iec_program_without_an_instance_init_is_called_but_its_init_is_not()
    {
        var st = System.IO.File.ReadAllText(RepoPath("tests", "review", "18-plain-iec-user.st"));
        var result = BuildMixed(Source("12-empty-component"), st, "AuditPlain");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain("AuditPlain__InstanceInit__", result.Text);
        Assert.Contains("; ST program AuditPlain: no __InstanceInit__", result.Text);
        Assert.Matches(@"LEA\s+__iec_AuditPlain\s+CAL\s+AuditPlain_L0", result.Text!);   // still runs every cycle
    }

    [Theory] // TKT-14: the declarations that make the ST compiler generate the init (X11)
    [InlineData("v : DINT := 0;", true)]
    [InlineData("p : PTR_TO DINT; v : DINT;", true)]
    [InlineData("t : TOF;", true)]                                   // library FB with an init
    [InlineData("t : TON;", false)]                                  // library FB without one
    [InlineData("f : LightFB;", true)]                               // generated adapter: PTR_TO members (D-029)
    [InlineData("s : STRING; v : DINT;", false)]
    [InlineData("u : SomeUnknownType;", true)]                       // unknown type: assume an init (a missing call would be silent)
    public void Iec_program_init_is_called_exactly_when_its_declarations_require_one(string declarations, bool called)
    {
        var takt = """
            [IecExport] type LightFB { in bool button; out bool relay; void Takt() { relay = button; } }
            program Audit { void Takt() { } }
            """;
        var st = $"PROGRAM prgProbe\nVAR {declarations} END_VAR\nEND_PROGRAM\n";
        var result = BuildMixed(takt, st, "prgProbe");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(called, result.Text!.Contains("CAL  prgProbe__InstanceInit__"));
    }

    [Fact] // TKT-14: the rule reproduces every probe of experiment X11 (MosaicL, F2)
    public void St_declaration_rule_matches_experiment_x11()
    {
        var probes = System.IO.File.ReadAllText(RepoPath("tests", "Takt.Tests", "TestData", "codegen", "st-program-init.st"));
        var pous = Takt.Compiler.Iec.StDeclarations.Parse([probes]);
        var library = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["TON"] = false, ["TOF"] = true };
        var withInit = Takt.Compiler.Iec.StDeclarations.WithInstanceInit(pous,
            t => library.TryGetValue(t, out var init) ? init : Takt.Compiler.Iec.StDeclarations.Elementary.Contains(t) ? false : null);
        string[] expected =
        [
            "FbInit", "FbWithTof", "P02_Init", "P04_Tof", "P06_FbInit", "P07_ArrayInit", "P09_StructInit", "P10_ExplicitZero",
            "P11_Constant", "P12_Retain", "P14_NestedTof", "P15_Temp", "P16_ArrayOfTof", "FbPtr", "P17_Ptr", "P18_FbPtr",
            "P19_InputDefault",
        ];
        string[] without = ["FbPlain", "P01_Plain", "P03_Ton", "P05_FbPlain", "P08_StructPlain", "P13_String"];
        Assert.All(expected, name => Assert.Contains(name, withInit));
        Assert.All(without, name => Assert.DoesNotContain(name, withInit));
    }

    [Fact] // TKT-15
    public void Interface_implementations_read_parameters_from_their_own_active_frames()
    {
        var result = EmittedCase("19-shared-interface-params");
        var implementations = result.Module!.Functions.Where(f => f.IsVirtual).ToArray();
        Assert.Equal(2, implementations.Length);
        Assert.All(implementations, f => Assert.Equal("IValue.Read", f.ParamBlock));
        var outer = implementations.Single(f => f.Name == "Outer.Read");
        var copy = Assert.IsType<IrAssign>(outer.Body[0]);
        Assert.Equal(new IrLocalPlace("ownValue", IrTypes.Int), copy.Target);
        Assert.Equal(new IrLoad(new IrParamPlace("IValue.Read", "value", IrTypes.Int)), copy.Value);
        Assert.Equal(new IrLoad(copy.Target), Assert.IsType<IrReturn>(outer.Body[^1]).Value);
        Assert.Contains("LDY  Outer_Read_ownValue", result.Text);
    }

    [Fact] // TKT-15
    public void Interface_ref_and_out_addresses_are_saved_for_cal_and_cai()
    {
        var result = EmittedCase("20-interface-ref-out");
        var outer = result.Module!.Functions.Single(f => f.Name == "Outer.Update");
        var address = new IrPointerType(IrTypes.Int);
        Assert.Equal(new IrAssign(new IrLocalPlace("original", address),
            new IrLoad(new IrParamPlace("IUpdate.Update", "value", address))), outer.Body[0]);
        Assert.Equal(new IrAssign(new IrLocalPlace("combined", address),
            new IrLoad(new IrParamPlace("IUpdate.Update", "result", address))), outer.Body[1]);
        Assert.Contains("CAL  M_Outer_Update", result.Text);
        Assert.Contains("CAI", result.Text);
        Assert.Contains("LDY  Outer_Update_original", result.Text);
        Assert.Contains("LDY  Outer_Update_combined", result.Text);
    }
}
