using Takt.Compiler;
using Takt.Compiler.Binding;
using Takt.Compiler.Iec;
using Takt.Compiler.Project;
using Takt.Compiler.Symbols;
using Takt.Interop.Mosaic;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Semantics;

/// <summary>3. Semantic tests – programs that must be accepted, and properties of the semantic model.</summary>
public class SemanticPositiveTests : SemanticTestBase
{
    [Fact]
    public void Enums_conversions_and_sbyte_are_accepted()
    {
        var c = Ok("""
            namespace Home { enum Cmd : byte { None, Up, Down, GoTo = 5, Off } }
            enum Level { Low = -1, Normal, High = 10 }
            type Blind { in Home.Cmd cmd; out Level lvl; Home.Cmd last = Home.Cmd.Up; void Takt() { if (cmd != Home.Cmd.None) last = cmd; } }
            Level Pick(Level a, int n) { if ((Level)n > a) return Level.High; return a; }
            program P
            {
                Home.Cmd c = Home.Cmd.Down;
                Level l;
                Blind b = { cmd = c, lvl = l };
                Home.Cmd[2] cs = [Home.Cmd.Up, Home.Cmd.Off];
                sbyte s = -128;
                short wide;
                int i;
                float f;
                void Takt()
                {
                    b.Takt();
                    wide = s;
                    f = s;
                    i = (int)f + (int)c + (int)(Pick(Level.Normal, i));
                    s = (sbyte)i;
                    c = (Home.Cmd)(i % 7);
                    foreach (Home.Cmd x in cs) { if (x == Home.Cmd.Off) i = i + 1; }
                }
            }
            """);
        var cmd = Assert.Single(c.Enums, e => e.Name == "Cmd");
        Assert.Equal(BuiltinTypeSymbol.Byte, cmd.Underlying);
        Assert.Equal([("None", 0L), ("Up", 1L), ("Down", 2L), ("GoTo", 5L), ("Off", 6L)], cmd.Members);
        var level = Assert.Single(c.Enums, e => e.Name == "Level");
        Assert.Equal(BuiltinTypeSymbol.Int, level.Underlying);
        Assert.Equal([-1L, 0L, 10L], level.Members.Select(m => m.Value));
    }

    [Fact]
    public void Explicit_conversions_of_constants_are_folded()
    {
        var c = Ok(Prog("a = (int)2.9; b = (int)-2.9; s = (sbyte)-128; f = (float)16777217; t = (time)250; m = (int)Mode.B;",
            "int a; int b; sbyte s; float f; time t; int m;", "enum Mode : byte { A, B = 7 }"));
        var values = c.Program!.Methods.Single(m => m.Name == "Takt").Body!.Statements
            .OfType<BoundExpressionStatement>().Select(s => ((BoundAssignment)s.Expression).Value.ConstantValue).ToList();
        Assert.Equal([2L, -2L, -128L, 16777216.0, 250L, 7L], values);
    }

    [Fact]
    public void Date_and_time_constants_are_folded()
    {
        var c = Ok(Prog("""
            a = (date)(@2026-11-24T23:59:59.9); b = (tod)(@2026-11-24T15:30:20.5); s = (uint)(@2026-11-24T00:00:00.5);
            i = (int)(@2026-11-24); f = (date)1795534220; x = @12:00 - @06:30; y = @23:00 + 2h; z = (dt)(@2026-11-24);
            p = @2026-11-24T00:00 == @2026-11-24; q = @2026-11-24 < @2026-11-25; t = (time)(@00:00:01);
            """, "date a; tod b; uint s; int i; date f; time x; tod y; dt z; bool p; bool q; time t;"));
        var values = c.Program!.Methods.Single(m => m.Name == "Takt").Body!.Statements
            .OfType<BoundExpressionStatement>().Select(s => ((BoundAssignment)s.Expression).Value.ConstantValue).ToList();
        Assert.Equal([1795478400.0, 55820500L, 1795478401L, 1795478400L, 1795478400.0, 19800000L, 90000000L, 1795478400.0,
            true, true, 1000L], values);
    }

