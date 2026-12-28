using Takt.Compiler;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;

namespace Takt.Tests.Interop;

/// <summary>FUNCTION_BLOCK and FUNCTION declared in the project's ST sources (D-070).</summary>
public class IecStPouTests : SemanticTestBase
{
    [Theory]
    [InlineData("'a//b'")]
    [InlineData("'a$'(*b'")]
    [InlineData("'a--b'")]
    [InlineData("\"a(*b\"")]
    public void Literal_does_not_hide_program_initializers(string literal)
    {
        var p = Assert.Single(StDeclarations.Parse([$"PROGRAM P VAR s: STRING := {literal}; n: DINT := 42; END_VAR END_PROGRAM"]));
        Assert.True(p.InitialValues);
        Assert.False(Assert.Single(StDeclarations.Parse(["PROGRAM P VAR n: DINT; (* := 42 *) END_VAR END_PROGRAM"])).InitialValues);
    }

    [Theory]
    [InlineData("(* END_FUNCTION *)")]
    [InlineData("// END_FUNCTION")]
    [InlineData("")]
    public void Library_comments_do_not_define_or_end_functions(string comment)
    {
        var p = Assert.Single(MlbReader.Read($"""
            (* __DECL FUNCTION Fake : BOOL END_FUNCTION *)
            __DECL FUNCTION RealFn : BOOL
            {comment}
            VAR_INPUT
                x : DINT;
            END_VAR
            END_FUNCTION
            """, "Lib").Pous);
        Assert.Equal("RealFn", p.Name);
        Assert.Equal("x", Assert.Single(p.Parameters).Name);
    }

    [Theory]
    [InlineData("ARRAY[1..2] OF Child", true)]
    [InlineData("Children", true)]
    [InlineData("Child", true)]
    [InlineData("ARRAY[1..2] OF INT", false)]
    public void Library_nested_array_initialization_uses_element(string type, bool expected)
    {
        var catalog = MlbReader.Read($"""
            TYPE Children : ARRAY[1..2] OF Child; END_TYPE
            __DECL FUNCTION_BLOCK Child
            VAR
                n : INT := 42;
            END_VAR
            END_FUNCTION_BLOCK
            __DECL FUNCTION_BLOCK Parent
            VAR
                items : {type};
            END_VAR
            END_FUNCTION_BLOCK
            """, "Lib");
        Assert.Equal(expected, catalog.FunctionBlocksWithInstanceInit().Contains("Parent"));
    }

    private const string St = """
        (* comment: FUNCTION_BLOCK Fake VAR_INPUT x : BOOL; END_VAR END_FUNCTION_BLOCK *)
        TYPE T_REC : STRUCT a : DINT := 3; END_STRUCT; END_TYPE

        FUNCTION_BLOCK Inner
          VAR_INPUT
            go : BOOL;
          END_VAR
          VAR_OUTPUT
            q : BOOL;
          END_VAR
          VAR
            n : DINT := 0;
          END_VAR
        END_FUNCTION_BLOCK

        FUNCTION_BLOCK Blind
          VAR_INPUT
            a1, a2 : BOOL;
            t_ud : TIME := T#30s;
            pulse : BOOL R_EDGE;
            wind : REAL;
            name : STRING[20];
          END_VAR
          VAR_INPUT CONSTANT
            scenes : ARRAY[0..3] OF USINT;
          END_VAR
          VAR_OUTPUT
            qu, qd : BOOL;
            pos : USINT;
          END_VAR
          VAR_IN_OUT
            shared : DINT;
          END_VAR
          VAR
            inner : Inner;
          END_VAR
        END_FUNCTION_BLOCK

        FUNCTION_BLOCK Plain
          VAR_INPUT
            x : DINT;
          END_VAR
          VAR_OUTPUT
            y : DINT;
          END_VAR
        END_FUNCTION_BLOCK

        FUNCTION_BLOCK UsesRec
          VAR_OUTPUT y : DINT; END_VAR
          VAR r : T_REC; END_VAR
        END_FUNCTION_BLOCK

        FUNCTION Scale : DINT
          VAR_INPUT
            x : DINT;
            k : DINT;
          END_VAR
          VAR_IN_OUT
            acc : DINT;
          END_VAR
          Scale := x * k;
        END_FUNCTION

        TYPE T_OTHER : STRUCT b : BOOL; END_STRUCT; END_TYPE
        TYPE T_PLAIN : STRUCT a : DINT; END_STRUCT; END_TYPE

        FUNCTION_BLOCK Fill
          VAR_INPUT
            n : DINT;
          END_VAR
          VAR_OUTPUT
            done : BOOL;
          END_VAR
          VAR_IN_OUT
            rec : T_PLAIN;
            other : T_OTHER;
          END_VAR
        END_FUNCTION_BLOCK

        FUNCTION Mul : DINT
          VAR_INPUT x : DINT; k : DINT; END_VAR
        END_FUNCTION

        FUNCTION Text : STRING[10]
          VAR_INPUT s : STRING[10]; END_VAR
        END_FUNCTION
        """;

