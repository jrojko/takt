using Takt.Compiler;

namespace Takt.Tests.Semantics;

public sealed class TypeGraphTests : SemanticTestBase
{
    [Fact]
    public void Type_graph_exports_declared_types_and_interface_relationships()
    {
        var compilation = Ok(Prog("", "T value;", """
            interface I { void Run(); }
            type T : I { void Run() {} }
            type Unused { void NeverCalled() {} }
            namespace Data {
                enum Mode { Off, On }
                struct Reading { int Value; }
                typedef int Celsius;
                alias Degrees = Celsius;
            }
            """));
        var graph = compilation.Dependencies!;

        var declarations = graph.Nodes.Where(node => node.Id.StartsWith("type:", StringComparison.Ordinal)).ToArray();
        Assert.Contains(declarations, node => node.Id == "type:I" && node.Type == "I");
        Assert.Contains(declarations, node => node.Id == "type:T" && node.Type == "T");
        Assert.Contains(declarations, node => node.Id == "type:Unused" && node.Type == "Unused");
        foreach (var name in new[] { "Mode", "Reading", "Celsius", "Degrees" })
            Assert.Contains(declarations, node => node.Id == $"type:Data.{name}" && node.TypeKind is not null);

        var implements = Assert.Single(graph.Edges, edge => edge.From == "type:T" && edge.To == "type:I");
        Assert.Equal("implements", implements.Kind);
        Assert.False(implements.Synchronous);
    }
}
