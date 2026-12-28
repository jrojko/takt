using Antlr4.Runtime;
using Antlr4.Runtime.Atn;
using Antlr4.Runtime.Dfa;
using Antlr4.Runtime.Misc;
using Antlr4.Runtime.Sharpen;
using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Syntax;

/// <summary>2. Parser tests: acceptance, rejection and diagnostics.</summary>
public class ParserTests
{
    [Fact]
    public void Cast_has_unary_precedence_and_does_not_steal_grouped_arithmetic()
    {
        var sum = Assert.IsType<BinaryExpression>(ParseExpression("(int)-x + y"));
        var cast = Assert.IsType<CastExpression>(sum.Left);
        Assert.Equal("int", cast.TargetType.Name.FullName);
        Assert.IsType<UnaryExpression>(cast.Operand);
        Assert.IsType<BinaryExpression>(ParseExpression("(a) - b"));
        Assert.IsType<BinaryExpression>(ParseExpression("(a) & b"));
        Assert.IsType<IndexExpression>(ParseExpression("(a)[i]"));
        Assert.IsType<CastExpression>(ParseExpression("(N.Mode)3"));
        Assert.IsType<UpdateExpression>(ParseExpression("(i)++"));
    }

    [Theory]
    [InlineData("int int = 10;")]
    [InlineData("byte byte = 1;")]
    public void Builtin_type_keywords_cannot_be_local_identifiers(string source)
    {
        var result = SyntaxParser.Parse(new Takt.Syntax.Text.SourceText("cast.takt", $"program P {{ void Takt() {{ {source} }} }}"));
        Assert.False(result.Success);
    }

    // --- positive -------------------------------------------------------------