    private static IecCatalog StCatalog => IecCatalog.Merge([Catalog, StDeclarations.Catalog([St])]);

    [Fact]
    public void Interfaces_of_function_blocks_and_functions_are_read()
    {
        var pous = StDeclarations.Catalog([St]).Pous;
        Assert.DoesNotContain(pous, p => p.Name == "Fake");
        var blind = Assert.Single(pous, p => p.Name == "Blind");
        Assert.Equal(IecPouKind.FunctionBlock, blind.Kind);
        Assert.Null(blind.Library);
        Assert.Equal(["a1", "a2", "t_ud", "pulse", "wind", "name", "scenes", "qu", "qd", "pos", "shared"], blind.Parameters.Select(p => p.Name));
        Assert.Equal(IecParameterDirection.InOut, blind.Parameters[^1].Direction);
        Assert.Equal(new IecParameter("pulse", "BOOL", IecParameterDirection.Input, true), blind.Parameters[3]);
        Assert.Equal("STRING[20]", blind.Parameters[5].Type);
        Assert.Equal("ARRAY[0..3] OF USINT", blind.Parameters[6].Type);
        Assert.True(blind.HasInstanceInit);                 // t_ud := T#30s
        Assert.Contains("Inner", blind.InternalTypes);
        Assert.False(Assert.Single(pous, p => p.Name == "Plain").HasInstanceInit);

        var scale = Assert.Single(pous, p => p.Name == "Scale");
        Assert.Equal(IecPouKind.Function, scale.Kind);
        Assert.Equal("DINT", scale.ReturnType);
        Assert.Equal(["x", "k", "acc"], scale.Parameters.Select(p => p.Name));
        Assert.Equal("STRING[10]", Assert.Single(pous, p => p.Name == "Text").ReturnType);
    }

    [Fact]
    public void Instance_init_is_found_transitively_through_blocks_and_structures()
    {
        var withInit = StCatalog.FunctionBlocksWithInstanceInit();
        Assert.Contains("Inner", withInit);      // n := 0
        Assert.Contains("Blind", withInit);
        Assert.DoesNotContain("Plain", withInit);
        Assert.Contains("UsesRec", withInit);    // T_REC has an initial value
    }

    [Fact]
    public void St_function_blocks_are_called_like_library_blocks()
    {
        var c = Ok("""
            program P
            {
                Blind jal;
                Plain[2] plains;
                bool up;
                int y;
                int sh;
                void Takt()
                {
                    jal(A1: true, T_UD: 30s, wind: 2.5, shared: ref sh);
                    up = jal.QU;
                    plains[1](x: 4);
                    y = plains[1].y + (int)jal.pos;
                }
            }
            """, StCatalog);
        var field = c.Program!.Fields.Single(f => f.Name == "jal");
        var fb = Assert.IsType<IecFbTypeSymbol>(field.Type);
        Assert.Equal("Blind", fb.Pou.Name);
        Assert.Null(fb.Pou.Library);
    }

    [Fact]
    public void St_functions_are_called_positionally_and_by_name()
    {
        Ok("""
            program P
            {
                int a = 2;
                int r;
                int s;
                void Takt()
                {
                    r = Scale(4, 3, ref a);
                    s = Mul(k: 2, x: 5);
                }
            }
            """, StCatalog);
    }

    [Fact]
    public void Errors_of_calls_are_reported()
    {
        Expect(Prog("", "NoSuchBlock b;"), "TK1003", "NoSuchBlock", catalog: StCatalog);
        Expect(Prog("p(nothing: 1);", "Plain p;"), "TK4014", "nothing", catalog: StCatalog);
        Expect(Prog("p(y: 1);", "Plain p;"), "TK4014", "y", catalog: StCatalog);          // an output is not an input
        Expect(Prog("p(x: true);", "Plain p;"), "TK2001", "true", catalog: StCatalog);
        Expect(Prog("p(4);", "Plain p;"), "TK4014", "4", catalog: StCatalog);
        Expect(Prog("r = Scale(1, 2);", "int r;"), "TK4006", "Scale", catalog: StCatalog);
        Expect(Prog("r = Mul(x: 1);", "int r;"), "TK4015", "Mul", catalog: StCatalog);
        Expect(Prog("r = Mul(1, 2, 3);", "int r;"), "TK4006", "Mul", catalog: StCatalog);
    }

    [Fact]
    public void Structure_in_out_of_a_block_is_read_and_called_by_reference()
    {
        var fill = Assert.Single(StDeclarations.Catalog([St]).Pous, p => p.Name == "Fill");
        Assert.Equal([new IecParameter("rec", "T_PLAIN", IecParameterDirection.InOut), new IecParameter("other", "T_OTHER", IecParameterDirection.InOut)],
            fill.Parameters.Skip(2));

        var c = Ok("""
            program P
            {
                Fill f;
                Fill[2] more;
                T_PLAIN data;
                T_PLAIN[3] list;
                T_OTHER oth;
                bool ok;
                void Takt()
                {
                    f(n: 1, rec: ref data, other: ref oth);
                    more[1](other: ref oth, rec: ref list[2]);
                    ok = f.done;
                }
            }
            """, StCatalog);
        Assert.IsType<StructTypeSymbol>(IecFb(c, "f").LookupMember("rec")!.Type);
    }

