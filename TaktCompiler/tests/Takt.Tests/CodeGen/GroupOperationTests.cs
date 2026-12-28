using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Compiler.Symbols;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Bulk operations: A06 (real extrema), A11/A13/A14 (groups as components), A15 and A17.</summary>
public class GroupOperationTests : SemanticTestBase
{
    private const string Lighting = """
        interface ILighting
        {
            void SetOn(bool on);
            [Aggregate(any)] bool IsOn();
            [Aggregate(max)] byte Level();
        }
        interface ISwitch
        {
            void SetOn(bool on);
            [Aggregate(all)] bool IsOn();
        }
        type Lamp : ILighting
        {
            bool on;
            void SetOn(bool value) { on = value; }
            bool IsOn() { return on; }
            byte Level() { return 1; }
        }
        type Room
        {
            ref ILighting[] items;
        }
        type Remote
        {
            ref ILighting target;
            void Apply() { target.SetOn(!target.IsOn()); }
        }
        type Button
        {
            event Changed(bool state);
            event bool Offer;
            void Takt() { emit Changed(true); emit Offer(); }
        }
        """;

    private static string Build(string source, string target = "F2")
    {
        var compilation = Compile(source, options: target == "K" ? new() { Target = TargetPlatform.K } : null);
        Assert.True(compilation.Diagnostics.Count == 0, string.Join("\n", compilation.Diagnostics));
        var result = XProBackend.Build(compilation, "Groups", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Text!;
    }

    private static string Hierarchy => Prog("""
            house.SetOn(true);
            state = house.IsOn();
            level = house.Level();
            ref ILighting local = &hall;
            local.SetOn(state);
            remote.Apply();
            """, """
            Lamp[2] kitchen;
            Lamp[3] hall;
            Lamp single;
            Room room = { items = [&hall[0], &single] };
            ref ILighting kitchenGroup = &kitchen;
            ref ILighting[] ground = [&kitchenGroup, &room.items, &single];
            ref ILighting house = &ground;
            Remote remote = { target = &house };
            bool state;
            byte level;
            """, Lighting);

    [Theory]
    [InlineData("F2")]
    [InlineData("K")]
    public void Arrays_become_references_without_data_of_their_own(string target)
    {
        var text = Build(Hierarchy, target);
        Assert.Contains("__indx(V_group_ILighting_Lamp_2_SetOn)", text);
        Assert.Contains("__indx(V_group_ILighting_ILighting_ref_slice_IsOn)", text);
        Assert.Contains("LEAX kitchen", text);
        // A generated type must precede every __indx of its entries: the assembler resolves it backwards only.
        Assert.True(text.IndexOf("V_group_ILighting_Lamp_2_SetOn:", StringComparison.Ordinal)
            < text.IndexOf("__indx(V_group_ILighting_Lamp_2_SetOn)", StringComparison.Ordinal));
    }

    [Fact]
    public void One_adapter_serves_every_array_of_the_same_shape()
    {
        var compilation = Ok(Prog("", """
            Lamp[2] first;
            Lamp[2] second;
            Remote a = { target = &first };
            Remote b = { target = &second };
            """, Lighting));
        Assert.Single(compilation.Types.OfType<ComponentTypeSymbol>(), t => t.Name.StartsWith("<group.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[Aggregate(avg)] int V();", "group of groups")]
    [InlineData("[Aggregate(none)] bool V();", "group of groups")]
    [InlineData("[Aggregate(first)] bool V();", "requires one of")]
    [InlineData("[Aggregate] bool V();", "requires one of")]
    [InlineData("[Aggregate(any)] void V();", "requires a result")]
    [InlineData("[Aggregate(any)] int V();", "requires a bool result")]
    [InlineData("[Aggregate(sum)] byte V();", "requires an int, uint, float or double result")]
    [InlineData("[Aggregate(max)] bool V();", "requires a numeric result")]
    public void Aggregate_contracts_are_checked_at_the_declaration(string member, string reason)
    {
        var diagnostic = Expect(Prog("", "", "interface I { " + member + " }"), "TK2103", "Aggregate");
        Assert.Contains(reason, diagnostic.Message);
    }

    [Fact]
    public void Aggregate_is_allowed_only_on_interface_methods()
    {
        Expect(Prog("", "", "type T { [Aggregate(any)] bool V() { return true; } }"), "TK5002", "Aggregate");
    }

    [Theory]
    [InlineData("bool V();", "has no [Aggregate]")]
    [InlineData("void V(ref int x);", "ref or out parameter")]
    public void Conversion_needs_a_complete_contract(string member, string reason)
    {
        var body = member.StartsWith("bool", StringComparison.Ordinal) ? "{ return true; }" : "{ }";
        var types = $"interface I {{ {member} }} type T : I {{ {member.TrimEnd(';')} {body} }} type U {{ ref I x; }}";
        var diagnostic = Expect(Prog("", "T[2] items; U u = { x = &items };", types), "TK2104", "items };");
        Assert.Contains(reason, diagnostic.Message);
    }

    [Theory]
    [InlineData("ref ILighting[] none = []; ref ILighting all = &none;", true)]
    [InlineData("ref ILighting[] none = []; ref ILighting[] outer = [&none];", true)]
    [InlineData("Room empty = { items = [] }; Remote r = { target = &empty.items };", true)]
    [InlineData("Lamp[1] some; ref ILighting all = &some;", false)]
    public void Empty_group_with_an_extremum_is_rejected(string members, bool rejected)
    {
        var compilation = Compile(Prog("", members, Lighting));
        Assert.Equal(rejected, compilation.Diagnostics.Any(d => d.Code == "TK2105"));
        Assert.All(compilation.Diagnostics, d => Assert.Equal("TK2105", d.Code));
    }

    [Fact]
    public void A_group_containing_its_user_is_recursion()
    {
        var types = Lighting + """
            type Relay : ILighting
            {
                ref ILighting next;
                void SetOn(bool value) { next.SetOn(value); }
                bool IsOn() { return false; }
                byte Level() { return 0; }
            }
            """;
        var compilation = Compile(Prog("all.SetOn(true);", """
            Relay[1] relays = [{ next = &lamps }];
            Lamp[2] lamps;
            """, types));
        Assert.DoesNotContain(compilation.Diagnostics, d => d.Code == "TK4009");

        var cycle = Compile(Prog("first.SetOn(true);", """
            Room second = { items = [&first] };
            Relay first = { next = &second.items };
            """, types));
        Assert.Contains(cycle.Diagnostics, d => d.Code == "TK4009");
    }

    [Fact]
    public void Nested_groups_of_one_shape_are_not_recursion()
    {
        var types = Lighting + """
            type Zone : ILighting
            {
                ref ILighting[] parts;
                void SetOn(bool value) { ref ILighting all = &parts; all.SetOn(value); }
                bool IsOn() { ref ILighting all = &parts; return all.IsOn(); }
                byte Level() { ref ILighting all = &parts; return all.Level(); }
            }
            """;
        Build(Prog("outer.SetOn(true); state = outer.IsOn(); level = outer.Level();", """
            Lamp lamp;
            Zone inner = { parts = [&lamp] };
            Zone outer = { parts = [&inner] };
            bool state;
            byte level;
            """, types));
    }

    [Fact]
    public void A_group_adds_one_level_to_the_call_depth()
    {
        var compilation = Ok(Prog("all.SetOn(true);", "Lamp[2] lamps; ref ILighting all = &lamps;", Lighting));
        Assert.Contains(compilation.Dependencies!.Edges, e => e.To.Contains("lamps<ILighting>/SetOn", StringComparison.Ordinal));
        Assert.Contains(compilation.Dependencies!.Edges, e => e.From.Contains("lamps<ILighting>/SetOn", StringComparison.Ordinal)
            && e.To.Contains("lamps[1]/SetOn", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ref ILighting x; ", "TK4013", "x; ")]
    [InlineData("Lamp one; ref Lamp x = &one;", "TK2106", "x = ")]
    [InlineData("int one; in int x = &one;", "TK2106", "x = ")]
    [InlineData("ref ILighting x = &later; ref ILighting[] later = [];", "TK3009", "later; ref")]
    [InlineData("Lamp one; Remote r = { target = &x }; ref ILighting x = &one;", "TK3009", "x }")]
    [InlineData("ref ILighting x = &x;", "TK3009", "x;")]
    public void Program_references_bind_themselves_in_declaration_order(string members, string code, string at) =>
        Expect(Prog("", members, Lighting), code, at);

    [Fact]
    public void A_type_cannot_initialize_its_own_reference() =>
        Expect(Prog("", "", "interface I { } type A : I { } type T { A a; ref I x = &a; }"), "TK2106", "&a");

    [Theory]
    [InlineData("house = &single;")]
    [InlineData("ground[0] = &single;")]
    public void Bindings_stay_static(string statement)
    {
        var compilation = Compile(Prog(statement,
            "Lamp single; ref ILighting[] ground = [&single]; ref ILighting house = &ground;", Lighting));
        Assert.Contains(compilation.Diagnostics, d => d.IsError);
    }

    private static string Keys(string members, string body = "") => Prog(body, "Button[3] keys; Button one; int last; " + members, Lighting);

    [Theory]
    [InlineData("on one[int i].Changed(bool state) { }", "TK2050", "[int i]")]
    [InlineData("on keys[byte i].Changed(bool state) { }", "TK2050", "[byte i]")]
    [InlineData("on keys[int i].Changed { }", "TK2050", "Changed {")]
    [InlineData("ref ILighting[] none = []; on keys.Missing { }", "TK2050", "Missing")]
    public void Group_subscription_errors(string members, string code, string at) => Expect(Keys(members), code, at);

    [Fact]
    public void Group_subscription_rejects_an_instance_listed_twice()
    {
        var types = Lighting + " type Panel { ref Button[] keys; }";
        var diagnostic = Expect(Prog("", "Button one; Panel panel = { keys = [&one, &one] }; on panel.keys.Changed(bool s) { }", types),
            "TK2050", "panel.keys.Changed");
        Assert.Contains("more than once", diagnostic.Message);
    }

    [Fact]
    public void Group_subscription_passes_the_position_in_declaration_order()
    {
        var types = Lighting + " type Panel { ref Button[] keys; }";
        var compilation = Ok(Prog("one.Takt();", """
            Button[2] keys;
            Button one;
            Panel panel = { keys = [&one, &keys[1]] };
            Panel nobody = { keys = [] };
            int last;
            on keys[int i].Changed(bool state) { last = i; }
            on panel.keys[int j].Changed(bool state) { last = j; }
            on keys.Offer { return false; }
            on nobody.keys.Changed(bool state) { }
            """, types));
        var result = XProBackend.Build(compilation, "Keys", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var emitting = result.Module!.Functions.Single(f => f.Name == "Button.Takt");
        var calls = emitting.Body.Select(s => s is IrEval { Expression: IrCall c } ? c : (s as IrJumpIfFalse)?.Condition as IrCall)
            .OfType<IrCall>().ToArray();
        // Changed: keys[0], keys[1], then the two positions of panel.keys; Offer: one handler for each of the two keys.
        Assert.Equal(new long[] { 0, 1, 0, 1 }, calls.Where(c => c.Arguments.Length == 2)
            .Select(c => (long)((IrConst)c.Arguments[0]).Value!));
        Assert.Equal(2, calls.Count(c => c.Function.Contains("Offer", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_reference_to_a_group_raises_no_events()
    {
        var types = """
            interface ISource { event Report; }
            type Source : ISource { event Report; }
            """;
        var diagnostic = Expect(Prog("", "Source[2] sources; ref ISource all = &sources; on all.Report { }", types), "TK2050", "all.Report");
        Assert.Contains("whole group", diagnostic.Message);
    }

    [Theory]
    [InlineData("float", "min", true)]
    [InlineData("double", "max", true)]
    [InlineData("int", "min", false)]
    [InlineData("float", "sum", false)]
    public void Real_extrema_test_for_nan(string type, string operation, bool tested)
    {
        var compilation = Ok(Prog($"result = {operation}(cells.value);", $"Cell[3] cells; {type} result;", $"type Cell {{ {type} value; }}"));
        var result = XProBackend.Build(compilation, "Extrema", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(tested, (result.Text!.Contains("NaN has nonzero significand", StringComparison.Ordinal) || result.Text!.Contains("NaN: above the bits of infinity", StringComparison.Ordinal)));
    }
}
