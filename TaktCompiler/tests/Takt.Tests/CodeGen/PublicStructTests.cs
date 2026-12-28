using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-074: [Public] / [PublicOut] on a struct or an array, names of the elements, [NotPublic], shared mirror types.</summary>
public class PublicStructTests : SemanticTestBase
{
    [Theory]
    [InlineData("line", "TK5006")]
    [InlineData("Line", "TK5006")]
    [InlineData("9first", "TK5007")]
    [InlineData("first one", "TK5007")]
    [InlineData("", "TK5007")]
    public void Invalid_element_names_fail_before_lowering(string name, string code)
    {
        Assert.Contains(Compile($"[Public(\"line\",\"{name}\")] global int[2] a;" + Prog("a[0]=1;")).Diagnostics, d => d.Code == code);
        Assert.Contains("lineB", Mirror("[Public(\"line\",\"lineB\")] global int[2] a;" + Prog("a[0]=1;")));
    }

    [Fact]
    public void Enum_names_follow_declaration_scope()
    {
        const string north = "namespace North { enum Zone { Red=0, Blue=1 } } ";
        const string south = "namespace South { enum Zone { Red=1, Blue=0 } } ";
        const string source = "namespace South { [Public(\"zones\", Names = Zone)] global int[2] light; } " +
            "program House { void Takt(){ South.light[0]=11; } }";
        string First(string text) => PublicExports.Compute(Ok(text)).Cells.First().Symbol;
        Assert.Equal("zones.Blue", First(north + south + source));
        Assert.Equal("zones.Blue", First(south + north + source));
        Assert.Equal("zones.Red", First("using North; " + north + source));
        Assert.Contains(Compile(north + source).Diagnostics, d => d.Code == "TK5007");
        Assert.Contains(Compile("using North; using West; " + north + north.Replace("North", "West") + source).Diagnostics, d => d.Code == "TK5007");
    }

    [Theory]
    [InlineData("dAtE")]
    [InlineData("TOD")]
    [InlineData("Dt")]
    [InlineData("time_of_day")]
    [InlineData("DATE_AND_TIME")]
    [InlineData("Resource")]
    [InlineData("TASK")]
    public void Reserved_public_names_are_rejected(string name)
    {
        Rejected($"[Public] global int {name};" + Prog($"{name}=1;"), name);
        Assert.Contains(name + "Val", Mirror($"[Public] global int {name}Val;" + Prog($"{name}Val=1;")));
    }

    [Fact]
    public void Parameter_blocks_and_labels_avoid_public_and_internal_names()
    {
        const string calc = "int Calc(int x){return x+1;} ";
        const string other = "int Calc_L0(int x){return x+2;} ";
        foreach (var functions in new[] { calc + other, other + calc })
        {
            var result = Build("[Public] global int b_CALC; " + functions + Prog("b_CALC=Calc(Calc_L0(b_CALC));"));
            Assert.Contains("b_CALC", result.PublicSt!);
            Assert.Contains("B_Calc_c1", result.Text!);
            Assert.Contains("_c1_L0:", result.Text!);
        }
        Assert.Contains("M_House_Calc_end_c1:", Build("program House { " + calc +
            "int Calc_end(int x){return x+2;} int y; void Takt(){y=Calc(Calc_end(y));} }").Text!);
        Assert.Contains("#reg F_Calc B_Calc", Build(calc + "global int y;" + Prog("y=Calc(y);")).Text!);
    }

    [Theory]
    [InlineData("a[i].b_2=20; a[i].b[1]=30;")]
    [InlineData("a[i].b[1]=30; a[i].b_2=20;")]
    public void Distinct_paths_get_distinct_pointer_tables(string writes)
    {
        var result = Build("struct S {int[2] b; int b_2;} [Public] global S[2] a; global int i;" + Prog("a[i].b[0]=10;" + writes));
        var tables = result.Text!.Split('\n').Where(l => l.Contains("#reg pointer G_pub_a_b")).ToArray();
        Assert.Equal(3, tables.Length);
        Assert.Equal(3, tables.Distinct().Count());
    }

