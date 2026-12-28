namespace Takt.Tests.Semantics;

public class CastTests : SemanticTestBase
{
    [Theory]
    [InlineData("bool")]
    [InlineData("byte")]
    [InlineData("sbyte")]
    [InlineData("short")]
    [InlineData("ushort")]
    [InlineData("int")]
    [InlineData("uint")]
    [InlineData("float")]
    [InlineData("double")]
    [InlineData("time")]
    [InlineData("date")]
    [InlineData("tod")]
    [InlineData("dt")]
    [InlineData("word")]
    [InlineData("dword")]
    [InlineData("Mode")]
    public void Text_conversions_have_native_cast_syntax_in_both_directions(string type)
    {
        Ok(Prog($"s = (string)x; x = ({type})s;", $"string s; {type} x;", "enum Mode : byte { Off, On }"));
    }

    [Fact]
    public void The_old_single_argument_spelling_is_rejected()
    {
        Expect(Prog("n = int(x);", "int n; float x;"), "TK2024", "int(x)");
        Expect(Prog("mode = Mode(n);", "Mode mode; int n;", "enum Mode : byte { Off, On }"), "TK2024", "Mode(n)");
        Expect(Prog("d = date(n);", "date d; int n;"), "TK2024", "date(n)");
        Ok(Prog("d = date(2026, 12, 4);", "date d;"));
    }
}
