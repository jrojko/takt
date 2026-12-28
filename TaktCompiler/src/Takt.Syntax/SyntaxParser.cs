using Antlr4.Runtime;
using Antlr4.Runtime.Atn;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Generated;
using Takt.Syntax.Parsing;
using Takt.Syntax.Text;

namespace Takt.Syntax;

/// <summary>Result of parsing one source file.</summary>
/// <param name="Root">The AST, or null when the file contains syntax errors.</param>
/// <param name="Diagnostics">Syntax diagnostics, in source order.</param>
public sealed record ParseResult(CompilationUnit? Root, IReadOnlyList<Diagnostic> Diagnostics)
{
    public bool Success => Root is not null && !Diagnostics.Any(d => d.IsError);
}

/// <summary>A half-open range of inactive source in UTF-16 offsets.</summary>
public readonly record struct InactiveRange(int Start, int End);

/// <summary>Entry point of the Takt frontend: source text → AST + diagnostics.</summary>
public static class SyntaxParser
{
    public static ParseResult ParseFile(string path)
    {
        string content;
        try
        {
            content = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var span = new SourceSpan(path, 1, 1, 1, 1, 0, 0);
            return new ParseResult(null, [SyntaxErrors.CannotReadFile.Create(span, ex.Message)]);
        }

        return Parse(new SourceText(path, content));
    }

    public static ParseResult Parse(string content, string filePath = "<input>") =>
        Parse(new SourceText(filePath, content));

    public static ParseResult Parse(SourceText source) => Parse(source, []);

    public static bool IsUserDefine(string name) => Preprocessor.CanDefine(name);

    /// <summary>Returns inactive source ranges without parsing the source, even during incomplete edits.</summary>
    public static IReadOnlyList<InactiveRange> GetInactiveRanges(SourceText source, IReadOnlyCollection<string> defines)
    {
        var ranges = new List<InactiveRange>();
        new Preprocessor(source, new DiagnosticBag(), defines).Run(ranges);
        return ranges;
    }

    public static ParseResult Parse(SourceText source, IReadOnlyCollection<string> defines)
    {
        var diagnostics = new DiagnosticBag();
        var preprocessor = new Preprocessor(source, diagnostics, defines);
        var content = preprocessor.Run();
        if (diagnostics.HasErrors)
        {
            return new ParseResult(null, diagnostics.ToSortedList());
        }
        var listener = new SyntaxErrorListener(source.FilePath, diagnostics);

        var parser = CreateParser(content, listener);
        var tree = parser.compilationUnit();

        // The AST is only built from an error-free parse tree; after error recovery the tree
        // may lack mandatory children and building a partial AST is not needed yet.
        if (diagnostics.HasErrors)
        {
            return new ParseResult(null, NestedTemplate(parser, content, source.FilePath) is { } nested
                ? [.. diagnostics.ToSortedList().Where(d => d.Span.StartOffset < nested.Span.StartOffset), nested]
                : diagnostics.ToSortedList());
        }

        var root = new AstBuilder(source.FilePath, diagnostics).Build(tree) with { SymbolChanges = [.. preprocessor.SymbolChanges] };
        return new ParseResult(diagnostics.HasErrors ? null : root, diagnostics.ToSortedList());
    }

    /// <summary>
    /// D-112: a quote or a brace in a string of a template nested in a hole ends the token of the outer template too early
    /// and every later token is wrong. Reports the first such template instead of the errors which follow from it.
    /// </summary>
    private static Diagnostic? NestedTemplate(TaktParser parser, string content, string path)
    {
        var tokens = (CommonTokenStream)parser.TokenStream;
        tokens.Fill();
        foreach (var token in tokens.GetTokens())
        {
            if (token.Type is not (TaktLexer.InterpolatedString or TaktLexer.UnterminatedString)
                || content[token.StartIndex] != '$') continue;
            var nested = false;
            var end = TemplateEnd(content, token.StartIndex, ref nested);
            if (!nested || end < 0 || end == token.StopIndex + 1) continue;
            var span = new SourceSpan(path, token.Line, token.Column + 1, token.Line, token.Column + 3,
                token.StartIndex, token.StartIndex + 2);
            return SyntaxErrors.InvalidInterpolation.Create(span,
                "a string inside a nested template cannot contain a quote or a brace; assign the nested text to a variable first");
        }
        return null;
    }

    /// <summary>The offset after the template <c>$"…"</c> at <paramref name="at"/> when templates may nest freely, or -1.</summary>
    private static int TemplateEnd(string text, int at, ref bool nested)
    {
        for (var i = at + 2; i < text.Length && text[i] is not ('\r' or '\n'); i++)
        {
            if (text[i] == '"') return i + 1;
            if (text[i] == '\\' || text[i] == '{' && i + 1 < text.Length && text[i + 1] == '{') i++;
            else if (text[i] == '{')
            {
                var depth = 1;
                for (i++; depth > 0; i++)
                {
                    if (i >= text.Length || text[i] is '\r' or '\n') return -1;
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}') depth--;
                    else if (text[i] == '$' && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        nested = true;
                        if ((i = TemplateEnd(text, i, ref nested)) < 0) return -1;
                        i--;
                    }
                    else if (text[i] == '"')
                    {
                        for (i++; i < text.Length && text[i] != '"'; i++)
                        {
                            if (text[i] is '\r' or '\n') return -1;
                            if (text[i] == '\\') i++;
                        }
                    }
                }
                i--;
            }
        }
        return -1;
    }

    // ANTLR increments its line number on LF only. Keep the original text for
    // raw literals and offsets, but report a lone CR as LF to the lexer.
    private sealed class SourceStream(string text) : AntlrInputStream(text)
    {
        public override int LA(int i)
        {
            var c = base.LA(i);
            return c == '\r' && base.LA(i == -1 ? 1 : i + 1) != '\n' ? '\n' : c;
        }
    }

    /// <summary>
    /// Creates a configured ANTLR parser. Exposed to tests (ambiguity detection);
    /// the rest of the compiler only uses <see cref="Parse(SourceText)"/>.
    /// </summary>
    internal static TaktParser CreateParser(string content, object listener, PredictionMode? mode = null)
    {
        // AntlrInputStream indexes UTF-16 code units, so token offsets match string indices.
        var lexer = new TaktLexer(new SourceStream(content));
        lexer.RemoveErrorListeners();
        if (listener is IAntlrErrorListener<int> lexerListener)
        {
            lexer.AddErrorListener(lexerListener);
        }

        var parser = new TaktParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        if (listener is IAntlrErrorListener<IToken> parserListener)
        {
            parser.AddErrorListener(parserListener);
        }

        parser.Interpreter.PredictionMode = mode ?? PredictionMode.LL;
        return parser;
    }
}
