using System.Diagnostics;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Syntax.Text;
using Takt.Tests.Semantics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.CodeGen;

/// <summary>4. IR tests and 5. xPRO code-generation tests.</summary>
public class CodeGenTests : SemanticTestBase
{
    private static Compilation FromProject(params string[] path)
    {
        var project = TaktProject.Load(RepoPath(path));
        if (project.IoConfig is not null)
        {
            var imported = ProjectLoader.Check(project);
            Assert.NotNull(imported.Compilation);
            Assert.False(imported.Compilation.HasErrors, string.Join("\n", imported.Diagnostics));
            return imported.Compilation;
        }

        var (sources, _, _) = ProjectLoader.Load(project);
        // STRUCT types and globals of the project's ST sources (D-049) next to the library fixture.
        var iec = project.IecSources.Select(s => System.IO.File.ReadAllText(System.IO.Path.Combine(project.Directory, s), MlbReader.FileEncoding)).ToList();
        var catalog = iec.Count == 0 ? Catalog : Takt.Compiler.Iec.IecCatalog.Merge([Catalog, Takt.Compiler.Iec.StDeclarations.Catalog(iec)]);
        var (compilation, diagnostics) = Compilation.FromSources(sources, catalog, new CompilationOptions(project.Target) { Export = project.Export });
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics));
        return compilation!;
    }

    private static XProBackend.Result Build(Compilation c, string name = "Test")
    {
        var result = XProBackend.Build(c, name, new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private static string Mos(string source) => Build(Ok(source)).Text!;

    [Theory]
    [InlineData("global time input; alias duration = input;")]
    [InlineData("global time[2] inputs; alias duration = inputs[1];")]
    public void Time_alias_preserves_operand_order_when_scaling(string declarations)
    {
        var module = Build(Ok(declarations + """
             global time a, b;
             program P { void Takt() { a = duration / 2; b = 3 * duration; } }
             """)).Module!;
        var operations = module.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>()
            .Select(s => s.Value).OfType<IrBinary>();
        var division = Assert.Single(operations, op => op.Op == IrBinaryOp.Div);
        Assert.IsType<IrLoad>(division.Left);
        Assert.IsType<IrConst>(division.Right);
        var product = Assert.Single(operations, op => op.Op == IrBinaryOp.Mul);
        Assert.IsType<IrConst>(product.Left);
        Assert.IsType<IrLoad>(product.Right);
    }

    private static void Golden(string actual, string file)
    {
        var path = RepoPath("tests", "Takt.Tests", "Golden", file);
        actual = actual.ReplaceLineEndings("\n");
        if (Environment.GetEnvironmentVariable("TAKT_UPDATE_GOLDEN") == "1")
        {
            System.IO.File.WriteAllText(path, actual);
        }

        Assert.True(System.IO.File.Exists(path), $"Golden file missing: {path} (run with TAKT_UPDATE_GOLDEN=1)");
        Assert.Equal(System.IO.File.ReadAllText(path).ReplaceLineEndings("\n"), actual);
    }

    // --- golden files (outputs verified in the Foxtrot 2 simulator) -------------

    public static TheoryData<string> GoldenProjects => new()
    {
        "Toggle", "Features", "Groups", "Types", "Export",
        "Public", "PublicStructs", "ShortCircuit", "LocalArrays", "ConstArrays",
        "CalendarParts", "CycleTime", "InstanceArrays", "Conversions", "DateTime",
        "Bits", "Structs", "Strings", "StringArrays", "PublicStrings",
        "Doubles", "Arrays", "StBlocks", "StInOut", "StMath",
    };

    [Theory]
    [MemberData(nameof(GoldenProjects))]
    public void Ir_matches_golden(string name)
    {
        var c = FromProject("tests", "verify", $"{name}.taktproj");
        var (module, diagnostics) = IrLowering.Lower(c, name);
        Assert.True(module is not null, string.Join("\n", diagnostics));
        Golden(IrPrinter.Print(module!), $"{name}.ir.txt");
    }

    [Theory]
    [MemberData(nameof(GoldenProjects))]
    public void Xpro_matches_golden(string name)
    {
        var result = Build(FromProject("tests", "verify", $"{name}.taktproj"), name);
        Golden(result.Text!, $"{name}.mos.txt");
    }

    [Fact]
    public void Stateful_sites_are_initialized_per_instance_and_respect_short_circuit()
    {
        var result = Build(Ok("""
            type Detector {
                bool gate;
                bool signal;
                bool rose;
                bool fell;
                int starts;
                bool Sample() { return signal; }
                void Check() {
                    once { starts = starts + 1; }
                    rose = gate && rising(Sample());
                    fell = falling(signal);
                }
            }
            program Main {
                Detector[2] detectors;
                void Takt() { detectors[0].Check(); detectors[1].Check(); }
            }
            """));
        var module = result.Module!;
        var type = module.Structs.Single(s => s.Name == "Detector");
        // once (1), rising (1 bit, D-066), falling (2)
        Assert.Equal(4, type.Fields.Count(f => f.Name.StartsWith("<state", StringComparison.Ordinal)));
        var init = module.Functions.Single(f => f.Name == "Detector.<init>");
        Assert.DoesNotContain(init.Body.OfType<IrAssign>(), a => a.Value is IrConst { Value: false });   // the memory is zero (D-110)
        Assert.Equal(1, init.Body.OfType<IrAssign>().Count(a => a.Value is IrConst { Value: true }));
        var rootInit = module.Functions.Single(f => f.Name == "Main.<init>");
        Assert.Equal(2, rootInit.Body.OfType<IrEval>().Count(e => e.Expression is IrCall { Function: "Detector.<init>" }));

        var check = module.Functions.Single(f => f.Name == "Detector.Check");
        var code = check.Body.Where(st => st is not IrSourceLine).ToArray();
        var guards = code.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(2, guards.Length);
        var call = Assert.Single(code.OfType<IrAssign>(), a => a.Value is IrEdge { Operand: IrCall { Function: "Detector.Sample" } });
        var setOnce = Assert.Single(code.OfType<IrAssign>(), a => a.Target is IrFieldPlace { Field: "<state0>" });
        Assert.True(Array.IndexOf(code, guards[0]) < Array.IndexOf(code, setOnce));
        Assert.True(Array.IndexOf(code, setOnce) < Array.IndexOf(code, guards[1]));
        Assert.True(Array.IndexOf(code, guards[1]) < Array.IndexOf(code, call));
        Assert.True(Array.IndexOf(code, call) <
            Array.FindIndex(code, st => st is IrLabel label && label.Id == guards[1].Target));
    }

    [Fact]
    public void Sample_history_uses_exact_types_and_captures_strings_before_overwriting()
    {
        var result = Build(Ok(Prog("""
            oldText = prev(text);
            moved = changed(value);
            """, "string[16] text; string[16] oldText; dt value; bool moved;")));
        var module = result.Module!;
        var state = module.Structs.Single(s => s.Name == "P").Fields;
        Assert.Equal(new IrStringType(16), state.Single(f => f.Name == "<state1>").Type);
        var wide = Assert.IsType<IrScalarType>(state.Single(f => f.Name == "<state3>").Type);
        Assert.True(wide.IsWide);
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;
        var capture = Assert.Single(body.OfType<IrAssign>(),
            a => a.Target is IrLocalPlace && a.Value is IrLoad { Place: IrFieldPlace { Field: "<state1>" } });
        var update = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrFieldPlace { Field: "<state1>" });
        Assert.True(body.IndexOf(capture) < body.IndexOf(update));
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value is IrBinary { Op: IrBinaryOp.Ne, Left.Type: IrScalarType { IsWide: true } });
    }

    [Fact]
    public void Conditional_calls_use_active_directives_at_each_call_site_in_each_file()
    {
        var main = new SourceText("main.takt", """
            namespace App {
                program P {
                    void Takt() {
                        Trace(1);
                        #undef DEBUG
                        Trace(2);
                        #if false
                        #define DEBUG
                        #endif
                        Trace(3);
                        #define debug
                        Trace(4);
                        #define DEBUG
                        Trace(5);
                    }
                }
            }
            """);
        var trace = new SourceText("trace.takt", """
            #undef DEBUG
            [Conditional(DEBUG)] void Trace(int value) {}
            void Quiet() { Trace(8); }
            #define DEBUG
            void Loud() { Trace(9); }
            """);
        var (compilation, diagnostics) = Compilation.FromSources([main, trace], Catalog, new CompilationOptions { Defines = ["DEBUG"] });
        Assert.Empty(diagnostics);
        Assert.NotNull(compilation);
        var module = Build(compilation).Module!;

        Assert.Equal([1L, 5L], TracedValues("App.P.Takt"));
        Assert.Empty(TracedValues("Quiet"));
        Assert.Equal([9L], TracedValues("Loud"));

        IEnumerable<long> TracedValues(string function) =>
            module.Functions.Single(f => f.Name == function).Body.OfType<IrEval>()
                .Select(s => Assert.IsType<IrCall>(s.Expression))
                .Where(c => c.Function == "Trace")
                .Select(c => (long)Assert.IsType<IrConst>(Assert.Single(c.Arguments)).Value);
    }

    [Fact]
    public void Conditional_calls_omit_argument_edges_when_disabled()
    {
        var result = Build(Ok(Prog("Read();", """
            [Conditional(DEBUG)] void Trace(int value) {}
            int Read() { Trace(Read()); return 3; }
            """)));
        var read = result.Module!.Functions.Single(f => f.Name == "P.Read");
        Assert.DoesNotContain(read.Body, statement => statement is IrAssign or IrEval);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Conditional_calls_follow_build_symbols_and_omit_implicit_argument_state(bool enabled)
    {
        var source = Prog("""
            Trace(Read());
            LocalTrace(rising(signal));
            PlatformTrace();
            OtherPlatformTrace();
            """, """
            bool signal;
            int Read() { return 3; }
            [Conditional(DEBUG)] void LocalTrace(bool value) {}
            """, """
            [Conditional(DEBUG)] void Trace(int value) {}
            [Conditional(FOXTROT_2)] void PlatformTrace() {}
            [Conditional(FOXTROT_K)] void OtherPlatformTrace() {}
            """);
        var compilation = Compile(source, options: new CompilationOptions { Defines = enabled ? ["DEBUG"] : [] });
        Assert.Empty(compilation.Diagnostics);
        var module = Build(compilation).Module!;
        var entry = module.Functions.Single(f => f.Name == "P.Takt");
        var calls = entry.Body.OfType<IrEval>().Select(s => Assert.IsType<IrCall>(s.Expression).Function);
        Assert.Equal(enabled ? ["Trace", "P.LocalTrace", "PlatformTrace"] : new[] { "PlatformTrace" }, calls);
        Assert.Equal(enabled, entry.Body.OfType<IrAssign>().Any(a => a.Value is IrCall { Function: "P.Read" }));
        Assert.Equal(enabled ? 1 : 0, module.Structs.Single(s => s.Name == "P").Fields.Count(f => f.Name.StartsWith("<state", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("[Conditional(DEBUG)] void Trace(int value) {} program P { void Takt() { Trace(\"bad\"); } }", "TK2001", "\"bad\"")]
    [InlineData("[Conditional(DEBUG)] int Read() { return 1; } program P { void Takt() {} }", "TK5002", "Conditional(")]
    [InlineData("[Conditional(\"DEBUG\")] void Trace() {} program P { void Takt() {} }", "TK5007", "Conditional(")]
    [InlineData("program P { [Startup][Conditional(DEBUG)] void Setup() {} void Takt() {} }", "TK5002", "Conditional(")]
    public void Conditional_calls_validate_arguments_and_disallow_automatic_entry_points(string source, string code, string marker)
    {
        Expect(source, code, marker);
    }

    [Fact]
    public void Bulk_array_call_captures_receiver_and_arguments_once_in_source_order()
    {
        var result = Build(Ok(Prog("rooms[NextRoom()].lamps.Set(label: text, level: NextLevel());", """
            Room[2] rooms;
            string[8] text;
            int NextRoom() { return 0; }
            int NextLevel() { text = "changed"; return 7; }
            """, """
            type Lamp {
                int brightness;
                string[8] caption;
                void Set(int level, string[8] label) { brightness = level; caption = label; }
            }
            type Room { Lamp[2] lamps; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var assignments = body.OfType<IrAssign>().ToArray();
        var index = Assert.Single(assignments, a => a.Value is IrCall { Function: "P.NextRoom" });
        var receiver = Assert.Single(assignments, a => a.Value is IrAddressOf { Place.Type: IrArrayType });
        var label = Assert.Single(assignments, a => a.Target is IrLocalPlace { Type: IrStringType });
        var level = Assert.Single(assignments, a => a.Value is IrCall { Function: "P.NextLevel" });
        var check = Assert.Single(body.OfType<IrJumpIfFalse>());
        var statement = Assert.Single(body.OfType<IrEval>());
        var call = Assert.IsType<IrCall>(statement.Expression);
        Assert.Equal("Lamp.Set", call.Function);
        Assert.IsType<IrElementPlace>(call.Receiver);
        Assert.Equal(new IrLoad(level.Target), call.Arguments[0]);
        Assert.Equal(new IrLoad(label.Target), call.Arguments[1]);
        Assert.Equal([index, receiver, label, level, check, statement],
            body.Where(s => s == index || s == receiver || s == label || s == level || s == check || s == statement));
    }

    [Fact]
    public void Bulk_array_call_dispatches_over_references_and_interface_slices()
    {
        var compilation = Ok("""
            interface I { void Off(); }
            type A : I { int state; void Off() { state = 0; } }
            type B : I { int state; void Off() { state = 1; } }
            type Group {
                ref A[2] fixedRefs;
                ref I[] members;
                void Off() { fixedRefs.Off(); members.Off(); }
            }
            program P {
                A a;
                B b;
                Group group = { fixedRefs = [&a, &a], members = [&a, &b] };
                void Takt() { group.Off(); }
            }
            """);
        var result = Build(compilation);
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Off").Body;
        var calls = body.OfType<IrEval>().Select(s => s.Expression).ToArray();
        Assert.IsType<IrCall>(calls[0]);
        Assert.IsType<IrDerefPlace>(((IrCall)calls[0]).Receiver);
        Assert.Equal("I.Off", Assert.IsType<IrInterfaceCall>(calls[1]).Method);
        Assert.Contains("CAI", result.Text!);
        var group = compilation.Types.Single(t => t.Name == "Group").Methods.Single();
        Assert.Contains(compilation.CallGraph.Callees(group), edge => edge.Callee.ToString() == "B.Off");
    }

    [Theory]
    [InlineData("lamps.Read();", "lamps.Read", "requires a void method")]
    [InlineData("value = lamps.Off();", "lamps.Off", "can only be used as a statement")]
    [InlineData("lamps.Exchange(ref value);", "lamps.Exchange", "does not support ref or out parameters")]
    [InlineData("lamps.Get(out value);", "lamps.Get", "does not support ref or out parameters")]
    public void Bulk_array_call_rejects_value_results_and_writable_parameters(string body, string marker, string message)
    {
        var diagnostic = Expect(Prog(body, "Lamp[2] lamps; int value;", """
            type Lamp {
                int Read() { return 0; }
                void Off() {}
                void Exchange(ref int value) {}
                void Get(out int value) { value = 0; }
            }
            """), "TK2046", marker);
        Assert.Contains(message, diagnostic.Message);
    }

    [Theory]
    [InlineData("any")]
    [InlineData("all")]
    [InlineData("none")]
    [InlineData("count")]
    public void Boolean_aggregate_tests_each_element_and_stops_at_the_decisive_value(string operation)
    {
        var count = operation == "count";
        var any = operation == "any";
        var type = count ? "int" : "bool";
        var result = Build(Ok(Prog($"value = {operation}(lamps.IsOn());", $"Lamp[2] lamps; {type} value;",
            "type Lamp { bool on; bool IsOn() { return on; } }")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var guards = body.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(2, guards.Length);
        var predicate = operation == "all"
            ? Assert.IsType<IrUnary>(guards[1].Condition).Operand
            : guards[1].Condition;
        Assert.Equal("Lamp.IsOn", Assert.IsType<IrCall>(predicate).Function);
        if (operation == "all") Assert.Equal(IrUnaryOp.Not, ((IrUnary)guards[1].Condition).Op);

        var store = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrFieldPlace);
        var accumulator = Assert.IsType<IrLoad>(store.Value).Place;
        var writes = body.OfType<IrAssign>().Where(a => a.Target == accumulator).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal(count ? (object)0L : !any, Assert.IsType<IrConst>(writes[0].Value).Value);
        Assert.True(body.IndexOf(writes[0]) < body.IndexOf(guards[0]));

        if (count)
        {
            Assert.Equal(IrBinaryOp.Add, Assert.IsType<IrBinary>(writes[1].Value).Op);
            Assert.DoesNotContain(body.OfType<IrJump>(), jump => jump.Target == guards[0].Target);
        }
        else
        {
            Assert.Equal(any, Assert.IsType<IrConst>(writes[1].Value).Value);
            Assert.Equal(guards[0].Target, Assert.IsType<IrJump>(body[body.IndexOf(writes[1]) + 1]).Target);
        }
    }

    [Fact]
    public void Boolean_aggregate_preserves_short_circuit_and_samples_interface_group_once()
    {
        var compilation = Ok("""
            interface I { bool Matches(int expected); }
            type Lamp : I { int level; bool Matches(int expected) { return level == expected; } }
            type Group {
                ref I[] members;
                bool enabled;
                bool edge;
                int Read() { return 7; }
                void Takt() { edge = enabled && rising(any(members.Matches(expected: Read()))); }
            }
            program P {
                Lamp lamp;
                Group group = { members = [&lamp] };
                void Takt() { group.Takt(); }
            }
            """);
        var result = Build(compilation);
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Takt").Body;
        var input = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "Group.Read" });
        var guards = body.OfType<IrJumpIfFalse>().ToArray();
        var predicate = Assert.Single(guards, a => a.Condition is IrInterfaceCall);
        var call = Assert.IsType<IrInterfaceCall>(predicate.Condition);
        Assert.Equal("I.Matches", call.Method);
        Assert.Equal(new IrLoad(input.Target), Assert.Single(call.Arguments));
        Assert.True(body.IndexOf(guards[0]) < body.IndexOf(input));
        Assert.True(body.IndexOf(input) < body.IndexOf(guards[1]));
        Assert.Contains("CAI", result.Text!);
        var group = compilation.Types.Single(t => t.Name == "Group").Methods.Single(m => m.Name == "Takt");
        Assert.Contains(compilation.CallGraph.Callees(group), edge => edge.Callee.ToString() == "Lamp.Matches");
    }

    [Theory]
    [InlineData("value = any(lamps.Read());", "lamps.Read")]
    [InlineData("value = all(lamps.Exchange(ref input));", "lamps.Exchange")]
    [InlineData("value = none(true);", "none(")]
    public void Boolean_aggregate_rejects_unsupported_projections(string body, string marker)
    {
        Expect(Prog(body, "Lamp[2] lamps; bool value; int input;", """
            type Lamp {
                int Read() { return 0; }
                bool Exchange(ref int candidate) { return candidate == 0; }
            }
            """), "TK2047", marker);
    }

    [Fact]
    public void Numeric_aggregate_sum_widens_narrow_values_in_an_interface_slice()
    {
        var result = Build(Ok("""
            interface IMeter { ushort Read(); }
            type Meter : IMeter { ushort sample; ushort Read() { return sample; } }
            type Group {
                ref IMeter[] meters;
                int Total() { return sum(meters.Read()); }
            }
            program P {
                Meter meter;
                Group group = { meters = [&meter] };
                int total;
                void Takt() { total = group.Total(); }
            }
            """));
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Total").Body;
        var assignments = body.OfType<IrAssign>().ToArray();
        var sample = Assert.Single(assignments, a => a.Value is IrInterfaceCall { Method: "IMeter.Read" });
        var addition = Assert.Single(assignments, a => a.Value is IrBinary
            { Op: IrBinaryOp.Add, Right: IrConvert { Type: var type } } && type == IrTypes.Int);
        var sum = Assert.IsType<IrBinary>(addition.Value);
        Assert.Equal(IrTypes.Int, sum.Type);
        Assert.Equal(new IrLoad(sample.Target), Assert.IsType<IrConvert>(sum.Right).Operand);
        Assert.Contains(assignments, a => a.Target == addition.Target && a.Value == new IrConst(IrTypes.Int, 0L));
        Assert.Contains("CAI", result.Text!);
    }

    [Theory]
    [InlineData("min", IrBinaryOp.Lt, "LTDF")]
    [InlineData("max", IrBinaryOp.Gt, "GTDF")]
    public void Numeric_aggregate_extrema_take_the_first_sample_before_comparing(
        string operation, IrBinaryOp comparison, string instruction)
    {
        var result = Build(Ok(Prog($"value = {operation}(meters.Read());", "Meter[2] meters; double value;",
            "type Meter { double sample; double Read() { return sample; } }")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var sample = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "Meter.Read" });
        var first = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrBinary { Op: IrBinaryOp.Ne });
        var compare = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrBinary b && b.Op == comparison
            && b.Left.Type == IrTypes.Double);
        var store = body.OfType<IrLabel>().Single(l => l.Id == first.Target);
        var copy = Assert.IsType<IrAssign>(body[body.IndexOf(store) + 1]);
        Assert.Equal(new IrLoad(sample.Target), copy.Value);
        Assert.True(body.IndexOf(sample) < body.IndexOf(first));
        Assert.True(body.IndexOf(first) < body.IndexOf(compare));
        Assert.True(body.IndexOf(compare) < body.IndexOf(store));
        Assert.Contains(instruction, result.Text!);
    }

    [Fact]
    public void Numeric_aggregate_average_widens_before_adding_and_divides_in_double()
    {
        var result = Build(Ok(Prog("value = avg(meters.Read(), empty: Fallback());",
            "Meter[2] meters; double value; double Fallback() { return 99; }",
            "type Meter { uint sample; uint Read() { return sample; } }")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.DoesNotContain(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Fallback" });
        var add = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary
            { Op: IrBinaryOp.Add, Right: IrConvert { Type: var type } } && type == IrTypes.Double);
        var division = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary { Op: IrBinaryOp.Div });
        var average = Assert.IsType<IrBinary>(division.Value);
        Assert.Equal(new IrLoad(add.Target), average.Left);
        Assert.Equal(new IrConst(IrTypes.Double, 2.0), average.Right);
        Assert.Contains("ULDF", result.Text!);
        Assert.Contains("DIDF", result.Text!);
    }

    [Theory]
    [InlineData("return min(meters.Read());", "meters.Read", "requires an 'empty:' fallback")]
    [InlineData("return max(meters.Read());", "meters.Read", "requires an 'empty:' fallback")]
    [InlineData("return avg(meters.Read());", "meters.Read", "requires an 'empty:' fallback")]
    [InlineData("return sum(meters.Ready());", "meters.Ready", "requires a numeric method")]
    public void Numeric_aggregate_validates_length_and_projection_type(string body, string marker, string message)
    {
        var diagnostic = Expect(Prog("", "", $$"""
            type Meter {
                int Read() { return 0; }
                bool Ready() { return true; }
            }
            type Group {
                ref Meter[] meters;
                double Assess() { {{body}} }
            }
            """), "TK2047", marker);
        Assert.Contains(message, diagnostic.Message);
    }

    [Theory]
    [InlineData("min", "int")]
    [InlineData("max", "int")]
    [InlineData("avg", "double")]
    public void Numeric_aggregate_evaluates_fallback_only_for_an_empty_slice(string operation, string resultType)
    {
        var result = Build(Ok($$"""
            interface IMeter { int Read(int offset); }
            type Meter : IMeter { int sample; int Read(int offset) { return sample + offset; } }
            type Group {
                ref IMeter[] meters;
                int Input() { return 1; }
                {{resultType}} Fallback() { return 99; }
                {{resultType}} Assess() { return {{operation}}(meters.Read(Input()), empty: Fallback()); }
            }
            program P {
                Meter meter;
                Group full = { meters = [&meter, &meter] };
                Group blank = { meters = [] };
                {{resultType}} first;
                {{resultType}} second;
                void Takt() { first = full.Assess(); second = blank.Assess(); }
            }
            """));
        var module = result.Module!;
        var init = module.Functions.Single(f => f.Name == "P.<init>").Body;
        var sizes = init.OfType<IrAssign>().Where(a => a.Target is IrFieldPlace { Field: "count" })
            .Select(a => Assert.IsType<IrConst>(a.Value).Value);
        Assert.Equal<object>([2L, 0L], sizes);

        var body = module.Functions.Single(f => f.Name == "Group.Assess").Body;
        var input = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "Group.Input" });
        var size = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad { Place: IrFieldPlace { Field: "count" } });
        var length = new IrLoad(size.Target);
        var empty = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrBinary
            { Op: IrBinaryOp.Ne, Right: IrConst { Value: 0L } } comparison && comparison.Left == length);
        var loop = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrBinary
            { Op: IrBinaryOp.Lt } comparison && comparison.Right == length);
        var read = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrInterfaceCall { Method: "IMeter.Read" });
        var fallbackLabel = body.OfType<IrLabel>().Single(l => l.Id == empty.Target);
        var fallback = Assert.IsType<IrAssign>(body[body.IndexOf(fallbackLabel) + 1]);
        Assert.Equal("Group.Fallback", Assert.IsType<IrCall>(fallback.Value).Function);
        Assert.True(body.IndexOf(input) < body.IndexOf(size));
        Assert.True(body.IndexOf(size) < body.IndexOf(empty));
        Assert.True(body.IndexOf(empty) < body.IndexOf(loop));
        Assert.True(body.IndexOf(loop) < body.IndexOf(read));
        Assert.True(body.IndexOf(read) < body.IndexOf(fallbackLabel));
        var skip = Assert.IsType<IrJump>(body[body.IndexOf(fallbackLabel) - 1]);
        Assert.True(body.IndexOf(fallback) < body.IndexOf(body.OfType<IrLabel>().Single(l => l.Id == skip.Target)));

        if (operation == "avg")
        {
            var division = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary { Op: IrBinaryOp.Div });
            var divisor = Assert.IsType<IrConvert>(Assert.IsType<IrBinary>(division.Value).Right);
            Assert.Equal(length, divisor.Operand);
            Assert.Equal(fallback.Target, division.Target);
            Assert.True(body.IndexOf(read) < body.IndexOf(division));
            Assert.True(body.IndexOf(division) < body.IndexOf(fallbackLabel));
        }
    }

    [Theory]
    [InlineData("sum(meters.Read(), empty: 0)", "TK2047", "sum(")]
    [InlineData("min(meters.Read(), fallback: 0)", "TK2047", "min(")]
    [InlineData("avg(meters.Read(), empty: false)", "TK2001", "false")]
    public void Numeric_aggregate_validates_the_fallback_argument(string expression, string code, string marker)
    {
        Expect(Prog($"value = {expression};", "Meter[2] meters; double value;",
            "type Meter { int Read() { return 0; } }"), code, marker);
    }

    [Fact]
    public void Array_aggregate_reads_a_struct_field_in_the_captured_array()
    {
        var result = Build(Ok(Prog("alarm = any(groups[Next()].samples.Alarm);", """
            Group[2] groups;
            bool alarm;
            int Next() { return 0; }
            """, """
            struct Sample { bool Alarm; }
            type Group { Sample[2] samples; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var index = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Next" });
        var capture = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrAddressOf { Place.Type: IrArrayType });
        var element = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrAddressOf
            { Place: IrElementPlace { Array: IrDerefPlace } });
        var predicate = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrLoad
            { Place: IrFieldPlace { Field: "Alarm", Base: IrDerefPlace { Pointer: IrLoad pointer } } }
            && pointer.Place == element.Target);
        Assert.True(body.IndexOf(index) < body.IndexOf(capture));
        Assert.True(body.IndexOf(capture) < body.IndexOf(element));
        Assert.True(body.IndexOf(element) < body.IndexOf(predicate));
    }

    [Fact]
    public void Array_aggregate_reads_each_referenced_field_once_for_an_extremum()
    {
        var result = Build(Ok("""
            type Meter { short Reading; }
            type Group {
                ref Meter[2] meters;
                short Minimum() { return min(meters.Reading); }
            }
            program P {
                Meter a;
                Meter b;
                Group group = { meters = [&a, &b] };
                short minimum;
                void Takt() { minimum = group.Minimum(); }
            }
            """));
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Minimum").Body;
        var sample = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad
            { Place: IrFieldPlace { Field: "Reading", Base: IrDerefPlace } });
        var compare = Assert.Single(body.OfType<IrJumpIfFalse>(), jump => jump.Condition is IrBinary
            { Op: IrBinaryOp.Lt, Left: IrConvert { Operand: IrLoad load } } && load.Place == sample.Target);
        var comparison = Assert.IsType<IrBinary>(compare.Condition);
        // R3-07: the extremum is kept in a 32-bit cell and read back as short
        var kept = Assert.IsType<IrLoad>(Assert.IsType<IrConvert>(comparison.Right).Operand).Place;
        Assert.Contains(body.OfType<IrAssign>(), a => a.Target == kept && a.Value == comparison.Left);
    }

    [Fact]
    public void Array_aggregate_reuses_builtin_property_on_the_element()
    {
        var result = Build(Ok(Prog("total = sum(delays.TotalMilliseconds);", "time[2] delays; int total;")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value is IrBinary { Op: IrBinaryOp.Add,
            Right: IrConvert { Operand: IrLoad { Place: IrElementPlace } } });
    }

    [Theory]
    [InlineData("enabled = any(rows.Reading);", "rows.Reading", "requires a bool member")]
    [InlineData("total = sum(rows.Alarm);", "rows.Alarm", "requires a numeric member")]
    [InlineData("enabled = any(rows.IsOn);", "rows.IsOn", "requires a readable member or a method call")]
    public void Array_aggregate_requires_a_readable_member_of_the_expected_type(string statement, string marker, string message)
    {
        var diagnostic = Expect(Prog(statement, "Sample[2] rows; bool enabled; int total;", """
            type Sample { int Reading; bool Alarm; bool IsOn() { return Alarm; } }
            """), "TK2047", marker);
        Assert.Contains(message, diagnostic.Message);
    }

    [Fact]
    public void Array_aggregate_reads_both_operands_from_the_same_bound_element()
    {
        var result = Build(Ok(Prog("total = sum(groups[0].meters.Voltage * groups[1 - 1].meters.Current);", """
            Group[2] groups;
            int total;
            """, """
            struct Meter { int Voltage; int Current; }
            type Group { Meter[3] meters; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var add = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary
            { Op: IrBinaryOp.Add, Right: IrBinary { Op: IrBinaryOp.Mul } });
        var product = Assert.IsType<IrBinary>(Assert.IsType<IrBinary>(add.Value).Right);
        var left = Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(product.Left).Place);
        var right = Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(product.Right).Place);
        Assert.Equal("Voltage", left.Field);
        Assert.Equal("Current", right.Field);
        Assert.Equal(left.Base, right.Base);
        var element = Assert.IsType<IrElementPlace>(left.Base);
        Assert.IsType<IrLoad>(element.Index);
    }

    [Theory]
    [InlineData("Group[3]", "i", "i")]
    [InlineData("Group[3, 2]", "i + 1, j", "i + 1, j")]
    [InlineData("Group[3]", "useFirst ? i : j", "useFirst ? i : j")]
    public void Array_aggregate_captures_a_shared_dynamic_source_once(string groupType, string leftIndex, string rightIndex)
    {
        var result = Build(Ok(Prog($"total = sum(groups[{leftIndex}].meters.Voltage * groups[{rightIndex}].meters.Current);",
            $"{groupType} groups; int i; int j; bool useFirst; int total;", """
            struct Meter { int Voltage; int Current; }
            struct Group { Meter[3] meters; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var source = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrAddressOf { Place.Type: IrArrayType });
        var element = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrAddressOf
            { Place: IrElementPlace { Array: IrDerefPlace { Pointer: IrLoad pointer } } } && pointer.Place == source.Target);
        var bound = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrBinary { Op: IrBinaryOp.Lt,
            Right: IrConst { Value: 3L } });
        Assert.True(body.IndexOf(source) < body.IndexOf(bound));
        Assert.True(body.IndexOf(bound) < body.IndexOf(element));

        var total = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrBinary
            { Op: IrBinaryOp.Add, Right: IrBinary { Op: IrBinaryOp.Mul } });
        var product = Assert.IsType<IrBinary>(Assert.IsType<IrBinary>(total.Value).Right);
        Assert.Collection(new[] { product.Left, product.Right }, voltage => CheckField(voltage, "Voltage"),
            current => CheckField(current, "Current"));

        void CheckField(IrExpr expression, string name)
        {
            var field = Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(expression).Place);
            Assert.Equal(name, field.Field);
            Assert.Equal(new IrLoad(element.Target), Assert.IsType<IrDerefPlace>(field.Base).Pointer);
        }
    }

    [Fact]
    public void Array_aggregate_keeps_projected_and_scalar_calls_inside_the_loop()
    {
        var result = Build(Ok(Prog("""
            alarm = any(sensors.Active && sensors.Read() > Limit(sensors.Threshold));
            total = count(Valid(sensors.Threshold));
            """, """
            Sensor[2] sensors;
            bool alarm;
            int total;
            int Limit(int value) { return value + 1; }
            bool Valid(int value) { return value >= 0; }
            """, """
            type Sensor { bool Active; int Threshold; int Value; int Read() { return Value; } }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var active = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad { Place: IrFieldPlace { Field: "Active" } });
        var skip = Assert.IsType<IrJumpIfFalse>(body[body.IndexOf(active) + 1]);
        Assert.Equal(new IrLoad(active.Target), skip.Condition);
        var read = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "Sensor.Read" });
        var limit = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Limit" });
        Assert.True(body.IndexOf(skip) < body.IndexOf(read));
        Assert.True(body.IndexOf(read) < body.IndexOf(limit));
        Assert.True(body.IndexOf(limit) < body.IndexOf(body.OfType<IrLabel>().Single(l => l.Id == skip.Target)));

        var valid = Assert.Single(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrCall { Function: "P.Valid" });
        var call = Assert.IsType<IrCall>(valid.Condition);
        Assert.IsType<IrThisPlace>(call.Receiver);
        Assert.Equal("Threshold", Assert.IsType<IrFieldPlace>(Assert.IsType<IrLoad>(Assert.Single(call.Arguments)).Place).Field);
    }

    [Theory]
    [InlineData("any(left.On && right.On)", "right.On", "same statically identifiable array")]
    [InlineData("any(groups[i].sensors.On && groups[j].sensors.On)", "groups[j].sensors.On", "same statically identifiable array")]
    [InlineData("any(groups[Next()].sensors.On && groups[Next()].sensors.On)", "groups[Next()].sensors.On", "same statically identifiable array", 2)]
    [InlineData("any(left.On && left.Exchange(ref i))", "left.Exchange", "ref or out parameters")]
    [InlineData("any(left.On && changed(flag))", "changed(", "stateful operators")]
    [InlineData("any(left.On && any(right.On))", "any(right", "cannot be nested")]
    public void Array_aggregate_rejects_ambiguous_or_unsupported_composed_projections(
        string expression, string marker, string message, int occurrence = 1)
    {
        var diagnostic = Expect(Prog($"flag = {expression};", """
            Sensor[2] left;
            Sensor[2] right;
            Group[2] groups;
            bool flag;
            int i;
            int j;
            int Next() { return i; }
            """, """
            type Sensor { bool On; bool Exchange(ref int value) { return value == 0; } }
            type Group { Sensor[2] sensors; }
            """), "TK2047", marker, occurrence);
        Assert.Contains(message, diagnostic.Message);
    }

    [Fact]
    public void Array_aggregate_captures_each_projected_calls_arguments_before_short_circuiting_the_methods()
    {
        var result = Build(Ok("""
            interface I { bool Matches(int lower, int upper); }
            type Sensor : I {
                int Sample;
                bool Matches(int lower, int upper) { return Sample >= lower && Sample <= upper; }
            }
            type Group {
                ref I[] members;
                int High() { return 9; }
                int Low() { return 2; }
                int Later() { return 5; }
                bool Check() { return any(members.Matches(upper: High(), lower: Low()) && members.Matches(Later(), 10)); }
            }
            program P {
                Sensor sensor;
                Group group = { members = [&sensor] };
                bool matches;
                void Takt() { matches = group.Check(); }
            }
            """));
        var body = result.Module!.Functions.Single(f => f.Name == "Group.Check").Body;
        var inputs = body.OfType<IrAssign>().Where(a => a.Value is IrCall).ToArray();
        Assert.Equal(["Group.High", "Group.Low", "Group.Later"], inputs.Select(a => Assert.IsType<IrCall>(a.Value).Function));
        var guards = body.OfType<IrJumpIfFalse>().ToArray();
        Assert.True(body.IndexOf(inputs[^1]) < body.IndexOf(guards[0]));

        var calls = body.OfType<IrAssign>().Where(a => a.Value is IrInterfaceCall).ToArray();
        Assert.Equal(2, calls.Length);
        var first = Assert.IsType<IrInterfaceCall>(calls[0].Value);
        var second = Assert.IsType<IrInterfaceCall>(calls[1].Value);
        Assert.Equal("I.Matches", first.Method);
        Assert.Equal(first.Method, second.Method);
        Assert.Equal(first.Reference, second.Reference);
        Assert.Equal<IrExpr>([new IrLoad(inputs[1].Target), new IrLoad(inputs[0].Target)], first.Arguments);
        Assert.Equal<IrExpr>([new IrLoad(inputs[2].Target), new IrConst(IrTypes.Int, 10L)], second.Arguments);
        var skip = Assert.IsType<IrJumpIfFalse>(body[body.IndexOf(calls[0]) + 1]);
        Assert.Equal(new IrLoad(calls[0].Target), skip.Condition);
        Assert.True(body.IndexOf(skip) < body.IndexOf(calls[1]));
        Assert.True(body.IndexOf(calls[1]) < body.IndexOf(body.OfType<IrLabel>().Single(l => l.Id == skip.Target)));
    }

    [Fact]
    public void Array_aggregate_does_not_bind_projected_members_in_captured_arguments()
    {
        Expect(Prog("alarm = any(sensors.Active && sensors.Matches(sensors.Level));", "Sensor[2] sensors; bool alarm;", """
            type Sensor {
                bool Active;
                int Level;
                bool Matches(int expected) { return Level == expected; }
            }
            """), "TK1007", "Level)");
    }

    [Fact]
    public void String_append_captures_target_and_prefix_before_evaluating_the_suffix()
    {
        var result = Build(Ok(Prog("""
            labels[Next()] += Rewrite();
            text += text;
            text += "!";
            """, """
            string[8][2] labels;
            string[8] text;
            int Next() { return 0; }
            string[8] Rewrite() { labels[0] = "new"; return "?"; }
            """)));
        var entry = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        var assignments = entry.Body.OfType<IrAssign>().ToArray();
        var index = Assert.Single(assignments, a => a.Value is IrCall { Function: "P.Next" });
        var prefix = Assert.Single(assignments, a => a.Target is IrLocalPlace && a.Value is IrLoad { Place: IrDerefPlace });
        var suffix = Assert.Single(assignments, a => a.Value is IrCall { Function: "P.Rewrite" });
        var store = Assert.Single(assignments, a => a.Target is IrDerefPlace && a.Value is IrLoad { Place: IrLocalPlace });
        Assert.True(Array.IndexOf(assignments, index) < Array.IndexOf(assignments, prefix));
        Assert.True(Array.IndexOf(assignments, prefix) < Array.IndexOf(assignments, suffix));
        Assert.True(Array.IndexOf(assignments, suffix) < Array.IndexOf(assignments, store));

        var concatenations = assignments.Where(a => a.Value is IrStringConcat).ToArray();
        Assert.Equal(2, concatenations.Length);
        Assert.IsType<IrLocalPlace>(concatenations[0].Target);
        Assert.IsType<IrLocalPlace>(concatenations[1].Target);
        Assert.All(concatenations, a => Assert.Equal(new IrStringType(8), a.Target.Type));
        var direct = Assert.Single(entry.Body.OfType<IrAppendStringLiteral>());
        Assert.IsType<IrFieldPlace>(direct.Target);
        Assert.Contains("SCON", result.Text!);
    }

    [Fact]
    public void String_append_to_the_terminator_guards_capacity_without_copying_the_prefix()
    {
        var result = Build(Ok(Prog("""
            const string Suffix = "long suffix";
            text += Suffix;
            labels[Next()] += "";
            """, "string[8] text; string[8][2] labels; int Next() { return 0; }")));
        var entry = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.DoesNotContain(entry.Locals, l => l.Type is IrStringType);
        var append = Assert.Single(entry.Body.OfType<IrAppendStringLiteral>());
        var check = Assert.Single(entry.Body.OfType<IrJumpIfFalse>());
        var condition = Assert.IsType<IrBinary>(check.Condition);
        Assert.Equal(IrBinaryOp.Lt, condition.Op);
        Assert.Equal(append.PrefixLength, Assert.IsType<IrLoad>(condition.Left).Place);
        Assert.Equal(8L, Assert.IsType<IrConst>(condition.Right).Value);
        Assert.True(entry.Body.IndexOf(check) < entry.Body.IndexOf(append));
        Assert.True(entry.Body.IndexOf(append) < entry.Body.IndexOf(entry.Body.OfType<IrLabel>().Single(l => l.Id == check.Target)));
        Assert.Single(entry.Body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Next" });

        var mos = result.Text!;
        var start = mos.IndexOf("; text += Suffix;", StringComparison.Ordinal);
        var literalAppend = mos[start..mos.IndexOf("; labels[Next()]", StringComparison.Ordinal)];
        Assert.Contains("SLEN", literalAppend);
        Assert.Contains("remaining string capacity", literalAppend);
        Assert.Contains("string destination at the terminator", literalAppend);
        Assert.DoesNotContain("empty string", literalAppend);
        Assert.Contains("RCHK", mos[mos.IndexOf("; labels[Next()]", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void String_append_uses_disjoint_variables_directly_and_snapshots_reference_aliases()
    {
        var result = Build(Ok(Prog("""
            first += second;
            left += right;
            string[8] local = "";
            string[8] suffix = "x";
            local += suffix;
            ref string[8] aliasText = &first;
            first += aliasText;
            """, "string[8] first; string[8] second;",
            "global string[8] left; global string[8] right;")));
        var entry = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        Assert.Collection(entry.Body.OfType<IrAppendStringVariable>(),
            a => Assert.IsType<IrFieldPlace>(a.Source),
            a => Assert.IsType<IrGlobalPlace>(a.Source),
            a => Assert.IsType<IrLocalPlace>(a.Source));
        var guard = entry.Body.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(3, guard.Length);
        Assert.All(guard, j => Assert.Equal(8L, Assert.IsType<IrConst>(Assert.IsType<IrBinary>(j.Condition).Right).Value));
        var fallback = Assert.Single(entry.Body.OfType<IrAssign>(), a => a.Value is IrStringConcat);
        Assert.IsType<IrDerefPlace>(Assert.IsType<IrLoad>(Assert.IsType<IrStringConcat>(fallback.Value).Parts[1]).Place);

        var mos = result.Text!;
        var start = mos.IndexOf("; first += second;", StringComparison.Ordinal);
        var append = mos[start..mos.IndexOf("; left += right;", start, StringComparison.Ordinal)];
        Assert.Contains("remaining string capacity", append);
        Assert.Contains("SCON", append);
        Assert.DoesNotContain("empty string", append);
    }

    [Theory]
    [InlineData("text += number;", "TK2002", "text +=")]
    [InlineData("label += \"x\";", "TK3014", "label +=")]
    [InlineData("text = (text += \"x\");", "TK4005", "text +=")]
    public void String_append_requires_writable_string_operands_and_an_assignment_context(string source, string code, string marker)
    {
        Expect(Prog(source, "int number; string text; readonly string label;"), code, marker);
    }

    [Fact]
    public void Startup_runs_at_the_end_of_initialization_before_the_first_cycle()
    {
        var compilation = Ok(Prog("", """
            int state = 7;
            bool wasFirstCycle;
            [Startup] void Setup() { wasFirstCycle = firstCycle(); }
            """));
        var result = XProBackend.Build(compilation, "Startup", new XProOptions(IecPrograms: ["prgUser"])
        {
            IecSourceTexts = ["""
                PROGRAM prgUser
                    VAR
                        state : INT := 2;
                    END_VAR
                END_PROGRAM
                """]
        });
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var module = result.Module!;
        Assert.Equal("P.Setup", module.Startup);
        Assert.NotNull(module.RootInit);
        var flags = module.FirstCycle!.Value;
        Assert.Contains(module.Globals, g => g.Name == flags.Active.Name && g.Initial is false);

        var mos = result.Text!;
        var p0 = mos[mos.IndexOf("P     0 ", StringComparison.Ordinal)..mos.IndexOf("E     0", StringComparison.Ordinal)];
        var p58 = mos[mos.IndexOf("P     58", StringComparison.Ordinal)..mos.IndexOf("E     58", StringComparison.Ordinal)];
        var calls = p58.Split('\n')
            .Where(line => line.StartsWith(" CAL ", StringComparison.Ordinal))
            .Select(line => line.Split(';')[0].Trim());
        Assert.Equal(["CAL  I_P", "CAL  prgUser__InstanceInit__", "CAL  M_P_Setup"], calls);
        Assert.DoesNotContain("M_P_Setup", p0);
    }

    [Fact]
    public void Startup_creates_an_initialization_section_even_without_other_initializers()
    {
        var result = Build(Ok(Prog("", "[Startup] void Setup() {}")));
        Assert.Null(result.Module!.RootInit);
        Assert.Contains("P     58", result.Text!);
        Assert.Contains("[Startup]", result.Text!);
    }

    [Fact]
    public void Events_dispatch_by_instance_in_source_order_with_shared_argument_snapshots()
    {
        var result = Build(Ok(Prog("left.Send(); right.Send();", """
            Sensor left;
            Sensor right;
            int state;
            on left.Changed(int value) state = value;
            on left.Changed(int sample) { state = state + sample; }
            """, """
            type Sensor
            {
                int value;
                event void Changed(int original);
                int Read() { value = value + 1; return value; }
                void Send() { emit Changed(original: Read()); }
            }
            """)));
        var send = result.Module!.Functions.Single(f => f.Name.EndsWith(".Send", StringComparison.Ordinal));
        var evaluate = Assert.Single(send.Body.OfType<IrAssign>(), a => a.Value is IrCall);
        Assert.EndsWith(".Read", Assert.IsType<IrCall>(evaluate.Value).Function);

        var guards = send.Body.OfType<IrJumpIfFalse>().ToArray();
        Assert.Equal(2, guards.Length);
        Assert.All(guards, guard =>
        {
            var match = Assert.IsType<IrBinary>(guard.Condition);
            Assert.Equal(IrBinaryOp.Eq, match.Op);
            Assert.IsType<IrThisPlace>(Assert.IsType<IrAddressOf>(match.Left).Place);
            var field = Assert.IsType<IrFieldPlace>(Assert.IsType<IrAddressOf>(match.Right).Place);
            Assert.Equal("left", field.Field);
            Assert.IsType<IrRootPlace>(field.Base);
        });
        var handlers = send.Body.OfType<IrEval>().Select(e => Assert.IsType<IrCall>(e.Expression)).ToArray();
        Assert.Equal(2, handlers.Length);
        Assert.EndsWith(".<event>.left.Changed.0", handlers[0].Function);
        Assert.EndsWith(".<event>.left.Changed.1", handlers[1].Function);
        Assert.All(handlers, handler =>
        {
            Assert.IsType<IrRootPlace>(handler.Receiver);
            Assert.Equal(evaluate.Target, Assert.IsType<IrLoad>(Assert.Single(handler.Arguments)).Place);
        });
        var mos = result.Text!;
        var declaration = mos.IndexOf("#reg P_P __root", StringComparison.Ordinal);
        var address = mos.IndexOf("LEA  __root~left", StringComparison.Ordinal);
        Assert.True(declaration >= 0 && address > declaration);
    }

    [Fact]
    public void An_event_without_subscribers_still_evaluates_its_arguments()
    {
        var result = Build(Ok(Prog("emit Updated(Read());", """
            event Updated(int value);
            int emit() { return 13; }
            int Read() { return emit(); }
            """)));
        var entry = result.Module!.Functions.Single(f => f.Name == result.Module.Entry);
        var evaluate = Assert.Single(entry.Body.OfType<IrAssign>());
        Assert.EndsWith(".Read", Assert.IsType<IrCall>(evaluate.Value).Function);
        Assert.Empty(entry.Body.OfType<IrJumpIfFalse>());
        Assert.Empty(entry.Body.OfType<IrEval>());
    }

    [Fact]
    public void Event_bindings_check_signatures_and_participate_in_recursion_analysis()
    {
        const string source = "type Sensor { event Changed; void Send() { emit Changed(); } }";
        Expect(Prog("", "Sensor sensor; on sensor.Changed(int value) { }", source), "TK2050", "Changed(int");
        Expect(Prog("emit Changed();", "Sensor sensor;", source), "TK2050", "Changed(", occurrence: 2);
        var recursion = Compile(Prog("sensor.Send();", "Sensor sensor; on sensor.Changed { sensor.Send(); }", source));
        Assert.Contains(recursion.Diagnostics, d => d.Code == "TK4009");
    }

    [Fact]
    public void Lifecycle_handlers_use_the_existing_initialization_and_cycle_order()
    {
        var result = Build(Ok(Prog("state = 30;", """
            int state = 7;
            on startup { state = 10; }
            on cycleStart { state = 20; }
            on cycleEnd { state = 40; }
            """)));
        var module = result.Module!;
        Assert.Equal(10L, AssignedValue(module.Startup));
        Assert.Equal(20L, AssignedValue(module.CycleStart));
        Assert.Equal(40L, AssignedValue(module.CycleEnd));

        var mos = result.Text!;
        var p0 = mos[mos.IndexOf("P     0 ", StringComparison.Ordinal)..mos.IndexOf("E     0", StringComparison.Ordinal)];
        var p58 = mos[mos.IndexOf("P     58", StringComparison.Ordinal)..mos.IndexOf("E     58", StringComparison.Ordinal)];
        Assert.DoesNotContain("[Startup]", p0);
        Assert.DoesNotContain("[CycleStart]", p58);
        Assert.DoesNotContain("[CycleEnd]", p58);
        Assert.True(p58.IndexOf("CAL  I_P", StringComparison.Ordinal) < p58.IndexOf("[Startup]", StringComparison.Ordinal));
        var cycleStart = p0.IndexOf("[CycleStart]", StringComparison.Ordinal);
        var entry = p0.IndexOf("CAL  M_P_Takt", StringComparison.Ordinal);
        var cycleEnd = p0.IndexOf("[CycleEnd]", StringComparison.Ordinal);
        Assert.True(cycleStart >= 0 && cycleStart < entry && entry < cycleEnd);

        object AssignedValue(string? function)
        {
            var method = module.Functions.Single(f => f.Name == function);
            var assignment = Assert.Single(method.Body.OfType<IrAssign>());
            return Assert.IsType<IrConst>(assignment.Value).Value;
        }
    }

    [Fact]
    public void On_sample_triggers_share_the_existing_detectors()
    {
        var result = Build(Ok(Prog("""
            int on = 3;
            on rising(Read()) rises = rises + on;
            on falling(input) falls = falls + 1;
            on changed(level) changes = changes + 1;
            """, """
            bool input;
            int level;
            int rises;
            int falls;
            int changes;
            bool Read() { return input; }
            """)));
        var module = result.Module!;
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrEdge { Operand: IrCall { Function: "P.Read" } });
        var updates = body.OfType<IrAssign>().Where(a => a.Target is IrFieldPlace { Field: "rises" or "falls" or "changes" });
        Assert.Equal(["rises", "falls", "changes"], updates.Select(a => ((IrFieldPlace)a.Target).Field));
        foreach (var update in updates)
        {
            var guard = Assert.IsType<IrJumpIfFalse>(body[body.IndexOf(update) - 1]);
            var end = body.OfType<IrLabel>().Single(l => l.Id == guard.Target);
            Assert.True(body.IndexOf(update) < body.IndexOf(end));
        }
    }

    [Theory]
    [InlineData("program P { int level; void Takt() { on rising(level) {} } }", "TK2042", "level)")]
    [InlineData("type C { on startup {} } program P { void Takt() {} }", "TK5002", "startup")]
    [InlineData("program P { [CycleEnd] void End() {} on cycleEnd {} void Takt() {} }", "TK5007", "cycleEnd")]
    [InlineData("program P { on cycleEnd {} on cycleEnd {} void Takt() {} }", "TK5007", "cycleEnd", 2)]
    public void On_handlers_validate_triggers_and_share_the_existing_hook_constraints(string source, string code, string marker, int occurrence = 1)
    {
        Expect(source, code, marker, occurrence);
    }

    [Fact]
    public void Startup_is_checked_as_an_independent_call_depth_root()
    {
        var declarations = string.Join(' ', Enumerable.Range(1, 18).Select(i => i == 18
            ? "void F18() {}"
            : $"void F{i}() {{ F{i + 1}(); }}"));
        var compilation = Compile(Prog("", "[Startup] void Setup() { F1(); }", declarations));
        var diagnostic = Assert.Single(compilation.Diagnostics, d => d.Code == "TK4010");
        Assert.Contains("P 58 -> P.Setup -> F1", diagnostic.Message);
    }

    [Theory]
    [InlineData("program P { [Startup] void Takt() {} }", "TK5002", 1)]
    [InlineData("type C { [Startup] void Setup() {} } program P { void Takt() {} }", "TK5002", 1)]
    [InlineData("program P { [Startup] void A() {} [Startup] void B() {} void Takt() {} }", "TK5007", 2)]
    public void Startup_requires_one_parameterless_void_method_of_the_root_program(string source, string code, int occurrence)
    {
        Expect(source, code, "Startup]", occurrence);
    }

    [Fact]
    public void Cycle_hooks_are_checked_as_independent_call_depth_roots()
    {
        var declarations = string.Join(' ', Enumerable.Range(1, 18).Select(i => i == 18
            ? "void F18() {}"
            : $"void F{i}() {{ F{i + 1}(); }}"));
        var compilation = Compile(Prog("", "[CycleEnd] void Finish() { F1(); }", declarations));
        var diagnostic = Assert.Single(compilation.Diagnostics, d => d.Code == "TK4010");
        Assert.Contains("P.Finish -> F1", diagnostic.Message);
    }

    [Theory]
    [InlineData("program P { [CycleStart] void Takt() {} }", "TK5002", "CycleStart]", 1)]
    [InlineData("program P { [CycleEnd] void End(int value) {} void Takt() {} }", "TK5002", "CycleEnd]", 1)]
    [InlineData("type Wrong { [CycleStart] void Start() {} } program P { void Takt() {} }", "TK5002", "CycleStart]", 1)]
    [InlineData("program P { [CycleEnd] void A() {} [CycleEnd] void B() {} void Takt() {} }", "TK5007", "CycleEnd]", 2)]
    public void Cycle_hooks_require_one_parameterless_void_root_method_per_phase(string source, string code, string marker, int occurrence)
    {
        Expect(source, code, marker, occurrence);
    }

    [Fact]
    public void Infix_implements_uses_static_types_without_evaluating_the_operand()
    {
        var result = Build(Ok(Prog("""
            supported = 1 < 2 && devices[Next()] implements Devices.ISwitchable == true;
            static assert(!(Other implements Devices.ISwitchable));
            static if (devices[Next()] implements Devices.ISwitchable) output = 7;
            else MissingMethod();
            """, """
            Devices.Lamp[2] devices;
            bool supported;
            int output;
            int Next() { return devices[Next()] implements Devices.ISwitchable ? 0 : 1; }
            """, """
            namespace Devices {
                interface ISwitchable { void SwitchOff(); }
                type Lamp : ISwitchable { void SwitchOff() {} }
            }
            type Other {}
            """)));
        var module = result.Module!;
        var entry = module.Functions.Single(f => f.Name == "P.Takt");
        var values = entry.Body.OfType<IrAssign>().Select(a => Assert.IsType<IrConst>(a.Value).Value);
        Assert.Equal([true, 7L], values);
        var next = module.Functions.Single(f => f.Name == "P.Next");
        Assert.Equal(0L, Assert.IsType<IrConst>(Assert.Single(next.Body.OfType<IrReturn>()).Value).Value);
        Assert.DoesNotContain(next.Body, s => s is IrAssign or IrEval);
        Assert.DoesNotContain(" RCHK", result.Text!);
    }

    [Theory]
    [InlineData("value implements int", "TK2035", "int;")]
    [InlineData("value implements Missing", "TK1003", "Missing;")]
    [InlineData("Check implements I", "TK2035", "Check implements")]
    public void Infix_implements_requires_a_value_or_type_and_an_interface(string condition, string code, string marker)
    {
        Expect(Prog($"bool supported = {condition};", "int value; void Check() {}", "interface I {}"), code, marker);
    }

    [Fact]
    public void Type_aliases_preserve_layout_identity_and_conversions()
    {
        var compilation = Ok("""
            using Units;
            alias Temperature = Celsius;
            alias Handler = IHandler;
            alias Setting = Mode;
            namespace Units {
                alias Celsius = float;
                alias Samples = short[2, 3];
                alias Caption = string[12];
            }
            interface IHandler { void Run(); }
            type Receiver : Handler { void Run() {} }
            enum Mode : byte { Off, On }
            program P {
                Temperature temperature;
                Units.Samples values;
                Caption[2] labels;
                Receiver receiver;
                Setting mode;
                void Takt() {
                    temperature = (Units.Celsius)2;
                    values[1, 2] = (short)3;
                    mode = (Setting)1;
                    static assert(implements(Receiver, Handler));
                    static assert(Setting.On == Mode.On);
                }
            }
            """);
        var result = Build(compilation);
        var fields = result.Module!.Structs.Single(s => s.Name == "P").Fields.ToDictionary(f => f.Name);
        Assert.Equal(new IrScalarType(IrScalar.Float), fields["temperature"].Type);
        Assert.Equal(new IrArrayType(new IrScalarType(IrScalar.Short), 6), fields["values"].Type);
        Assert.Equal(new IrArrayType(new IrStringType(12), 2), fields["labels"].Type);
        Assert.Equal(new IrScalarType(IrScalar.Byte), fields["mode"].Type);
        Assert.Equal("IHandler", Assert.Single(compilation.Types.Single(t => t.Name == "Receiver").Interfaces).Name);
    }

    [Theory]
    [InlineData("alias A = B; alias B = A;", "TK1013", "A;", 1)]
    [InlineData("alias A = Missing;", "TK1003", "Missing;", 1)]
    [InlineData("global int live; alias A = live; global A other;", "TK1006", "A other", 1)]
    [InlineData("alias A = int[4]; global A[2] values;", "TK2008", "A[2]", 1)]
    public void Type_aliases_diagnose_invalid_targets_even_when_unused(string declarations, string code, string marker, int occurrence)
    {
        Expect(Prog("", top: declarations), code, marker, occurrence);
    }

    [Fact]
    public void Local_constants_fold_in_methods_and_functions_without_allocating_locals()
    {
        var result = Build(Ok(Prog("""
            const int Limit = Base + External;
            {
                const int Twice = Limit * 2;
                static assert(Twice == 14);
                static if (Twice == 14) output = Twice;
                else MissingMethod();
            }
            seen = firstCycle();
            """, "const int Base = 5; int output; bool seen;", """
            const int External = 2;
            int Read() { const int Value = External + 3; return Value; }
            """)));
        var module = result.Module!;
        var entry = module.Functions.Single(f => f.Name == "P.Takt");
        var read = module.Functions.Single(f => f.Name == "Read");
        Assert.Empty(entry.Locals);
        Assert.Empty(read.Locals);
        Assert.Contains(entry.Body.OfType<IrAssign>(), a => a.Value is IrConst { Value: 14L });
        Assert.Contains(read.Body.OfType<IrReturn>(), r => r.Value is IrConst { Value: 5L });
        Assert.NotNull(module.FirstCycle);
    }

    [Theory]
    [InlineData("const int Limit = live + 1;", "TK3007", "live + 1")]
    [InlineData("const string[1] Label = \"ab\";", "TK2037", "\"ab\"")]
    [InlineData("const int Limit = 1; Limit = 2;", "TK3015", "Limit = 2")]
    [InlineData("int Limit = 1; { const int Limit = 2; }", "TK1011", "Limit = 2")]
    [InlineData("{ const int Limit = 1; } live = Limit;", "TK1002", "Limit;")]
    [InlineData("const int Limit = Later; const int Later = 1;", "TK1002", "Later;")]
    public void Local_constants_require_constant_values_and_follow_block_scope(string body, string code, string marker)
    {
        Expect(Prog(body, "int live;"), code, marker);
    }

    [Fact]
    public void FirstCycle_is_shared_by_the_program_components_and_free_functions()
    {
        var result = Build(Ok("""
            bool First() { return firstCycle(); }
            type Detector {
                bool seen;
                void Check() { seen = firstCycle() && First(); }
            }
            program Main {
                Detector detector;
                bool seen;
                void Takt() { seen = firstCycle(); detector.Check(); }
            }
            """));
        var module = result.Module!;
        var (active, pending) = Assert.IsType<(IrGlobalPlace, IrGlobalPlace)>(module.FirstCycle);
        Assert.Contains(module.Globals, g => g.Name == active.Name && g.Initial is false && !g.Retain);
        Assert.Contains(module.Globals, g => g.Name == pending.Name && g.Initial is true && !g.Retain);
        Assert.Contains(module.Functions.Single(f => f.Name == "First").Body,
            s => s is IrReturn { Value: IrLoad load } && load.Place == active);
        Assert.Contains(module.Functions.Single(f => f.Name == "Detector.Check").Body,
            s => s is IrAssign { Value: IrLoad load } && load.Place == active);
        Assert.Contains(module.Functions.Single(f => f.Name == "Main.Takt").Body,
            s => s is IrAssign { Value: IrLoad load } && load.Place == active);

        var mos = result.Text!;
        var cycle = mos[mos.IndexOf("P     0 ", StringComparison.Ordinal)..mos.IndexOf("E     0", StringComparison.Ordinal)];
        var entry = cycle.IndexOf("CAL", StringComparison.Ordinal);
        var set = cycle.IndexOf(" LD   G_firstCyclePending\r\n WR   G_firstCycleActive", StringComparison.Ordinal);
        Assert.True(set >= 0 && set < entry);
        Assert.Matches(@" LD +bool 0[^\r\n]*\r?\n WR +G_firstCycleActive\b", cycle[entry..]);
        Assert.Contains("P     58", mos);

        var withoutIntrinsic = Build(Ok(Prog("firstCycle();", top: "void firstCycle() {}")));
        Assert.Null(withoutIntrinsic.Module!.FirstCycle);
    }

    [Theory]
    [InlineData("program P { void Takt() { if (firstCycle(true)) {} } }", "TK2045")]
    [InlineData("program P { void Takt() { static if (firstCycle()) {} } }", "TK2044")]
    [InlineData("program P { void Takt() { firstCycle(); } }", "TK2044")]
    [InlineData("[IecExport] type Detector { void Takt() { if (firstCycle()) {} } }", "TK2044")]
    public void FirstCycle_requires_a_parameterless_runtime_value_in_an_application(string source, string code)
    {
        Expect(source, code, "firstCycle");
    }

    [Fact]
    public void Clock_parts_use_signed_arithmetic_and_evaluate_the_receiver_once()
    {
        var result = Build(Ok(Prog("""
            second = Read().Second;
            millis = clock.Millisecond;
            hour = clock.Hour;
            """, """
            dt now;
            tod clock;
            int second;
            int millis;
            int hour;
            dt Read() { return now; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var instructions = result.Text!.Split('\n').Select(line => line.Trim());
        Assert.Single(instructions, line => line.StartsWith("SCNV", StringComparison.Ordinal) && line.Contains("DT_TO_TOD", StringComparison.Ordinal));
        Assert.Equal(2, instructions.Count(line => line.StartsWith("DIVS", StringComparison.Ordinal)));
        Assert.Equal(3, instructions.Count(line => line.StartsWith("MODS", StringComparison.Ordinal)));
    }

    [Fact]
    public void Time_properties_use_existing_xpro_conversions_and_evaluate_the_receiver_once()
    {
        var result = Build(Ok(Prog("""
            day = clock.Date;
            todValue = clock.TimeOfDay;
            ms = elapsed.TotalMilliseconds;
            seconds = Read().TotalSeconds;
            """, "dt clock; date day; tod todValue; time elapsed; int ms; double seconds; time Read() { return elapsed; }")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var mos = result.Text!;
        Assert.Contains("midnight of the day", mos);
        Assert.Contains("DT_TO_TOD", mos);
        Assert.Contains("ILDF", mos);
        Assert.Contains("LDQ  lreal 1000.0", mos);
        Assert.Contains("DIDF", mos);
    }

    [Fact]
    public void Date_time_plus_time_produces_a_date_time()
    {
        var result = Build(Ok(Prog("d = d + x;", "dt d; time x;")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var assignment = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrFieldPlace { Field: "d" });
        Assert.Equal(IrScalar.DateAndTime, Assert.IsType<IrScalarType>(assignment.Value.Type).Kind);
        Assert.Contains("ADDF", result.Text!);
    }

    [Fact]
    public void Calendar_shifts_use_whole_milliseconds_and_preserve_operand_order()
    {
        var result = Build(Ok(Prog("""
            deadline = elapsed + ReadClock();
            midnight = day - elapsed;
            ready = enabled && CheckClock() + 1ms > deadline;
            """, """
            dt clock;
            date day;
            dt deadline;
            dt midnight;
            time elapsed;
            bool enabled;
            bool ready;
            dt ReadClock() { elapsed = 5s; return clock; }
            dt CheckClock() { return clock; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var saved = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrConvert
            { Operand: IrLoad { Place: IrFieldPlace { Field: "elapsed" } }, Type: var type } && type == IrTypes.Double);
        var read = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.ReadClock" });
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>());
        var check = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.CheckClock" });
        Assert.True(body.IndexOf(saved) < body.IndexOf(read));
        Assert.True(body.IndexOf(guard) < body.IndexOf(check));
        var shift = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrFieldPlace { Field: "deadline" });
        var seconds = Assert.IsType<IrBinary>(Assert.IsType<IrConvert>(shift.Value).Operand);
        Assert.Equal(IrBinaryOp.Div, seconds.Op);
        var milliseconds = Assert.IsType<IrBinary>(seconds.Left);
        Assert.Equal(new IrLoad(saved.Target), milliseconds.Left);
        Assert.Equal(IrUnaryOp.RoundDouble, Assert.IsType<IrUnary>(milliseconds.Right).Op);
        Assert.Contains("RNDD", result.Text!);
        Assert.Contains("ADDF", result.Text!);
        Assert.Contains("SUDF", result.Text!);
        Assert.Contains("DIDF", result.Text!);
    }

    [Fact]
    public void Calendar_difference_and_weekday_emit_wide_arithmetic_and_preserve_evaluation()
    {
        var result = Build(Ok(Prog("""
            elapsed = clock - Read();
            ready = enabled && Read().DayOfWeek == 1;
            """, """
            dt clock;
            date day;
            time elapsed;
            bool enabled;
            bool ready;
            date Read() { clock = @1970-01-01T00:00; return day; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var saved = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrUnary
            { Op: IrUnaryOp.RoundDouble, Operand: IrBinary { Left: IrConvert { Operand: IrLoad { Place: IrFieldPlace { Field: "clock" } } } } });
        var reads = body.OfType<IrAssign>().Where(a => a.Value is IrCall { Function: "P.Read" }).ToArray();
        Assert.Equal(2, reads.Length);
        Assert.True(body.IndexOf(saved) < body.IndexOf(reads[0]));
        var condition = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrLoad { Place: IrFieldPlace { Field: "enabled" } });
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>(), j => j.Condition == new IrLoad(condition.Target));
        Assert.True(body.IndexOf(guard) < body.IndexOf(reads[1]));
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value == new IrConst(IrTypes.Time, (long)int.MinValue));
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value == new IrConst(IrTypes.Time, (long)int.MaxValue));
        Assert.Contains("SUDF", result.Text!);
        Assert.Contains("FLOD", result.Text!);
        Assert.Contains("MODS", result.Text!);
    }

    [Theory]
    [InlineData("TotalMinutes", 60_000.0)]
    [InlineData("TotalHours", 3_600_000.0)]
    [InlineData("TotalDays", 86_400_000.0)]
    public void Time_total_uses_the_correct_lreal_divisor(string property, double divisor)
    {
        var result = Build(Ok(Prog($"value = Read().{property};",
            "time elapsed; double value; time Read() { return elapsed; }")));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var update = Assert.Single(body.OfType<IrAssign>(), a => a.Target is IrFieldPlace { Field: "value" });
        var divide = Assert.IsType<IrBinary>(update.Value);
        Assert.Equal(IrBinaryOp.Div, divide.Op);
        Assert.Equal(new IrConst(IrTypes.Double, divisor), divide.Right);
        Assert.Contains("ILDF", result.Text!);
        Assert.Contains("DIDF", result.Text!);
    }

    [Fact]
    public void Properties_use_accessors_for_ordinary_and_aggregate_calls_without_storage()
    {
        var result = Build(Ok(Prog("""
            lamps[Next()].State = Read();
            onCount = count(lamps.State);
            off = lamps[0].IsOff;
            """, """
            Lamp[2] lamps;
            int onCount;
            bool off;
            int Next() { return 0; }
            bool Read() { return true; }
            """, """
            type Lamp {
                bool relay;
                bool IsOff => !relay;
                bool State {
                    get { return relay; }
                    set => relay = value;
                }
            }
            """)));
        var module = result.Module!;
        Assert.Equal(["relay"], module.Structs.Single(s => s.Name == "Lamp").Fields.Select(f => f.Name));
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;
        var index = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Next" });
        var value = Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var set = Assert.Single(body.OfType<IrEval>(), a => a.Expression is IrCall { Function: "Lamp.<set>.State" });
        var receiver = Assert.IsType<IrDerefPlace>(Assert.IsType<IrCall>(set.Expression).Receiver);
        var capture = Assert.Single(body.OfType<IrAssign>(), a => a.Target == Assert.IsType<IrLoad>(receiver.Pointer).Place);
        Assert.True(body.IndexOf(index) < body.IndexOf(capture));
        Assert.True(body.IndexOf(capture) < body.IndexOf(value));
        Assert.True(body.IndexOf(value) < body.IndexOf(set));
        Assert.Contains(body.OfType<IrJumpIfFalse>(), a => a.Condition is IrCall { Function: "Lamp.<get>.State" });
        Assert.Contains(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "Lamp.<get>.IsOff" });
    }

    [Theory]
    [InlineData("lamp.On = true;", "TK2048", "lamp.On")]
    [InlineData("Change(ref lamp.On);", "TK4016", "lamp.On")]
    public void A_getter_only_property_has_no_writable_address(string body, string code, string marker)
    {
        Expect(Prog(body, "Lamp lamp; void Change(ref bool v) { v = true; }", "type Lamp { bool On => true; }"), code, marker);
    }

    [Fact]
    public void Integer_identities_remove_only_the_operator_and_its_neutral_constant()
    {
        var result = Build(Ok(Prog("""
            a = a + 0;
            a = 0 + a;
            a = a - 0;
            a = a * 1;
            a = 1 * a;
            a = a / 1;
            u = u + (uint)0;
            u = u / (uint)1;
            """, "int a; uint u;")));
        var assignments = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>().ToArray();
        Assert.Equal(8, assignments.Length);
        Assert.All(assignments, assignment => Assert.Equal(assignment.Target, Assert.IsType<IrLoad>(assignment.Value).Place));
    }

    [Fact]
    public void Integer_identities_preserve_calls_index_checks_and_other_arithmetic()
    {
        var result = Build(Ok(Prog("""
            a = Read() + 0;
            a = values[index] * 1;
            a = Read() * 0;
            f = f + 0.0;
            """, """
            int a; int[4] values; int index; float f;
            int Read() { a = a + 1; return a; }
            """)));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var assignments = body.OfType<IrAssign>().ToArray();
        Assert.Equal(2, assignments.Count(a => a.Value is IrCall { Function: "P.Read" }));
        Assert.Equal([IrBinaryOp.Mul, IrBinaryOp.Add], assignments.Select(a => a.Value).OfType<IrBinary>().Select(b => b.Op));
        Assert.Contains(" RCHK 3 ", result.Text!);
    }

    [Fact]
    public void Constant_branches_are_omitted_but_for_initializer_is_kept()
    {
        var c = Ok(Prog("""
            if (Debug) x = 99; else x = 7;
            while (false) x = 99;
            for (x = 17; false; x = 99) x = 99;
            """, "int x;", "const bool Debug = false;"));
        var result = Build(c);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.DoesNotContain(body, statement => statement is IrJumpIfFalse);
        var values = body.OfType<IrAssign>().Select(a => (long)Assert.IsType<IrConst>(a.Value).Value);
        Assert.Equal(new[] { 7L, 17L }, values);
    }

    [Fact]
    public void Arrays_with_bounds_and_dimensions_index_one_block_and_check_every_dimension()
    {
        // D-054 (X15): a[i] of int[1..5] subtracts the lower bound; m[i, j] of int[3, 4] checks i < 3 and j < 4, then the block.
        var mos = Mos(Prog("x = a[i]; x = a[5]; x = m[i, j]; x = m[2, 3]; x = b ? i : j;", "int[1..5] a; int[3, 4] m; int i; int j; int x; bool b;"));
        Assert.Contains(" LD   dint 1\r\n SUB\r\n RCHK 4 ", mos);
        Assert.Contains(" LDX  a[4]\r\n", mos);
        Assert.Contains(" RCHK 2                         ; range check of one dimension (D-054)", mos);
        Assert.Contains(" RCHK 3                         ; range check of one dimension (D-054)", mos);
        Assert.Contains(" RCHK 11 ", mos);
        Assert.Contains(" LDX  m[11]\r\n", mos);
        Assert.Contains("JMC", mos);                                       // ?: only evaluates the chosen branch
    }

    [Fact]
    public void Double_constants_keep_double_precision_and_use_lreal_instructions()
    {
        // D-053: real literals used as double take their exact double value; constant expressions fold in double.
        var mos = Mos(Prog("d = 0.1; e = 1.0 / 3.0; e = -d + e * 2.0; f = (float)d; i = (int)d; d = f;",
            "double d; double e; float f; int i;"));
        var values = LanguageBoundaryTests.LoadedDoubles(mos);
        Assert.Contains(0.1, values);                                   // not the REAL 0.1 (0.10000000149011612)
        Assert.Contains(1.0 / 3.0, values);
        Assert.DoesNotContain("LDQ  lreal 0.", mos);                     // R3-09: MosaicL reads some fractions 1 ulp off
        Assert.Contains("CSGD", mos);
        Assert.Contains("MUDF", mos);
        Assert.Contains("ADDF", mos);
        Assert.Contains("DFF", mos);                                     // double -> float
        Assert.Contains("IDFL", mos);                                    // double -> int, toward zero (F2/K verified)
        Assert.Contains("FDF", mos);                                     // float -> double
    }

    [Fact]
    public void String_temporaries_are_reused_and_sized_to_their_value()
    {
        // D-050: the frame of a POU is allocated on the system stack at every call of its methods; 20 temporaries of
        // string[255] overflowed the stack of the K series (E-93 80). Ten statements need one small temporary.
        var c = Ok(Prog(string.Concat(Enumerable.Range(0, 10).Select(i => $"s = t.Left({i + 1}) + \"x\"; "))
            + "u = u.Left(2) + u;", "string[10] s; string[20] t; string[30] u;"));
        var (module, _) = IrLowering.Lower(c, "Test");
        var temps = module!.Functions.Single(f => f.Name == "P.Takt").Locals.Where(l => l.Type is IrStringType).ToList();
        Assert.Equal(2, temps.Count);   // A slice and a concatenation result coexist, then the slots can be reused.
        Assert.All(temps, t => Assert.True(((IrStringType)t.Type).Capacity <= 30, t.ToString()));
    }

    [Theory]
    [InlineData("source.Left(3)", 4)]
    [InlineData("source.Right(8)", 9)]
    [InlineData("source.Substring(8, 2)", 3)]
    [InlineData("source.Substring(8, count)", 41)]
    public void String_slice_bounds_reduce_the_capacity_of_concat_temporaries(string expression, int expectedCapacity)
    {
        var result = Build(Ok(Prog($"text = {expression} + \"!\";", "string[80] text; string[40] source; int count;")));
        var entry = result.Module!.Functions.Single(f => f.Name == "P.Takt");
        var concat = Assert.Single(entry.Body.OfType<IrAssign>(), a => a.Value is IrStringConcat);
        Assert.Equal(new IrStringType(expectedCapacity), concat.Target.Type);
    }

    [Fact]
    public void Output_is_deterministic_crlf_and_culture_independent()
    {
        var source = System.IO.File.ReadAllText(RepoPath("tests", "verify", "Features.takt"));
        string BuildIn(string culture) => WithCulture(culture, () => Build(Ok(source)).Text!);
        var a = BuildIn("en-US");
        Assert.Equal(a, BuildIn("cs-CZ"));
        Assert.Equal(a, BuildIn("tr-TR"));
        Assert.Contains("\r\n", a);
        Assert.DoesNotContain("\n", a.Replace("\r\n", ""));
        Assert.EndsWith("\r\n", a);   // MosaicL hangs/fails on files without a final line break
    }

    // --- instruction selection (patterns of the ST compiler, experiment X0) -----------------

    [Fact]
    public void Signed_and_unsigned_operations_use_the_matching_instructions()
    {
        var mos = Mos(Prog("""
            i = i * j; i = i / j; i = i % j; b = i < j; b = i <= j; b = i >= j; b = i != j;
            u = u * v; u = u / v; u = u % v; b = u < v; b = u > v; i = -i;
            """, "int i; int j; uint u; uint v; bool b;"));
        var mnemonics = mos.Split("\r\n").Select(l => l.Split(';')[0].Trim().Split(' ')[0]).ToHashSet();
        foreach (var op in new[] { "MULS", "DIVS", "MODS", "LTS", "CSGL", "MUL", "DIVL", "MOD", "LT", "GT" })
        {
            Assert.Contains(op, mnemonics);
        }

        Assert.Contains(" GTS\r\n NEG", mos);    // <=
        Assert.Contains(" LTS\r\n NEG", mos);    // >=
        Assert.Contains(" EQ\r\n NEG", mos);     // !=
    }

    [Fact]
    public void Bool_literals_and_references_follow_the_verified_patterns()
    {
        var mos = Mos("""
            global bool g; global int n;
            type T { in bool a; out bool b; ref int c; void Takt() { b = !a; c = c + 1; } }
            program P { T t = { a = g, b = g, c = n }; bool x; void Takt() { x = true; x = false; t.Takt(); } }
            """);
        Assert.Contains("LD   bool -1", mos);
        Assert.Contains("LD   bool 0", mos);
        Assert.Contains(" LDIB", mos);   // in bool  -> bit address (X2)
        Assert.Contains(" WRIB", mos);   // out bool
        Assert.Contains(" LDIL", mos);   // ref int
        Assert.Contains(" WRIL", mos);
        Assert.Contains("LEA  G_g", mos);
        Assert.Contains("WRX  t~a", mos);
        Assert.Contains("P     58", mos);
    }

    [Fact]
    public void Locals_live_in_the_temp_struct_of_the_pou_and_are_cleared()
    {
        var mos = Mos(Prog("int a; int b = 3; s = a + b;", "int s;"));
        Assert.Contains("#struct P_P__temp__", mos);
        Assert.Contains("LINK __SizeOf(P_P__temp__)", mos);
        Assert.Contains(" WRY  P_Takt_a", mos);
        Assert.Contains(" LD   dint 0", mos);   // D-017: default value, the ST compiler does not clear temporaries
    }

    [Fact]
    public void Nested_calls_are_evaluated_into_temporaries_left_to_right()
    {
        var c = Ok(Prog("x = F(1) + F(2);", "int x;", "int F(int a) { return a; }"));
        var (module, _) = IrLowering.Lower(c, "T");
        var takt = module!.Functions.Single(f => f.Name == "P.Takt");
        var assigns = takt.Body.OfType<IrAssign>().Select(a => IrPrinter.Place(a.Target) + " = " + IrPrinter.Expr(a.Value)).ToList();
        Assert.Equal(["%__t0 = call F(1:int)", "%__t1 = call F(2:int)", "this.x = (add.int %__t0 %__t1)"], assigns);
    }

    [Fact]
    public void Function_entry_label_differs_from_its_pou_name()
    {
        var mos = Mos(Prog("x = F(1);", "int x;", "int F(int a) { return a + 1; }"));
        Assert.Contains("#pou F_F", mos);
        Assert.Contains("F_F_L0:", mos);       // a label equal to the POU name is a "duplicit label" (found in Mosaic)
        Assert.Contains("CAL  F_F_L0", mos);
        Assert.Contains("LEA  B_F", mos);
    }

    [Fact]
    public void Names_that_differ_only_in_case_are_made_unique()
    {
        var c = FromProject("tests", "Takt.Tests", "TestData", "codegen", "CaseNames.taktproj");
        var result = Build(c, "CaseNames");
        Assert.Equal("State_c1", result.Names!.Field("House", "State"));
        Assert.Equal("state", result.Names.Field("House", "state"));
        Assert.Equal("T_motor_c1", result.Names.Struct("motor"));
        Assert.Equal("G_COUNT_c1", result.Names.Global("COUNT"));
        Assert.Equal("M_House_takt_c1", result.Names.Function("House.takt"));
    }

    // --- stage D patterns (X4, X0 arrays, D-030) -------------------------------------------------

    [Fact]
    public void Interface_references_are_object_plus_label_numbers_and_dispatch_with_cai()
    {
        var mos = Build(FromProject("tests", "verify", "Groups.taktproj"), "Groups").Text!;
        Assert.Contains("#struct R_ISwitchable", mos);
        Assert.Contains("  pointer this,", mos);
        Assert.Contains("  udint m_IsOn,", mos);
        Assert.Contains("V_Lamp_IsOn:\r\n POP  1", mos);                       // virtual entry falls through into the method
        Assert.Contains("LD   udint __indx(V_Lamp_Set)", mos);                    // slot written in P 58 init
        Assert.Contains(" CAI", mos);
        Assert.Contains("#defpou A_ISwitchable_Set", mos);                         // shared parameter block of the interface method
        Assert.Contains("LD   B_ISwitchable_Set~on", mos);                  // implementations read it
        Assert.Contains("#struct S_Slice", mos);                                   // reference array with inferred length
        Assert.Contains("R_ISwitchable[3] all_items", mos);                        // its storage in the owner
        Assert.Contains("MUL  __sizeof(R_ISwitchable)", mos);
    }

    [Fact]
    public void Arrays_follow_the_st_compiler_patterns()
    {
        var mos = Mos(Prog("v[i] = v[i] + 1; b[i] = true; v[2] = 3; x = b[1];", "int[4] v; bool[10] b; int i; bool x;"));
        Assert.Contains("dint[4] v", mos);
        Assert.Contains("aligned bool[16] b", mos);   // like the ST compiler: bit array rounded up to whole bytes
        Assert.Contains("RCHK 3", mos);
        Assert.Contains("MUL  4", mos);
        Assert.Contains("RCHK 9", mos);
        Assert.Contains("WRX  v[2]", mos);            // constant index: direct operand
        Assert.Contains("LDX  b[1]", mos);
    }

    [Fact]
    public void Short_values_are_sign_extended_and_converted_to_real()
    {
        var mos = Mos(Prog("f = s; i = s * 2; f = f * 1.5 - f / 2.0; b = f < 1.0;", "short s; int i; float f; bool b;"));
        Assert.Contains(" EXTW", mos);
        Assert.Contains(" ILF", mos);
        Assert.Contains(" MUF", mos);
        Assert.Contains(" DIF", mos);
        Assert.Contains(" SUF", mos);
        Assert.Contains(" LTF", mos);
        Assert.Contains("LD   real 1.5", mos);
    }

    [Fact]
    public void Calls_of_own_methods_take_this_from_base_x_after_link()
    {
        var mos = Mos(Prog("Step(1);", "int order; void Step(int k) { order = order * 10 + k; }"));
        Assert.DoesNotContain("C_P_Takt", mos);                    // no static this cell any more (D-042, X9)
        Assert.Contains("M_P_Takt:\r\n LINK", mos);                // nothing is stored before LINK
        Assert.Matches(@"LEAX byte %X0[^\r\n]*\r\n CAL  M_P_Step", mos);   // this = byte address of base X
    }

    [Fact]
    public void Exported_type_without_members_can_call_its_own_methods()
    {
        var result = Build(Ok("[IecExport] type Fb { void Takt() { Tick(); } void Tick() { } }" + Prog("")));
        Assert.Contains(" LEAX byte %X0", result.IecAdapters!);
        Assert.DoesNotContain("C_Fb_Takt", result.IecAdapters!);
    }

    // --- stage E: IEC adapters (D-029, X5) -------------------------------------------------------

    private static XProBackend.Result BuildExport() =>
        XProBackend.Build(FromProject("tests", "verify", "Export.taktproj"), "Export",
            new XProOptions(Generator: "takt-test", IecPrograms: ["prgUser"]));

    [Fact]
    public void Exported_type_gets_an_st_adapter_and_its_golden_files_match()
    {
        var result = BuildExport();
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Golden(result.IecAdapters!, "Export.iec.st.txt");
        Golden(result.Declarations!, "Export.decl.mos.txt");
        var st = result.IecAdapters!;
        Assert.Contains("FUNCTION_BLOCK LightFB", st);
        Assert.Contains("VAR_INPUT\r\n    button : BOOL;", st);
        Assert.Contains("VAR_OUTPUT\r\n    relay : BOOL;\r\n    count : DINT;", st);
        Assert.Contains("ref_button : PTR_TO BOOL;", st);
        Assert.Contains("step : DINT := 1;", st);                 // Takt initial value -> ST initializer
        Assert.Contains(" LEAX button\r\n WRX  ref_button", st);  // IEC entry binds references to the own slots
        Assert.Contains("JMP  M_LightFB_Takt_body", st);
        Assert.DoesNotContain("__", st.Replace("__temp__", "").Replace("__InstanceInit__", ""));   // ST rule (X5)
        Assert.DoesNotContain("#defpou LightFB", result.Text);     // layout comes from the adapter
        Assert.Contains("__iec_prgUser", result.Text);
        Assert.Contains("CAL  prgUser__InstanceInit__", result.Text);
        Assert.DoesNotContain("C_LightFB_Takt", result.Declarations + st);   // this comes from base X (D-042)
        Assert.DoesNotContain("address of the first member", st);
    }

    public static TheoryData<string, string> AdapterErrors => new()
    {
        { "IEC FB name with double underscore", "[IecExport] type Bad__Name { in bool a; void Takt() { } }" + Prog("") },
        { "member named like an ST keyword", "[IecExport] type Fb { in bool a; int of; void Takt() { } }" + Prog("") },
    };

    [Theory]
    [MemberData(nameof(AdapterErrors))]
    public void Adapter_limitations_are_reported(string name, string source)
    {
        var result = XProBackend.Build(Ok(source), "T");
        Assert.False(result.Success, name);
        Assert.Contains(result.Diagnostics, d => d.Code == "TK9001");
    }

    // --- stage F: PUBLIC mirror and Home Assistant metadata (D-034, X7) --------------------------

    [Fact]
    public void Published_variables_live_in_the_st_mirror_and_its_golden_files_match()
    {
        var c = FromProject("tests", "verify", "Public.taktproj");
        var result = Build(c, "Public");
        Golden(result.PublicSt!, "Public.public.st.txt");
        var exports = Takt.Compiler.Exports.PublicExports.Compute(c);
        Golden(Takt.Compiler.Exports.HaCatalog.Write(exports.Entities, "takt_public_test", "Takt Public test", "test"), "Public.entities.json.txt");

        var st = result.PublicSt!;
        Assert.Contains("state {PUBLIC} : BOOL;", st);                        // HaLight publishes office.state ...
        Assert.Contains("  TaktPub_House_hall : STRUCT\r\n    state : BOOL;", st);   // ... the other light keeps a private cell
        Assert.Contains("rooms : ARRAY[0..1] OF TaktPub_House_rooms;", st);
        Assert.Contains("requestedTemperature {PUBLIC_API} : REAL;", st);
        Assert.Contains("cycles {PUBLIC} {PUBLIC_API} : DINT;", st);
        Assert.Contains("  bootCount {PUBLIC} : DINT;", st);
        Assert.DoesNotContain("__", st);                                       // ST rule (X5)

        var mos = result.Text!;
        Assert.Contains("pointer state,", mos);                                // the instance holds a reference
        Assert.Contains(" LEA  House~office~state\r\n WRX  office~state", mos);  // bound before the first cycle
        Assert.Contains(" LEA  House~rooms[1]~temperature\r\n WRX  rooms[1]~temperature", mos);
        Assert.Contains(" LD   dint 5\r\n WR   bootCount", mos);                // published global: initial value in its cell
        Assert.DoesNotContain("G_bootCount", mos);
        Assert.Contains("Home~away", mos);
        Assert.True(mos.IndexOf("WRX  allOff", StringComparison.Ordinal) < mos.IndexOf("CAL  I_Room", StringComparison.Ordinal),
            "references are bound before the init routines that write initial values through them");
    }

    [Fact]
    public void Published_strings_are_string_cells_of_the_mirror_and_text_sensors()
    {
        // D-052: [Public]/[PublicApi]/[HaSensor] on string[N] -> STRING[N] in the ST mirror, the instance holds a reference.
        var c = FromProject("tests", "verify", "PublicStrings.taktproj");
        var result = Build(c, "PublicStrings");
        Golden(result.PublicSt!, "PublicStrings.public.st.txt");
        var exports = Takt.Compiler.Exports.PublicExports.Compute(c);
        Golden(Takt.Compiler.Exports.HaCatalog.Write(exports.Entities, "takt_publicstrings_test", "Takt PublicStrings test", "test"),
            "PublicStrings.entities.json.txt");

        var st = result.PublicSt!;
        Assert.Contains("line {PUBLIC} : STRING[20];", st);
        Assert.Contains("apiText {PUBLIC_API} : STRING[10];", st);
        Assert.Contains("  greeting {PUBLIC} : STRING[16];", st);
        Assert.Contains("  boilerState {PUBLIC} : STRING[24];", st);

        var mos = result.Text!;
        Assert.Contains("pointer line,   ; reference to string[20]", mos);
        Assert.Contains(" LEA  Panel~displays[1]~line\r\n WRX  displays[1]~line", mos);
        Assert.Contains(" LEA  greeting\r\n LD   16\r\n DST", mos);       // published global: initial value into its cell
        Assert.Contains(" LDX  line\r\n LD   20\r\n DST", mos);           // string written through the reference
        Assert.DoesNotContain("G_greeting", mos);
        Assert.True(mos.IndexOf("WRX  shortText", StringComparison.Ordinal) < mos.IndexOf("CAL  I_Display", StringComparison.Ordinal),
            "references are bound before the init routines that write initial values through them");

        var sensors = exports.Entities.Where(e => e.Platform == Takt.Compiler.Exports.HaPlatform.Sensor).ToList();
        Assert.Equal(["Panel.lastEvent", "boilerState"], sensors.Select(e => e.Symbol));
        Assert.All(sensors, e => Assert.True(e.Unit is null && e.DeviceClass is null && e.StateClass is null));
    }

    [Fact]
    public void Public_exports_list_paths_cells_and_entities()
    {
        var c = FromProject("tests", "verify", "Public.taktproj");
        var e = Takt.Compiler.Exports.PublicExports.Compute(c);
        Assert.Equal(
            ["House.office.state", "House.hall.state", "House.rooms[0].temperature", "House.rooms[1].temperature", "House.alarmActive",
             "House.requestedTemperature", "House.cycles", "House.temperature", "House.awayMode", "House.allOff", "bootCount", "Home.away"],
            e.Cells.Select(x => x.Symbol));
        Assert.False(e.Cells.Single(x => x.Symbol == "House.hall.state").Public);
        Assert.Equal((false, true), e.Cells.Single(x => x.Symbol == "House.requestedTemperature") is var r ? (r.Public, r.Api) : default);
        Assert.Equal(["office_main", "alarm", "living_temperature", "away_mode", "all_off"], e.Entities.Select(x => x.Id));
        Assert.Equal("House.office.state", e.Entities[0].Symbol);
    }

    [Fact]
    public void Catalog_is_valid_json_without_addresses_and_revision_follows_the_sources()
    {
        var c = FromProject("tests", "verify", "Public.taktproj");
        var e = Takt.Compiler.Exports.PublicExports.Compute(c);
        var json = Takt.Compiler.Exports.HaCatalog.Write(e.Entities, "x", "X", Takt.Compiler.Exports.HaCatalog.Revision(Takt.Compiler.Exports.HaCatalog.BuildNumber(["a", "b"])));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal("light", doc.RootElement.GetProperty("entities")[0].GetProperty("platform").GetString());
        Assert.Equal("House.office.state", doc.RootElement.GetProperty("entities")[0].GetProperty("command_symbol").GetString());
        Assert.False(doc.RootElement.GetProperty("entities")[1].TryGetProperty("command_symbol", out _));   // binary_sensor is read-only
        Assert.DoesNotContain("address", json);
        Assert.Contains("Teplota obývák", json);                               // UTF-8, not \u escapes
        Assert.NotEqual(Takt.Compiler.Exports.HaCatalog.BuildNumber(["a", "b"]), Takt.Compiler.Exports.HaCatalog.BuildNumber(["a", "c"]));
        Assert.Equal("0000abcd", Takt.Compiler.Exports.HaCatalog.Revision(0xABCDu));     // revision = build number, 8 hex digits
        Assert.Equal("my_house_2", Takt.Compiler.Exports.HaCatalog.DefaultControllerId("My House 2"));
    }

    public static TheoryData<string, string> PublicErrors => new()
    {
        { "published field in an exported type", "[IecExport] type Fb { in bool a; [Public] int n; void Takt() { } }" + Prog("") },
        { "published member named like an ST keyword", Prog("", "[Public] bool of;") },
    };

    [Theory]
    [MemberData(nameof(PublicErrors))]
    public void Public_limitations_are_reported(string name, string source)
    {
        var result = XProBackend.Build(Ok(source), "T");
        Assert.False(result.Success, name);
        Assert.Contains(result.Diagnostics, d => d.Code == "TK9001");
    }

    // --- short-circuit evaluation of && / || (D-035, pattern of the ST compiler for a nested IF, X0) ----

    [Fact]
    public void Call_on_the_right_of_and_runs_only_when_the_left_is_true()
    {
        var mos = Mos(Prog("r = a && F();", "bool a; bool r; bool F() { return true; }"));
        var jump = mos.IndexOf("JMC", StringComparison.Ordinal);
        var call = mos.IndexOf("CAL  M_P_F", StringComparison.Ordinal);
        Assert.True(jump > 0 && call > jump, "the call comes after the conditional jump");
        Assert.Matches(" WRY  (\\w+)\\r\\n LDY  \\1\\r\\n JMC  ", mos);   // t := a; IF t THEN … (X0: LDX r1 / JMC)
        Assert.DoesNotContain(" AND", mos);
    }

    [Fact]
    public void Call_on_the_right_of_or_runs_only_when_the_left_is_false()
    {
        var mos = Mos(Prog("r = a || F();", "bool a; bool r; bool F() { return true; }"));
        Assert.Matches(" LDY  \\w+\\r\\n JMD  ", mos);   // IF NOT t THEN (D-069: LDY / JMD, without the NEG)
        Assert.True(mos.IndexOf("CAL  M_P_F", StringComparison.Ordinal) > mos.IndexOf("JMD", StringComparison.Ordinal));
        Assert.DoesNotContain(" OR ", mos);
    }

    [Fact]
    public void Without_effects_on_the_right_both_sides_are_combined_with_and()
    {
        var mos = Mos(Prog("r = a && b;", "bool a; bool b; bool r;"));
        Assert.Contains(" AND", mos);
        Assert.DoesNotContain("JMC", mos);
    }

    [Theory]
    [InlineData("r = i < 4 && v[i] > 0;", "range check of a run-time index")]
    [InlineData("r = d != 0 && 100 / d > 1;", "division by a variable")]
    public void Range_checks_and_divisions_on_the_right_are_short_circuited(string body, string what)
    {
        var mos = Mos(Prog(body, "int i; int d; int[4] v; bool r;"));
        var jump = mos.IndexOf("JMC", StringComparison.Ordinal);
        var risky = Math.Max(mos.IndexOf("RCHK", StringComparison.Ordinal), mos.IndexOf("DIVS", StringComparison.Ordinal));
        Assert.True(jump > 0 && risky > jump, what);
    }

    [Fact]
    public void Calls_in_the_right_side_are_hoisted_after_the_jump_and_while_conditions_rerun_them()
    {
        var c = Ok(Prog("while (n < 3 && F(n + G())) n = n + 1;", "int n; bool F(int x) { return true; } int G() { return 1; }"));
        var (module, _) = IrLowering.Lower(c, "T");
        var ir = IrPrinter.Print(module!);
        var takt = ir[ir.IndexOf("method P.Takt", StringComparison.Ordinal)..];
        var top = takt.IndexOf(" L0:", StringComparison.Ordinal);
        var jump = takt.IndexOf("ifnot %__t", StringComparison.Ordinal);
        var g = takt.IndexOf("call P.G", StringComparison.Ordinal);
        Assert.True(top < jump && jump < g, "G() (nested in the right side) runs after the jump, inside the loop");
    }

    // --- local arrays in the Y frame (D-036, ST compiler output X0, block move verified in X8) ----------

    [Fact]
    public void Local_arrays_live_in_the_frame_like_st_var_temp_and_start_zeroed()
    {
        var mos = Mos(Prog("int[4] w; short[3] s; bool[10] f; bool after = true; w[1] = 11; w[i] = 22; s[i] = 5; n = s[i]; f[i] = true; b = f[3] && after;",
            "int i; int n; bool b;"));
        Assert.Contains("  dint[4] P_Takt_w,", mos);
        Assert.Contains("  int[3] P_Takt_s,", mos);
        Assert.Contains("  aligned bool[16] P_Takt_f", mos);                        // X0: bool arrays in whole bytes
        // single values come before the arrays (size of LINK), so no bool follows a bool array in a frame
        Assert.True(mos.IndexOf("  bool P_Takt_after,", StringComparison.Ordinal) is var after and >= 0
            && after < mos.IndexOf("  dint[4] P_Takt_w,", StringComparison.Ordinal));
        Assert.Contains("#table byte __Init___P_Takt_w =", mos);                     // X0: initial values from a byte table
        Assert.Contains(" SRC  byte __Init___P_Takt_w\r\n LEAY byte P_Takt_w[0]", mos);
        Assert.Contains(" LD   16 ", mos);                                           // 4 x dint
        Assert.Contains(" MOV  %X0", mos);
        Assert.Contains(" WRY  P_Takt_w[1]", mos);                                   // constant index
        Assert.Contains(" LEAY P_Takt_w\r\n LDX  i\r\n RCHK 3", mos);              // run-time index with range check
        Assert.Contains(" LDIW ", mos);                                              // short element ...
        Assert.Contains(" EXTW ", mos);                                              // ... sign extended
        Assert.Contains(" LEAY P_Takt_f\r\n LDX  i\r\n RCHK 9", mos);              // bit array: index without MUL
        Assert.True(mos.IndexOf("#table byte", StringComparison.Ordinal) < mos.IndexOf("#struct P_P__temp__", StringComparison.Ordinal),
            "tables come before the frame structure, as in the ST compiler output");
    }

    [Fact]
    public void Local_array_initializers_become_byte_tables_copied_by_src_mov()
    {
        var mos = Mos(Prog("short[3] s = [-2, 300, 7]; bool[10] b = [true, false, true, false, false, false, false, false, true, true]; " +
            "float[2] f = [1.25, -0.5]; int[2] w = [100000, -6]; n = s[0] + w[1];", "int n;"));
        Assert.Contains("#table byte __Init___P_Takt_s =    ; start values of local array s", mos);
        Assert.Contains("      254, 255, 44, 1, 7, 0", mos);                    // little endian, two's complement (X0: 7, 0, 0, 0, 8, …)
        Assert.Contains("      5, 3", mos);                                     // bits 0, 2 | 8, 9
        Assert.Contains("      0, 0, 160, 63, 0, 0, 0, 191", mos);              // IEEE 754 1.25 / -0.5
        Assert.Contains("      160, 134, 1, 0, 250, 255, 255, 255", mos);       // 100000 / -6
        Assert.Contains(" SRC  byte __Init___P_Takt_w", mos);
        Assert.Contains(" LEAY byte P_Takt_w[0]", mos);
        Assert.Contains(" LD   8 ", mos);                                       // 2 x dint
    }

    [Fact]
    public void Local_array_initializer_in_a_loop_runs_in_every_iteration()
    {
        var c = Ok(Prog("for (int r = 0; r < 3; r = r + 1) { int[2] acc = [10, 20]; n = n + acc[0]; }", "int n;"));
        var (module, _) = IrLowering.Lower(c, "T");
        var ir = IrPrinter.Print(module!);
        var takt = ir[ir.IndexOf("method P.Takt", StringComparison.Ordinal)..];
        Assert.True(takt.IndexOf(" L0:", StringComparison.Ordinal) < takt.IndexOf("%acc = [10:int, 20:int]", StringComparison.Ordinal),
            "the initializer stands inside the loop body");
    }

    // --- build number published for Home Assistant (D-039) -------------------------------------------------------

    [Fact]
    public void Build_number_is_published_read_only_and_written_before_the_first_cycle()
    {
        var c = FromProject("tests", "verify", "Public.taktproj");
        var result = XProBackend.Build(c, "Public", new XProOptions(Generator: "takt-test", Revision: 0x12345678u));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Contains("  TaktRevision {PUBLIC_OUT} : UDINT;", result.PublicSt);   // in .pub as PUB_OUT: Home Assistant only reads it
        var text = result.Text!;
        var p58 = text[text.IndexOf("P     58", StringComparison.Ordinal)..];
        Assert.StartsWith(" LD   udint 305419896", p58[(p58.IndexOf('\n') + 1)..]);   // first thing in P58
        Assert.Contains(" WR   TaktRevision", p58);

        var without = Build(c, "Public");
        Assert.DoesNotContain("TaktRevision", without.PublicSt);
        Assert.DoesNotContain("TaktRevision", without.Text);
    }

    [Fact]
    public void Build_number_alone_makes_a_mirror_and_a_P58()
    {
        var result = XProBackend.Build(Ok(Prog("x = 1;", "int x;")), "T", new XProOptions(Generator: "takt-test", Revision: 7u));
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        Assert.Contains("VAR_GLOBAL\r\n  TaktRevision {PUBLIC_OUT} : UDINT;", result.PublicSt);
        Assert.Contains(" LD   udint 7", result.Text);
    }

    [Fact]
    public void Build_number_name_is_reserved()
    {
        var result = XProBackend.Build(Ok("[Public] global int TaktRevision;" + Prog("")), "T", new XProOptions(Generator: "takt-test", Revision: 1u));
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "TK9001" && d.Message.Contains("TaktRevision", StringComparison.Ordinal));
    }

    // --- instance arrays: members with a run-time index, arrays of IEC FB instances (D-040) ---------------------

    [Fact]
    public void Member_of_an_element_with_a_run_time_index_is_member_of_element_zero_plus_index_times_size()
    {
        var mos = Mos(Prog("l[i].on = true; n = l[i].count;", "L[4] l; int i; int n;", "type L { bool on; int count; }"));
        Assert.Contains(" LEAX l[0]~on", mos);
        Assert.Contains(" MUL  __sizeof(T_L)", mos);
        Assert.Contains(" MUL  8 ", mos);                                   // bool member: bit address
        Assert.Contains(" WRIB ", mos);
        Assert.Contains(" LEAX l[0]~count", mos);
        Assert.Contains(" LDIL ", mos);
    }

    [Fact]
    public void Bool_array_member_of_an_element_with_a_run_time_index_takes_the_element_offset_in_bits()
    {
        // The address of l[0]~bits is a bit address; without the × 8 a write of l[i].bits[k] landed in element 0.
        var mos = Mos(Prog("l[i].bits[k] = !l[i].bits[k];", "L[4] l; int i; int k;", "type L { int count; bool[4] bits; }"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(mos, @"MUL  __sizeof\(T_L\)[^\n]*\n\s*MUL  8 ").Count);
        Assert.Contains(" WRIB ", mos);
    }

    [Fact]
    public void Arrays_of_iec_fb_instances_are_laid_out_like_st_and_called_with_a_run_time_index()
    {
        var mos = Mos(Prog("t[i](IN: true, PT: 1s); q = t[i].Q;", "TON[3] t; int i; bool q;"));
        Assert.Contains("  TON[3] t,", mos);                                 // X0: fbCnt[3] cnts
        Assert.Contains(" LEAX t[0]~IN", mos);
        Assert.Contains(" MUL  __sizeof(TON)", mos);
        Assert.Contains(" CAL  TON_L0", mos);
        Assert.Contains(" LEAX t[0]~Q", mos);
    }

    [Fact]
    public void Iec_fb_inputs_below_two_run_time_indices_take_their_offsets_from_the_instance_in_element_zero()
    {
        var mos = Mos(Prog("r[i].t[j](IN: true, PT: 1s); q = r[i].t[j].Q;", "Room[2] r; int i; int j; bool q;", "type Room { TON[3] t; }"));
        // instance address: element 0 of both arrays + i × room size + j × timer size
        Assert.Matches(@"LEAX r\[0\]~t[^\n]*\n LDX  i\s+RCHK 1[^\n]*\s+MUL  __sizeof\(T_Room\)[^\n]*\s+ADD\s+LDX  j\s+RCHK 2[^\n]*\s+MUL  __sizeof\(TON\)", mos);
        // input = instance address + (input − instance) of r[0].t[0], in bits for a bool input
        Assert.Matches(@"LEAX r\[0\]~t\[0\]~IN\s+LDY  P_Takt___t\d+\s+LEAX r\[0\]~t\[0\]\s+SUB[^\n]*\s+MUL  8[^\n]*\s+ADD\s+WRIB", mos);
        Assert.Matches(@"LEAX r\[0\]~t\[0\]~PT\s+LDY  P_Takt___t\d+\s+LEAX r\[0\]~t\[0\]\s+SUB[^\n]*\s+ADD\s+WRIL", mos);
        Assert.Contains(" CAL  TON_L0", mos);
    }

    [Fact]
    public void Iec_fb_inputs_behind_a_reference_take_their_offsets_from_the_sample_instance()
    {
        var mos = Mos(Prog("u.Takt();", "Room r; U u = { room = &r };",
            "type Room { TON[3] t; } type U { ref Room room; int j; bool q; void Takt() { room.t[j](IN: true, PT: 1s); q = room.t[j].Q; } }"));
        Assert.Matches(@"LDX  room\s+LD   O_T_Room[^\n]*\s+ADD\s+LDX  j\s+RCHK 2[^\n]*\s+MUL  __sizeof\(TON\)", mos);
        Assert.Matches(@"LEA  __root~r~t\[0\]~IN\s+LDY  U_Takt___t\d+\s+LEA  __root~r~t\[0\]\s+SUB[^\n]*\s+MUL  8[^\n]*\s+ADD\s+WRIB", mos);
        Assert.Contains(" CAL  TON_L0", mos);
        // the code names the sample instance: MosaicL needs the root declared before the methods
        var root = System.Text.RegularExpressions.Regex.Match(mos, @"#reg \S+ __root\b");
        Assert.True(root.Success && root.Index < mos.IndexOf("LEA  __root~r~t[0]~IN", StringComparison.Ordinal));
    }

    [Fact]
    public void Member_below_two_run_time_indices_adds_both_element_offsets_in_path_order()
    {
        var mos = Mos(Prog("r[i].l[j].on = !r[i].l[j].on; r[i].l[j].count = r[i].l[j].count + 1;", "R[2] r; int i; int j;",
            "type L { bool on; int count; } type R { L[3] l; }"));
        // element 0 of both arrays, then i × room size and j × light size, both in bits for the bool member
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(mos,
            @"LEAX r\[0\]~l\[0\]~on[^\n]*\n LDX  i\r\n RCHK 1[^\n]*\n MUL  __sizeof\(T_R\)[^\n]*\n MUL  8 [^\n]*\n ADD\r\n" +
            @" LDX  j\r\n RCHK 2[^\n]*\n MUL  __sizeof\(T_L\)[^\n]*\n MUL  8 [^\n]*\n ADD\r\n").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(mos,
            @"LEAX r\[0\]~l\[0\]~count[^\n]*\n LDX  i\r\n RCHK 1[^\n]*\n MUL  __sizeof\(T_R\)[^\n]*\n ADD\r\n" +
            @" LDX  j\r\n RCHK 2[^\n]*\n MUL  __sizeof\(T_L\)[^\n]*\n ADD\r\n").Count);
    }

    [Fact]
    public void Element_with_a_constant_index_below_a_run_time_index_is_element_zero_plus_offset()
    {
        var mos = Mos(Prog("l[i].bits[1] = true; flag = l[i].bits[2]; n = l[i].items[1].a; l[i].copy = l[i].items[2];",
            "L[4] l; int i; bool flag; int n;", "struct D { int a; bool f; } type L { bool[4] bits; D[3] items; D copy; }"));
        Assert.Matches(@"LEAX l\[0\]~bits\[1\][^\n]*\n LDX  i\r\n RCHK 3[^\n]*\n MUL  __sizeof\(T_L\)[^\n]*\n MUL  8 [^\n]*\n ADD\r\n WRIB", mos);
        Assert.Matches(@"LEAX l\[0\]~bits\[2\][^\n]*\n LDX  i\r\n RCHK 3[^\n]*\n MUL  __sizeof\(T_L\)[^\n]*\n MUL  8 [^\n]*\n ADD\r\n LDIB", mos);
        Assert.Contains(" LEAX l[0]~items[1]~a", mos);
        Assert.Contains(" LEAX l[0]~items[2]", mos);
    }

    [Fact]
    public void Binary_sensor_carries_its_device_class_into_the_catalog()
    {
        var c = Ok("namespace sk_zap { [HaBinarySensor(Name = \"Svítí – suterén\", Id = \"lights_group_p1pp_on\", DeviceClass = \"light\")] global bool p1PP; }" + Prog(""));
        var e = Takt.Compiler.Exports.PublicExports.Compute(c).Entities.Single();
        Assert.Equal(("sk_zap.p1PP", "light"), (e.Symbol, e.DeviceClass));         // the same symbol as prgMain's sk_zap.p1PP
        Assert.Contains("\"device_class\": \"light\"", Takt.Compiler.Exports.HaCatalog.Write([e], "x", "X", "00000000"));
    }

    // --- remanent globals -------------------------------------------------------------------

    private const string RetainTestLibrary = "[IecExport] type Counter { out int count; void Takt() { count = 1; } }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Retain_globals_without_initial_values_allocate_remanent_storage_without_initialization(bool library)
    {
        var source = """
            struct Data { int member; }
            global retain int r;
            global retain int[2] values;
            global retain Data data;
            global retain Data[2] items;

            """ + (library ? RetainTestLibrary : Prog(""));
        var result = Build(Ok(source));
        Assert.Equal(library, result.Module!.IsLibrary);
        Assert.Null(result.Module.RootInit);
        Assert.All(result.Module.Globals, g =>
        {
            Assert.True(g.Retain);
            Assert.Null(g.Initial);
        });
        var declarations = result.Declarations ?? result.Text!;
        Assert.Equal(4, declarations.Split('\n').Count(line => line.StartsWith("#rem ", StringComparison.Ordinal)));
        Assert.DoesNotMatch(@"(?m)^P\s+58\b", result.Text!);
    }

    public static TheoryData<bool, string, string> RetainErrors
    {
        get
        {
            var cases = new TheoryData<bool, string, string>();
            foreach (var library in new[] { false, true })
            {
                cases.Add(library, "global retain int r = 1;", "explicit initializer");
                cases.Add(library, "global retain int[2] r = [1, 2];", "explicit initializer");
                cases.Add(library, "struct Data { int member; } global retain Data r = { member = 1 };", "explicit initializer");
                cases.Add(library, "struct Data { int member; } global retain Data[2] r = [{ member = 1 }, { member = 2 }];", "explicit initializer");
                cases.Add(library, "struct Data { int member = 1; } global retain Data r;", "struct member defaults");
                cases.Add(library, "struct Data { int member = 1; } global retain Data[2] r;", "struct member defaults");
                cases.Add(library, "struct Data { int member = 1; } struct Outer { Data[2] nested; } global retain Outer r;", "struct member defaults");
                cases.Add(library, "[Public] global retain int r;", "the PUBLIC mirror is not remanent");
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(RetainErrors))]
    public void Retain_initialization_and_publication_are_rejected_at_the_global_declaration(bool library, string declaration, string reason)
    {
        var c = Ok(declaration + "\n" + (library ? RetainTestLibrary : Prog("")));
        Assert.Equal(library, c.IsLibrary);
        var result = XProBackend.Build(c, "T");
        Assert.False(result.Success);
        Assert.Null(result.Text);
        var error = Assert.Single(result.Diagnostics, d => d.IsError);
        Assert.Equal("TK9001", error.Code);
        Assert.Contains(reason, error.Message);
        Assert.Equal(File, error.Span.FilePath);
        Assert.Equal(declaration.LastIndexOf(" r", StringComparison.Ordinal) + 1, error.Span.StartOffset);
    }

    // --- 6. Mosaic integration (needs Mosaic 2026.1, Python, simulator) -----------------------

    // Same discovery convention as tests/Integration/Run-All.ps1. Retain needs manual
    // restarts. The separate CP-1001 pilots must never be picked up by directory-wide discovery.
    private static IEnumerable<string> ProjectsIn(string folder) =>
        Directory.EnumerateFiles(RepoPath(folder), "*.taktproj")
            .Select(path => $"{folder}/{Path.GetFileName(path)}").Order(StringComparer.Ordinal);

    public static TheoryData<string, string> IntegrationCases
    {
        get
        {
            var cases = new TheoryData<string, string>();
            foreach (var project in ProjectsIn("tests/verify"))
            {
                var name = Path.GetFileNameWithoutExtension(project);
                if (name == "Retain") continue;
                var script = name == "Groups" ? "tests/Integration/test_groups.py"
                    : $"tests/Integration/test_{name.ToLowerInvariant()}.py";
                cases.Add(project, script);
            }
            return cases;
        }
    }

    private static IEnumerable<string> CompileOnlyProjects =>
        ProjectsIn("tests/Integration/probes").Append("tests/Takt.Tests/TestData/codegen/CaseNames.taktproj");

    public static TheoryData<string> CompileOnlyCases => new(CompileOnlyProjects);

    [Fact]
    public void Every_automatic_verification_project_has_a_behavior_test()
    {
        Assert.NotEmpty(IntegrationCases);
        foreach (var row in IntegrationCases)
            Assert.True(System.IO.File.Exists(RepoPath((string)row[1])), $"Missing test for {row[0]}: {row[1]}");
    }

    public static TheoryData<string> ConversionCases =>
        new(ProjectsIn("tests/verify").Concat(CompileOnlyProjects));

    [Theory]
    [MemberData(nameof(ConversionCases))]
    public void No_conversion_of_the_integration_projects_follows_other_text(string project)
    {
        var result = Build(FromProject(project), Path.GetFileNameWithoutExtension(project));
        Assert.Empty(InterpolationTests.ConversionsAfterOtherText(result.Text!));
    }

    private sealed class MosaicTheoryAttribute : TheoryAttribute
    {
        public MosaicTheoryAttribute()
        {
            if (Environment.GetEnvironmentVariable("TAKT_MOSAIC_INTEGRATION") != "1")
                Skip = "Requires Mosaic 2026.1 and TAKT_MOSAIC_INTEGRATION=1.";
        }
    }

    [MosaicTheory]
    [MemberData(nameof(IntegrationCases))]
    public void Mosaic_simulator_integration(string project, string test) => RunMosaic(project, test);

    [MosaicTheory]
    [MemberData(nameof(CompileOnlyCases))]
    public void Mosaic_simulator_integration_compile_only(string project) => RunMosaic(project, "");

    private static void RunMosaic(string project, string test)
    {
        // Discovery may have happened under a different environment from execution.
        Assert.Equal("1", Environment.GetEnvironmentVariable("TAKT_MOSAIC_INTEGRATION"));
        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{RepoPath("tests", "Integration", "Run-Integration.ps1")}\" -Project \"{RepoPath(project)}\"";
        if (test.Length > 0) args += $" -Test \"{RepoPath(test)}\"";
        var psi = new ProcessStartInfo("powershell.exe", args) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, output);
        Assert.Contains("INTEGRATION PASS", output);
    }
}
