using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

/// <summary>L38: aliases of static paths.</summary>
public class AliasTests : SemanticTestBase
{
    [Theory]
    [InlineData("G.C")]
    [InlineData("H.C")]
    [InlineData("T.C")]
    public void Global_alias_follows_type_aliases_to_constants(string path)
    {
        const string types = "type T { const int C=2; } alias G=T; alias H=G;";
        Ok("alias V=" + path + ";" + types + "static assert(V==2); program P {void Takt(){}}");
        Assert.Contains(Compile(types + "alias V=G.D; program P {void Takt(){}}").Diagnostics, d => d.IsError);
        Assert.Contains(Compile("alias S=T; alias T=S; program P {void Takt(){}}").Diagnostics, d => d.Code == "TK1013");
    }

    [Theory]
    [InlineData("var t=2; y=t;")]
    [InlineData("F(out var t); y=t;")]
    [InlineData("signal held=delay(1s); if(held.Active)y=1;")]
    public void Place_alias_does_not_hide_contextual_types(string body)
    {
        const string header = "using N; namespace N {global int z; alias var=z; alias signal=z;} global int y;";
        Ok(header + "program P {void F(out int v){v=1;} void Takt(){" + body + "}}");
        Assert.Contains(Compile("alias var=bool; program P {void Takt(){var t=2;}}").Diagnostics, d => d.Code == "TK2001");
    }

    [Fact]
    public void Ambiguous_global_diagnostic_identifies_both_namespaces()
    {
        const string top = "using A; using B; namespace A {global int x;} namespace B {global int x;}";
        var d = Assert.Single(Compile(top + Prog("int y=x;")).Diagnostics, e => e.Code == "TK1004");
        Assert.Contains("A.x", d.Message);
        Assert.Contains("B.x", d.Message);
        Ok(top + Prog("int y=B.x;"));
    }

    private const string Top = """
        struct Pos { short x; bool on; }
        global int[8] lamps; global Pos[3] places; global word state;
        alias Lamp = lamps; alias First = lamps[0]; alias Third = lamps[1 + 1];
        alias Place = places[1]; alias PlaceX = Place.x; alias Ready = state[3]; alias Low = state[0];
        global int speed; alias Later = speed; alias Limit = P.Max; alias Again = Third;
        """;

    private const string Members = """
        const int Max = 4; int[4] data; int i; bool[2] flags;
        alias Mine = data[Max - 1]; alias Spot = flags[1];
        """;

    [Fact]
    public void Aliases_keep_type_writability_and_identity()
    {
        var compilation = Ok(Prog("""
            Lamp[2] = First + Third; First = 1; PlaceX = (short)4; Place.on = true;
            Ready = true; Low = Ready; Later = Later + 2; Mine = Limit; Spot = Mine == 0; Again = Again + 1;
            alias Cell = data[2]; alias Inner = Cell;
            Cell = 7; Inner = Inner + Cell;
            int local = 1; alias Same = local; Same = 5;
            alias Parts = places[2]; Parts = Place;
            """, Members, Top));
        var result = XProBackend.Build(compilation, "Alias", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void An_alias_builds_the_same_code_as_the_path()
    {
        string Text(string body) => XProBackend.Build(Ok(Prog(body, Members, Top)), "Same",
            new XProOptions(Generator: "takt-test")).Text!;
        // the comments quote the source
        static string[] Code(string text) => [.. text.ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.Split(';')[0].TrimEnd()).Where(line => line.Length > 0)];
        Assert.Equal(Code(Text("lamps[2] = places[1].x; data[3] = 1; state[3] = true;")),
            Code(Text("Third = PlaceX;     Mine = 1;    Ready = true; ")));
    }

    [Fact]
    public void Aliases_of_io_paths_and_iec_globals_keep_their_access()
    {
        const string top = "alias Button = IO.Pracovna.TlacitkoHlavni; alias Relay = IO.Pracovna.ReleSvetlo; alias Alarm = EXISTINGALARMSTATE;";
        Ok(Prog("Relay = Button && Alarm; alias Local = IO.Pracovna.Teplota; float t = Local;", top: top));
        Assert.True(Compile(Prog("Button = true;", top: top)).HasErrors);
    }

    [Fact]
    public void Local_aliases_see_the_names_of_their_declaration()
    {
        Ok(Prog("int k = 2; { alias A = k; { int lamps = 0; alias B = First; B = A + lamps; } }", Members, Top));
        Assert.Contains(Compile(Prog("alias A = k; int k = 2;")).Diagnostics, d => d.Code == "TK1002");
    }

    [Theory]
    [InlineData("alias A = data[i];", "TK2088")]
    [InlineData("alias A = data[0] + 1;", "TK2088")]
    [InlineData("alias A = Get();", "TK2088")]
    [InlineData("alias A = Level;", "TK2088")]
    [InlineData("alias A = int;", "TK2088")]
    [InlineData("alias A = data[9];", "TK2018")]
    [InlineData("alias A = Max; A = 1;", "TK3015")]
    [InlineData("A = 1; alias A = i;", "TK1002")]
    [InlineData("alias i = data[0]; alias i = data[1];", "TK1011")]
    public void Invalid_local_aliases_are_rejected(string body, string code)
    {
        var compilation = Compile(Prog(body, Members + " int Get() { return 1; } int Level { get => 1; }"));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }

    [Theory]
    [InlineData("global int[4] v; global int k; alias A = v[k];", "TK2088")]
    [InlineData("global int v; alias A = v; global A other;", "TK1006")]
    [InlineData("alias A = P.B; ", "TK1006")]
    public void Invalid_global_aliases_are_diagnosed_even_when_unused(string top, string code)
    {
        var compilation = Compile(Prog("", "int n;", top));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void A_cycle_of_value_aliases_is_one_clear_error()
    {
        var compilation = Compile(Prog("", top: "global int[4] v; alias A = B[0]; alias B = A[0];"));
        Assert.True(compilation.HasErrors);
    }

    [Fact]
    public void Member_aliases_are_not_members_for_other_types()
    {
        var compilation = Compile(Prog("int x = Box.Item;", top: "type Box { int[2] data; alias Item = data[0]; }"));
        Assert.True(compilation.HasErrors);
    }
}
