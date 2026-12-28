using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler;

/// <summary>
/// The JSON scanner of the generated programs (J09), written in Takt in <c>JsonRuntime.takt</c>. It is added to a
/// compilation only when one of its sources reads JSON, so other programs do not change.
/// </summary>
internal static class JsonScanner
{
    /// <summary>Names of the scanner start with this prefix; programs must not declare them.</summary>
    public const string Prefix = "taktJson";

    /// <summary>The name of the added source in diagnostics, listings and dependency graphs.</summary>
    public const string FileName = "takt-json-runtime.takt";

    /// <summary>Functions which the generated code of a read operation calls.</summary>
    public static readonly string[] EntryPoints =
    [
        "taktJsonLoad", "taktJsonFail", "taktJsonMember", "taktJsonElement", "taktJsonFirst", "taktJsonNext",
        "taktJsonRequire", "taktJsonBool", "taktJsonSigned", "taktJsonUnsigned", "taktJsonFloat", "taktJsonDouble",
        "taktJsonString",
    ];

    public static SourceText Source()
    {
        using var stream = typeof(JsonScanner).Assembly.GetManifestResourceStream("Takt.Compiler.Json.JsonRuntime.takt")
            ?? throw new InvalidOperationException("The JSON runtime is missing from the compiler.");
        using var reader = new StreamReader(stream);
        return new SourceText(FileName, reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    public static CompilationUnit Parse(SourceText source)
    {
        var result = SyntaxParser.Parse(source, []);
        return result.Root ?? throw new InvalidOperationException(
            $"The JSON runtime does not parse: {string.Join(Environment.NewLine, result.Diagnostics)}");
    }
}
