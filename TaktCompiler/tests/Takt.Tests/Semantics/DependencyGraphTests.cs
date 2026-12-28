using Takt.Compiler;

namespace Takt.Tests.Semantics;

public sealed class DependencyGraphTests : SemanticTestBase
{
    private const string Sensor = """
        type Sensor {
            event Changed;
            void Update() { emit Changed(); }
        }
        """;

    [Fact]
    public void Subscriptions_use_exact_instances_and_only_contribute_one_handler_frame_at_a_time()
    {
        var compilation = Ok(Prog("a.Update(); a.Update();", """
            Sensor a;
            Sensor b;
            on a.Changed b.Update();
            on a.Changed b.Update();
            on a.Changed b.Update();
            """, Sensor));
        var graph = compilation.Dependencies!;
        Assert.Empty(graph.Cycles);
        var events = graph.Nodes.Where(node => node.Kind == "event").ToArray();
        Assert.Equal(2, events.Length);
        Assert.Equal(events[0].DeclarationId, events[1].DeclarationId);
        Assert.NotEqual(events[0].Id, events[1].Id);
        var subscriptions = graph.Edges.Where(edge => edge.Kind == "handler").ToArray();
        Assert.Equal([0, 1, 2], subscriptions.Select(edge => edge.Order!.Value));
        Assert.All(subscriptions, edge => Assert.Equal(events[0].Id, edge.From));
        Assert.Equal(4, Assert.Single(graph.DepthResults).KnownFrames);
        var entry = Assert.Single(graph.EntryPoints);
        var sites = graph.Edges.Where(edge => edge.From == entry.NodeId && edge.Kind == "call").ToArray();
        Assert.Equal(2, sites.Length);
        Assert.NotEqual(sites[0].Source, sites[1].Source);
    }

    [Fact]
    public void Event_cycle_contains_each_step_and_reports_one_closed_path()
    {
        var compilation = Compile(Prog("a.Update();", """
            Sensor a;
            Sensor b;
            on a.Changed b.Update();
            on b.Changed a.Update();
            """, Sensor));
        Assert.Equal("TK4009", Assert.Single(compilation.Diagnostics).Code);
        var graph = compilation.Dependencies!;
        var cycle = Assert.Single(graph.Cycles);
        var edges = cycle.EdgeIds.Select(id => graph.Edges.Single(edge => edge.Id == id)).ToArray();
        Assert.Equal(6, edges.Length);
        foreach (var kind in new[] { "emit", "handler", "call" })
            Assert.Equal(2, edges.Count(edge => edge.Kind == kind));
        for (var i = 0; i < edges.Length; i++)
        {
            Assert.Equal(edges[i].To, edges[(i + 1) % edges.Length].From);
            Assert.True(edges[i].Source.Length > 0);
        }
    }

    [Fact]
    public void Unreachable_branch_is_ignored_and_runtime_branch_marks_potential_cycle()
    {
        var compilation = Compile(Prog("A();", """
            bool condition;
            void A() { if (condition) A(); }
            void B() { if (false) B(); }
            """));
        var graph = compilation.Dependencies!;
        Assert.True(Assert.Single(graph.Cycles).Potential);
        Assert.Equal("potentialCycle", Assert.Single(graph.Diagnostics).Classification);
    }

    [Fact]
    public void Structural_back_reference_does_not_connect_the_execution_graph()
    {
        var compilation = Ok(Prog("a.Takt();", """
            Item a = { other = b };
            Item b = { other = a };
            """, """
            interface I { void Takt(); }
            type Item : I {
                ref I other;
                void Takt() {}
            }
            """));
        var graph = compilation.Dependencies!;
        Assert.Empty(graph.Cycles);
        var references = graph.Edges.Where(edge => edge.Kind == "reference").ToArray();
        Assert.Equal(2, references.Length);
        Assert.Equal(references[0].From, references[1].To);
        Assert.Equal(references[1].From, references[0].To);
    }

    [Fact]
    public void Dispatch_resolves_port_and_ref_local_and_expands_dynamic_array()
    {
        var compilation = Ok(Prog("runner.Takt();", """
            First a;
            Second b;
            Runner runner = { targets = [a, b] };
            """, """
            interface I { void Step(); }
            type First : I { void Step() {} }
            type Second : I { void Step() {} }
            type Runner {
                ref I[2] targets;
                int selected;
                void Takt() { ref I target = targets[selected]; target.Step(); }
            }
            """));
        var graph = compilation.Dependencies!;
        var targets = graph.Edges.Where(edge => edge.Kind == "indirectCall").ToArray();
        Assert.Equal(2, targets.Length);
        Assert.All(targets, edge => Assert.True(edge.Possible));
        Assert.Equal(["method:P.a/Step", "method:P.b/Step"], targets.Select(edge => edge.To));
        Assert.Equal(targets[0].SiteId, targets[1].SiteId);
    }

    [Fact]
    public void External_targets_are_case_folded_and_make_the_depth_incomplete()
    {
        var compilation = Compile(Prog("""
            t(IN: true, PT: 20ms);
            T(IN: false, PT: 20ms);
            bad = IS_INVALID_REAL(1.5);
            bad = is_invalid_real(1.5);
            """, "TON t; TON T; bool bad;"));
        var graph = compilation.Dependencies!;
        Assert.Equal(2, graph.Nodes.Count(node => node.Kind == "stFunctionBlock" && node.Opaque));
        var function = Assert.Single(graph.Nodes, node => node.Kind == "stFunction");
        Assert.Equal(2, graph.Edges.Count(edge => edge.To == function.Id));
        Assert.False(graph.IsComplete);
        Assert.False(Assert.Single(graph.DepthResults).Complete);
        Assert.Contains(graph.Diagnostics, message => message.Diagnostic.Code == "TK4027");
    }

    [Theory]
    [InlineData(17, false)]
    [InlineData(18, true)]
    public void Checks_the_measured_frame_limit(int frames, bool error)
    {
        var methods = string.Join(" ", Enumerable.Range(1, frames - 1).Select(i =>
            $"void M{i}() {{ {(i + 1 == frames ? "" : $"M{i + 1}();")} }}"));
        var compilation = Compile(Prog("M1();", methods), options: new CompilationOptions(TargetPlatform.F2));
        var depth = Assert.Single(compilation.Dependencies!.DepthResults);
        Assert.Equal(frames, depth.KnownFrames);
        Assert.Equal(frames - 1, depth.EdgeIds.Length);
        Assert.Equal(error, compilation.Diagnostics.Any(diagnostic => diagnostic.Code == "TK4010"));
    }
}