    [Fact]
    public void Calendar_shifts_fold_at_millisecond_precision()
    {
        Ok(Prog("""
            static assert(AfterMidnight == @2026-11-25T00:00);
            static assert((AfterMidnight - 1ms) == @2026-11-24T23:59:59.999);
            static assert((@1970-01-01T00:00:00.300 + 600ms) == @1970-01-01T00:00:00.900);
            static assert((90min + @2026-11-24) == @2026-11-24T01:30);
            static assert((@2026-11-24 + (-1h)) == @2026-11-23T23:00);
            """, top: """
            const dt AfterMidnight = @2026-11-24T23:59:59.999 + 1ms;
            """));
    }

    [Theory]
    [InlineData("clock - todValue")]
    [InlineData("clock + day")]
    [InlineData("elapsed - clock")]
    public void Calendar_shift_keeps_unsupported_operator_combinations_out(string operation)
    {
        Expect(Prog($"value = {operation};", "dt clock; date day; tod todValue; time elapsed; dt value;"), "TK2002", operation);
    }

    [Fact]
    public void Calendar_difference_and_weekday_fold_before_and_after_the_epoch()
    {
        Ok(Prog("""
            static assert(@2026-11-25T00:00 - @2026-11-24T23:59:59.999 == 1ms);
            static assert(@2026-11-24 - @2026-11-24T00:00:00.001 == -1ms);
            static assert(@2026-11-24T00:00:00.001 - @2026-11-24 == 1ms);
            static assert(@2026-11-25 - @2026-11-24 == 24h);
            static assert(@2026-12-24 - @2026-11-24 == 2147483647ms);
            static assert(@2026-11-24 - @2026-12-24 == -2147483648ms);
            static assert(@1970-01-01.DayOfWeek == 4);
            static assert(@2026-11-29.DayOfWeek == 7);
            static assert(@2026-11-30T12:00.DayOfWeek == 1);
            static assert((@1970-01-01 - 1ms).DayOfWeek == 3);
            static assert(((date)-345600).DayOfWeek == 7);
            """));
    }

    [Fact]
    public void Implements_folds_declared_type_and_interface_relationships()
    {
        Ok(Prog("""
            static assert(LampImplementsSwitch);
            static assert(implements(lamp, Devices.ISwitchable));
            static assert(implements(group.item, Devices.ISwitchable));
            static assert(!implements(group.item, Devices.IHeat));
            static assert(!implements(int, Devices.ISwitchable));
            static if (implements(relay, Devices.ISwitchable)) UnknownMethod();
            else output = 7;
            """, """
            Devices.Lamp lamp;
            Devices.Group group = { item = &lamp };
            Devices.Relay relay;
            int output;
            """, """
            namespace Devices {
                interface ISwitchable { void SwitchOff(); }
                interface IHeat { void Heat(); }
                type Lamp : ISwitchable { void SwitchOff() {} }
                type Relay { void SwitchOff() {} }
                type Group { ref ISwitchable item; }
            }
            const bool LampImplementsSwitch = implements(Devices.Lamp, Devices.ISwitchable);
            """));
    }

    [Theory]
    [InlineData("implements(1, I)", "implements")]
    [InlineData("implements(value, int)", "int)")]
    [InlineData("implements(Read, I)", "Read,")]
    public void Implements_requires_a_type_or_variable_and_an_interface(string expression, string marker)
    {
        Expect(Prog($"bool supported = {expression};", "int value;", "interface I {} int Read() { return 0; }"), "TK2035", marker);
    }

    [Fact]
    public void Implements_can_be_shadowed_by_a_user_function()
    {
        Ok(Prog("bool supported = implements(5);", top: "bool implements(int value) { return value == 5; }"));
    }

    [Fact]
    public void Sizeof_folds_target_byte_sizes_including_fixed_value_arrays()
    {
        Ok(Prog("""
            static assert(sizeof(matrix) == 24);
            static assert(sizeof(labels) == 18);
            static assert(sizeof(Settings.Width) == 2);
            static assert(sizeof(frame.label) == 13);
            static assert(ByteCount == 8);
            """, "int[-1..0, 3] matrix; string[5][3] labels; Frame frame;", """
            namespace Settings { enum Width : ushort { Normal } }
            struct Frame { string[12] label; }
            const int ByteCount = sizeof(dt);
            static assert(sizeof(word) == 2);
            static assert(sizeof(string) == 81);
            """));
    }

