using System.Collections.Immutable;
using System.Text;
using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Generated;
using Takt.Syntax.Text;

namespace Takt.Syntax.Parsing;

/// <summary>
/// Interpolated strings and JSON templates (X04–X09). The template is split into static text and holes; every hole is
/// parsed by the Takt parser at its original position, so that spans and diagnostics point into the source.
/// </summary>
internal sealed partial class AstBuilder
{
    /// <summary>Stands for a hole while the indentation or the JSON structure of a template is processed.</summary>
    private const char HoleMark = '';

    /// <summary>A template as static characters with their source offsets; a hole is one <see cref="HoleMark"/>.</summary>
    private sealed class Template
    {
        public StringBuilder Text { get; } = new();
        public List<int> Offsets { get; } = [];
        public List<InterpolationHole> Holes { get; } = [];

        public void Add(char c, int offset)
        {
            Text.Append(c);
            Offsets.Add(offset);
        }
    }

    private Expression Interpolated(IToken token, string? modifier, string fullText, SourceSpan span)
    {
        var json = modifier == "json";
        var raw = token.Type != TaktLexer.InterpolatedString;
        var source = token.InputStream.GetText(Interval.Of(0, token.InputStream.Size - 1));
        var interpolated = token.Type != TaktLexer.RawStringLiteral;
        var prefix = token.Type == TaktLexer.InterpolatedRawString ? 5 : token.Type == TaktLexer.InterpolatedString ? 2 : 3;
        var start = token.StartIndex + prefix;
        var end = token.StopIndex + 1 - (raw ? 3 : 1);

        if (ReadTemplate(source, start, end, raw, interpolated) is not { } template)
            return new LiteralExpression(LiteralKind.String, "", fullText, span);

        ImmutableArray<InterpolationPart> parts;
        if (json)
        {
            if (Minify(template, source, span) is not { } minified)
                return new LiteralExpression(LiteralKind.String, "", fullText, span);
            parts = Split(minified, template.Holes, span);
        }
        else
        {
            var text = template.Text.ToString();
            if (raw) text = ParseRawString("\"\"\"" + text + "\"\"\"", span);
            if (modifier == "compact") text = CompactString(text);
            // a rejected indentation yields no text: keep the holes out of the result
            if (template.Holes.Count != text.Count(c => c == HoleMark))
                return new LiteralExpression(LiteralKind.String, "", fullText, span);
            parts = Split(text, template.Holes, span);
        }

        return new InterpolatedStringExpression(json ? InterpolationKind.Json : InterpolationKind.Text, parts, fullText, span);
    }

