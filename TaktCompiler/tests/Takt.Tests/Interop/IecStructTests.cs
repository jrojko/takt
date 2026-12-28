using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;

namespace Takt.Tests.Interop;

/// <summary>Import of IEC STRUCT types and VAR_GLOBAL variables (D-049).</summary>
public class IecStructTests : SemanticTestBase
{
    private const string ProjectSt = """
        (* comment with TYPE inside *)
        VAR_GLOBAL
           pozice : USINT;
        END_VAR

        TYPE
          T_JAL : STRUCT
            cmd    : USINT;  (* command *)
            t1, t2 : BOOL;
            hist   : ARRAY[0..2] OF UINT;
            shifted : ARRAY[1..3] OF INT;
          END_STRUCT;
          T_INIT : STRUCT
            x : DINT := 5;
          END_STRUCT;
        END_TYPE

        VAR_GLOBAL
          zal_101 {PUBLIC} : T_JAL; (* web *)
          zal_102, zal_103 : T_JAL;
        END_VAR

        VAR_GLOBAL CONSTANT
          LIMIT : INT := 10;
        END_VAR

        FUNCTION_BLOCK fbX
          VAR_INPUT
            inside : BOOL;
          END_VAR
          VAR_GLOBAL
            notGlobal : BOOL;
          END_VAR
        END_FUNCTION_BLOCK
        """;

    [Fact]
    public void St_structs_and_globals_are_read()
    {
        var catalog = StDeclarations.Catalog([ProjectSt]);
        var jal = Assert.Single(catalog.Structs, s => s.Name == "T_JAL");
        Assert.Equal(["cmd", "t1", "t2", "hist", "shifted"], jal.Members.Select(m => m.Name));
        Assert.Equal(new IecStructMember("hist", "UINT", 3, 0), jal.Members[3]);
        Assert.Equal(new IecStructMember("shifted", "INT", 3, 1), jal.Members[4]);
        Assert.False(jal.HasInitialValues);
        Assert.True(Assert.Single(catalog.Structs, s => s.Name == "T_INIT").HasInitialValues);

        Assert.Equal(["pozice", "zal_101", "zal_102", "zal_103", "LIMIT"], catalog.Globals.Select(g => g.Name));
        Assert.Equal("T_JAL", catalog.Globals.Single(g => g.Name == "zal_101").Type);
        Assert.Equal(IecAccess.ReadOnly, catalog.Globals.Single(g => g.Name == "LIMIT").Access);
        Assert.DoesNotContain(catalog.Globals, g => g.Name == "notGlobal");
    }

    [Fact]
    public void Iec_structs_are_usable_from_takt()
    {
        var catalog = IecCatalog.Merge([Catalog, StDeclarations.Catalog([ProjectSt])]);
        var c = Ok("""
            program P
            {
                T_JAL copy;
                int sum;
                void Takt()
                {
                    ref t_jal web = ZAL_101;
                    zal_101.CMD = 1;
                    copy = zal_102;
                    zal_103 = copy;
                    sum = (int)(copy.hist[2]) + web.cmd + LIMIT;
                    web.t2 = copy.T1;
                }
            }
            """, catalog);
        var jal = Assert.IsType<StructTypeSymbol>(c.Program!.Fields.Single(f => f.Name == "copy").Type);
        Assert.True(jal.IsIec);
        Assert.Equal(BuiltinTypeSymbol.Byte, jal.LookupField("CMD")!.Type);
    }

    [Fact]
    public void Unsupported_iec_struct_members_and_initial_values_are_reported()
    {
        var catalog = IecCatalog.Merge([Catalog, StDeclarations.Catalog([ProjectSt])]);
        // D-054: ARRAY[1..3] keeps its bounds: shifted[1] is the first element, shifted[0] is outside
        Expect(Prog("x = zal_101.shifted[0];", "int x;"), "TK2018", "0]", catalog: catalog);
        Expect(Prog("", "T_INIT t;"), "TK2008", "T_INIT", catalog: catalog);
        Expect(Prog("LIMIT = 1;"), "TK3014", "LIMIT", catalog: catalog);
    }

    [Fact]
    public void Library_structs_are_read()
    {
        const string lib = """
            (*` {CSY}Knihovna{ENU}Library : SysLib{} 5.4 *)
            TYPE TTecoDateTime :
              STRUCT
                year             : usint;  (*`{ENU} last two numbers*)
                milisec          : uint;
              END_STRUCT;
            END_TYPE

            __DECL FUNCTION GetDateTime : dt
              VAR
                tmp              : TTecoDateTime;
              END_VAR
            END_FUNCTION
            """;
        var catalog = MlbReader.Read(lib, "SysLib");
        var s = Assert.Single(catalog.Structs);
        Assert.Equal("TTecoDateTime", s.Name);
        Assert.Equal("SysLib", s.Library);
        Assert.Equal(["year", "milisec"], s.Members.Select(m => m.Name));
        Assert.Empty(catalog.Globals);
        Assert.Single(catalog.Pous);
    }
}
