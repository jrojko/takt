namespace Takt.Tests.Semantics;

/// <summary>L37: constant expressions in array bounds and string capacities.</summary>
public class ArrayBoundTests : SemanticTestBase
{
    [Fact]
    public void Constant_expressions_give_lengths_bounds_and_capacities()
    {
        Ok(Prog("""
            const int Local = Count + 1;
            int[a * 10] data;
            int[Local, 2] grid;
            static assert(countof(data) == 50);
            static assert(countof(grid) == 8);
            """, """
            int[a * 10] pole;
            int[-Count..Count] window;
            int[1..a, 0..Count - 1] table;
            string[a * 4] text;
            string[a][Count] texts;
            Row row;
            static assert(countof(pole) == 50);
            static assert(countof(window) == 7);
            static assert(countof(table) == 15);
            static assert(sizeof(text) == 21);
            static assert(countof(texts) == 3);
            static assert(countof(row) == 6);
            """, top: """
            const int a = 5;
            const int Count = 3;
            alias Row = int[Count * 2];
            """));
    }

    [Fact]
    public void Bounds_may_refer_forward_to_constants_enum_items_and_type_members()
    {
        Ok(Prog("int[Box.Size] copy; static assert(countof(copy) == 4);", "Box box; Data data;", top: """
            struct Data { int[Later] values; int[Box.Size] more; int[(int)Mode.Last] modes; }
            type Box
            {
                int[Size] slots;
                const int Size = Later * 2;
            }
            const int Later = (int)Mode.Last - 1;
            enum Mode { A, B, C, Last }
            """));
    }

    [Fact]
    public void Bounds_that_are_not_constant_integers_are_rejected()
    {
        Expect(Prog("", "int count; int[count] data;"), "TK2084", "count]");
        Expect(Prog("var count = 4; int[count * 2] data;"), "TK2084", "count * 2");
        Expect(Prog("", "int[Half] data;", top: "const float Half = 2.5;"), "TK2084", "Half]");
        Expect(Prog("", "int[0..true] data;"), "TK2084", "true");
        Expect(Prog("", "int[Missing] data;"), "TK1002", "Missing");
    }

    [Fact]
    public void Invalid_lengths_and_bounds_are_rejected()
    {
        Expect(Prog("", "int[N - 3] data;", top: "const int N = 3;"), "TK0008", "N - 3");
        Expect(Prog("", "int[N..N - 1] data;", top: "const int N = 3;"), "TK0008", "N..N - 1");
        Expect(Prog("", "string[N * 100] data;", top: "const int N = 3;"), "TK2029", "string[N * 100]");
    }

    [Fact]
    public void Cycles_through_bounds_are_reported()
    {
        var cycle = Compile(Prog("", "int x;", top: "const int A = B; const int B = A; struct S { int[A] v; }"));
        Assert.Contains(cycle.Diagnostics, d => d.Code == "TK2036");
        var alias = Compile(Prog("", "Row x;", top: "const int N = countof(Row); alias Row = int[N];"));
        Assert.Contains(alias.Diagnostics, d => d.Code == "TK1013");
    }

    [Fact]
    public void Indexing_statements_are_not_mistaken_for_declarations()
    {
        Ok(Prog("""
            data[a] = 1;
            data[a + 1] = 2;
            grid[a, a - 1] = 3;
            int[a] other;
            other[0] = data[a];
            """, "int[10] data; int[3, 3] grid;", top: "const int a = 1;"));
    }
}
