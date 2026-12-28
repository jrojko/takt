using Takt.Syntax;
using Takt.Syntax.Ast;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Syntax;

/// <summary>
/// AST golden files and locale independence (spec § 2.1, "Povinné testy" 5).
/// Golden files: tests/Takt.Tests/Golden/*.ast.txt. To regenerate after an intended change run
/// the tests with TAKT_UPDATE_GOLDEN=1 and review the diff.
/// </summary>
public class GoldenAndLocaleTests
{
    public static TheoryData<string, string> GoldenCases => new()
    {
        { "tests/Takt.Tests/TestData/projects/house/House.takt", "House.ast.txt" },
        { "tests/Takt.Tests/TestData/syntax/all-syntax.takt", "all-syntax.ast.txt" },
    };

    [Theory]
    [MemberData(nameof(GoldenCases))]
    public void Ast_dump_matches_golden_file(string source, string golden)
    {
        // Relative path so that the dump does not depend on the checkout location.
        var text = File.ReadAllText(Path.Combine(RepoRoot, source));
        var result = SyntaxParser.Parse(text, source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var actual = AstPrinter.Print(result.Root!);

        var goldenPath = RepoPath("tests", "Takt.Tests", "Golden", golden);
        if (Environment.GetEnvironmentVariable("TAKT_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(goldenPath, actual);
        }

        Assert.True(File.Exists(goldenPath), $"Golden file missing: {goldenPath} (run with TAKT_UPDATE_GOLDEN=1)");
        var expected = File.ReadAllText(goldenPath).ReplaceLineEndings("\n");
        Assert.Equal(expected, actual);
    }

    private const string LocaleSample = """
        program Indicator
        {
            int Index;
            int index;
            int III;
            float gain = 3.25;
            time t = 10min;
            bool Ii;

            void Takt() { index = Index + III; gain = gain * 1.5; }
            void takt() { }
        }
        """;

    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    [InlineData("tr-TR")]   // dotted/dotless i: ToUpper("i") != "I" in Turkish
    public void Parsing_is_independent_of_current_culture(string culture)
    {
        var reference = WithCulture("en-US", () => AstPrinter.Print(ParseOk(LocaleSample)));
        var actual = WithCulture(culture, () => AstPrinter.Print(ParseOk(LocaleSample)));
        Assert.Equal(reference, actual);
        Assert.Contains("Literal real 3.25", actual);   // decimal point, not comma
        Assert.Contains("Field int Index", actual);
        Assert.Contains("Field int index", actual);
    }

    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("tr-TR")]
    public void Diagnostics_are_independent_of_current_culture(string culture)
    {
        const string bad = "program P { int x = 99999999999999999999; }";
        var reference = WithCulture("en-US", () => string.Join("\n", SyntaxParser.Parse(bad).Diagnostics));
        var actual = WithCulture(culture, () => string.Join("\n", SyntaxParser.Parse(bad).Diagnostics));
        Assert.Equal(reference, actual);
    }
}
