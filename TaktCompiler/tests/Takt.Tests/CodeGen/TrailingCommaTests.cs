using Takt.Backend.XPro;
using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class TrailingCommaTests : SemanticTestBase
{
    private const string Source = """
        enum Mode { Off, On~ }
        interface I { int Read(int n~); }
        interface J { event Changed(int reading~); }
        type Sensor : I, J~
        {
            in int step;
            out int last;
            event Changed(int reading~);
            int Read(int n~) { return n + step; }
            void Send() { last = step; emit Changed(step~); }
        }
        struct Payload { [JsonName("v"~), JsonFormat("F2"~)~] float value; }
        int Add(int a, int b~) { return a + b; }
        const int[2~] Table = [10, 20~];
        static assert(Mode.On != Mode.Off~);
        static assert(1 in [1, 2~], "membership"~);
        program P
        {
            int previous0;
            int previous1;
            Sensor[2~] sensors = [{ step = 1, last = &previous0~ }, { step = 2, last = &previous1~ }~];
            int[2, 2~] matrix;
            string[20~][2~] labels;
            string[100 tracked] input;
            int count;
            int[2] items;
            int reported;
            bool ready;
            Payload payload;
            on sensors[1~].Changed(int reading~) { reported = reading; }
            int Combine(int a, int b~) { return Add(a, b~); }
            void Takt()
            {
                int a = 0;
                int b = 0;
                for (a = 0, b = 0~; a < 2; a++, b++~)
                    matrix[a, b~] = Table[a~];
                (a, b~) = (b, a~);
                a = Combine(b: b, a: a~);
                a = a switch { 0 => 10, _ => 20~ };
                ready = json.parse(input, { "v": out payload.value, "items"?: out items, count: out count~ }~);
                on rising(ready~) { sensors[1~].Send(); }
                reported = sensors[1~].Read(n: matrix[0, 0~]~);
            }
        }
        """;

    [Theory]
    [InlineData(",")]
    [InlineData(", // end of list\n")]
    [InlineData(", /* end of list */")]
    public void Trailing_comma_preserves_AST_and_xPRO(string separator)
    {
        var plain = Source.Replace("~", "");
        var withComma = Source.Replace("~", separator);

        Assert.Equal(AstPrinter.Print(TestUtil.ParseOk(plain), withSpans: false),
            AstPrinter.Print(TestUtil.ParseOk(withComma), withSpans: false));
        Assert.Equal(Xpro(plain), Xpro(withComma));
    }

    [Theory]
    [InlineData("[HaLight(Name = \"light\", Id = \"lamp\"~)] global bool light;")]
    [InlineData("program P { void Takt() { for (i = 0~; ; i++~) {} } }")]
    [InlineData("program P { on sensors[0, 1~].Changed {} }")]
    [InlineData("const int tracked = 2; global int[1, tracked~] a;")]
    public void Additional_list_variants_preserve_AST(string template)
    {
        var plain = template.Replace("~", "");
        var withComma = template.Replace("~", ",");
        Assert.Equal(AstPrinter.Print(TestUtil.ParseOk(plain), withSpans: false),
            AstPrinter.Print(TestUtil.ParseOk(withComma), withSpans: false));
    }

    [Theory]
    [InlineData("type C : I| J~ {}")]
    [InlineData("type C : ~ {}")]
    [InlineData("enum E { A| B~ }")]
    [InlineData("enum E { ~ }")]
    [InlineData("[A| B~] global int x;")]
    [InlineData("[~] global int x;")]
    [InlineData("[A(1| 2~)] global int x;")]
    [InlineData("[A(~)] global int x;")]
    [InlineData("int F(int a| int b~) { return a; }")]
    [InlineData("int F(~) { return 0; }")]
    [InlineData("global int[1| 2~] a;")]
    [InlineData("global int[~] a;")]
    [InlineData("global string[10][2~] a;")]
    [InlineData("global string[10][~] a;")]
    [InlineData("global int[2] a = [1| 2~];")]
    [InlineData("global int[2] a = [~];")]
    [InlineData("const int[2] A = [1| 2~];")]
    [InlineData("const int[2] A = [~];")]
    [InlineData("global C c = { a = 1| b = 2~ };")]
    [InlineData("global C c = { ~ };")]
    [InlineData("static assert(true| \"message\"~);")]
    [InlineData("static assert(~);")]
    [InlineData("program P { on sensors[0| 1~].Changed {} }")]
    [InlineData("program P { on sensors[~].Changed {} }")]
    [InlineData("program P { void Takt() { emit E(a| b~); } }")]
    [InlineData("program P { void Takt() { emit E(~); } }")]
    [InlineData("program P { void Takt() { on rising(a| b~) {} } }")]
    [InlineData("program P { void Takt() { on rising(~) {} } }")]
    [InlineData("program P { void Takt() { F(a: 1| b: 2~); } }")]
    [InlineData("program P { void Takt() { F(~); } }")]
    [InlineData("program P { void Takt() { (a| b~) = (1, 2); } }")]
    [InlineData("program P { void Takt() { (a, b) = (1| 2~); } }")]
    [InlineData("program P { void Takt() { for (a = 0| b = 0~; ; ) {} } }")]
    [InlineData("program P { void Takt() { for (~; ; ) {} } }")]
    [InlineData("program P { void Takt() { for (; ; a++| b++~) {} } }")]
    [InlineData("program P { void Takt() { for (; ; ~) {} } }")]
    [InlineData("program P { void Takt() { a = x in [1| 2~]; } }")]
    [InlineData("program P { void Takt() { a = x in [~]; } }")]
    [InlineData("program P { void Takt() { a = x switch { 1 => 2| _ => 3~ }; } }")]
    [InlineData("program P { void Takt() { a = x switch { ~ }; } }")]
    [InlineData("program P { void Takt() { a = cells[i| j~]; } }")]
    [InlineData("program P { void Takt() { a = cells[~]; } }")]
    [InlineData("program P { void Takt() { json.parse(s, { \"i\": out i| \"j\": out j~ }); } }")]
    [InlineData("program P { void Takt() { json.parse(s, { ~ }); } }")]
    public void Empty_items_and_extra_commas_are_syntax_errors(string template)
    {
        AssertInvalid(template.Replace("|", ",").Replace("~", ",,"));
        if (template.Contains('|'))
            AssertInvalid(template.Replace("|", ",,").Replace("~", ""));
    }

    [Theory]
    [InlineData("global int[2] a = [~];")]
    [InlineData("global C c = {~};")]
    [InlineData("global int[~] a;")]
    [InlineData("global string[10][~] a;")]
    [InlineData("[A(~)] global int x;")]
    [InlineData("program P { event E(~); void Takt(~) { emit E(~); F(~); } }")]
    [InlineData("program P { void Takt() { for (~; ; ~) {} } }")]
    [InlineData("program P { void Takt() { a = x in [~]; } }")]
    [InlineData("program P { void Takt() { a = x switch {~}; } }")]
    [InlineData("program P { void Takt() { json.parse(s, {~}); } }")]
    public void Empty_lists_remain_valid_and_cannot_contain_a_comma(string template)
    {
        TestUtil.ParseOk(template.Replace("~", ""));
        AssertInvalid(template.Replace("~", ","));
    }

    [Theory]
    [InlineData("global string[20 tracked,] s;")]
    [InlineData("program P { on sensors[int i,].Changed {} }")]
    [InlineData("program P { void Takt() { a = flags[1..7,]; } }")]
    [InlineData("program P { void Takt() { a = (x,); } }")]
    [InlineData("program P { void Takt() { (a,) = (1,); } }")]
    [InlineData("program P { void Takt() { for (int i = 0,; ; ) {} } }")]
    [InlineData("program P { void Takt() { for (; i < 2,; ) {} } }")]
    [InlineData("program P { void Takt() { x in 1..2,; } }")]
    public void Comma_is_rejected_outside_a_list(string source) => AssertInvalid(source);

    private static void AssertInvalid(string source)
    {
        var parsed = SyntaxParser.Parse(source);
        Assert.False(parsed.Success, source);
        Assert.Contains(parsed.Diagnostics, diagnostic => diagnostic.IsError);
    }

    private static string Xpro(string source)
    {
        var result = XProBackend.Build(Ok(source), "TrailingComma", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        // Full-line comments include the original Takt source, including its punctuation.
        return string.Join('\n', result.Text!.Split('\n').Where(line => !line.StartsWith(';')));
    }
}
