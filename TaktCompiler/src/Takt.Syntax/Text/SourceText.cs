namespace Takt.Syntax.Text;

/// <summary>Source file content together with the path used in diagnostics.</summary>
public sealed class SourceText
{
    public SourceText(string filePath, string content)
    {
        FilePath = filePath;
        Content = content;
    }

    /// <summary>Path as given by the caller; it is reported verbatim in diagnostics.</summary>
    public string FilePath { get; }

    public string Content { get; }

    public static SourceText FromFile(string path)
    {
        // UTF-8 with or without BOM. Line endings are not normalised: the lexer
        // treats \r and \n as whitespace and positions are computed by ANTLR.
        return new SourceText(path, File.ReadAllText(path));
    }
}
