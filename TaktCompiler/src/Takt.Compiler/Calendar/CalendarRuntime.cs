using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler;

/// <summary>
/// D-081: the functions behind <c>date(y, m, d)</c>, <c>tod(h, m, s[, ms])</c> and <c>dt(y, m, d, h, m, s[, ms])</c>, written
/// in Takt in <c>CalendarRuntime.takt</c>. It is added to a compilation only when one of its sources writes such a call, so
/// other programs do not change; functions which nothing calls are left out of the code (O03).
/// </summary>
internal static class CalendarRuntime
{
    /// <summary>Names of the functions start with this prefix; programs must not declare them.</summary>
    public const string Prefix = "taktCalendar";

    /// <summary>The name of the added source in diagnostics, listings and dependency graphs.</summary>
    public const string FileName = "takt-calendar-runtime.takt";

    public const string DateFunction = Prefix + "Date";
    public const string TodFunction = Prefix + "Tod";
    public const string DtFunction = Prefix + "Dt";

    public static SourceText Source()
    {
        using var stream = typeof(CalendarRuntime).Assembly.GetManifestResourceStream("Takt.Compiler.Calendar.CalendarRuntime.takt")
            ?? throw new InvalidOperationException("The calendar runtime is missing from the compiler.");
        using var reader = new StreamReader(stream);
        return new SourceText(FileName, reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    public static CompilationUnit Parse(SourceText source)
    {
        var result = SyntaxParser.Parse(source, []);
        return result.Root ?? throw new InvalidOperationException(
            $"The calendar runtime does not parse: {string.Join(Environment.NewLine, result.Diagnostics)}");
    }
}
