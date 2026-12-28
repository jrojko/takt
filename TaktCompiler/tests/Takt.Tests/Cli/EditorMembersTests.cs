using Takt.Cli;

namespace Takt.Tests.Cli;

public class EditorMembersTests
{
    private const string Template = """
        program P
        {
            string[10] s;
            string[10 tracked] t;
            int n;
            void Takt()
            {
                @
            }
        }
        """;

    [Theory]
    [InlineData("n = s.", false)]
    [InlineData("if (t.", true)]
    [InlineData("on rising(t.", true)]
    [InlineData("n = t.Left(1).", true)]
    public void Members_of_an_unfinished_expression_come_from_the_receiver_type(string line, bool tracked)
    {
        var text = Template.Replace("@", line);
        var result = EditorMembers.Analyze(null, text, null, text.IndexOf(line, StringComparison.Ordinal) + line.Length);

        Assert.True(result.Analyzed);
        Assert.Contains(result.Members, m => m.Name == "IndexOf" && m.Parameters.Count == 1);
        Assert.Equal(tracked, result.Members.Any(m => m.Name == "Truncated"));
    }

    [Fact]
    public void Uses_of_unchanged_text_carry_positions_and_signatures()
    {
        var text = Template.Replace("@", "n = s.IndexOf(\"a\");");
        var use = Assert.Single(EditorMembers.Analyze(null, text, null, null).Uses);

        Assert.Equal("IndexOf", text[use.Start..use.End]);
        Assert.Equal("int string[10].IndexOf(string text)", use.Member.Signature);
    }

    [Fact]
    public void Input_initializer_resolves_completion_and_definition_in_the_declaring_instance()
    {
        const string text = """
            type Source { bool lower; bool upper; }
            type Light { in bool button; }
            program P
            {
                Source stairs;
                bool enabled => true;
                Light light = { button = stairs.lower || enabled };
                void Takt() { }
            }
            """;
        var use = text.LastIndexOf("lower", StringComparison.Ordinal);
        var path = Path.GetFullPath("test.takt");
        var exact = EditorMembers.Analyze(path, text, null, null);
        Assert.Empty(exact.Diagnostics);
        var symbol = Assert.Single(exact.Symbols, s => s.Start == use);
        Assert.Equal("lower", symbol.Member.Name);
        Assert.Equal(1, symbol.Member.Declaration?.Line);
        var port = Assert.Single(exact.Symbols, s => s.Start == text.LastIndexOf("button", StringComparison.Ordinal));
        Assert.Equal(2, port.Member.Declaration?.Line);
        var completion = EditorMembers.Analyze(path, text, null, use);
        Assert.Contains(completion.Members, s => s.Name == "upper");
        Assert.DoesNotContain(completion.Members, s => s.Name.StartsWith("<input", StringComparison.Ordinal));
    }
}
