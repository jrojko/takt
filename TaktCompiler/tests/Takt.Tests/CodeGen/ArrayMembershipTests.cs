using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class ArrayMembershipTests : SemanticTestBase
{
    [Fact]
    public void Array_membership_uses_equality_types_and_requires_an_array()
    {
        Expect(Prog("bool match = 0 in true;"), "TK2064", "true;");
        Expect(Prog("bool match = 0 in flags;", "bool[2] flags;"), "TK2002", "0 in");
        Expect(Prog("bool match = 0 in items;", "Item[2] items;", "struct Item { int value; }"), "TK2064", "items;", 2);
    }

    [Fact]
    public void Array_membership_walks_fixed_and_bound_arrays_and_skips_the_rest_after_a_match()
    {
        var compilation = Ok(Prog("""
            bool found = Read() in modes;
            bool inMatrix = 7 in matrix;
            bool inEmpty = group.Contains();
            """, """
            Mode[2] modes;
            short[1..2, 4..5] matrix;
            Group group = { values = [] };
            Mode Read() { return Mode.Night; }
            """, """
            enum Mode { Auto, Night }
            type Group { ref bool[] values; bool Contains() { return true in values; } }
            """));
        var result = XProBackend.Build(compilation, "ArrayMembership", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var read = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Read" });
        var check = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary { Op: IrBinaryOp.Eq } equal
            && equal.Left == new IrLoad(read.Target));
        var bound = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Lt, Right: IrConst { Value: 2L } });
        Assert.True(body.IndexOf(read) < body.IndexOf(bound) && body.IndexOf(bound) < body.IndexOf(check));
        Assert.Equal(new IrJump(bound.Target), body[body.IndexOf(check) + 2]);
        Assert.Contains(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Lt, Right: IrConst { Value: 4L } });

        var slice = result.Module.Functions.Single(f => f.Name == "Group.Contains").Body;
        var sliceBound = Assert.Single(slice.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Lt, Right: IrLoad { Place: IrFieldPlace { Field: "count" } } });
        var compare = Assert.Single(slice.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary { Op: IrBinaryOp.Eq });
        Assert.True(slice.IndexOf(sliceBound) < slice.IndexOf(compare));
        Assert.Contains(slice.Take(slice.IndexOf(sliceBound)).OfType<IrAssign>(), s => s.Value is IrConst { Value: false });
    }

    [Fact]
    public void Array_membership_captures_text_before_selecting_the_array_and_respects_short_circuiting()
    {
        var compilation = Ok(Prog("found = enabled && label in racks[Pick()].labels;", """
            bool enabled;
            bool found;
            string[16] label;
            Rack[2] racks;
            int Pick() { label = "changed"; return 1; }
            """, "type Rack { string[8][2] labels; }"));
        var result = XProBackend.Build(compilation, "ArrayMembershipStrings", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("SCMP", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        var snapshot = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrLoad { Place: IrFieldPlace { Field: "label" } });
        var pick = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Pick" });
        var guard = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrLoad);
        var compare = Assert.Single(body.OfType<IrJumpIfFalse>(), s => s.Condition is IrBinary
            { Op: IrBinaryOp.Eq, Left: IrLoad value } && value.Place == snapshot.Target);
        Assert.True(body.IndexOf(guard) < body.IndexOf(snapshot) && body.IndexOf(snapshot) < body.IndexOf(pick)
            && body.IndexOf(pick) < body.IndexOf(compare) && body.IndexOf(compare) < body.IndexOf(new IrLabel(guard.Target)));
    }
}
