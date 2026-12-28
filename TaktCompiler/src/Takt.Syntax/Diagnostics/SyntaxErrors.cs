namespace Takt.Syntax.Diagnostics;

/// <summary>
/// Diagnostics of the syntax phase (TK0xxx). Semantic diagnostics use TK1xxx and later
/// ranges and are defined in Takt.Compiler. See docs/diagnostics.md.
/// </summary>
public static class SyntaxErrors
{
    /// <summary>Generic parser error: unexpected token.</summary>
    public static readonly DiagnosticDescriptor UnexpectedToken =
        new("TK0001", DiagnosticSeverity.Error, "{0}");

    /// <summary>Lexer: character that cannot start any token.</summary>
    public static readonly DiagnosticDescriptor InvalidCharacter =
        new("TK0002", DiagnosticSeverity.Error, "invalid character {0}");

    /// <summary>Lexer: number glued to letters that are not a time unit.</summary>
    public static readonly DiagnosticDescriptor MalformedNumber =
        new("TK0003", DiagnosticSeverity.Error,
            "malformed numeric literal '{0}'; time units are d, h, min (or m), s and ms (e.g. 2h30min)");

    public static readonly DiagnosticDescriptor UnterminatedString =
        new("TK0004", DiagnosticSeverity.Error, "unterminated string literal");

    public static readonly DiagnosticDescriptor UnterminatedComment =
        new("TK0005", DiagnosticSeverity.Error, "unterminated block comment");

    public static readonly DiagnosticDescriptor IntegerOutOfRange =
        new("TK0006", DiagnosticSeverity.Error, "integer literal '{0}' is too large");

    public static readonly DiagnosticDescriptor TimeOutOfRange =
        new("TK0007", DiagnosticSeverity.Error, "time literal '{0}' exceeds the 32-bit signed time range");

    public static readonly DiagnosticDescriptor InvalidArrayLength =
        new("TK0008", DiagnosticSeverity.Error, "invalid array dimension '{0}': a positive length or bounds lo..hi with lo <= hi (D-054)");

    public static readonly DiagnosticDescriptor CannotReadFile =
        new("TK0009", DiagnosticSeverity.Error, "cannot read source file: {0}");

    public static readonly DiagnosticDescriptor InvalidDateTime =
        new("TK0010", DiagnosticSeverity.Error, "invalid date or time literal '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidTimeLiteral =
        new("TK0011", DiagnosticSeverity.Error, "invalid time literal '{0}': {1}");

    public static readonly DiagnosticDescriptor InvalidRawString =
        new("TK0012", DiagnosticSeverity.Error, "invalid raw string literal: {0}");

    public static readonly DiagnosticDescriptor PreprocessorDirective =
        new("TK0013", DiagnosticSeverity.Error, "{0}");

    public static readonly DiagnosticDescriptor PreprocessorError =
        new("TK0014", DiagnosticSeverity.Error, "#error {0}");

    public static readonly DiagnosticDescriptor PreprocessorWarning =
        new("TK0015", DiagnosticSeverity.Warning, "#warning {0}");

    public static readonly DiagnosticDescriptor InvalidInterpolation =
        new("TK0016", DiagnosticSeverity.Error, "invalid interpolated string: {0}");

    public static readonly DiagnosticDescriptor InvalidJsonTemplate =
        new("TK0017", DiagnosticSeverity.Error, "invalid JSON template: {0}");
}