    private static ImmutableArray<InterpolationPart> Split(string text, List<InterpolationHole> holes, SourceSpan span)
    {
        var parts = ImmutableArray.CreateBuilder<InterpolationPart>();
        var next = 0;
        var from = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != HoleMark) continue;
            if (i > from) parts.Add(new InterpolationText(text[from..i], span));
            if (i < text.Length) parts.Add(holes[next++]);
            from = i + 1;
        }

        return parts.ToImmutable();
    }

    private Template? ReadTemplate(string source, int start, int end, bool raw, bool interpolated)
    {
        var template = new Template();
        for (var i = start; i < end; i++)
        {
            var c = source[i];
            if (c == HoleMark)
                return Invalid(source, i, "the character U+E000 is reserved");
            if (!raw && c == '\\')
            {
                var escaped = source[++i];
                template.Add(escaped switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => escaped }, i - 1);
                continue;
            }

            if (!interpolated || c is not ('{' or '}'))
            {
                template.Add(c, i);
                continue;
            }

            var run = 1;
            while (i + run < end && source[i + run] == c) run++;
            if (!raw)
            {
                // $"…": a doubled brace is a brace, a single one opens a hole
                if (run >= 2)
                {
                    template.Add(c, i);
                    i++;
                    continue;
                }
                if (c == '}') return Invalid(source, i, "a single '}' must be written as '}}'");
            }
            else if (c == '}' || run < 2)
            {
                // $$"""…""": braces are text unless two of them open a hole
                for (var k = 0; k < run; k++) template.Add(c, i + k);
                i += run - 1;
                continue;
            }
            else
            {
                // of a longer run the last two braces open the hole
                for (var k = 0; k < run - 2; k++) template.Add(c, i + k);
                i += run - 2;
            }

            var open = i;
            if (ReadHole(source, open, raw ? 2 : 1, end) is not var (hole, after)) return null;
            if (hole is null) return null;
            template.Add(HoleMark, open);
            template.Holes.Add(hole);
            i = after - 1;
        }

        return template;
    }

    private Template? Invalid(string source, int offset, string reason)
    {
        _diagnostics.Error(SyntaxErrors.InvalidInterpolation, SpanAt(source, offset, offset + 1), reason);
        return null;
    }

    /// <summary>Reads <c>{ expression [: format] }</c> (or with doubled braces) starting at <paramref name="open"/>.</summary>
    private (InterpolationHole? Hole, int After)? ReadHole(string source, int open, int braces, int end)
    {
        var first = open + braces;
        var depth = 0;
        var colon = -1;
        for (var i = first; i < end; i++)
        {
            var c = source[i];
            if (c == '/' && i + 1 < end && source[i + 1] == '*')
            {
                var close = source.IndexOf("*/", i + 2, end - i - 2, StringComparison.Ordinal);
                if (close < 0) break;
                i = close + 1;
                continue;
            }
            if (c == '/' && i + 1 < end && source[i + 1] == '/')
            {
                while (i < end && source[i] is not ('\r' or '\n')) i++;
                continue;
            }
            if (c == '@')
            {
                var lexer = new TaktLexer(new AntlrInputStream(source[i..end]));
                lexer.RemoveErrorListeners();
                var literal = lexer.NextToken();
                if (literal.Type is TaktLexer.TodLiteral or TaktLexer.DtLiteral && literal.StartIndex == 0)
                    i += literal.StopIndex;
                continue;
            }
            if (c == '"')
            {
                for (i++; i < end && source[i] != '"'; i++)
                    if (source[i] == '\\') i++;
                continue;
            }

            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' || c == '}' && depth > 0) depth--;
            // the first ':' outside brackets starts the format, so a conditional expression needs parentheses
            else if (c == ':' && depth == 0 && colon < 0) colon = i;
            else if (c == '}')
            {
                if (braces == 2 && (i + 1 >= end || source[i + 1] != '}')) break;
                var valueEnd = colon < 0 ? i : colon;
                var holeSpan = SpanAt(source, open, i + braces);
                var format = colon < 0 ? null : source[(colon + 1)..i].Trim();
                if (string.IsNullOrWhiteSpace(source[first..valueEnd]) || format is "")
                {
                    Invalid(source, open, "a hole needs an expression and a format after ':' must not be empty");
                    return null;
                }

                var value = ParseHole(source, first, valueEnd);
                return value is null ? null : (new InterpolationHole(value, format,
                    colon < 0 ? holeSpan : SpanAt(source, colon + 1, i), holeSpan), i + braces);
            }
        }

        Invalid(source, open, braces == 1 ? "missing '}'" : "missing '}}'");
        return null;
    }

    private Expression? ParseHole(string source, int start, int end)
    {
        // blank everything before the expression: offsets, lines and columns stay those of the source
        var padded = new char[end];
        for (var i = 0; i < start; i++) padded[i] = source[i] is '\n' or '\r' ? source[i] : ' ';
        source.CopyTo(start, padded, start, end - start);

        var errors = _diagnostics.Items.Count;
        var listener = new SyntaxErrorListener(_filePath, _diagnostics);
        var parser = SyntaxParser.CreateParser(new string(padded), listener);
        var tree = parser.expression();
        if (_diagnostics.Items.Count == errors && parser.CurrentToken.Type != TokenConstants.EOF)
            Invalid(source, parser.CurrentToken.StartIndex, $"unexpected '{parser.CurrentToken.Text}' in a hole");
        return _diagnostics.Items.Count == errors ? Expr(tree) : null;
    }

    private SourceSpan SpanAt(string source, int start, int end)
    {
        (int Line, int Column) Position(int offset)
        {
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < offset; i++)
                if (source[i] == '\n' || source[i] == '\r' && (i + 1 == source.Length || source[i + 1] != '\n'))
                    { line++; lineStart = i + 1; }
            return (line, offset - lineStart + 1);
        }

        var (startLine, startColumn) = Position(start);
        var (endLine, endColumn) = Position(end);
        return new SourceSpan(_filePath, startLine, startColumn, endLine, endColumn, start, end);
    }

    /// <summary>
    /// Checks that the template is one JSON value (RFC 8259) in which holes stand for whole values, and removes the
    /// white space outside JSON strings (X08, X09).
    /// </summary>
    private string? Minify(Template template, string source, SourceSpan span)
    {
        var text = template.Text.ToString();
        var result = new StringBuilder(text.Length);
        var position = 0;
        string? failure = null;
        var failedAt = 0;

        bool Fail(string reason)
        {
            if (failure is null) (failure, failedAt) = (reason, position);
            return false;
        }

        void Space()
        {
            while (position < text.Length && text[position] is ' ' or '\t' or '\r' or '\n') position++;
        }

        bool Take(char expected)
        {
            Space();
            if (position >= text.Length || text[position] != expected) return false;
            result.Append(text[position++]);
            return true;
        }

        bool String()
        {
            if (!Take('"')) return Fail("a string in double quotes is expected");
            while (position < text.Length)
            {
                var c = text[position];
                if (c == HoleMark) return Fail("a hole must be a whole value, not a part of a string or a key");
                if (c < ' ') return Fail("a control character in a string must be escaped");
                result.Append(c);
                position++;
                if (c == '"') return true;
                if (c != '\\') continue;
                if (position >= text.Length) break;
                var escaped = text[position];
                if (escaped == 'u')
                {
                    if (position + 4 >= text.Length || !text.Substring(position + 1, 4).All(char.IsAsciiHexDigit))
                        return Fail("\\u needs four hexadecimal digits");
                    result.Append(text, position, 5);
                    position += 5;
                }
                else if ("\"\\/bfnrt".Contains(escaped))
                {
                    result.Append(escaped);
                    position++;
                }
                else return Fail($"invalid escape '\\{escaped}'");
            }

            return Fail("unterminated string");
        }

        bool Digits()
        {
            var from = position;
            while (position < text.Length && char.IsAsciiDigit(text[position])) result.Append(text[position++]);
            return position > from;
        }

        bool Number()
        {
            if (position < text.Length && text[position] == '-') result.Append(text[position++]);
            if (position < text.Length && text[position] == '0')
            {
                result.Append(text[position++]);
                if (position < text.Length && char.IsAsciiDigit(text[position])) return Fail("a number cannot start with 0");
            }
            else if (!Digits()) return Fail("a value is expected");
            if (position < text.Length && text[position] == '.')
            {
                result.Append(text[position++]);
                if (!Digits()) return Fail("digits are expected after '.'");
            }
            if (position < text.Length && text[position] is 'e' or 'E')
            {
                result.Append(text[position++]);
                if (position < text.Length && text[position] is '+' or '-') result.Append(text[position++]);
                if (!Digits()) return Fail("digits are expected in the exponent");
            }
            return true;
        }

        bool Value(int depth)
        {
            Space();
            if (position >= text.Length) return Fail("a value is expected");
            var c = text[position];
            // the container itself is a level, also when it is empty (TaktFuzz N-018)
            if (c is '{' or '[' && depth >= 32) return Fail("the template is nested too deeply");
            if (c == HoleMark)
            {
                result.Append(text[position++]);
                return true;
            }
            if (c == '"') return String();
            if (c is '{' or '[')
            {
                var close = c == '{' ? '}' : ']';
                Take(c);
                if (Take(close)) return true;
                do
                {
                    if (c == '{')
                    {
                        Space();
                        if (!String()) return false;
                        if (!Take(':')) return Fail("':' is expected after a key");
                    }
                    if (!Value(depth + 1)) return false;
                }
                while (Take(','));
                return Take(close) || Fail($"',' or '{close}' is expected");
            }
            foreach (var word in new[] { "true", "false", "null" })
            {
                if (string.CompareOrdinal(text, position, word, 0, word.Length) != 0) continue;
                result.Append(word);
                position += word.Length;
                return true;
            }
            return Number();
        }

        if (Value(0))
        {
            Space();
            if (position == text.Length) return result.ToString();
            Fail("only one JSON value is allowed");
        }

        var at = failedAt < template.Offsets.Count ? SpanAt(source, template.Offsets[failedAt], template.Offsets[failedAt] + 1) : span;
        _diagnostics.Error(SyntaxErrors.InvalidJsonTemplate, at, failure!);
        return null;
    }
}
