using Takt.Compiler.Analysis;

namespace Takt.Tests.Semantics;

public sealed class DependencySequenceTests : SemanticTestBase
{
    [Theory]
    [InlineData("tan")]
    [InlineData("sin")]
    public void Math_runtime_constants_do_not_break_sequence_export(string function)
    {
        var c = Ok(Prog("x=" + function + "(x);", "double x;"));
        Assert.NotEmpty(DependencySequence.Build(c, c.Dependencies!));
    }

    [Theory]
    [InlineData("n++; n += B();", 1)]
    [InlineData("n = B();", 1)]
    [InlineData("V += B();", 3)]
    public void Update_input_is_already_captured(string body, int count)
    {
        var c = Ok(Prog(body, "int n; int V {get => n; set => n=value;} int B(){return 2;}"));
        var graph = c.Dependencies!;
        var steps = EntryBody(graph, DependencySequence.Build(c, graph));
        Assert.Equal(count, steps.Count);
        Assert.Equal("B", Target(graph, steps[count / 2]));
    }

    [Fact]
    public void Reactive_expressions_list_control_calls_before_the_optional_operand()
    {
        var compilation = Ok(Prog("probe.Check();", "Probe probe;", """
            type Probe {
                bool output;
                bool Start() { return true; }
                bool Stop() { return false; }
                bool Level() { return true; }
                void Done() {}
                void Check() {
                    output = repeat(Level(), 2) triggered rising(Start()) until Stop();
                    output = pulse(1s) | blink(1s) | repeat(Level(), 0);
                    on repeat(every(1s), 2) Done();
                }
            }
            """));
        var graph = compilation.Dependencies!;
        var check = DependencySequence.Build(compilation, graph).Single(body => body.OwnerId.Contains("Check")).Steps;
        Assert.Equal(["Start", "Stop"], check.Take(2).Select(step => Target(graph, step)));
        Assert.Equal("While active", check[2].Label);
        Assert.Equal("While the repetition is not finished", check[2].Steps![0].Label);
        Assert.Equal("Level", Target(graph, check[2].Steps![0].Steps![0]));
        Assert.Equal("Trigger", Assert.Single(check.Skip(3)).Label);
    }

    [Fact]
    public void Reactive_phases_and_the_input_of_hold_keep_their_calls()
    {
        var compilation = Ok(Prog("probe.Check();", "Probe probe;", """
            type Probe {
                bool output;
                bool First() { return true; }
                bool Second() { return true; }
                bool Input() { return true; }
                void Check() {
                    signal w = repeat(First(), 2) then delay(1s) then repeat(Second(), 1);
                    output = w.Active;
                    output = hold(Input(), 1s);
                }
            }
            """));
        var graph = compilation.Dependencies!;
        var check = DependencySequence.Build(compilation, graph).Single(body => body.OwnerId.Contains("Check")).Steps;
        Assert.Equal(["While phase 1 is current", "While phase 3 is current"], check.Take(2).Select(step => step.Label));
        Assert.Equal("Input", Target(graph, check[2]));
    }

    [Fact]
    public void Preserves_source_argument_order_then_choice_and_loop_phases()
    {
        var compilation = Ok(Prog("""
            Combine(b: Second(), a: First());
            if (Ready()) {
                for (int i = First(); Ready(); i = Second()) {
                    if (Ready()) continue;
                    Work();
                }
            } else {
                Other();
                return;
            }
            """, """
            int First() { return 1; }
            int Second() { return 2; }
            bool Ready() { return true; }
            void Combine(int a, int b) {}
            void Work() {}
            void Other() {}
            """));
        var graph = compilation.Dependencies!;
        var first = EntryBody(graph, DependencySequence.Build(compilation, graph));
        Assert.Equal(["Second", "First", "Combine", "Ready"], first.Take(4).Select(step => Target(graph, step)));
        Assert.Equal("Combine(b: Second(), a: First())", first[2].Label);
        var branch = first[4];
        Assert.Equal("choice", branch.Kind);
        Assert.Equal("If", branch.Label);
        Assert.Equal("Ready()", branch.Condition);
        Assert.Equal(["Then", "Else"], branch.Steps!.Select(step => step.Label));
        var loopBranch = branch.Steps![0].Steps!;
        Assert.Equal("First", Target(graph, loopBranch[0]));
        var loop = loopBranch[1];
        Assert.Equal("loop", loop.Kind);
        Assert.Equal("For", loop.Label);
        Assert.Equal("Ready()", loop.Condition);
        Assert.Equal(["Test before each iteration", "Body if the test passes", "Iteration update"],
            loop.Steps!.Select(step => step.Label));
        var body = loop.Steps![1].Steps!;
        Assert.Equal("Ready", Target(graph, body[0]));
        Assert.Equal("continue", body[1].Steps![0].Steps![0].Kind);
        Assert.Equal("Work", Target(graph, body[2]));
        Assert.Equal("Second", Target(graph, Assert.Single(loop.Steps[2].Steps!)));
        Assert.Equal("return", branch.Steps[1].Steps![1].Kind);
    }

