using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class ConsumableEventTests : SemanticTestBase
{
    [Fact]
    public void Bool_event_dispatches_by_instance_until_an_ordered_handler_consumes_it()
    {
        var compilation = Ok(Prog("consumed = left.Send(); right.Notify();", """
            Source left;
            Source right;
            bool consumed;
            int observed;
            on left.Raised(int value, int channel) { observed = value; return false; }
            on left.Raised(int value, int channel) { return true; }
            on left.Raised(int value, int channel) { observed = channel; return false; }
            on right.Raised(int value, int channel) { return true; }
            """, """
            type Source {
                event bool Raised(int value, int channel);
                int ReadValue() { return 10; }
                int ReadChannel() { return 1; }
                bool Send() { return emit Raised(channel: ReadChannel(), value: ReadValue()); }
                void Notify() { emit Raised(10, 1); }
            }
            """));
        var result = XProBackend.Build(compilation, "ConsumableEvents", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "Source.Send").Body;
        var arguments = body.OfType<IrAssign>().Where(a => a.Value is IrCall).ToArray();
        Assert.Equal(["Source.ReadChannel", "Source.ReadValue"], arguments.Select(a => ((IrCall)a.Value).Function));
        var consume = body.OfType<IrJumpIfFalse>().Where(j => j.Condition is IrCall).ToArray();
        Assert.Equal(new[] { "P.<event>.left.Raised.0", "P.<event>.left.Raised.1", "P.<event>.left.Raised.2", "P.<event>.right.Raised.0" },
            consume.Select(j => ((IrCall)j.Condition).Function));
        var returned = Assert.IsType<IrLoad>(Assert.Single(body.OfType<IrReturn>()).Value);
        var initialized = Assert.Single(body.OfType<IrAssign>(),
            a => a.Target == returned.Place && a.Value is IrConst { Value: false });
        Assert.True(body.IndexOf(arguments[^1]) < body.IndexOf(initialized));
        var done = Assert.IsType<IrLabel>(body[body.IndexOf(Assert.Single(body.OfType<IrReturn>())) - 1]);
        var fields = new[] { "left", "left", "left", "right" };
        for (var i = 0; i < consume.Length; i++)
        {
            var branch = consume[i];
            var call = Assert.IsType<IrCall>(branch.Condition);
            Assert.Equal(IrTypes.Bool, call.Type);
            Assert.Equal(new IrExpr[] { new IrLoad(arguments[1].Target), new IrLoad(arguments[0].Target) }, call.Arguments);
            var index = body.IndexOf(branch);
            var instanceGuard = Assert.IsType<IrJumpIfFalse>(body[index - 1]);
            var match = Assert.IsType<IrBinary>(instanceGuard.Condition);
            Assert.Equal(fields[i], Assert.IsType<IrFieldPlace>(Assert.IsType<IrAddressOf>(match.Right).Place).Field);
            Assert.Equal(branch.Target, instanceGuard.Target);
            Assert.Equal(new IrAssign(returned.Place, new IrConst(IrTypes.Bool, true)), body[index + 1]);
            Assert.Equal(new IrJump(done.Id), body[index + 2]);
            Assert.Equal(new IrLabel(branch.Target), body[index + 3]);
        }
    }

    [Fact]
    public void Bool_event_without_subscribers_returns_false_and_respects_short_circuiting()
    {
        var compilation = Ok(Prog("Notify(); Guarded();", """
            event bool Raised(int value);
            bool enabled;
            int count;
            int Read() { count = count + 1; return count; }
            bool Notify() { return emit Raised(Read()); }
            bool Guarded() { return enabled && emit Raised(Read()); }
            """));
        var result = XProBackend.Build(compilation, "UnconsumedEvent", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var notify = result.Module!.Functions.Single(f => f.Name == "P.Notify").Body;
        var input = Assert.Single(notify.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        var returned = Assert.Single(notify.OfType<IrReturn>());
        Assert.Equal(new IrConst(IrTypes.Bool, false), returned.Value);
        Assert.True(notify.IndexOf(input) < notify.IndexOf(returned));
        Assert.Empty(notify.OfType<IrJumpIfFalse>());

        var guarded = result.Module.Functions.Single(f => f.Name == "P.Guarded").Body;
        var guard = Assert.Single(guarded.OfType<IrJumpIfFalse>());
        var guardedInput = Assert.Single(guarded.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Read" });
        Assert.True(guarded.IndexOf(guard) < guarded.IndexOf(guardedInput)
            && guarded.IndexOf(guardedInput) < guarded.IndexOf(new IrLabel(guard.Target)));
    }

    [Fact]
    public void Bool_handlers_check_returns_and_expression_emits_still_create_call_graph_edges()
    {
        const string source = "type Source { event bool Raised; bool Send() { return emit Raised(); } }";
        Expect(Prog("", "Source source; on source.Raised { }", source), "TK4001", "Raised {");
        Expect(Prog("", "Source source; on source.Raised { return 1; }", source), "TK2001", "1;");
        Expect(Prog("bool taken = emit Notice();", "event void Notice;"), "TK2015", "emit Notice");
        var recursion = Compile(Prog("", "Source source; on source.Raised { return source.Send(); }", source));
        Assert.Contains(recursion.Diagnostics, d => d.Code == "TK4009");
    }
}