    [Fact]
    public void House_example_parses_without_diagnostics()
    {
        var result = SyntaxParser.ParseFile(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.takt"));
        Assert.Empty(result.Diagnostics);
        Assert.True(result.Success);
    }

    [Fact]
    public void Syntax_corpus_parses_without_diagnostics()
    {
        var result = SyntaxParser.ParseFile(RepoPath("tests", "Takt.Tests", "TestData", "syntax", "all-syntax.takt"));
        Assert.True(result.Diagnostics.Count == 0, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void Postfix_increment_parses_as_an_update_statement()
    {
        var statement = Assert.IsType<ExpressionStatement>(Assert.Single(ParseStatements("i++;")));
        var update = Assert.IsType<UpdateExpression>(statement.Expression);
        Assert.True(update.Increment);
        Assert.True(update.Postfix);
        Assert.Equal("i", Assert.IsType<NameExpression>(update.Target).Name.Text);
    }

    [Fact]
    public void String_append_parses_as_compound_assignment()
    {
        var statement = Assert.IsType<ExpressionStatement>(Assert.Single(ParseStatements("""text += "x";""")));
        var assignment = Assert.IsType<AssignmentExpression>(statement.Expression);
        Assert.True(assignment.IsAppend);
        Assert.Equal("text", Assert.IsType<NameExpression>(assignment.Target).Name.Text);
        Assert.Equal("x", Assert.IsType<LiteralExpression>(assignment.Value).Value);
    }

    [Fact]
    public void Preprocessor_masks_inactive_text_and_keeps_directives_inside_active_literals()
    {
        var source = """"
            #define MODE
            #if MODE && (!false == true)
              #warning active
            /* A directive inside this comment is ordinary text.
            #error comment
            */
            global string text = """
                #error raw string
                """;
            #elif true
            /* """ invalid disabled source
            #if true
            #error inactive
            #endif
            #else
            invalid
            #endif
            """".ReplaceLineEndings("\r\n");
        var result = SyntaxParser.Parse(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal("TK0015", warning.Code);
        Assert.Equal((3, 3), (warning.Span.StartLine, warning.Span.StartColumn));
        Assert.Equal(source.IndexOf("#warning", StringComparison.Ordinal), warning.Span.StartOffset);
    }

    [Fact]
    public void Region_directives_preserve_active_code_raw_text_and_diagnostic_positions()
    {
        var source = """"
            #region Přízemí
              #region Commands
              #if false
              #endregion
              global int inactive;
              #else
              global string label = """
                #region raw text
                #endregion
                """;
              #endif
              #endregion
              #warning kept
            """".ReplaceLineEndings("\r\n");

        var result = SyntaxParser.Parse(source);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var declaration = Assert.IsType<GlobalDeclaration>(Assert.Single(result.Root!.Declarations));
        Assert.Equal("label", declaration.Name.Text);
        var initializer = Assert.IsType<ExpressionInitializer>(declaration.Initializer);
        var literal = Assert.IsType<LiteralExpression>(initializer.Expression);
        Assert.Equal("#region raw text\n#endregion", literal.Value);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal("TK0015", warning.Code);
        Assert.Equal((13, 3), (warning.Span.StartLine, warning.Span.StartColumn));
        Assert.Equal(source.IndexOf("#warning", StringComparison.Ordinal), warning.Span.StartOffset);
    }

    [Fact]
    public void Every_example_file_parses()
    {
        string[] files = [.. new[] { ExamplePath(), RepoPath("tests", "verify") }.SelectMany(d => Directory.GetFiles(d, "*.takt", SearchOption.AllDirectories))];
        Assert.Contains(files, f => f.EndsWith("Toggle.takt", StringComparison.Ordinal));
        foreach (var file in files)
        {
            var result = SyntaxParser.ParseFile(file);
            Assert.True(result.Success, file + "\n" + string.Join("\n", result.Diagnostics));
        }
    }

    [Theory]
    [InlineData("valid-identifiers.takt")]
    // The following are syntactically valid; their errors are semantic (milestone B).
    [InlineData("invalid-entrypoint.takt")]
    [InlineData("invalid-iec-export.takt")]
    [InlineData("invalid-public-export.takt")]
    public void Case_sensitivity_scenarios_that_are_syntactically_valid(string file)
    {
        var result = SyntaxParser.ParseFile(RepoPath("tests", "case-sensitivity", file));
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("")]
    [InlineData("// only a comment\n")]
    [InlineData("using A.B.C;")]
    [InlineData("namespace A.B { }")]
    [InlineData("program P { }")]
    [InlineData("type T { }")]
    [InlineData("interface I { }")]
    [InlineData("enum E { A }")]
    [InlineData("global bool g;")]
    [InlineData("extern int e;")]
    [InlineData("void F() { }")]
    // Syntactically fine, semantically wrong – the parser must not reject them:
    [InlineData("program P { BOOL b; Void Takt() { } }")]
    [InlineData("program P { void Takt() { var x = 3; } }")]
    [InlineData("program P { in bool b; void Takt() { 1 < 2 < 3; } }")]
    public void Minimal_inputs_parse(string source) => ParseOk(source);

    // --- ambiguity --------------------------------------------------------------

    private sealed class AmbiguityCollector : BaseErrorListener
    {
        public List<string> Reports { get; } = [];

        public override void ReportAmbiguity(Parser recognizer, DFA dfa, int startIndex, int stopIndex,
            bool exact, BitSet ambigAlts, ATNConfigSet configs)
        {
            var rule = recognizer.RuleNames[dfa.atnStartState.ruleIndex];
            Reports.Add($"{rule}: '{recognizer.TokenStream.GetText(Interval.Of(startIndex, stopIndex))}'");
        }

        public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol,
            int line, int charPositionInLine, string msg, RecognitionException e) =>
            Reports.Add($"syntax error {line}:{charPositionInLine} {msg}");
    }

    [Theory]
    [InlineData("tests/Takt.Tests/TestData/projects/house/House.takt")]
    [InlineData("tests/Takt.Tests/TestData/syntax/all-syntax.takt")]
    public void Grammar_has_no_exact_ambiguities_on_sample(string relativePath)
    {
        // r1 fix: before it, `[HaLight(Name = "x")]` was ambiguous (attributeArgument alt 1 vs 2).
        var text = File.ReadAllText(Path.Combine(RepoRoot, relativePath));
        var collector = new AmbiguityCollector();
        var parser = SyntaxParser.CreateParser(text, collector, PredictionMode.LL_EXACT_AMBIG_DETECTION);
        parser.AddErrorListener(collector);
        parser.compilationUnit();
        Assert.True(collector.Reports.Count == 0, string.Join("\n", collector.Reports));
    }

    // --- negative -------------------------------------------------------------

    public static TheoryData<string, string, string, int, int> InvalidPrograms => new()
    {
        // name, source, expected code, line, column of the FIRST diagnostic
        { "unterminated preprocessor branch", "  #if true\nglobal int x;", "TK0013", 1, 3 },
        { "active preprocessor error", "#if TAKT\n  #error cannot build\n#endif", "TK0014", 2, 3 },
        { "missing semicolon", "program P {\n  bool a\n  void Takt() { }\n}", "TK0001", 3, 3 },
        { "unclosed brace", "program P {\n  void Takt() {\n  }\n", "TK0001", 4, 1 },
        { "invalid character", "program P { void Takt() { a = b @ c; } }", "TK0002", 1, 33 },
        { "non-ASCII identifier", "program P { bool stavŘ; }", "TK0002", 1, 22 },
        { "malformed time", "program P { void Takt() { t = 500msx; } }", "TK0003", 1, 31 },
        { "submillisecond time", "program P { time t = 1.0001s; }", "TK0011", 1, 22 },
        { "unordered time units", "program P { time t = 1s2min; }", "TK0011", 1, 22 },
        { "repeated minute unit", "program P { time t = 1min2m; }", "TK0011", 1, 22 },
        { "overflowing time total", "program P { time t = 2147483s648ms; }", "TK0007", 1, 22 },
        { "unterminated string", "program P { string s = \"abc;\n}", "TK0004", 1, 24 },
        { "unterminated raw string", "program P { string s = \"\"\"abc;\n}", "TK0004", 1, 24 },
        { "raw string indentation", "program P { string s = \"\"\"\na\n  \"\"\"; }", "TK0012", 1, 24 },
        { "unterminated comment", "program P { /* never closed\n }", "TK0005", 1, 13 },
        { "integer too large", "program P { int x = 99999999999999999999; }", "TK0006", 1, 21 },
        { "time too large", "program P { time t = 600h; }", "TK0007", 1, 22 },
        { "zero array length", "program P { int[0] a; }", "TK0008", 1, 17 },
        { "reversed array bounds", "program P { int[5..1] a; }", "TK0008", 1, 17 },
        { "negative array length", "program P { int[-3] a; }", "TK0008", 1, 17 },
        { "hex literal too large", "program P { dword d = 0x1FFFFFFFF; }", "TK0006", 1, 23 },
        { "malformed hex literal", "program P { dword d = 0xFG; }", "TK0003", 1, 23 },
        { "no such date", "program P { date d = @2026-02-29; }", "TK0010", 1, 22 },
        { "invalid @ date-time", "program P { dt d = @2026-02-29T22:00; }", "TK0010", 1, 20 },
        { "month 13", "program P { date d = @2026-13-01; }", "TK0010", 1, 22 },
        { "year zero", "program P { date d = @0000-12-31; }", "TK0010", 1, 22 },
        { "year above 9999", "program P { date d = @10000-01-01; }", "TK0010", 1, 22 },
        { "hour 24", "program P { tod t = @24:00; }", "TK0010", 1, 21 },
        { "minute 60", "program P { tod t = @12:60; }", "TK0010", 1, 21 },
        { "four decimal places", "program P { tod t = @12:00:00.0001; }", "TK0010", 1, 21 },
        { "invalid date in dt", "program P { dt t = @2026-04-31T12:00; }", "TK0010", 1, 20 },
        { "IEC date literal", "program P { date x = D#2026-11-24; }", "TK0002", 1, 23 },
        { "IEC tod literal", "program P { tod x = TOD#06:32:15.08; }", "TK0002", 1, 24 },
        { "IEC dt literal", "program P { dt x = DT#2026-11-24-06:32; }", "TK0002", 1, 22 },
        { "builtin type as a declared name", "type int { int n; }", "TK0001", 1, 6 },
        { "class keyword", "class Foo { }", "TK0001", 1, 11 },
        { "uppercase keyword PROGRAM", "PROGRAM P { }", "TK0001", 1, 11 },
        { "top-level field without global", "bool x;", "TK0001", 1, 7 },
        { "generic type member", "type T { List<int> items; }", "TK0001", 1, 14 },
        { "lambda", "program P { void Takt() { f = (x) => x; } }", "TK0001", 1, 35 },
        { "foreach with colon", "type T { void M() { foreach (ref I l : ls) l.Off(); } }", "TK0001", 1, 38 },
        { "nested namespace", "namespace A { namespace B { } }", "TK0001", 1, 15 },
        { "missing return type", "program P { Takt() { } }", "TK0001", 1, 17 },
        { "else without if", "program P { void Takt() { else x = 1; } }", "TK0001", 1, 27 },
        { "statement at top level", "x = 1;", "TK0001", 1, 3 },
        { "array length statement", "program P { int[int x] a; }", "TK0001", 1, 21 },
    };

    [Theory]
    [MemberData(nameof(InvalidPrograms))]
    public void Invalid_programs_report_diagnostic_at_position(string name, string source, string code, int line, int column)
    {
        var result = SyntaxParser.Parse(source, "bad.takt");
        Assert.False(result.Success, name);
        Assert.Null(result.Root);
        var first = result.Diagnostics[0];
        Assert.True((code, line, column) == (first.Code, first.Span.StartLine, first.Span.StartColumn),
            $"{name}: expected {code} at {line}:{column}, got {first}\nall: {string.Join("\n", result.Diagnostics)}");
        Assert.Equal("bad.takt", first.Span.FilePath);
        Assert.Equal(DiagnosticSeverity.Error, first.Severity);
    }

    [Fact]
    public void Diagnostic_text_names_file_line_column_and_expected_token()
    {
        var result = SyntaxParser.Parse("program P\n}", "dir/broken.takt");
        Assert.Equal("dir/broken.takt(2,1): error TK0001: missing '{' before '}'",
            Assert.Single(result.Diagnostics).ToString());
    }

    [Theory]
    [InlineData("Type", "\n")]
    [InlineData("TYPE", " ")]
    public void Mis_cased_type_keyword_points_to_the_keyword_and_suggests_lowercase(string keyword, string separator)
    {
        var result = SyntaxParser.Parse($"{keyword} Light{separator}{{ }}", "bad.takt");
        Assert.False(result.Success);
        Assert.Equal($"bad.takt(1,1): error TK0001: use lowercase 'type' instead of '{keyword}' to declare a type",
            result.Diagnostics[0].ToString());
    }

    [Theory]
    [InlineData("program P { void Takt() { int do = 0; } }")]
    [InlineData("struct do { int Value; }")]
    public void Do_is_not_an_identifier(string source)
    {
        var result = SyntaxParser.Parse(source);
        Assert.False(result.Success);
        var d = result.Diagnostics[0];
        Assert.Equal("TK0001", d.Code);
        Assert.Equal(source.IndexOf("do", StringComparison.Ordinal), d.Span.StartOffset);
    }

    [Theory]
    [InlineData("do { }", "")]
    [InlineData("do { }", "\nint next = 1;")]
    [InlineData("do x = 1;", "\nint next = 1;")]
    public void Missing_do_while_semicolon_points_to_the_end_of_the_condition(string body, string following)
    {
        var source = $"program P {{ void Takt() {{ {body} while (false){following}\n}} }}";
        var d = Assert.Single(SyntaxParser.Parse(source).Diagnostics);
        Assert.Equal("TK0001", d.Code);
        Assert.Equal(source.IndexOf("false)", StringComparison.Ordinal) + "false".Length, d.Span.StartOffset);
        Assert.Equal("missing ';' after the condition of a 'do ... while' loop", d.Message);
    }

    [Fact]
    public void Missing_semicolon_message_is_readable()
    {
        var d = SyntaxParser.Parse("program P {\n  bool a\n  void Takt() { }\n}").Diagnostics[0];
        Assert.Equal("TK0001", d.Code);
        Assert.Equal("unexpected 'void'; missing ';' at the end of line 2?", d.Message);
    }

    [Fact]
    public void End_of_file_is_named_in_message()
    {
        var d = SyntaxParser.Parse("program P {").Diagnostics[0];
        Assert.Contains("end of file", d.Message);
    }

    [Fact]
    public void Non_ascii_identifier_message_explains_rule()
    {
        var d = SyntaxParser.Parse("program P { bool stavŘ; }").Diagnostics[0];
        Assert.Contains("ASCII", d.Message);
        Assert.Contains("U+0158", d.Message);
    }

    [Fact]
    public void Multiple_errors_are_all_reported_in_source_order()
    {
        var result = SyntaxParser.Parse("program P { bool a = 1msx; int b = 9999999999999999999999; void Takt() { x = @; } }");
        Assert.True(result.Diagnostics.Count >= 2, string.Join("\n", result.Diagnostics));
        Assert.Equal(result.Diagnostics.OrderBy(d => d.Span.StartOffset), result.Diagnostics);
    }

    [Fact]
    public void Missing_file_is_a_diagnostic_not_an_exception()
    {
        var result = SyntaxParser.ParseFile(Path.Combine(RepoRoot, "does-not-exist.takt"));
        Assert.Equal("TK0009", Assert.Single(result.Diagnostics).Code);
    }
}
