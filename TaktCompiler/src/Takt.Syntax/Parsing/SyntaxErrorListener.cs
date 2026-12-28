using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Generated;
using Takt.Syntax.Text;

namespace Takt.Syntax.Parsing;

/// <summary>
/// Turns ANTLR lexer/parser errors into Takt diagnostics with file, line and column.
/// ANTLR's own wording ("mismatched input … expecting …") is replaced by a shorter
/// "unexpected X; expected Y" form, and error tokens of the lexer get dedicated codes.
/// </summary>
internal sealed class SyntaxErrorListener : IAntlrErrorListener<int>, IAntlrErrorListener<IToken>
{
    private const int MaxExpectedShown = 8;

    private readonly string _filePath;
    private readonly DiagnosticBag _diagnostics;

    public SyntaxErrorListener(string filePath, DiagnosticBag diagnostics)
    {
        _filePath = filePath;
        _diagnostics = diagnostics;
    }

    // Lexer: a character that does not start any token.
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line,
        int charPositionInLine, string msg, RecognitionException e)
    {
        var lexer = (Lexer)recognizer;
        var start = lexer.TokenStartCharIndex;
        var stop = lexer.InputStream.Index;
        var text = ((ICharStream)lexer.InputStream).GetText(Interval.Of(start, Math.Max(start, stop)));
        var ch = text.Length > 0 ? text[..1] : "?";
        var span = new SourceSpan(_filePath, line, charPositionInLine + 1, line, charPositionInLine + 2, start, start + 1);
        _diagnostics.Error(SyntaxErrors.InvalidCharacter, span, Describe(ch));
    }

    // Parser.
    public void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line,
        int charPositionInLine, string msg, RecognitionException e)
    {
        var span = TokenSpan(offendingSymbol, line, charPositionInLine);

        switch (offendingSymbol.Type)
        {
            case TaktLexer.MalformedNumber:
                _diagnostics.Error(SyntaxErrors.MalformedNumber, span, offendingSymbol.Text);
                return;
            case TaktLexer.UnterminatedString:
            case TaktLexer.UnterminatedRawString:
                _diagnostics.Error(SyntaxErrors.UnterminatedString, span);
                return;
            case TaktLexer.UnterminatedBlockComment:
                _diagnostics.Error(SyntaxErrors.UnterminatedComment, span);
                return;
        }

        var parser = (Parser)recognizer;
        if (parser.Context is TaktParser.DoWhileStatementContext loop
            && loop.RPAREN()?.Symbol is { TokenIndex: >= 0 } close
            && parser.GetExpectedTokens() is { Count: 1 } expectedAtLoopEnd
            && expectedAtLoopEnd.Contains(TaktLexer.SEMI))
        {
            _diagnostics.Error(SyntaxErrors.UnexpectedToken, TokenSpan(close, close.Line, close.Column),
                "missing ';' after the condition of a 'do ... while' loop");
            return;
        }

        string message;
        if (e is NoViableAltException prediction)
        {
            // The expected set of a failed prediction belongs to the decision start, not to the
            // point of failure, and is misleading; give the token and a targeted hint instead.
            var start = prediction.StartToken;
            if (parser.Context is TaktParser.DeclarationContext
                && start.Type == TaktLexer.Identifier
                && start.Text != "type"
                && string.Equals(start.Text, "type", StringComparison.OrdinalIgnoreCase)
                && offendingSymbol.Type == TaktLexer.LBRACE
                && offendingSymbol.TokenIndex == start.TokenIndex + 2
                && parser.InputStream is ITokenStream tokens
                && tokens.Get(start.TokenIndex + 1).Type == TaktLexer.Identifier)
            {
                span = TokenSpan(start, start.Line, start.Column);
                message = $"use lowercase 'type' instead of '{start.Text}' to declare a type";
            }
            else
            {
                message = $"unexpected {TokenText(offendingSymbol)}" + MissingSemicolonHint(parser, offendingSymbol);
            }
        }
        else
        {
            var expected = ExpectedTokens(parser, e);
            if (msg.StartsWith("missing ", StringComparison.Ordinal) && expected is not null)
            {
                message = $"missing {expected} before {TokenText(offendingSymbol)}";
            }
            else
            {
                message = expected is null
                    ? $"unexpected {TokenText(offendingSymbol)}"
                    : $"unexpected {TokenText(offendingSymbol)}; expected {expected}";
            }
        }

        _diagnostics.Error(SyntaxErrors.UnexpectedToken, span, message + ReactiveWhileHint(parser, offendingSymbol));
    }

    /// <summary>
    /// After a forgotten ';' the keyword of the next 'while' statement reads as the modifier of a reactive
    /// expression, so the error appears only behind its condition.
    /// </summary>
    private static string ReactiveWhileHint(Parser parser, IToken offending)
    {
        if (parser.InputStream is not ITokenStream tokens) return string.Empty;
        for (var i = offending.TokenIndex - 1; i > 0; i--)
        {
            var token = tokens.Get(i);
            if (token.Type is TaktLexer.SEMI or TaktLexer.LBRACE or TaktLexer.RBRACE) break;
            if (token.Type != TaktLexer.WHILE) continue;
            // hidden tokens are skipped by the lexer, so the previous token is the last one of the expression
            var previous = tokens.Get(i - 1);
            return previous.Line < token.Line
                    && previous.Type is not (TaktLexer.SEMI or TaktLexer.LBRACE or TaktLexer.RBRACE)
                    && EndsOperand(previous)
                ? $"; 'while' continues the expression of line {previous.Line}: missing ';' at its end?"
                : string.Empty;
        }
        return string.Empty;
    }

    private static bool EndsOperand(IToken token) => token.Type is TaktLexer.Identifier or TaktLexer.RPAREN
        or TaktLexer.RBRACK or TaktLexer.IntegerLiteral or TaktLexer.HexLiteral or TaktLexer.BinaryLiteral or TaktLexer.OctalLiteral or TaktLexer.RealLiteral
        or TaktLexer.TimeLiteral or TaktLexer.StringLiteral or TaktLexer.RawStringLiteral
        or TaktLexer.InterpolatedString or TaktLexer.InterpolatedRawString or TaktLexer.TRUE or TaktLexer.FALSE
        or TaktLexer.DateLiteral or TaktLexer.TodLiteral or TaktLexer.DtLiteral or TaktLexer.INCREMENT or TaktLexer.DECREMENT;

    /// <summary>
    /// The most common C#-style mistake: a statement or declaration that is not terminated,
    /// so the next line's first token is unexpected.
    /// </summary>
    private static string MissingSemicolonHint(Parser parser, IToken offending)
    {
        if (offending.TokenIndex <= 0 || parser.InputStream is not ITokenStream tokens)
        {
            return string.Empty;
        }

        var previous = tokens.Get(offending.TokenIndex - 1);
        var endsOperand = previous.Type is TaktLexer.Identifier or TaktLexer.RPAREN or TaktLexer.RBRACK
            or TaktLexer.IntegerLiteral or TaktLexer.HexLiteral or TaktLexer.BinaryLiteral or TaktLexer.OctalLiteral or TaktLexer.RealLiteral or TaktLexer.TimeLiteral
            or TaktLexer.StringLiteral or TaktLexer.RawStringLiteral
            or TaktLexer.InterpolatedString or TaktLexer.InterpolatedRawString or TaktLexer.TRUE or TaktLexer.FALSE or TaktLexer.RBRACE
            or TaktLexer.DateLiteral or TaktLexer.TodLiteral or TaktLexer.DtLiteral or TaktLexer.INCREMENT or TaktLexer.DECREMENT;
        var endLine = previous.Type is TaktLexer.RawStringLiteral or TaktLexer.InterpolatedRawString
            ? previous.Line + previous.Text.Count(c => c == '\n')
            : previous.Line;
        return endsOperand && endLine < offending.Line
            ? $"; missing ';' at the end of line {endLine}?"
            : string.Empty;
    }

    private SourceSpan TokenSpan(IToken token, int line, int column)
    {
        if (token.Type == TokenConstants.EOF)
        {
            return new SourceSpan(_filePath, line, column + 1, line, column + 1, token.StartIndex, token.StartIndex);
        }

        var end = AstBuilder.EndPosition(token);
        return new SourceSpan(_filePath, line, column + 1, end.Line, end.Column,
            token.StartIndex, token.StopIndex + 1);
    }

    private static string? ExpectedTokens(Parser parser, RecognitionException? e)
    {
        var set = e?.GetExpectedTokens() ?? parser.GetExpectedTokens();
        if (set is null || set.Count == 0)
        {
            return null;
        }

        var names = set.ToList()
            .Select(t => DisplayName(parser.Vocabulary, t))
            .Distinct()
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        if (names.Count > MaxExpectedShown)
        {
            return null; // a long list is noise; "unexpected X" is clearer
        }

        return names.Count == 1 ? names[0] : "one of " + string.Join(", ", names);
    }

    private static string DisplayName(IVocabulary vocabulary, int tokenType)
    {
        if (tokenType == TokenConstants.EOF)
        {
            return "end of file";
        }

        return tokenType switch
        {
            TaktLexer.Identifier => "identifier",
            TaktLexer.IntegerLiteral => "integer",
            TaktLexer.RealLiteral => "real number",
            TaktLexer.TimeLiteral => "time literal",
            TaktLexer.StringLiteral or TaktLexer.RawStringLiteral
                or TaktLexer.InterpolatedString or TaktLexer.InterpolatedRawString => "string",
            _ => vocabulary.GetLiteralName(tokenType) ?? vocabulary.GetDisplayName(tokenType),
        };
    }

    private static string TokenText(IToken token) => token.Type switch
    {
        TokenConstants.EOF => "end of file",
        TaktLexer.Identifier => $"identifier '{token.Text}'",
        _ => $"'{token.Text}'",
    };

    private static string Describe(string ch)
    {
        var c = ch[0];
        var text = char.IsControl(c) || char.IsWhiteSpace(c)
            ? $"U+{(int)c:X4}"
            : $"'{ch}' (U+{(int)c:X4})";
        // Spec § 2.1: identifiers are ASCII in 0.2; Unicode only in strings and comments.
        return c > 0x7F ? text + "; Takt 0.2 identifiers are ASCII only, non-ASCII text is allowed in strings and comments" : text;
    }
}
