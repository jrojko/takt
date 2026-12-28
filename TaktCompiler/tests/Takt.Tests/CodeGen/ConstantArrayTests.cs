using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>D-080: <c>const T[N] name = [ ... ];</c> - an array of numbers in code memory (#data + #def, read with LEA and LDI*).</summary>
public class ConstantArrayTests : SemanticTestBase
{
    private static string Xpro(string source)
    {
        var result = XProBackend.Build(Ok(source), "Const", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return result.Text!;
    }

    [Fact]
    public void Table_is_data_in_code_memory_and_an_element_is_read_through_its_address()
    {
        var text = Xpro(Prog("v = Crc[i];", "int i; int v;", "const ushort[3] Crc = [0, 4129, 513];"));
        Assert.Contains("#data byte __Init___Crc", text);
        Assert.Contains("0, 0, 33, 16, 1, 2", text);                 // little endian
        Assert.Contains("#def __Const__Crc uint[3] __Init___Crc", text);
        var read = text.IndexOf("LEA  __Const__Crc", StringComparison.Ordinal);
        Assert.True(read >= 0, text);
        var after = text[read..];
        var order = new[] { "LDX  i", "RCHK 2", "MUL  2", "ADD", "LDIW" }.Select(s => after.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.All(order, o => Assert.True(o >= 0, after));
        Assert.Equal(order.OrderBy(o => o), order);
    }

    [Theory]
    [InlineData("byte", "1, 2, 255", "usint[3]", "LDIB", false)]
    [InlineData("short", "-2, 300, 7", "int[3]", "LDIW", true)]
    [InlineData("int", "-2, 300, 7", "dint[3]", "LDIL", false)]
    [InlineData("uint", "4000000000, 300, 7", "udint[3]", "LDIL", false)]
    [InlineData("float", "1.5, -0.5, 2", "real[3]", "LDIL", false)]
    public void Element_types_use_their_size_and_instruction(string type, string values, string declared, string load, bool extend)
    {
        var text = Xpro(Prog("v = T[i];", "int i; double v;", $"const {type}[3] T = [{values}];"));
        Assert.Contains($"#def __Const__T {declared} __Init___T", text);
        var tail = text[text.IndexOf("LEA  __Const__T", StringComparison.Ordinal)..];
        Assert.Contains(load == "LDIB" ? " LDI " : " " + load, tail.Replace("LDIB", "LDI "));
        if (extend) Assert.Contains("EXTW", tail);
    }

    [Fact]
    public void Bytes_are_little_endian_for_wide_values()
    {
        var text = Xpro(Prog("v = T[i];", "int i; int v;", "const int[2] T = [-6, 100000];"));
        Assert.Contains("250, 255, 255, 255, 160, 134, 1, 0", text);
    }

    [Fact]
    public void Values_are_constant_expressions()
    {
        var text = Xpro(Prog("v = T[i];", "int i; int v;", "const int N = 10; const int[3] T = [N * 2, N + 5, -N];"));
        Assert.Contains("20, 0, 0, 0, 15, 0, 0, 0, 246, 255, 255, 255", text);
    }

    [Fact]
    public void Constant_of_a_type_is_one_table_for_all_instances()
    {
        var text = Xpro(Prog("a.Add(1); b.Add(2);", "M a; M b;",
            "type M { const ushort[3] Steps = [100, 200, 300]; int sum; void Add(int k) { sum = sum + Steps[k]; } }"));
        Assert.Equal(1, text.Split("#data byte __Init___M_Steps").Length - 1);
        Assert.Equal(1, text.Split("#def __Const__M_Steps").Length - 1);
    }

    [Fact]
    public void Two_constants_with_the_same_name_in_different_types_are_two_tables()
    {
        var text = Xpro(Prog("a.Add(1); b.Add(2);", "A a; B b;",
            "type A { const byte[2] T = [1, 2]; int sum; void Add(int k) { sum = T[k]; } } " +
            "type B { const byte[2] T = [3, 4]; int sum; void Add(int k) { sum = T[k]; } }"));
        Assert.Contains("#def __Const__A_T", text);
        Assert.Contains("#def __Const__B_T", text);
    }

    [Fact]
    public void Constant_index_is_range_checked_at_compile_time()
    {
        Expect(Prog("v = T[3];", "int v;", "const int[3] T = [1, 2, 3];"), "TK2018", "3];", 2);
    }

    [Fact]
    public void Number_of_values_must_match_the_length()
    {
        var d = Expect(Prog("", "", "const ushort[4] T = [1, 2, 3];"), "TK2107", "[1, 2, 3]");
        Assert.Contains("3 value(s)", d.Message);
    }

    [Fact]
    public void Value_must_be_a_constant()
    {
        var c = Compile(Prog("", "int x;", "const int[2] T = [1, x];"));
        Assert.NotEmpty(c.Diagnostics);
    }

    [Theory]
    [InlineData("T[0] = 1;", "TK3014")]
    [InlineData("T[i] = T[1] + 1;", "TK3014")]
    [InlineData("ref int r = T[0];", "TK3003")]
    [InlineData("ref int[3] r = T;", "TK2108")]
    [InlineData("v = T;", "TK2108")]
    [InlineData("int[3] copy = T;", "TK2001")]
    public void Table_cannot_be_written_referenced_or_copied(string statement, string code)
    {
        var c = Compile(Prog(statement, "int v; int i;", "const int[3] T = [1, 2, 3];"));
        Assert.Contains(c.Diagnostics, d => d.Code == code);
    }

    [Theory]
    [InlineData("bool[2] T = [true, false]")]
    [InlineData("string[4][2] T = [\"a\", \"b\"]")]
    [InlineData("double[2] T = [1.0, 2.0]")]
    [InlineData("int[2, 2] T = [1, 2, 3, 4]")]
    public void Only_one_dimensional_numeric_tables_are_supported(string declaration)
    {
        var c = Compile(Prog("", "", "const " + declaration + ";"));
        Assert.Contains(c.Diagnostics, d => d.Code == "TK2008");
    }

    [Fact]
    public void Array_without_the_list_is_not_a_constant()
    {
        var c = Compile(Prog("", "", "const int[2] T = 1;"));
        Assert.Contains(c.Diagnostics, d => d.Code == "TK2008");
    }
}
