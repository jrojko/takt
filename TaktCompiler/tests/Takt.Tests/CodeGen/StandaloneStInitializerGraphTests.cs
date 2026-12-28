using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Backend.XPro;
using Takt.Syntax.Text;

namespace Takt.Tests.CodeGen;

public sealed class StandaloneStInitializerGraphTests
{
    [Fact]
    public void CompleteDependencies_adds_only_emitted_st_program_initializers_to_p58()
    {
        var (compilation, diagnostics) = Compilation.FromSources([
            new SourceText("main.takt", "program Main { void Takt() { } }")]);
        Assert.NotNull(compilation);
        Assert.Empty(diagnostics);

        var st = """
            PROGRAM PrgInit
              VAR value : DINT := 1; END_VAR
            END_PROGRAM
            PROGRAM PrgPlain
              VAR value : DINT; END_VAR
            END_PROGRAM
            FUNCTION_BLOCK WithInit
              VAR count : DINT := 2; END_VAR
            END_FUNCTION_BLOCK
            PROGRAM PrgNested
              VAR child : ARRAY [1..2] OF WithInit; END_VAR
            END_PROGRAM
            """;
        string[] programs = ["PrgInit", "PrgPlain", "PrgNested", "PrgExternal"];
        var graph = IrLowering.CompleteDependencies(compilation!, "Main", [], programs, [st]);

        var init = Assert.Single(graph.EntryPoints, entry => entry.Process == "P 58" &&
            entry.NodeId == "stProgramInit:PRGINIT.__INSTANCEINIT__");
        Assert.Equal(24, init.Limit);
        Assert.DoesNotContain(graph.EntryPoints, entry => entry.NodeId == "stProgramInit:PRGPLAIN.__INSTANCEINIT__");
        Assert.Contains(graph.EntryPoints, entry => entry.NodeId == "stProgramInit:PRGNESTED.__INSTANCEINIT__");
        Assert.Contains(graph.EntryPoints, entry => entry.NodeId == "stProgramInit:PRGEXTERNAL.__INSTANCEINIT__");
        var initializer = Assert.Single(graph.Nodes, node => node.Id == init.NodeId);
        Assert.Equal("PrgInit.__InstanceInit__", initializer.Name);
        Assert.True(initializer.Opaque);
        var depth = Assert.Single(graph.DepthResults, result => result.NodeId == init.NodeId);
        Assert.Equal(1, depth.KnownFrames);
        Assert.False(depth.Complete);

        var build = XProBackend.Build(compilation!, "Main", new XProOptions(IecPrograms: programs) { IecSourceTexts = [st] });
        Assert.True(build.Success);
        Assert.Matches(@"CAL\s+PrgInit__InstanceInit__", build.Text);
        Assert.Matches(@"CAL\s+PrgNested__InstanceInit__", build.Text);
        Assert.Matches(@"CAL\s+PrgExternal__InstanceInit__", build.Text);
        Assert.DoesNotMatch(@"CAL\s+PrgPlain__InstanceInit__", build.Text);
    }
}