    private const string Blind = "struct Blind { byte cmd; [PublicOut] byte pos; [NotPublic] int secret; }\n";

    private static XProBackend.Result Build(string source)
    {
        var compilation = Ok(source);
        return XProBackend.Build(compilation, "T", new XProOptions(Generator: "takt-test"));
    }

    private static string Mirror(string source)
    {
        var result = Build(source);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return result.PublicSt!;
    }

    private static void Rejected(string source, string what)
    {
        var result = Build(source);
        Assert.False(result.Success, "expected an error: " + what);
        Assert.Contains(result.Diagnostics, d => d.Code == "TK9001");
    }

    [Fact]
    public void Public_out_of_a_scalar_is_public_out_in_the_mirror_and_one_direction_flag_of_the_cell()
    {
        var st = Mirror("[PublicOut] global int a = 3; [Public] global int b;" + Prog("a = b;"));
        Assert.Contains("a {PUBLIC_OUT} : DINT;", st);
        Assert.Contains("b {PUBLIC} : DINT;", st);
        var cells = PublicExports.Compute(Ok("[PublicOut] global int a;" + Prog("a = 1;"))).Cells;
        Assert.True(cells.Single().Out);
    }

    [Fact]
    public void A_published_struct_has_its_members_as_cells_with_their_own_direction()
    {
        var st = Mirror(Blind + "[Public] global Blind blind;" + Prog("blind.cmd = 1; blind.pos = 2; blind.secret = 3;"));
        Assert.Contains("TaktPub_blind : STRUCT", st);
        Assert.Contains("cmd {PUBLIC} : USINT;", st);
        Assert.Contains("pos {PUBLIC_OUT} : USINT;", st);
        Assert.Contains("secret : DINT;", st);             // [NotPublic]: the cell is there, without a directive
        Assert.Contains("blind : TaktPub_blind;", st);
    }

    [Fact]
    public void A_struct_with_the_global_PublicOut_attribute_is_output_except_the_members_that_say_otherwise()
    {
        var st = Mirror("struct S { bool a; [Public] bool b; [NotPublic] bool c; }\n[PublicOut] global S s;" + Prog("s.a = s.b;"));
        Assert.Contains("a {PUBLIC_OUT} : BOOL;", st);
        Assert.Contains("b {PUBLIC} : BOOL;", st);
        Assert.Contains("c : BOOL;", st);
    }

    [Fact]
    public void A_struct_that_is_an_output_as_a_whole_has_the_direction_on_its_root()
    {
        var st = Mirror("struct G { float level; int count; }[PublicOut] global G gauge; [PublicOut] global G[2] pair;" + Prog("gauge.level = 1.0; pair[1].count = 2;"));
        Assert.Contains("gauge {PUBLIC_OUT} : TaktPub_gauge;", st);
        Assert.Contains("pair {PUBLIC_OUT} : ARRAY[0..1] OF", st);
        Assert.DoesNotContain("level {PUBLIC", st);          // the members have no directive of their own
        Assert.Contains("    level : REAL;", st);
    }

    [Fact]
    public void Elements_with_names_of_their_own_are_roots_that_share_one_structure()
    {
        var st = Mirror(Blind + "[Public(\"blind_a\", \"blind_b\")] global Blind[2] blinds;" + Prog("blinds[1].cmd = blinds[0].cmd;"));
        Assert.Contains("blind_a : TaktPub_blind_a;", st);
        Assert.Contains("blind_b : TaktPub_blind_a;", st);
        Assert.Equal(1, st.Split("STRUCT").Length - 2);     // one structure type for both roots
    }

