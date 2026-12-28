using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

/// <summary>P05: [Conditional] on methods of components.</summary>
public class ConditionalMethodTests : SemanticTestBase
{
    private const string Types = """
        type Child { int count; [Conditional(NEVER)] void Trace(int value) { count = value; } void Takt() { Trace(Next()); } int Next() { return 1; } }
        """;

    [Fact]
    public void Disabled_component_methods_are_omitted_with_their_arguments()
    {
        var compilation = Ok(Prog("child.Trace(child.Next()); children.Trace(2); child.Takt();",
            "Child child; Child[3] children;", Types));
        var result = XProBackend.Build(compilation, "ConditionalMethods", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var calls = result.Module!.Functions.Where(f => f.Name != "Child.Trace").SelectMany(f => f.Body).Where(s => s is not Takt.Compiler.IR.IrSourceLine).Select(s => s.ToString()!).ToList();
        Assert.True(!calls.Any(s => s.Contains("Child.Trace")), string.Join(" | ", calls));
        Assert.Contains(calls, s => s.Contains("Child.Takt"));
    }

    [Theory]
    [InlineData("type C { [Conditional(DEBUG)] void Takt() {} }", "calls it automatically")]
    [InlineData("type C { [Conditional(DEBUG)] int Read() { return 1; } }", "only a void")]
    [InlineData("interface I { void Reset(); } type C : I { [Conditional(DEBUG)] void Reset() {} }", "through the interface")]
    [InlineData("interface I { [Conditional(DEBUG)] void Reset(); }", "an interface method")]
    [InlineData("type C { [Conditional(DEBUG)] event Changed(int value); }", "an event (")]
    [InlineData("type C { [Conditional(DEBUG)] event Changed; }", "an event (")]
    public void Indirect_and_automatic_targets_are_explained(string top, string text)
    {
        var compilation = Compile(Prog("", top: top));
        Assert.Contains(compilation.Diagnostics, d => d.Code == "TK5002" && d.ToString()!.Contains(text));
    }

    [Fact]
    public void Attributed_event_handlers_are_explained()
    {
        var compilation = Compile("""
            type Sensor { event Changed(int value); }
            program P {
                Sensor sensor;
                [Conditional(DEBUG)] on sensor.Changed(int value) {}
                void Takt() {}
            }
            """);
        Assert.Contains(compilation.Diagnostics, d => d.Code == "TK5002" && d.ToString()!.Contains("an event handler"));
    }

    [Fact]
    public void Fields_and_methods_with_attributes_still_parse()
    {
        Ok(Prog("", "int on; [Conditional(DEBUG)] void Log(int value) { on = value; }", "type C { int[2] data; }"));
    }
}
