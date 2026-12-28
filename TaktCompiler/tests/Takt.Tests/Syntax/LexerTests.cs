using Antlr4.Runtime;
using Takt.Syntax.Generated;
using Takt.Syntax;
using Takt.Syntax.Text;

namespace Takt.Tests.Syntax;

/// <summary>1. Lexer tests: token classification of the generated TaktLexer.</summary>
public class LexerTests
{
    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Interpolation_does_not_activate_a_commented_define(string eol)
    {
        var text = string.Join(eol, "program P { void Takt(){ string s = $\"{\"//\"}\"; /*",
            "#define FLAG", "*/", "#if FLAG", "int a=1;", "#else", "int a=2;", "#endif", "} }");
        var source = new SourceText("P", text);
        Assert.Empty(SyntaxParser.Parse(source, []).Diagnostics);
        var inactive = Assert.Single(SyntaxParser.GetInactiveRanges(source, []));
        Assert.Equal("int a=1;", text[inactive.Start..inactive.End]);
        var control = Assert.Single(SyntaxParser.GetInactiveRanges(source, ["FLAG"]));
        Assert.Equal("int a=2;", text[control.Start..control.End]);
    }

    [Theory]
    [InlineData("$\"{1 /* : */ + 2}\"")]
    [InlineData("$\"{1 /* } */ + 2}\"")]
    [InlineData("$$\"\"\"{{1 /* : */ + 2}}\"\"\"")]
    [InlineData("$\"{@12:34:56.789}\"")]
    [InlineData("$\"{1 + 2}\"")]
    public void Hole_ignores_delimiters_inside_tokens(string expression)
    {
        Assert.Empty(SyntaxParser.Parse("program P {void Takt(){string s=" + expression + ";}}").Diagnostics);
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Diagnostics_and_eof_have_exclusive_positions(string eol)
    {
        var empty = SyntaxParser.Parse("// text" + eol).Root!.Span;
        Assert.Equal((2, 1), (empty.EndLine, empty.EndColumn));
        var error = Assert.Single(SyntaxParser.Parse("// text" + eol + "/*" + eol + "abc").Diagnostics);
        Assert.Equal((2, 1, 3, 4), (error.Span.StartLine, error.Span.StartColumn, error.Span.EndLine, error.Span.EndColumn));
        Assert.Equal(5 + eol.Length, error.Span.Length);
    }

    private static List<(int Type, string Text)> Lex(string input)
    {
        var lexer = new TaktLexer(new AntlrInputStream(input));
        lexer.RemoveErrorListeners();
        return lexer.GetAllTokens().Select(t => (t.Type, t.Text)).ToList();
    }

    private static int Single(string input)
    {
        var tokens = Lex(input);
        Assert.Single(tokens);
        return tokens[0].Type;
    }

    [Theory]
    [InlineData("type", TaktLexer.TYPE)]
    [InlineData("program", TaktLexer.PROGRAM)]
    [InlineData("interface", TaktLexer.INTERFACE)]
    [InlineData("in", TaktLexer.IN)]
    [InlineData("out", TaktLexer.OUT)]
    [InlineData("ref", TaktLexer.REF)]
    [InlineData("using", TaktLexer.USING)]
    [InlineData("global", TaktLexer.GLOBAL)]
    [InlineData("extern", TaktLexer.EXTERN)]
    [InlineData("retain", TaktLexer.RETAIN)]
    [InlineData("foreach", TaktLexer.FOREACH)]
    [InlineData("void", TaktLexer.VOID)]
    [InlineData("bool", TaktLexer.BOOL)]
    public void Keywords_are_lowercase(string text, int expected) => Assert.Equal(expected, Single(text));

    [Theory]
    [InlineData("Type")]     // spec § 2.1: Type is not the keyword type
    [InlineData("TYPE")]
    [InlineData("Program")]
    [InlineData("IN")]       // IEC input name, e.g. TON.IN
    [InlineData("BOOL")]     // BOOL is not the built-in (bool)(that is a semantic matter; lexically an identifier)
    [InlineData("Takt")]
    [InlineData("takt")]
    [InlineData("_x1")]
    [InlineData("ISwitchable")]
    public void Case_variants_of_keywords_and_type_names_are_identifiers(string text) =>
        Assert.Equal(TaktLexer.Identifier, Single(text));

    [Theory]
    [InlineData("500ms")]
    [InlineData("5s")]
    [InlineData("10min")]
    [InlineData("2h")]
    [InlineData("0ms")]
    [InlineData("10m")]
    [InlineData("1.5s")]
    public void Time_literals(string text) => Assert.Equal(TaktLexer.TimeLiteral, Single(text));

    [Theory]
    [InlineData("@2026-11-24", TaktLexer.DateLiteral)]
    [InlineData("@1970-01-01", TaktLexer.DateLiteral)]
    [InlineData("@06:30", TaktLexer.TodLiteral)]
    [InlineData("@23:59:59.999", TaktLexer.TodLiteral)]
    [InlineData("@2026-11-24T11:38:52.35", TaktLexer.DtLiteral)]
    [InlineData("@2026-11-24T06:30", TaktLexer.DtLiteral)]
    public void Date_and_time_literals(string text, int token) => Assert.Equal(token, Single(text));

    [Theory]
    [InlineData("0x1F", TaktLexer.HexLiteral)]
    [InlineData("0XFFFF", TaktLexer.HexLiteral)]
    [InlineData("0xG1", TaktLexer.MalformedNumber)]
    [InlineData("0x1Fz", TaktLexer.MalformedNumber)]
    [InlineData("<<", TaktLexer.SHL)]
    [InlineData(">>", TaktLexer.SHR)]
    [InlineData("|", TaktLexer.PIPE)]
    [InlineData("^", TaktLexer.CARET)]
    [InlineData("~", TaktLexer.TILDE)]
    [InlineData("&", TaktLexer.AMP)]
    [InlineData("&&", TaktLexer.AND_AND)]
    [InlineData("||", TaktLexer.OR_OR)]
    public void Hex_literals_and_bitwise_operators(string text, int token) => Assert.Equal(token, Single(text));

    [Theory]
    [InlineData("500msx")]
    [InlineData("5sec")]
    [InlineData("12abc")]
    [InlineData("1.5sec")]
    [InlineData("2h30mx")]
    public void Number_glued_to_letters_is_one_malformed_token(string text) =>
        Assert.Equal(TaktLexer.MalformedNumber, Single(text));

    [Fact]
    public void Numbers()
    {
        Assert.Equal(TaktLexer.IntegerLiteral, Single("42"));
        Assert.Equal(TaktLexer.RealLiteral, Single("3.25"));
    }

    [Fact]
    public void Strings_and_error_tokens()
    {
        Assert.Equal(TaktLexer.StringLiteral, Single("\"a \\\"b\\\" \\\\ \\n\""));
        Assert.Equal(TaktLexer.StringLiteral, Single("\"Příliš žluťoučký\""));
        Assert.Equal(TaktLexer.UnterminatedString, Single("\"abc"));
        Assert.Equal(TaktLexer.UnterminatedRawString, Single("\"\"\"abc\n"));
        Assert.Equal(TaktLexer.UnterminatedBlockComment, Single("/* never closed"));
        Assert.Equal(TaktLexer.UnterminatedBlockComment, Single("/* a ** b *"));
    }

    [Fact]
    public void Comments_and_whitespace_are_skipped()
    {
        var tokens = Lex("a // line\r\n/* block\n ** */ b\t");
        Assert.Equal(["a", "b"], tokens.Select(t => t.Text));
    }

    [Fact]
    public void Block_comment_ending_with_double_star_is_terminated() =>
        Assert.Equal(["x"], Lex("/* a **/ x").Select(t => t.Text));

    [Fact]
    public void Longest_match_for_operators()
    {
        var tokens = Lex("a<=b==c!=d&&e||!f&g");
        Assert.Equal(
            [TaktLexer.Identifier, TaktLexer.LE, TaktLexer.Identifier, TaktLexer.EQ, TaktLexer.Identifier,
             TaktLexer.NE, TaktLexer.Identifier, TaktLexer.AND_AND, TaktLexer.Identifier, TaktLexer.OR_OR,
             TaktLexer.NOT, TaktLexer.Identifier, TaktLexer.AMP, TaktLexer.Identifier],
            tokens.Select(t => t.Type));
    }
}