    [Fact]
    public void Emits_instance_dispatch_and_handler_order_for_a_consumable_event()
    {
        var compilation = Ok(Prog("""
            bool consumed = item.Trigger();
            """, """
            Item item;
            on item.Offered { return false; }
            on item.Offered { return true; }
            """, """
            type Item {
                event bool Offered;
                bool Trigger() { return emit Offered(); }
            }
            """));
        var graph = compilation.Dependencies!;
        var bodies = DependencySequence.Build(compilation, graph);
        var emitted = Assert.Single(graph.Nodes, node => node.Kind == "event");
        var steps = Assert.Single(bodies, body => body.OwnerId == emitted.Id).Steps;
        var edges = steps.Select(step => graph.Edges.Single(edge => edge.Id == Assert.Single(step.EdgeIds!))).ToArray();
        Assert.Equal([0, 1], edges.Select(edge => edge.Order));
        Assert.False(edges[0].Conditional);
        Assert.True(edges[1].Conditional);
        Assert.Contains("consumed", steps[1].Label);
        var trigger = Assert.Single(bodies, body => body.OwnerId == "method:Item.Trigger");
        Assert.Equal("emit", Assert.Single(graph.Edges, e => e.SiteId == trigger.Steps[0].SiteId).Kind);
    }

    [Fact]
    public void One_interface_interaction_keeps_all_compiler_targets_at_the_same_site()
    {
        var compilation = Ok(Prog("ref IStep target = runner.targets[index]; target.Step();", """
            One a;
            Two b;
            Runner runner = { targets = [a, b] };
            int index;
            """, """
            interface IStep { void Step(); }
            type One : IStep { void Step() {} }
            type Two : IStep { void Step() {} }
            type Runner { ref IStep[2] targets; }
            """));
        var graph = compilation.Dependencies!;
        var interaction = Assert.Single(EntryBody(graph, DependencySequence.Build(compilation, graph)));
        Assert.Equal("interaction", interaction.Kind);
        var alternatives = graph.Edges.Where(edge => edge.SiteId == interaction.SiteId).ToArray();
        Assert.Equal(["method:P.a/Step", "method:P.b/Step"], alternatives.Select(edge => edge.To));
        Assert.All(alternatives, edge => Assert.True(edge.Possible));
    }

    [Fact]
    public void Sequence_bodies_remain_available_on_a_reported_cycle()
    {
        var compilation = Compile(Prog("Takt();"));
        var graph = compilation.Dependencies!;
        Assert.Single(graph.Cycles);
        Assert.Equal("Takt", Target(graph, Assert.Single(EntryBody(graph, DependencySequence.Build(compilation, graph)))));
    }

    [Fact]
    public void Short_circuit_switch_and_do_while_preserve_their_control_transitions()
    {
        var compilation = Ok(Prog("""
            if (TestA() && TestB()) {
                switch (Select()) {
                    case 1: Work(); nobreak;
                    default: break;
                }
            }
            do { Work(); } while (TestA());
            """, """
            bool TestA() { return true; }
            bool TestB() { return true; }
            int Select() { return 1; }
            void Work() {}
            """));
        var graph = compilation.Dependencies!;
        var body = EntryBody(graph, DependencySequence.Build(compilation, graph));
        Assert.Equal("TestA", Target(graph, body[0]));
        Assert.Equal("optional", body[1].Kind);
        Assert.Equal("If true", body[1].Label);
        Assert.Equal("TestA()", body[1].Condition);
        Assert.Equal("TestA() && TestB()", body[2].Condition);
        Assert.Equal("TestB", Target(graph, Assert.Single(body[1].Steps!)));

        var whenTrue = body[2].Steps![0].Steps!;
        Assert.Equal("Select", Target(graph, whenTrue[0]));
        var cases = whenTrue[1].Steps!;
        Assert.Equal("case", cases[0].Kind);
        Assert.Equal("fallthrough", cases[0].Steps![1].Kind);
        Assert.Equal("break", Assert.Single(cases[1].Steps!).Kind);

        var loop = body[3];
        Assert.Equal("loop", loop.Kind);
        Assert.Equal("Work", Target(graph, Assert.Single(loop.Steps![0].Steps!)));
        Assert.Equal("TestA", Target(graph, Assert.Single(loop.Steps[1].Steps!)));
    }