    [Fact]
    public void An_array_published_with_an_enum_is_one_root_with_the_enumerators_as_members()
    {
        var st = Mirror("enum Z { A, B, C }\n[Public(\"zones\", Names = Z)] global bool[3] lit;" + Prog("lit[1] = lit[0];"));
        Assert.Contains("zones : TaktPub_zones;", st);
        Assert.Contains("B {PUBLIC} : BOOL;", st);
    }

    [Fact]
    public void A_plain_array_stays_an_array_in_the_mirror()
    {
        var st = Mirror("[Public] global bool[3] lamps; [Public] global int[2] w;" + Prog("lamps[1] = lamps[0];"));
        Assert.Contains("lamps {PUBLIC} : ARRAY[0..2] OF BOOL;", st);
        Assert.Contains("w {PUBLIC} : ARRAY[0..1] OF DINT;", st);
    }

    [Fact]
    public void A_run_time_index_goes_through_a_table_of_pointers_bound_before_the_first_cycle()
    {
        var result = Build(Blind + "[Public(\"a\", \"b\")] global Blind[2] blinds; global int i;" + Prog("blinds[i].cmd = 1;"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        Assert.Contains("#reg pointer G_pub_a_cmd[2]", mos);
        Assert.Contains(" LEA  a~cmd\r\n WR   G_pub_a_cmd[0]", mos);
        Assert.Contains(" LEA  b~cmd\r\n WR   G_pub_a_cmd[1]", mos);
    }

    [Fact]
    public void A_published_struct_is_copied_as_one_block_when_it_has_an_address()
    {
        var result = Build(Blind + "[Public] global Blind blind; global Blind copy;" + Prog("copy = blind; blind = copy;"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        Assert.Contains(" LEA  blind", mos);
        Assert.Contains(" MOV  %X0", mos);
        Assert.DoesNotContain(" LD   blind~cmd", mos);
    }

    [Fact]
    public void A_published_array_element_with_a_run_time_index_is_still_copied_member_by_member()
    {
        var result = Build(Blind + "[Public(\"a\", \"b\")] global Blind[2] arr; global Blind copy; global int i;" + Prog("copy = arr[i]; arr[i] = copy;"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(" MOV  %X0", result.Text!);
        Assert.Contains("~cmd", result.Text!);
    }

    [Fact]
    public void Initial_values_of_a_published_struct_are_written_by_the_init()
    {
        var result = Build("struct S { int a = 4; string[4] t = \"ok\"; }\n[Public] global S s;" + Prog("s.a = s.a + 1;"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains(" LD   dint 4\r\n WR   s~a", result.Text!);
    }

    [Fact]
    public void Limits_are_reported_by_the_code_generator()
    {
        const string s = "struct S { int a; int[2] v; }\n";
        Rejected(s + "[Public] global retain S r;" + Prog("r.a = 1;"), "retain");
    }

    [Fact]
    public void A_published_struct_is_passed_by_reference_and_bound_to_a_ref_port_as_the_address_of_its_variable()
    {
        const string s = "struct S { int a; bool b; }\n[Public] global S g; [Public(\"p\", \"q\")] global S[2] pq; [Public] global S[2] plain;\n"
            + "type W { ref S r; void Takt() { r.a = r.a + 1; } }\nvoid Use(ref S x) { x.a = 1; }\n";
        var result = Build(s + "program Main { W w = { r = pq[1] }; void Takt() { Use(ref g); Use(ref plain[1]); w.Takt(); } }");
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        Assert.Contains(" LEA  g ", mos);
        Assert.Contains(" LEA  q ", mos);
        Assert.Contains(" LEA  plain[1]", mos);
    }

    [Fact]
    public void A_second_run_time_index_reaches_the_element_through_a_table_of_pointers_to_the_elements()
    {
        var result = Build("struct D { int a; bool f; }\nstruct S { bool[2] v; int[3] w; D[2] ds; }\n[Public(\"a\", \"b\")] global S[2] s; global int i; global int j;"
            + Prog("s[i].v[j] = true; s[i].w[j] = 5; s[i].ds[j].f = true;"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        // the table holds the addresses of the published structs, bound by the init
        Assert.Contains("#reg pointer G_pub_a[2]", mos);
        Assert.Matches(@" LEA  a [^\n]*\n WR   G_pub_a\[0\]", mos);
        Assert.Matches(@" LEA  b [^\n]*\n WR   G_pub_a\[1\]", mos);
        // pointer of the element, offset of the member (bits for bool), then the second index
        const string element = @"LEA  G_pub_a\s+LD   G_i\s+RCHK 1[^\n]*\s+MUL  4[^\n]*\s+ADD\s+LDIL[^\n]*\s+";
        Assert.Matches(element + @"MUL  8[^\n]*\s+LD   O_T_S\S*[^\n]*\s+ADD\s+LD   G_j\s+RCHK 1[^\n]*\s+ADD\s+WRIB", mos);
        Assert.Matches(element + @"LD   O_T_S\S*[^\n]*\s+ADD\s+LD   G_j\s+RCHK 2[^\n]*\s+MUL  4[^\n]*\s+ADD\s+WRIL", mos);
        Assert.Matches(element + @"MUL  8[^\n]*\s+LD   O_T_S\S*[^\n]*\s+ADD\s+LD   G_j\s+RCHK 1[^\n]*\s+MUL  __sizeof\(T_D\)[^\n]*\s+MUL  8[^\n]*\s+ADD\s+WRIB", mos);
    }

    [Theory]
    [InlineData("[Public(\"p\", \"q\")] global S[2] d;", "G_pub_p", "p", "q")]
    [InlineData("[Public] global S[2] d;", "G_pub_d", "d[0]", "d[1]")]
    public void A_published_element_with_a_run_time_index_is_passed_by_reference_through_the_table_of_its_elements(
        string declaration, string table, string first, string second)
    {
        var result = Build("struct In { int b; bool f; }\nstruct S { int a; In inner; }\n" + declaration + " global int i;\n"
            + "void Use(ref S x) { x.a = 1; } void Mark(ref In y) { y.f = true; }\n" + Prog("Use(ref d[i]); Mark(ref d[i].inner);"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        Assert.Matches($@" LEA  {System.Text.RegularExpressions.Regex.Escape(first)} [^\n]*\n WR   {table}\[0\]", mos);
        Assert.Matches($@" LEA  {System.Text.RegularExpressions.Regex.Escape(second)} [^\n]*\n WR   {table}\[1\]", mos);
        // ref d[i]: the pointer from the table; ref d[i].inner: the pointer + the offset of inner
        Assert.Matches($@"LEA  {table}\s+LD   G_i\s+RCHK 1[^\n]*\s+MUL  4[^\n]*\s+ADD\s+LDIL[^\n]*\s+WR   B_Use~x", mos);
        Assert.Matches($@"LEA  {table}\s+LD   G_i\s+RCHK 1[^\n]*\s+MUL  4[^\n]*\s+ADD\s+LDIL[^\n]*\s+LD   O_T_S\S*[^\n]*\s+ADD\s+WR   B_Mark~y", mos);
    }

    [Fact]
    public void A_published_array_that_stays_an_array_takes_two_run_time_indexes_as_well()
    {
        var result = Build("struct S { int n; int[3] w; }\n[Public] global S[2] t; global int i; global int j; global int r;"
            + Prog("t[i].w[j] = t[i].w[j] + 1; r = t[i].w[2];"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var mos = result.Text!;
        Assert.Matches(@" LEA  t\[0\][^\n]*\n WR   G_pub_t\[0\]", mos);
        Assert.Matches(@" LEA  t\[1\][^\n]*\n WR   G_pub_t\[1\]", mos);
        Assert.Contains(" LEA  G_pub_t", mos);
        // one run-time index keeps its table of pointers to the cells of the member
        Assert.Contains("#reg pointer G_pub_t[2]", mos);
        Assert.Contains("#reg pointer G_pub_t_w[2]", mos);
    }
}
