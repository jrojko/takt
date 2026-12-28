using System.Text;
using System.Text.RegularExpressions;
using Takt.Compiler.Iec;

namespace Takt.Interop.Mosaic;

/// <summary>
/// Reads the interface of IEC POUs from a Mosaic library (.mlb). Libraries contain the ST declaration of
/// every public POU as text blocks <c>__DECL FUNCTION_BLOCK … END_FUNCTION_BLOCK</c> /
/// <c>__DECL FUNCTION name : type … END_FUNCTION</c>, readable even when the implementation is encrypted
/// (research: pou-calling-convention.md). Only declarations are read; nothing is executed or rewritten.
/// </summary>
public static partial class MlbReader
{
    static MlbReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Mosaic writes libraries in Windows-1250.</summary>
    public static Encoding FileEncoding => Encoding.GetEncoding(1250);

    public static IecCatalog ReadFile(string path)
    {
        var text = File.ReadAllText(path, FileEncoding);
        return Read(text, LibraryNameFromFile(path, text));
    }

    /// <summary><c>StdLib_V23_20261021.mlb</c> → <c>StdLib</c>; the header line "Library : X" wins if present.</summary>
    public static string LibraryNameFromFile(string path, string text)
    {
        var header = HeaderRegex().Match(text);
        if (header.Success)
        {
            return header.Groups[1].Value;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        var m = FileNameRegex().Match(name);
        return m.Success ? m.Groups[1].Value : name;
    }

    public static IecCatalog Read(string text, string library)
    {
        var pous = new List<IecPou>();
        var aliases = Takt.Compiler.Iec.StDeclarations.ArrayAliasesOf(text);   // D-076: TUni_BUFF of ComLib
        foreach (Match m in DeclRegex().Matches(StDeclarations.MaskNonCode(text)))
        {
            var kind = m.Groups["kind"].Value.Equals("FUNCTION_BLOCK", StringComparison.OrdinalIgnoreCase)
                ? IecPouKind.FunctionBlock
                : IecPouKind.Function;
            var name = m.Groups["name"].Value;
            var returnType = m.Groups["ret"].Success ? m.Groups["ret"].Value : null;
            var body = m.Groups["body"].Value;
            pous.Add(ParseBody(name, kind, library, returnType, body, aliases));
        }

        // STRUCT types of the library (TYPE Name : STRUCT … END_STRUCT; END_TYPE), D-049
        var structs = Takt.Compiler.Iec.StDeclarations.Catalog([text], library).Structs;
        return new IecCatalog(pous, [], [], [library], structs);
    }

    private static IecPou ParseBody(string name, IecPouKind kind, string library, string? returnType, string body, IReadOnlyDictionary<string, string> aliases)
    {
        var parameters = new List<IecParameter>();
        var internalTypes = new List<string>();
        var hasInit = false;
        string? section = null;

        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var upper = line.ToUpperInvariant();
            if (upper.StartsWith("VAR", StringComparison.Ordinal) && !upper.Contains(':'))
            {
                section = upper.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                continue;
            }

            if (upper.StartsWith("END_VAR", StringComparison.Ordinal))
            {
                section = null;
                continue;
            }

            var decl = VarRegex().Match(line);
            if (!decl.Success || section is null) continue;

            var type = decl.Groups["type"].Value.Trim();
            var isEdge = false;
            var edge = EdgeRegex().Match(type);
            if (edge.Success)
            {
                isEdge = true;
                type = edge.Groups[1].Value;
            }

            hasInit |= decl.Groups["init"].Success && section != "VAR_TEMP";
            var names = decl.Groups["names"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            foreach (var n in names)
            {
                switch (section)
                {
                    case "VAR_INPUT":
                        parameters.Add(new IecParameter(n, type, IecParameterDirection.Input, isEdge));
                        break;
                    case "VAR_OUTPUT":
                        parameters.Add(new IecParameter(n, type, IecParameterDirection.Output));
                        break;
                    case "VAR_IN_OUT":
                        parameters.Add(new IecParameter(n, Takt.Compiler.Iec.StDeclarations.ExpandArrayAlias(type, aliases), IecParameterDirection.InOut));
                        break;
                    case "VAR":
                        internalTypes.Add(StDeclarations.ExpandArrayAlias(type, aliases));
                        break;
                }
            }
        }

        return new IecPou(name, kind, library, returnType, parameters, hasInit, internalTypes);
    }

    [GeneratedRegex(@"__DECL\s+(?<kind>FUNCTION_BLOCK|FUNCTION)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(\s*:\s*(?<ret>[A-Za-z_][A-Za-z0-9_]*))?(?<body>.*?)END_(FUNCTION_BLOCK|FUNCTION)\b",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeclRegex();

    [GeneratedRegex(@"^(?<names>[A-Za-z_][A-Za-z0-9_]*(\s*,\s*[A-Za-z_][A-Za-z0-9_]*)*)\s*:\s*(?<type>[^:;=]+?)\s*(?<init>:=[^;]*)?;", RegexOptions.CultureInvariant)]
    private static partial Regex VarRegex();

    [GeneratedRegex(@"^(\S+)\s+(R_EDGE|F_EDGE)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EdgeRegex();

    [GeneratedRegex(@"Library\s*:\s*([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9]*?)(_V\d+(_\d+)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex FileNameRegex();
}