    [Fact]
    public void Foreach_header_and_else_if_chain_preserve_their_tests_and_transfers()
    {
        var compilation = Ok(Prog("""
            foreach (ref IZone zone in group.zones) {
                if (zone.IsOn()) continue;
                else if (Ready()) break;
                else if (Again()) return;
                else Work();
            }
            """, """
            Zone a;
            Group group = { zones = [a] };
            bool Ready() { return true; }
            bool Again() { return false; }
            void Work() {}
            """, """
            interface IZone { bool IsOn(); }
            type Zone : IZone { bool IsOn() { return true; } }
            type Group { ref IZone[1] zones; }
            """));
        var graph = compilation.Dependencies!;
        var loop = Assert.Single(EntryBody(graph, DependencySequence.Build(compilation, graph)));
        Assert.Equal("foreach (ref IZone zone in group.zones)", loop.Label);
        Assert.Equal("zone.IsOn()", loop.Steps![0].Label);
        var choice = loop.Steps[1];
        Assert.Equal("zone.IsOn()", choice.Condition);
        Assert.Equal(["branch", "elseIf", "elseIf", "branch"], choice.Steps!.Select(step => step.Kind));
        Assert.Equal("continue", Assert.Single(choice.Steps![0].Steps!).Kind);
        Assert.Equal("Ready()", choice.Steps[1].Condition);
        Assert.Equal("Ready", Target(graph, choice.Steps[1].Steps![0]));
        Assert.Equal("break", Assert.Single(choice.Steps[1].Steps![1].Steps!).Kind);
        Assert.Equal("Again", Target(graph, choice.Steps[2].Steps![0]));
        Assert.Equal("return", Assert.Single(choice.Steps[2].Steps![1].Steps!).Kind);
        Assert.Equal("Work", Target(graph, Assert.Single(choice.Steps[3].Steps!)));
    }

    [Fact]
    public void Transfers_omit_unreachable_continuations_in_the_sequence()
    {
        var compilation = Ok(Prog("""
            do { break; } while (Ready());
            for (int i = 0; Ready(); i = Next()) { break; }
            if (Ready()) return;
            else return;
            Work();
            """, """
            bool Ready() { return true; }
            int Next() { return 1; }
            void Work() {}
            """));
        var graph = compilation.Dependencies!;
        var sequence = EntryBody(graph, DependencySequence.Build(compilation, graph));
        var doLoop = sequence[0];
        Assert.Equal("break", Assert.Single(Assert.Single(doLoop.Steps!).Steps!).Kind);
        Assert.DoesNotContain(sequence[1].Steps!, step => step.Label == "Iteration update");
        Assert.Equal("Ready", Target(graph, sequence[2]));
        Assert.Equal(4, sequence.Count);
        Assert.Equal(2, sequence[3].Steps!.Count(step => step.Steps?.Single().Kind == "return"));
    }

    private static IReadOnlyList<DependencySequenceStep> EntryBody(DependencyGraph graph, IReadOnlyList<DependencySequenceBody> bodies)
    {
        var entry = Assert.Single(graph.EntryPoints);
        var caller = Assert.Single(graph.Nodes, node => node.Id == entry.NodeId);
        return Assert.Single(bodies, body => body.OwnerId == caller.DeclarationId).Steps;
    }

    private static string Target(DependencyGraph graph, DependencySequenceStep step)
    {
        Assert.Equal("interaction", step.Kind);
        var edge = Assert.Single(graph.Edges, edge => edge.SiteId == step.SiteId);
        return Assert.Single(graph.Nodes, node => node.Id == edge.To).Name;
    }
}