    [Fact]
    public void Named_array_type_is_usable_as_in_out()   // D-073
    {
        const string st = """
            TYPE
              NUMS : ARRAY[0..3] OF DINT;
              REC : STRUCT list : ARRAY[0..1] OF DINT; END_STRUCT;
            END_TYPE
            FUNCTION_BLOCK Sum
              VAR_IN_OUT
                values : NUMS;
              END_VAR
            END_FUNCTION_BLOCK
            """;
        var catalog = IecCatalog.Merge([Catalog, StDeclarations.Catalog([st])]);
        var sum = Assert.Single(StDeclarations.Catalog([st]).Pous, p => p.Name == "Sum");
        Assert.Equal("ARRAY[0..3] OF DINT", sum.Parameters.Single(p => p.Name == "values").Type);   // the alias is expanded
        Ok("""
            program P
            {
                Sum s;
                int[4] data;
                void Takt() { s(values: ref data); }
            }
            """, catalog);
    }

    [Fact]
    public void Library_byte_buffer_is_in_out_of_an_array_start_address()   // D-076
    {
        const string lib = """
            TYPE BUF : ARRAY [0..1400] OF usint;
            END_TYPE

            __DECL FUNCTION_BLOCK Snd
              VAR_INPUT
                len : uint;
              END_VAR
              VAR_IN_OUT
                data : BUF;
              END_VAR
            END_FUNCTION_BLOCK
            """;
        var catalog = IecCatalog.Merge([Catalog, MlbReader.Read(lib, "ComLib")]);
        Assert.Equal("ARRAY[0..1400] OF usint", Assert.Single(catalog.Pous, p => p.Name == "Snd").Parameters.Single(p => p.Name == "data").Type);
        const string members = "Snd s; byte[450] rx; string[8] text; int[450] wide; byte[2000] big; uint n;";
        Ok(Prog("s(len: 1, data: ref rx);", members), catalog);              // a byte array: its first byte
        Ok(Prog("s(len: 1, data: ref rx[n]);", members), catalog);           // an element: the buffer starts there
        Ok(Prog("s(len: 1, data: ref text);", members), catalog);            // a string: its characters
        Expect(Prog("s(len: 1, data: ref wide);", members), "TK2001", "wide", 2, catalog: catalog);    // not bytes
        Expect(Prog("s(len: 1, data: ref wide[1]);", members), "TK2001", "wide", 2, catalog: catalog);
        Expect(Prog("s(len: 1, data: ref big);", members), "TK2001", "big", 2, catalog: catalog);       // longer than the buffer
    }

    private static IecFbTypeSymbol IecFb(Compilation c, string field) =>
        (IecFbTypeSymbol)c.Program!.Fields.Single(f => f.Name == field).Type;

    [Fact]
    public void Structure_in_out_errors_are_reported()
    {
        const string members = "Fill f; T_PLAIN data; T_OTHER oth; int num;";
        Expect(Prog("f(rec: ref oth, other: ref oth);", members), "TK2001", "oth", 2, catalog: StCatalog);                // another structure type
        Expect(Prog("f(rec: data, other: ref oth);", members), "TK4007", "rec: data", catalog: StCatalog);        // missing ref
        Expect(Prog("f(n: ref num, rec: ref data, other: ref oth);", members), "TK4007", "n: ref num", catalog: StCatalog); // ref othn an input
        Expect(Prog("f(rec: ref data);", members), "TK4014", "f(rec: ref data)", catalog: StCatalog); // VAR_IN_OUT without an argument
        Expect(Prog("f(rec: ref data, other: ref oth, rec: ref data);", members), "TK4014", "rec", 2, catalog: StCatalog); // twice
        Expect(Prog("f(rec: ref num, other: ref oth);", members), "TK2001", "num", 2, catalog: StCatalog);                // not a structure
        Expect(Prog("f(rec: ref 5, other: ref oth);", members), "TK4016", "5", catalog: StCatalog);    // not a variable
        Expect(Prog("num = (int)f.rec.a;", members), "TK4014", "rec", catalog: StCatalog);                        // an in-out is not readable
        Expect(Prog("f.rec = data;", members), "TK4014", "rec", catalog: StCatalog);                            // nor assignable
        Expect(Prog("g(rec: ref data);", "Plain g; T_PLAIN data;"), "TK4014", "rec", catalog: StCatalog);        // Plain has no in-out
    }

    [Fact]
    public void Named_ref_is_only_for_in_out_of_iec_blocks_and_functions()
    {
        Expect(Prog("r = Scale(x: 1, k: 2, acc: i);", "int r; int i;"), "TK4007", "acc: i", catalog: StCatalog);
        Ok(Prog("r = Scale(x: 1, k: 2, acc: ref i);", "int r; int i;"), StCatalog);
    }
}
