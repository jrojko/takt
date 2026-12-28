namespace Takt.Tests.Semantics;

/// <summary>L40 + B02: sizeof of bool, bool arrays and Takt structs follows the layout of the target.</summary>
public class SizeofLayoutTests : SemanticTestBase
{
    [Fact]
    public void Bools_and_bool_arrays()
    {
        Ok(Prog("bool b; static assert(sizeof(b) == 1);", "bool[17] flags; bool[3, 3] grid;", top: """
            static assert(sizeof(bool) == 1);
            """).Replace("void Takt()", "static assert(sizeof(flags) == 3); static assert(sizeof(grid) == 2);\n    void Takt()"));
    }

    [Fact]
    public void Structs_pack_consecutive_bools_without_alignment()
    {
        Ok(Prog("""
            static assert(sizeof(Pos) == 2);
            static assert(sizeof(Config) == 11);
            static assert(sizeof(Flags) == 5);
            static assert(sizeof(Nine) == 2);
            static assert(sizeof(Split) == 4);
            static assert(sizeof(history) == 6);
            static assert(sizeof(cfg.limits) == 4);
            static assert(sizeof(Mixed) == 1 + 2 + 8 + 4 + 9 + 10 + 2);
            static assert(sizeof(Even) == 2 + 2 + 1);
            static assert(sizeof(Empty) == 1);
            """, "Config cfg; Pos[3] history; int[sizeof(Config)] image;", top: """
            struct Pos { byte value; bool moving; }
            struct Config { byte up; byte down; Pos[2] limits; bool enabled; float gain; }
            struct Flags { bool a; bool b; bool c; bool d; bool e; bool f; float humidity; }
            struct Nine { bool a; bool b; bool c; bool d; bool e; bool f; bool g; bool h; bool i; }
            struct Split { bool a; Pos nested; bool b; }
            enum Mode : byte { Off }
            struct Mixed { Mode mode; short s; double d; time t; string[8] text; string[8 tracked] log; byte[2] raw; }
            struct Even { short s; bool[10] flags; bool after; }
            struct Empty { }
            """));
    }

    [Fact]
    public void Struct_size_is_usable_in_bounds_before_the_struct_is_declared()
    {
        Ok(Prog("static assert(countof(image) == 6);", "byte[sizeof(Later)] image;", top: """
            struct Earlier { byte[sizeof(Later)] bytes; }
            struct Later { int a; short b; }
            """));
    }

    [Fact]
    public void Unknown_layouts_are_rejected()
    {
        Expect(Prog("var n = sizeof(Light);", top: "type Light { int level; }"), "TK2035", "Light);");
        Expect(Prog("var n = sizeof(Odd);", top: "struct Odd { byte a; bool[8] flags; }"), "TK2035", "Odd);");
        var cycle = Compile(Prog("", top: "struct Loop { byte[sizeof(Loop)] bytes; }"));
        Assert.Contains(cycle.Diagnostics, d => d.Code == "TK2035");
    }
}
