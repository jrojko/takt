using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class StaticEventSourceTests : SemanticTestBase
{
    private const string Components = """
        type Sensor
        {
            int reading;
            event Report;
            event bool Offer;
            void Send() { emit Report(); }
            bool SendOffer() { return emit Offer(); }
        }
        type Rack
        {
            Sensor main;
            Sensor[2] channels;
        }
        """;

    [Fact]
    public void Nested_and_indexed_sources_dispatch_to_exact_instances_in_declaration_order()
    {
        var compilation = Ok(Prog("""
            rack.main.Send();
            accepted = racks[First].channels[1].SendOffer();
            """, """
            const int First = 0;
            Rack rack;
            Rack[2] racks;
            Sensor[6] grid;
            bool accepted;
            int reports;
            on rack.main.Report reports = reports + 1;
            on racks[First].channels[1].Offer { return false; }
            on racks[1].main.Offer { return false; }
            on racks[0].channels[1 + 0].Offer { return true; }
            on grid[5].Offer { return false; }
            """, Components));
        var result = XProBackend.Build(compilation, "StaticEventSources", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("__root~racks[0]~channels[1]", result.Text);
        Assert.Contains("__root~grid[5]", result.Text);

        var report = result.Module!.Functions.Single(f => f.Name == "Sensor.Send");
        var reportGuard = Assert.Single(report.Body.OfType<IrJumpIfFalse>());
        Assert.Equal("__root.rack.main", SourcePath(reportGuard));

        var offer = result.Module.Functions.Single(f => f.Name == "Sensor.SendOffer");
        var instanceGuards = offer.Body.OfType<IrJumpIfFalse>().Where(j => j.Condition is IrBinary).ToArray();
        Assert.Equal(new[] { "__root.racks[0].channels[1]", "__root.racks[1].main",
            "__root.racks[0].channels[1]", "__root.grid[5]" }, instanceGuards.Select(SourcePath));
        var handlers = offer.Body.OfType<IrJumpIfFalse>().Select(j => j.Condition).OfType<IrCall>();
        Assert.Equal(new[] { "P.<event>.racks.<index0>.channels.<index1>.Offer.0",
            "P.<event>.racks.<index1>.main.Offer.0", "P.<event>.racks.<index0>.channels.<index1>.Offer.1",
            "P.<event>.grid.<index5>.Offer.0" }, handlers.Select(call => call.Function));
    }

    [Fact]
    public void Event_source_paths_reject_dynamic_and_out_of_range_indices()
    {
        Expect(Prog("", "Sensor[2] sensors; int i; on sensors[i].Report { }", Components), "TK2050", "sensors[i]");
        Expect(Prog("", "Sensor[2] sensors; on sensors[2].Report { }", Components), "TK2018", "2].Report");
    }

    [Fact]
    public void Nested_event_sources_remain_in_the_call_graph()
    {
        var compilation = Compile(Prog("", "Rack rack; on rack.main.Report rack.main.Send();", Components));
        Assert.Contains(compilation.Diagnostics, d => d.Code == "TK4009");
    }

    private const string Wired = """
        interface ISource
        {
            event Report;
            event bool Offer(int code);
        }
        type Sensor : ISource
        {
            event Report;
            event bool Offer(int number);
            void Send() { emit Report(); }
            bool SendOffer() { return emit Offer(1); }
        }
        type Meter : ISource
        {
            event Report;
            event bool Offer(int code);
            void Send() { emit Report(); }
        }
        type Panel
        {
            ref Sensor direct;
            ref ISource contract;
            ref ISource[] list;
        }
        type Relay { ref Sensor next; }
        type Hop { ref Relay via; }
        type Room
        {
            Sensor own;
            Panel panel = { direct = &own, contract = &own, list = [&own] };
        }
        """;

    [Fact]
    public void Sources_through_references_resolve_to_the_bound_instance_in_declaration_order()
    {
        var compilation = Ok(Prog("sensor.Send(); meter.Send();", """
            Sensor sensor;
            Meter meter;
            Panel panel = { direct = &sensor, contract = &meter, list = [&sensor, &meter] };
            Relay relay = { next = &panel.direct };
            Hop hop = { via = &relay };
            Room[2] rooms;
            int n;
            on sensor.Report n = 1;
            on panel.direct.Report n = 2;
            on panel.list[0].Report n = 3;
            on hop.via.next.Report n = 4;
            on panel.contract.Report n = 5;
            on panel.list[1].Report n = 6;
            on rooms[1].panel.direct.Report n = 7;
            on rooms[1].panel.contract.Report n = 8;
            on rooms[1].panel.list[0].Report n = 9;
            on rooms[1].own.Report n = 10;
            on panel.contract.Offer(int value) { return value > 0; }
            """, Wired));
        var result = XProBackend.Build(compilation, "ReferenceEventSources", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        string[] Guards(string method) => result.Module!.Functions.Single(f => f.Name == method)
            .Body.OfType<IrJumpIfFalse>().Where(j => j.Condition is IrBinary).Select(SourcePath).ToArray();
        string[] Handlers(string method) => result.Module!.Functions.Single(f => f.Name == method)
            .Body.OfType<IrEval>().Select(e => e.Expression).OfType<IrCall>().Select(c => c.Function).ToArray();

        Assert.Equal(new[] { "__root.sensor", "__root.sensor", "__root.sensor", "__root.sensor",
            "__root.rooms[1].own", "__root.rooms[1].own", "__root.rooms[1].own", "__root.rooms[1].own" }, Guards("Sensor.Send"));
        Assert.Equal(new[] { "P.<event>.sensor.Report.0", "P.<event>.panel.direct.Report.0",
            "P.<event>.panel.list.<index0>.Report.0", "P.<event>.hop.via.next.Report.0",
            "P.<event>.rooms.<index1>.panel.direct.Report.0", "P.<event>.rooms.<index1>.panel.contract.Report.0",
            "P.<event>.rooms.<index1>.panel.list.<index0>.Report.0", "P.<event>.rooms.<index1>.own.Report.0" },
            Handlers("Sensor.Send"));
        Assert.Equal(new[] { "__root.meter", "__root.meter" }, Guards("Meter.Send"));
        Assert.Equal(new[] { "P.<event>.panel.contract.Report.0", "P.<event>.panel.list.<index1>.Report.0" },
            Handlers("Meter.Send"));

        // E09: the graph lists the handlers under the concrete instance, whatever path was written.
        var graph = compilation.Dependencies!;
        Assert.Contains(graph.Nodes, node => node.Name == "on P.meter.Report #2");
        Assert.Contains(graph.Nodes, node => node.Name == "on P.rooms[1].own.Report #4");
        Assert.Contains(graph.Nodes, node => node.Id == "event:ISource.Report" && node.Kind == "event");
    }

    [Theory]
    [InlineData("type S : I { }", "TK2101")]
    [InlineData("type S : I { void Changed(int v) { } }", "TK2101")]
    [InlineData("type S : I { event Changed; }", "TK2102")]
    [InlineData("type S : I { event bool Changed(int v); }", "TK2102")]
    [InlineData("type S : I { event Changed(float v); }", "TK2102")]
    public void Implementations_must_declare_the_interface_events(string type, string code)
    {
        var compilation = Compile(Prog("", "", "interface I { event Changed(int v); } " + type));
        Assert.Equal(code, Assert.Single(compilation.Diagnostics).Code);
    }

    [Theory]
    [InlineData("interface I { event A; event A; }", "TK1001")]
    [InlineData("interface I { void A(); event A; }", "TK1001")]
    [InlineData("interface I { event A(ref int v); }", "TK2050")]
    [InlineData("interface I { [Conditional(\"X\")] event A; }", "TK5002")]
    public void Interface_event_declarations_are_checked(string top, string code) =>
        Assert.Contains(Compile(Prog("", "", top)).Diagnostics, d => d.Code == code);

    private const string Bound = "Panel panel = { direct = &s, contract = &s, list = [&s] }; ";

    [Theory]
    [InlineData(Bound + "on panel.list[1].Report { }", "TK2050")]
    [InlineData(Bound + "on panel.contract.Missing { }", "TK2050")]
    [InlineData(Bound + "on panel.contract.Offer { return true; }", "TK2050")]
    [InlineData(Bound + "int i; on panel.list[i].Report { }", "TK2050")]
    [InlineData(Bound + "void Raise() { panel.contract.Report(); }", "TK2050")]
    [InlineData("Panel panel; on panel.direct.Report { }", "TK3001")]
    public void Invalid_reference_sources_are_reported(string members, string code) =>
        Assert.Contains(Compile(Prog("", "Sensor s; " + members, Wired)).Diagnostics, d => d.Code == code);

    /// <summary>Static event bindings rely on this: a reference is bound exactly once, with constant indices.</summary>
    [Theory]
    [InlineData("Panel other = { direct = &many[i], contract = &a, list = [&a] };", "", "TK3002")]
    [InlineData("Panel other = { contract = &a, list = [&a] };", "", "TK3001")]
    [InlineData("", "panel.direct = b;", "TK2")]
    [InlineData("", "panel.direct = &b;", "TK2")]
    [InlineData("", "panel.contract = b;", "TK3014")]
    [InlineData("", "panel.list[0] = b;", "TK3014")]
    [InlineData("", "(panel.contract, panel.list[0]) = (b, a);", "TK3014")]
    [InlineData("void Swap(ref Sensor target) { target = b; }", "Swap(ref panel.direct);", "TK2")]
    [InlineData("void Swap(ref ISource target) { target = b; }", "Swap(ref panel.contract);", "TK2")]
    [InlineData("", "foreach (ref ISource item in panel.list) item = b;", "TK3014")]
    public void References_are_bound_statically_and_never_rebound(string members, string body, string code)
    {
        var compilation = Compile(Prog(body,
            "Sensor a; Sensor b; Sensor[2] many; int i; Panel panel = { direct = &a, contract = &a, list = [&a] }; " + members,
            Wired));
        Assert.Contains(compilation.Diagnostics, d => d.IsError && d.Code.StartsWith(code, StringComparison.Ordinal));
    }

    [Fact]
    public void A_reference_source_cannot_bind_an_exported_component() =>
        Assert.Contains(Compile(Prog("", "Exported e; Holder h = { target = &e }; on h.target.Report { }", """
            [IecExport] type Exported { event Report; void Takt() { } }
            type Holder { ref Exported target; }
            """)).Diagnostics, d => d.Code == "TK2050");

    [Fact]
    public void Handlers_bound_through_an_interface_take_part_in_cycle_analysis() =>
        Assert.Contains(Compile(Prog("",
            "Sensor a; Panel panel = { direct = &a, contract = &a, list = [&a] }; on panel.contract.Report a.Send();",
            Wired)).Diagnostics, d => d.Code == "TK4009");

    private static string SourcePath(IrJumpIfFalse guard)
    {
        var match = Assert.IsType<IrBinary>(guard.Condition);
        Assert.Equal(IrBinaryOp.Eq, match.Op);
        Assert.IsType<IrThisPlace>(Assert.IsType<IrAddressOf>(match.Left).Place);
        return FormatPlace(Assert.IsType<IrAddressOf>(match.Right).Place);

        static string FormatPlace(IrPlace place) => place switch
        {
            IrRootPlace => "__root",
            IrFieldPlace field => $"{FormatPlace(field.Base)}.{field.Field}",
            IrElementPlace element => $"{FormatPlace(element.Array)}[{Assert.IsType<IrConst>(element.Index).Value}]",
            _ => throw new InvalidOperationException(place.ToString()),
        };
    }
}