    [Theory]
    [InlineData("sizeof(Block)", "", "Block)")]
    [InlineData("sizeof(data)", "int[65536, 65537] data;", "data)")]
    [InlineData("sizeof(1)", "", "sizeof")]
    public void Sizeof_reports_unsupported_or_oversized_operands(string expression, string members, string marker)
    {
        Expect(Prog($"int size = {expression};", members, "type Block { int value; }"), "TK2035", marker);
    }

    [Fact]
    public void Sizeof_can_be_shadowed_by_a_user_function()
    {
        Ok(Prog("int size = sizeof(5);", top: "int sizeof(int value) { return value; }"));
    }

    [Fact]
    public void Clock_parts_fold_datetime_and_signed_time_of_day_values()
    {
        Ok(Prog("""
            static assert(Clock.Hour == 15 && Clock.Minute == 30);
            static assert(Clock.Second == 20 && Clock.Millisecond == 500);
            static assert(End.Hour == 23 && End.Minute == 59 && End.Second == 59 && End.Millisecond == 999);
            static assert((@23:00 + 2h).Hour == 25);
            static assert(BeforeMidnight.Hour == -1 && BeforeMidnight.Minute == -1);
            static assert(BeforeMidnight.Second == -1 && BeforeMidnight.Millisecond == -1);
            """, top: """
            const dt Clock = @2026-11-24T15:30:20.500;
            const tod End = @23:59:59.999;
            const tod BeforeMidnight = (tod)-3661001;
            """));
    }

    [Fact]
    public void Time_properties_fold_literals_and_named_constants()
    {
        var c = Ok(Prog("""
            static assert(Seconds == -1.25);
            static assert((-90s).TotalMinutes == -1.5);
            static assert(90min.TotalHours == 1.5);
            static assert(36h.TotalDays == 1.5);
            a = Clock.Date;
            b = Clock.TimeOfDay;
            ms = (-2147483648ms).TotalMilliseconds;
            s = 1.5s.TotalSeconds;
            """, "date a; tod b; int ms; double s;", """
            const double Seconds = Offset.TotalSeconds;
            const dt Clock = @2026-11-24T15:30:20.500;
            const time Offset = -1250ms;
            """));
        var values = c.Program!.Methods.Single(m => m.Name == "Takt").Body!.Statements
            .OfType<BoundExpressionStatement>().Select(s => ((BoundAssignment)s.Expression).Value.ConstantValue).ToList();
        Assert.Equal([1795478400.0, 55820500L, (long)int.MinValue, 1.5], values);
    }

    [Theory]
    [InlineData("elapsed.TotalMilliseconds = 0;", "TK3015", "elapsed.TotalMilliseconds")]
    [InlineData("ms = elapsed.totalMilliseconds;", "TK1007", "totalMilliseconds")]
    [InlineData("ms = clock.TotalMilliseconds;", "TK1007", "TotalMilliseconds")]
    [InlineData("clock.Hour = 1;", "TK3015", "clock.Hour")]
    [InlineData("clock.DayOfWeek = 1;", "TK3015", "clock.DayOfWeek")]
    [InlineData("ms = elapsed.Hour;", "TK1007", "Hour")]
    public void Time_properties_are_read_only_case_sensitive_and_type_specific(string body, string code, string marker)
    {
        Expect(Prog(body, "int ms; time elapsed; dt clock;"), code, marker);
    }

    [Fact]
    public void Bitwise_constants_are_folded()
    {
        var c = Ok(Prog("""
            a = ~0x0F & 0xFF; b = 0xF0 | 0x0F; x = 0xFF ^ 0x0F; s = 1 << 31; r = 0x80000000 >> 31; w = 0xFFFF & ~0x00FF;
            v = (word)0x1234 << 8; y = ~(byte)0x0F; m = (word)0x1234 & ~0x00FF; n = (dword)0 | -1; e = 0xAB == 171; z = true ^ true;
            """,
            "int a; int b; int x; uint s; uint r; word w; word v; byte y; word m; dword n; bool e; bool z;"));
        var values = c.Program!.Methods.Single(m => m.Name == "Takt").Body!.Statements
            .OfType<BoundExpressionStatement>().Select(s => ((BoundAssignment)s.Expression).Value.ConstantValue).ToList();
        Assert.Equal([240L, 255L, 240L, 2147483648L, 1L, 65280L, 0x3400L, 240L, 0x1200L, 4294967295L, true, false], values);
    }

