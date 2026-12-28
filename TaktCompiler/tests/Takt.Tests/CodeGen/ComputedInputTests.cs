using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class ComputedInputTests : SemanticTestBase
{
    [Fact]
    public void Input_reads_dispatch_to_getters_and_reference_only_ports_keep_their_layout()
    {
        var source = """
            type Light
            {
                in bool button;
                in bool enabled;
                bool Read() { return enabled && button; }
            }
            program P
            {
                bool a; bool b; bool on;
                bool Either => a || b;
                Light direct = { button = a, enabled = on };
                Light computed = { button = a || IO.Pracovna.TlacitkoHlavni, enabled = on };
                Light property = { button = Either, enabled = on };
                Light constant = { button = true, enabled = on };
                Light forwarded = { button = computed.button, enabled = on };
                void Takt() { b = direct.Read() || forwarded.Read() || property.Read() || constant.Read(); }
            }
            """;
        var program = Ok(source);
        var (ir, diagnostics) = IrLowering.Lower(program, "Inputs");
        Assert.NotNull(ir);
        Assert.Empty(diagnostics);
        var ports = Assert.Single(ir.Structs, s => s.Name == "Light").Fields;
        Assert.IsType<IrInterfaceRefType>(Assert.Single(ports, p => p.Name == "button").Type);
        Assert.IsType<IrPointerType>(Assert.Single(ports, p => p.Name == "enabled").Type);
        Assert.Equal(3, ir.Functions.Count(f => f.IsInputGetter));
        var graph = program.Dependencies!;
        var read = Assert.Single(graph.Nodes, n => n.InstancePath == "P.forwarded" && n.Name == "Read");
        var edge = Assert.Single(graph.Edges, e => e.From == read.Id && e.Kind == "indirectCall");
        Assert.Contains(graph.Nodes, n => n.Id == edge.To && n.Name.Contains("computed.button", StringComparison.Ordinal));

        var result = XProBackend.Build(program, "Inputs");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("CAI", result.Text);
        Assert.Contains("PRACOVNA_TLACITKO", result.Text);
    }

    [Theory]
    [InlineData("int", "source[index] + 1", "1")]
    [InlineData("double", "(double)source[index] / (double)2", "1.5")]
    [InlineData("string[12]", "flag ? \"yes\" : \"no\"", "\"fallback\"")]
    public void Computed_input_arrays_lower_indexed_reads(string type, string expression, string constant)
    {
        var result = XProBackend.Build(Ok($$"""
            type Reader
            {
                in {{type}}[] entries;
                {{type}} Read(int i) { return entries[i]; }
            }
            program P
            {
                int[2] source = [2, 4]; int index; bool flag;
                Reader reader = { entries = [{{expression}}, {{constant}}] };
                {{type}} result;
                void Takt() { result = reader.Read(index); }
            }
            """), "Inputs");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("CAI", result.Text);
    }

    [Theory]
    [InlineData("self.value + 1", "", "")]
    [InlineData("Read()", "int Read() { return self.Value(); }", "")]
    [InlineData("other.value + 1", "", "Reader other = { value = self.value + 1 };")]
    public void Computed_inputs_report_recursive_evaluation(string expression, string method, string fields)
    {
        var program = Compile($$"""
            type Reader { in int value; int Value() { return value; } }
            program P
            {
                Reader self = { value = {{expression}} };
                {{fields}}
                {{method}}
                void Takt() { }
            }
            """);
        Assert.Contains(program.Diagnostics, d => d.Code == "TK4009");
    }
}
