using Takt.Syntax.Text;

namespace Takt.Syntax.Diagnostics;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// A compiler message. <see cref="Code"/> is stable (tests and documentation refer to it);
/// <see cref="Message"/> is human readable and may be reworded.
/// </summary>
public sealed record Diagnostic(DiagnosticSeverity Severity, string Code, string Message, SourceSpan Span)
{
    public bool IsError => Severity == DiagnosticSeverity.Error;

    /// <summary>
    /// MSBuild canonical form <c>file(line,col): error TK0001: message</c>, which Visual Studio,
    /// VS Code and most CI log parsers turn into clickable locations.
    /// </summary>
    public override string ToString()
    {
        var severity = Severity switch
        {
            DiagnosticSeverity.Error => "error",
            DiagnosticSeverity.Warning => "warning",
            _ => "info",
        };
        return $"{Span.FilePath}({Span.StartLine},{Span.StartColumn}): {severity} {Code}: {Message}";
    }
}

/// <summary>Accumulates diagnostics in the order they were reported.</summary>
public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _items = [];

    public IReadOnlyList<Diagnostic> Items => _items;

    public bool HasErrors => _items.Any(d => d.IsError);

    public void Add(Diagnostic diagnostic) => _items.Add(diagnostic);

    public void AddRange(IEnumerable<Diagnostic> diagnostics) => _items.AddRange(diagnostics);

    public void Error(DiagnosticDescriptor descriptor, SourceSpan span, params object[] args)
        => _items.Add(descriptor.Create(span, args));

    /// <summary>Diagnostics sorted by file, position and code – deterministic output.</summary>
    public IReadOnlyList<Diagnostic> ToSortedList() =>
        _items
            .OrderBy(d => d.Span.FilePath, StringComparer.Ordinal)
            .ThenBy(d => d.Span.StartOffset)
            .ThenBy(d => d.Code, StringComparer.Ordinal)
            .ToList();
}

/// <summary>Template of a diagnostic: stable code, severity and message format.</summary>
public sealed record DiagnosticDescriptor(string Code, DiagnosticSeverity Severity, string MessageFormat)
{
    public Diagnostic Create(SourceSpan span, params object[] args) =>
        new(Severity, Code, args.Length == 0 ? MessageFormat : string.Format(System.Globalization.CultureInfo.InvariantCulture, MessageFormat, args), span);
}