    [Fact]
    public void Iec_date_and_time_types_map_to_takt_types()
    {
        Assert.Equal(BuiltinTypeSymbol.Date, BuiltinTypeSymbol.FromIec("DATE"));
        Assert.Equal(BuiltinTypeSymbol.TimeOfDay, BuiltinTypeSymbol.FromIec("time_of_day"));
        Assert.Equal(BuiltinTypeSymbol.TimeOfDay, BuiltinTypeSymbol.FromIec("TOD"));
        Assert.Equal(BuiltinTypeSymbol.DateAndTime, BuiltinTypeSymbol.FromIec("DATE_AND_TIME"));
        Assert.Equal(BuiltinTypeSymbol.DateAndTime, BuiltinTypeSymbol.FromIec("DT"));
    }

    [Fact]
    public void House_example_is_valid_with_StdLib_and_io_catalog()
    {
        var c = Ok(System.IO.File.ReadAllText(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.takt")));
        Assert.Equal("House", c.Program!.Name);
        var light = c.Types.Single(t => t.Name == "Light");
        Assert.Equal("Home.ISwitchable", Assert.Single(light.Interfaces).FullName);
    }

    [Fact]
    public void House_project_file_checks_clean()
    {
        var project = TaktProject.Load(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.taktproj"));
        var (compilation, diagnostics) = ProjectLoader.Check(project);
        Assert.True(diagnostics.Count == 0, string.Join("\n", diagnostics));
        Assert.NotNull(compilation);
        Assert.Equal(TargetPlatform.F2, compilation!.Options.Target);
    }

    [Fact]
    public void House_without_catalog_reports_missing_library_and_io()
    {
        var c = Compile(System.IO.File.ReadAllText(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.takt")), IecCatalog.Empty);
        Assert.Equal(["TK1005", "TK1002", "TK1002"], c.Diagnostics.Select(d => d.Code));
    }

    [Fact]
    public void Toggle_verification_program_is_valid() =>
        Ok(System.IO.File.ReadAllText(RepoPath("tests", "verify", "Toggle.takt")));

    [Fact]
    public void Valid_case_sensitivity_scenario() =>
        Ok(System.IO.File.ReadAllText(RepoPath("tests", "case-sensitivity", "valid-identifiers.takt")));

    [Fact]
    public void Interface_groups_shared_instances_and_explicit_calls()
    {
        Ok("""
            interface ISwitchable { bool IsOn(); void Off(); }
            type Light : ISwitchable
            {
                in bool button; out bool relay; bool state; bool previous;
                bool IsOn() { return state; }
                void Off() { state = false; }
                void Takt() { if (button && !previous) state = !state; previous = button; relay = state; }
            }
            type Group
            {
                ref ISwitchable[] lights;
                bool AnyOn() { foreach (ref ISwitchable l in lights) if (l.IsOn()) return true; return false; }
                void Off() { foreach (ref ISwitchable l in lights) l.Off(); }
            }
            program P
            {
                global_b b1; bool b2; bool r1; bool r2; bool allOff;
                Light a = { button = b1, relay = r1 };
                Light b = { button = b2, relay = r2 };
                Group ground = { lights = [&a, &b] };
                Group everything = { lights = [&a, &b, &a] };   // one instance in several groups
                void Takt() { a.Takt(); b.Takt(); if (allOff) everything.Off(); }
            }
            """.Replace("global_b b1;", "bool b1;"));
    }

    [Fact]
    public void Ports_can_be_chained_through_composite_types()
    {
        Ok("""
            type Light { in bool button; out bool relay; void Takt() { relay = button; } }
            type Room
            {
                in bool button; out bool lamp;
                Light light = { button = button, relay = lamp };
                void Takt() { light.Takt(); }
            }
            program P
            {
                Room office = { button = IO.Pracovna.TlacitkoHlavni, lamp = IO.Pracovna.ReleSvetlo };
                void Takt() { office.Takt(); }
            }
            """);
    }

    [Fact]
    public void Binding_to_member_of_earlier_sibling_is_allowed()
    {
        Ok("""
            type Src { out bool o; void Takt() { } }
            type Dst { in bool i; void Takt() { } }
            program P { bool x; Src s = { o = x }; Dst d = { i = s.o }; void Takt() { s.Takt(); d.Takt(); } }
            """);
    }

    [Fact]
    public void Iec_function_blocks_functions_and_globals()
    {
        Ok("""
            using StdLib;
            extern bool ExistingAlarmState;
            program P
            {
                TON t1;
                StdLib.TON t2;
                ton t3;                 // IEC names are case-insensitive
                bool q; time et; time sum; bool bad;
                void Takt()
                {
                    t1(IN: q, PT: 500ms);
                    t2(In: true, pt: 2s);   // "in" (lowercase) is a Takt keyword; IEC names are case-insensitive, so In/IN work
                    q = t1.Q && t2.q;
                    et = t1.ET;
                    sum = ADD_TIME(et, 10min);
                    sum = add_time(IN1: et, IN2: 1h);
                    bad = IS_INVALID_REAL(1.5);
                    ExistingAlarmState = q;
                    existingalarmstate = !q;        // unqualified IEC global, case-insensitive
                    q = IO.Pracovna.TlacitkoHlavni; // I/O symbol (read)
                    IO.pracovna.releSvetlo = q;     // I/O path is case-insensitive too
                }
            }
            """);
    }

    [Fact]
    public void Numeric_conversions_and_constants()
    {
        Ok(Prog("""
            s = 5; i = s; f = s; f = b; u = us; i = us; b = 255; s = -32768; i = -2147483648;
            i = i * 2 + s / 3 - b % 4; f = f * 1.5 - 2.0; u = u + 1; s = s + 1;
            t = 5s + 10min - 2h; t = t * 3; t = 2 * t; t = t / 4; ok = t > 1ms;
            ok = i == 3 || (f < 1.0 && !ok); ok = s != b;
            """, "byte b; short s; ushort us; int i; uint u; float f; time t; bool ok;"));
    }

    [Fact]
    public void Control_flow_and_returns()
    {
        Ok(Prog("""
            for (int k = 0; k < 8; k = k + 1) { if (xs[k] < 0) continue; n = n + xs[k]; }
            while (n > 100) { n = n - 1; if (n == 50) break; }
            foreach (int v in xs) n = n + v;
            n = Max(n, 3) + Abs(-n);
            Swap(ref n, ref m);
            """,
            """
            int n; int m; int[8] xs;
            int Abs(int v) { if (v < 0) return -v; else return v; }
            int Forever() { while (true) { } }
            int Loop() { for (;;) { return 1; } }
            void Swap(ref int a, ref int b) { int t = a; a = b; b = t; }
            """,
            "int Max(int a, int b) { if (a > b) return a; return b; }"));
    }

    [Fact]
    public void Named_arguments_for_methods()
    {
        Ok(Prog("x = Clamp(v: x, hi: 10, lo: 0);", "int x; int Clamp(int v, int lo, int hi) { if (v < lo) return lo; if (v > hi) return hi; return v; }"));
    }

    [Fact]
    public void Public_attributes_globals_retain_and_iec_export()
    {
        Ok("""
            global bool emergencyStop;
            [Public] global retain int restartCount = 3;
            [IecExport]
            type LightFB { in bool button; out bool relay; bool state; void Takt() { relay = button; } }
            program House
            {
                [Public] bool alarmActive;
                [PublicApi] float requestedTemperature = 21.5;
                [HaLight(Name = "Pracovna", Id = "office-main")]
                LightFB office = { button = emergencyStop, relay = alarmActive };
                void Takt() { office.Takt(); restartCount = restartCount + 1; }
            }
            """);
    }

    [Fact]
    public void Ref_locals_alias_variables()
    {
        Ok(Prog("ref int alias = &counter; alias = alias + 1; ref int other = counter; other = 0;", "int counter;"));
    }

    [Fact]
    public void Iec_call_near_the_depth_limit_warns()
    {
        // P.Takt (1) -> M1..M15 (16) -> TON (17): within the F2 limit, but TON's internal nesting is unknown.
        var methods = string.Concat(Enumerable.Range(1, 15).Select(i =>
            i == 15 ? "void M15() { t(IN: true, PT: 1s); } " : $"void M{i}() {{ M{i + 1}(); }} "));
        var c = Compile(Prog("M1();", "TON t; " + methods));
        var d = Assert.Single(c.Diagnostics);
        Assert.Equal(("TK4017", Takt.Syntax.Diagnostics.DiagnosticSeverity.Warning), (d.Code, d.Severity));
        Assert.False(c.HasErrors);
    }

    [Fact]
    public void Call_depth_within_limit_is_accepted_and_beyond_is_rejected()
    {
        string Chain(int n)
        {
            var functions = string.Concat(Enumerable.Range(1, n).Select(i =>
                i == n ? $"void F{i}() {{ }} " : $"void F{i}() {{ F{i + 1}(); }} "));
            return functions + Prog("F1();");
        }

        // P0 -> P.Takt (1) -> F1 (2) ... -> F16 (17): exactly the F2 limit.
        Ok(Chain(16));
        var c = Compile(Chain(17));
        var d = Assert.Single(c.Diagnostics);
        Assert.Equal("TK4010", d.Code);
        Assert.Contains("call depth 18 exceeds the limit 17 of target F2", d.Message);

        var k = Compile(Chain(16), options: new CompilationOptions(TargetPlatform.K));
        Assert.Equal("TK4010", Assert.Single(k.Diagnostics).Code);

        // L: 24 levels run in the simulator (X12), 25 overflow.
        Assert.Empty(Compile(Chain(23), options: new CompilationOptions(TargetPlatform.L)).Diagnostics);
        var l = Assert.Single(Compile(Chain(24), options: new CompilationOptions(TargetPlatform.L)).Diagnostics);
        Assert.Equal("TK4010", l.Code);
        Assert.Contains("call depth 25 exceeds the limit 24 of target L", l.Message);
    }

    [Fact]
    public void Recursion_through_interface_dispatch_is_detected()
    {
        var c = Compile("""
            interface IStep { void Step(); }
            type A : IStep { ref IStep next; void Step() { next.Step(); } }
            program P { A a = { next = a }; void Takt() { a.Step(); } }
            """);
        var d = Assert.Single(c.Diagnostics);
        Assert.Equal("TK4009", d.Code);
        Assert.Contains("A.Step -> A.Step", d.Message);
    }

    // --- bound tree --------------------------------------------------------------------------

    [Fact]
    public void Bound_tree_of_Toggle()
    {
        var c = Ok(System.IO.File.ReadAllText(RepoPath("tests", "verify", "Toggle.takt")));
        var main = c.Program!;
        var toggleField = main.Fields.Single(f => f.Name == "toggle");

        // Instance initializer binds both references to globals.
        var init = Assert.IsType<BoundObjectInitializer>(toggleField.Initializer);
        Assert.Equal(["input", "output"], init.Members.Select(m => m.Member.Name));
        var input = Assert.IsType<BoundReferenceInitializer>(init.Members[0].Value);
        var target = Assert.IsType<BoundVariableAccess>(input.Target);
        Assert.Equal("button", Assert.IsType<GlobalSymbol>(target.Variable).Name);

        // Main.Takt: cycles = cycles + 1; toggle.Takt(); presses = toggle.count;
        var takt = main.Methods.Single(m => m.Name == "Takt");
        var stmts = takt.Body!.Statements;
        Assert.Equal(3, stmts.Length);
        var call = Assert.IsType<BoundCall>(Assert.IsType<BoundExpressionStatement>(stmts[1]).Expression);
        Assert.Equal("Toggle.Takt", call.Callee.ToString());
        Assert.False(call.IsInterfaceCall);
        Assert.Equal("toggle", Assert.IsType<BoundVariableAccess>(call.Receiver).Variable.Name);

        // Call graph: Main.Takt -> Toggle.Takt
        Assert.Contains(c.CallGraph.Callees(takt), e => e.Callee == call.Callee);
    }

    [Fact]
    public void Implicit_conversions_are_explicit_in_bound_tree()
    {
        var c = Ok(Prog("i = s + i;", "short s; int i;"));
        var stmt = (BoundExpressionStatement)c.Program!.Methods.Single().Body!.Statements[0];
        var add = Assert.IsType<BoundBinary>(Assert.IsType<BoundAssignment>(stmt.Expression).Value);
        Assert.Equal(BuiltinTypeSymbol.Int, add.Type);
        var conv = Assert.IsType<BoundConversion>(add.Left);
        Assert.Equal(BuiltinTypeSymbol.Short, conv.Operand.Type);
    }

    [Fact]
    public void Constants_are_folded()
    {
        var c = Ok(Prog("", "int x = 2 * (3 + 4) - 1; time t = 2 * 5s + 500ms; bool b = 1 < 2 && !false;"));
        var values = c.Program!.Fields.Select(f => ((BoundValueInitializer)f.Initializer!).Value.ConstantValue).ToList();
        Assert.Equal([13L, 10_500L, true], values);
    }

    [Fact]
    public void Static_assertions_bind_without_adding_runtime_calls()
    {
        var c = Ok("""
            static assert(2h30m == 150min);
            namespace N { static assert(E.A < E.B); enum E { A, B } }
            program P {
                static assert(true);
                bool Check() {
                    static assert(true ? true : Check());
                    return true;
                }
                void Takt() { }
            }
            """);
        var check = c.Program!.Methods.Single(m => m.Name == "Check");
        Assert.Empty(c.CallGraph.Callees(check));
    }

    [Fact]
    public void Static_if_binds_only_the_selected_branch()
    {
        var c = Ok("""
            program P {
                int[2] values;
                int Pick() {
                    static if (countof(values) == 2) return 77;
                    else return Missing();
                }
                void Takt() { }
            }
            """);
        var pick = c.Program!.Methods.Single(m => m.Name == "Pick");
        Assert.IsType<BoundReturn>(Assert.Single(pick.Body!.Statements));
        Assert.Empty(c.CallGraph.Callees(pick));
    }

    [Fact]
    public void Constants_and_symbol_queries_share_compile_time_values()
    {
        var c = Ok("""
            const time Timeout = Timing.Base + 30min;
            namespace Timing { const time Base = 2h; }
            type Light { const int Limit = 7; }
            program P {
                int[-1..0, 2..4] matrix;
                static assert(countof(matrix) == 6);
                static assert(Timeout == 2h30m);
                string title = nameof(Light.Limit);
                int level = Light.Limit;
                void Takt() { }
            }
            """);
        var values = c.Program!.Fields.Skip(1)
            .Select(f => Assert.IsType<BoundValueInitializer>(f.Initializer).Value.ConstantValue);
        Assert.Equal(new object[] { "Limit", 7L }, values);
        Assert.Empty(c.Globals);
    }

    [Fact]
    public void Interface_call_is_marked_and_edges_go_to_all_implementations()
    {
        var c = Ok("""
            interface I { void Off(); }
            type A : I { void Off() { } }
            type B : I { void Off() { } }
            type G { ref I[] items; void Off() { foreach (ref I x in items) x.Off(); } }
            program P { A a; B b; G g = { items = [&a, &b] }; void Takt() { g.Off(); } }
            """);
        var gOff = c.Types.Single(t => t.Name == "G").Methods.Single();
        var callees = c.CallGraph.Callees(gOff).Select(e => e.Callee.ToString()).OrderBy(s => s, StringComparer.Ordinal);
        Assert.Equal(["A.Off", "B.Off", "I.Off"], callees);
    }

    // --- IEC import --------------------------------------------------------------------------

    [Fact]
    public void Mlb_reader_parses_function_blocks_and_functions()
    {
        var catalog = MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb"));
        Assert.Equal(["StdLib"], catalog.Libraries);
        var ton = catalog.Pous.Single(p => p.Name == "TON");
        Assert.Equal(IecPouKind.FunctionBlock, ton.Kind);
        Assert.Equal(["IN:bool:Input", "PT:time:Input", "Q:bool:Output", "ET:time:Output"],
            ton.Parameters.Select(p => $"{p.Name}:{p.Type}:{p.Direction}"));
        Assert.Equal(["R_TRIG", "time"], ton.InternalTypes);
        Assert.False(ton.HasInstanceInit);

        Assert.True(catalog.Pous.Single(p => p.Name == "F_TRIG").HasInstanceInit);   // M : bool := TRUE
        var ctu = catalog.Pous.Single(p => p.Name == "CTU");
        Assert.True(ctu.Parameters.Single(p => p.Name == "CU").IsEdge);              // CU : bool R_EDGE

        var add = catalog.Pous.Single(p => p.Name == "ADD_TIME");
        Assert.Equal(IecPouKind.Function, add.Kind);
        Assert.Equal("time", add.ReturnType);
        Assert.Equal(["IN1", "IN2"], add.Parameters.Select(p => p.Name));
    }

    private static string? InstalledStdLib() => ProjectLoader.DefaultLibraryDirectories()
        .SelectMany(dir => Directory.EnumerateFiles(dir, "StdLib_V*.mlb").OrderDescending(StringComparer.Ordinal))
        .FirstOrDefault();

    private sealed class InstalledStdLibFactAttribute : FactAttribute
    {
        public InstalledStdLibFactAttribute()
        {
            if (InstalledStdLib() is null) Skip = "A local Mosaic StdLib is required.";
        }
    }

    [InstalledStdLibFact]
    public void Mlb_reader_reads_installed_StdLib_when_available()
    {
        var lib = InstalledStdLib();
        Assert.NotNull(lib);
        var catalog = MlbReader.ReadFile(lib);
        Assert.Contains(catalog.Pous, p => p.Name == "TON" && p.Kind == IecPouKind.FunctionBlock);
        Assert.Contains(catalog.Pous, p => p.Name == "CTUD");
    }

    [Fact]
    public void Ambiguous_iec_symbols_are_rejected()
    {
        var catalog = IecCatalog.Merge([Catalog, SymbolCatalogFile.Parse("""{ "globals": [ { "name": "Alarm", "type": "BOOL" }, { "name": "ALARM", "type": "BOOL" } ] }""")]);
        var source = Prog("x = alarm;", "bool x;");
        var d = Expect(source, "TK1004", "alarm", catalog: catalog);
        Assert.Contains("'Alarm'", d.Message);
        Assert.Contains("'ALARM'", d.Message);
    }

    [Fact]
    public void Takt_symbols_take_precedence_over_iec_symbols()
    {
        // A Takt global named like an IEC FB: exact Takt match wins, no ambiguity.
        Ok("global int Ton;" + Prog("Ton = 1;"));
    }

    // --- case sensitivity, spec § 2.1 "Povinné testy" ------------------------------------------

    [Fact]
    public void Mandatory_case_tests()
    {
        // 1. state and State are separate; duplicate state is an error.
        Ok(Prog("state = State;", "bool state; bool State;"));
        Expect(Prog("", "bool state; bool state;"), "TK1001", "state", 2);

        // 2. Type is not type (syntax, see ParserTests); BOOL is not bool.
        Expect(Prog("", "BOOL b;"), "TK1003", "BOOL");

        // 3. EXISTINGALARMSTATE can be written as ExistingAlarmState.
        Ok("extern bool ExistingAlarmState;" + Prog("ExistingAlarmState = true;"));

        // 4. IecExport Motor/motor and Public Temperature/temperature collide (see SemanticErrorTests).
        var iec = Compile(System.IO.File.ReadAllText(RepoPath("tests", "case-sensitivity", "invalid-iec-export.takt")));
        Assert.Contains(iec.Diagnostics, d => d.Code == "TK5005");
        var pub = Compile(System.IO.File.ReadAllText(RepoPath("tests", "case-sensitivity", "invalid-public-export.takt")));
        Assert.Equal("TK5006", Assert.Single(pub.Diagnostics).Code);
        var entry = Compile(System.IO.File.ReadAllText(RepoPath("tests", "case-sensitivity", "invalid-entrypoint.takt")));
        Assert.Equal("TK4012", Assert.Single(entry.Diagnostics).Code);
    }

    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void Iec_lookup_is_independent_of_culture(string culture)
    {
        // "i"/"I" fold differently in Turkish culture; IEC lookup must use ASCII folding.
        var catalog = IecCatalog.Merge([Catalog, SymbolCatalogFile.Parse("""{ "globals": [ { "name": "INPUT_INDEX", "type": "DINT" } ] }""")]);
        var diagnostics = WithCulture(culture, () =>
            Compile(Prog("x = input_index + Input_Index;", "int x;"), catalog).Diagnostics);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Diagnostics_are_sorted_and_deterministic()
    {
        var source = Prog("x = 1; y = 2;", "", "type A { } type A { }");
        var first = string.Join("\n", Compile(source).Diagnostics);
        var second = string.Join("\n", Compile(source).Diagnostics);
        Assert.Equal(first, second);
        var offsets = Compile(source).Diagnostics.Select(d => d.Span.StartOffset).ToList();
        Assert.Equal(offsets.OrderBy(o => o), offsets);
    }

    [Fact]
    public void Syntax_errors_stop_before_semantic_analysis()
    {
        var (compilation, diagnostics) = Compilation.FromSources([new SourceText("x.takt", "program P { void Takt() { x = ; } }")]);
        Assert.Null(compilation);
        Assert.All(diagnostics, d => Assert.StartsWith("TK0", d.Code));
    }
}
