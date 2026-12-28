namespace Takt.Syntax.Text;

/// <summary>
/// Region of a source file. Lines and columns are 1-based; the end position is
/// exclusive (it points just after the last character). Offsets are 0-based
/// character indices into <see cref="SourceText.Content"/>.
/// A tab counts as one column.
/// </summary>
public readonly record struct SourceSpan(
    string FilePath,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    int StartOffset,
    int EndOffset)
{
    public static SourceSpan None { get; } = new(string.Empty, 0, 0, 0, 0, 0, 0);

    public int Length => EndOffset - StartOffset;

    /// <summary>Span covering both <paramref name="a"/> and <paramref name="b"/> (same file).</summary>
    public static SourceSpan Cover(SourceSpan a, SourceSpan b)
    {
        var start = a.StartOffset <= b.StartOffset ? a : b;
        var end = a.EndOffset >= b.EndOffset ? a : b;
        return new SourceSpan(a.FilePath, start.StartLine, start.StartColumn, end.EndLine, end.EndColumn,
            start.StartOffset, end.EndOffset);
    }

    /// <summary>Compact position used in AST dumps: <c>line:col-line:col</c>.</summary>
    public string ToShortString() => $"{StartLine}:{StartColumn}-{EndLine}:{EndColumn}";

    public override string ToString() => $"{FilePath}({StartLine},{StartColumn})";
}
