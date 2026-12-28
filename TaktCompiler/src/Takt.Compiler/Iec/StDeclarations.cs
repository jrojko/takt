using System.Text.RegularExpressions;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.Iec;

/// <summary>
/// Minimal reader of ST declarations (iecSources of a mixed project, generated ST adapters): which PROGRAM, FUNCTION_BLOCK
/// and STRUCT types exist and which of them get <c>&lt;name&gt;__InstanceInit__</c> from the Mosaic ST compiler.
/// Rule of experiment X11 (MosaicL, F2): a POU or structure has an instance init when one of its declarations has an initial
/// value (<c>:=</c> in any VAR section, CONSTANT, RETAIN, VAR_INPUT and VAR_TEMP included, even an explicit zero), a pointer
/// (<c>PTR_TO</c>, initialised to nil) or an instance or array of a type that has one (TOF, FB or STRUCT with <c>:=</c>,
/// nested). The same rule decides library FBs from their <c>__DECL</c> (D-019). Only declarations are read; bodies are ignored.
/// </summary>
public static class StDeclarations
{
    /// <param name="Kind">PROGRAM, FUNCTION_BLOCK or STRUCT.</param>
    /// <param name="InitialValues">A declaration of the POU has <c>:=</c>.</param>
    /// <param name="MemberTypes">Types of its variables (element type for arrays).</param>
    public sealed record Pou(string Kind, string Name, bool InitialValues, IReadOnlyList<string> MemberTypes);

    private static readonly RegexOptions Options = RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex NonCode = new(
        @"\(\*.*?\*\)|//[^\r\n]*|'(?:\$[^\r\n]|[^'$\r\n]|'')*'|""(?:\$[^\r\n]|[^""$\r\n]|"""")*""", Options);

    /// <summary>Mask comments and IEC strings in lexical order before matching declarations.</summary>
    public static string MaskNonCode(string text) =>
        NonCode.Replace(text, m => m.Value[0] is '/' or '(' ? " " : "''");
    private static readonly Regex PouBlock = new(@"\b(PROGRAM|FUNCTION_BLOCK)\s+([A-Za-z_]\w*)(.*?)\bEND_\1\b", Options);
    private static readonly Regex VarBlock = new(@"\bVAR\w*\b(.*?)\bEND_VAR\b", Options);
    private static readonly Regex TypeBlock = new(@"\bTYPE\b(.*?)\bEND_TYPE\b", Options);
    private static readonly Regex StructType = new(@"([A-Za-z_]\w*)\s*:\s*STRUCT\b(.*?)\bEND_STRUCT\b", Options);
    private static readonly Regex DeclaredType = new(@":\s*(?:ARRAY\s*\[[^\]]*\]\s*OF\s+)?([A-Za-z_]\w*)", Options);

    /// <summary>Pointers get an instance init (nil, X11: PTR_TO); REF_TO and POINTER are treated the same way to be safe.</summary>
    private static readonly Regex Pointer = new(@"\b(?:PTR_TO|REF_TO|POINTER\s+TO)\b", Options);

    /// <summary>Elementary types: no instance init of their own (X11: DINT, BOOL, STRING without :=).</summary>
    public static readonly IReadOnlySet<string> Elementary = new HashSet<string>(IecNameComparer.Instance)
    {
        "BOOL", "BYTE", "WORD", "DWORD", "LWORD", "SINT", "INT", "DINT", "LINT", "USINT", "UINT", "UDINT", "ULINT",
        "REAL", "LREAL", "TIME", "DATE", "TOD", "TIME_OF_DAY", "DT", "DATE_AND_TIME", "STRING", "WSTRING", "CHAR",
    };

    /// <summary>PROGRAM, FUNCTION_BLOCK and STRUCT declarations of ST source texts.</summary>
    public static IReadOnlyList<Pou> Parse(IEnumerable<string> texts)
    {
        var result = new List<Pou>();
        foreach (var raw in texts)
        {
            var text = MaskNonCode(raw);
            foreach (Match t in TypeBlock.Matches(text))
            {
                foreach (Match s in StructType.Matches(t.Groups[1].Value))
                {
                    result.Add(new Pou("STRUCT", s.Groups[1].Value, HasInitialValues(s.Groups[2].Value), Types(s.Groups[2].Value)));
                }
            }

            foreach (Match p in PouBlock.Matches(text))
            {
                var declarations = string.Join(";", VarBlock.Matches(p.Groups[3].Value).Select(v => v.Groups[1].Value));
                result.Add(new Pou(p.Groups[1].Value.ToUpperInvariant(), p.Groups[2].Value, HasInitialValues(declarations), Types(declarations)));
            }
        }

        return result;
    }

    /// <summary>Use the xPRO linker's conservative rule for ST program declarations supplied outside the project.</summary>
    public static Func<string, bool> ProgramsWithInstanceInit(IReadOnlyList<Pou> pous, Func<string, bool?> external)
    {
        var withInit = WithInstanceInit(pous, type => external(type) ?? (Elementary.Contains(type) ? false : null));
        var declared = pous.Where(pou => pou.Kind == "PROGRAM").Select(pou => pou.Name).ToHashSet(IecNameComparer.Instance);
        return program => !declared.Contains(program) || withInit.Contains(program);
    }

    /// <summary>
    /// Names (case-insensitive) of the declared POUs and structures that get an instance init; <paramref name="external"/>
    /// tells it for types declared elsewhere: true/false when known (library FBs, elementary types), null when unknown.
    /// An unknown type counts as having one: a call of a missing init fails loudly in Mosaic, a missing call would silently
    /// leave initial values and nil pointers unset.
    /// </summary>
    public static IReadOnlySet<string> WithInstanceInit(IReadOnlyList<Pou> pous, Func<string, bool?> external)
    {
        var withInit = new HashSet<string>(IecNameComparer.Instance);
        var declared = new HashSet<string>(pous.Select(p => p.Name), IecNameComparer.Instance);
        bool changed;
        do
        {
            changed = false;
            foreach (var p in pous.Where(p => !withInit.Contains(p.Name)))
            {
                if (p.InitialValues || p.MemberTypes.Any(t => withInit.Contains(t) || (!declared.Contains(t) && external(t) != false)))
                {
                    changed |= withInit.Add(p.Name);
                }
            }
        }
        while (changed);

        return withInit;
    }

    private static readonly Regex Pragma = new(@"\{[^}]*\}", Options);
    private static readonly Regex GlobalBlock = new(@"\bVAR_GLOBAL\b(?<qual>(?:\s+(?:CONSTANT|RETAIN|PERSISTENT))*)(?<body>.*?)\bEND_VAR\b", Options);
    private static readonly Regex Declaration = new(
        @"^\s*(?<names>[A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s*(?:AT\s+%\S+\s*)?:\s*" +
        @"(?:ARRAY\s*\[(?<dims>[^\]]*)\]\s*OF\s+)?(?<type>[A-Za-z_]\w*(?:\s*\[\s*\d+\s*\])?)", Options);

    /// <summary>
    /// Catalog of the STRUCT types and top-level VAR_GLOBAL variables of ST texts (D-049): the project's ST sources, or the
    /// <c>TYPE … END_TYPE</c> blocks of a library (<paramref name="library"/>). A global's PLC symbol is its name; a CONSTANT
    /// global is read-only. Arrays keep their ST type text ARRAY[lo..hi(, lo..hi)*] OF T, which Takt maps with any bounds (D-054).
    /// </summary>
    public static IecCatalog Catalog(IEnumerable<string> texts, string? library = null)
    {
        var structs = new List<IecStruct>();
        var globals = new List<IecVariable>();
        var pous = new List<IecPou>();
        var cleaned = texts.Select(raw => Pragma.Replace(MaskNonCode(raw), " ")).ToList();
        var aliases = ArrayAliases(cleaned);
        foreach (var cleanText in cleaned)
        {
            var text = ExpandAliases(cleanText, aliases);
            foreach (Match t in TypeBlock.Matches(text))
            {
                foreach (Match s in StructType.Matches(t.Groups[1].Value))
                {
                    var body = s.Groups[2].Value;
                    var members = Declarations(body)
                        .SelectMany(d => d.Names.Select(n => new IecStructMember(n, d.Type, d.Length, d.Lower)))
                        .ToList();
                    structs.Add(new IecStruct(s.Groups[1].Value, members, HasInitialValues(body), library));
                }
            }

            if (library is not null) continue;
            pous.AddRange(PouInterfaces(text));
            var outside = PouBlock.Replace(TypeBlock.Replace(text, " "), " ");
            outside = Regex.Replace(outside, @"\bFUNCTION\b.*?\bEND_FUNCTION\b", " ", Options);
            foreach (Match g in GlobalBlock.Matches(outside))
            {
                var constant = g.Groups["qual"].Value.Contains("CONSTANT", StringComparison.OrdinalIgnoreCase);
                foreach (var d in Declarations(g.Groups["body"].Value))
                {
                    var type = d.Length is { } n ? $"ARRAY[{d.Lower}..{d.Lower + n - 1}] OF {d.Type}" : d.Type;
                    globals.AddRange(d.Names.Select(name =>
                        new IecVariable(name, type, constant ? IecAccess.ReadOnly : IecAccess.ReadWrite, name)));
                }
            }
        }

        return new IecCatalog(pous, globals, [], library is null ? [] : [library], structs);
    }

    /// <summary>Named array types of an ST or library text (comments, strings and pragmas are removed first), D-076.</summary>
    public static IReadOnlyDictionary<string, string> ArrayAliasesOf(string raw) =>
        ArrayAliases([Pragma.Replace(MaskNonCode(raw), " ")]);

    /// <summary>The array type a library declares under <paramref name="type"/> (<c>TUni_BUFF</c> = <c>ARRAY[0..1400] OF usint</c>), else the type itself.</summary>
    public static string ExpandArrayAlias(string type, IReadOnlyDictionary<string, string> aliases) =>
        aliases.TryGetValue(type.Trim(), out var array) ? IecArray.Parse(array)?.ToString() ?? type : type;

    private static readonly Regex ArrayAlias = new(@"(?<![\w])(?<name>[A-Za-z_]\w*)\s*:\s*(?<array>ARRAY\s*\[[^\]]*\]\s*OF\s+[A-Za-z_]\w*)\s*;", Options);

    /// <summary>Named array types <c>TYPE X : ARRAY[a..b] OF T; END_TYPE</c> (OSCAT HOLIDAY_DATA_ARRAY, BLIND_SCENE_ARRAY): name to array text.</summary>
    private static Dictionary<string, string> ArrayAliases(IEnumerable<string> texts)
    {
        var result = new Dictionary<string, string>(IecNameComparer.Instance);
        foreach (var text in texts)
        {
            foreach (Match t in TypeBlock.Matches(text))
            {
                foreach (Match a in ArrayAlias.Matches(StructType.Replace(t.Groups[1].Value, " ")))
                {
                    result[a.Groups["name"].Value] = Regex.Replace(a.Groups["array"].Value, @"\s+", " ");
                }
            }
        }

        return result;
    }

    /// <summary>Replaces <c>: ALIAS</c> in declarations by the array type it names (D-073); the alias declaration itself is untouched.</summary>
    private static string ExpandAliases(string text, Dictionary<string, string> aliases)
    {
        foreach (var (name, array) in aliases)
        {
            text = Regex.Replace(text, @":\s*" + Regex.Escape(name) + @"(?!\w)(?!\s*:)", ": " + array, Options);
        }

        return text;
    }

    private static readonly Regex FunctionBlockBlock = new(@"\bFUNCTION_BLOCK\s+(?<name>[A-Za-z_]\w*)(?<body>.*?)\bEND_FUNCTION_BLOCK\b", Options);
    private static readonly Regex FunctionBlock = new(
        @"\bFUNCTION\s+(?<name>[A-Za-z_]\w*)\s*:\s*(?<ret>[A-Za-z_]\w*(?:\s*\[\s*\d+\s*\])?)(?<body>.*?)\bEND_FUNCTION\b", Options);
    private static readonly Regex SectionBlock = new(
        @"\b(?<kind>VAR_INPUT|VAR_OUTPUT|VAR_IN_OUT|VAR\w*)\b(?<qual>(?:\s+(?:CONSTANT|RETAIN|PERSISTENT))*)(?<body>.*?)\bEND_VAR\b", Options);
    private static readonly Regex EdgeSuffix = new(@"\b(?:R_EDGE|F_EDGE)\b", Options);

    /// <summary>
    /// FUNCTION_BLOCK and FUNCTION declarations of ST texts (comments, strings and pragmas already removed), D-070: the
    /// interface (VAR_INPUT, VAR_OUTPUT, VAR_IN_OUT; VAR only as internal types) as <see cref="IecPou"/> without a library.
    /// Bodies are ignored. A block of the same name declared twice keeps the first.
    /// </summary>
    internal static IEnumerable<IecPou> PouInterfaces(string text)
    {
        foreach (Match m in FunctionBlockBlock.Matches(text))
        {
            yield return Interface(m.Groups["name"].Value, IecPouKind.FunctionBlock, null, m.Groups["body"].Value);
        }

        // FUNCTION_BLOCK is one word for \b, so "FUNCTION" never matches inside it
        foreach (Match m in FunctionBlock.Matches(text))
        {
            yield return Interface(m.Groups["name"].Value, IecPouKind.Function, Regex.Replace(m.Groups["ret"].Value, @"\s+", ""), m.Groups["body"].Value);
        }
    }

    private static IecPou Interface(string name, IecPouKind kind, string? returnType, string body)
    {
        var parameters = new List<IecParameter>();
        var all = new List<string>();
        foreach (Match section in SectionBlock.Matches(body))
        {
            var direction = section.Groups["kind"].Value.ToUpperInvariant() switch
            {
                "VAR_INPUT" => (IecParameterDirection?)IecParameterDirection.Input,
                "VAR_OUTPUT" => IecParameterDirection.Output,
                "VAR_IN_OUT" => IecParameterDirection.InOut,
                _ => null,
            };
            var declarations = section.Groups["body"].Value;
            all.Add(declarations);
            if (direction is not { } d) continue;
            foreach (var part in declarations.Split(';'))
            {
                var decl = Declaration.Match(part);
                if (!decl.Success) continue;
                var type = Regex.Replace(decl.Groups["type"].Value, @"\s+", "");
                if (decl.Groups["dims"].Success)
                {
                    type = IecArray.Parse($"ARRAY[{decl.Groups["dims"].Value}] OF {type}")?.ToString() ?? $"ARRAY[{decl.Groups["dims"].Value}] OF {type}";
                }

                var edge = d == IecParameterDirection.Input && EdgeSuffix.IsMatch(part[(decl.Index + decl.Length)..]);
                foreach (var n in decl.Groups["names"].Value.Split(','))
                {
                    parameters.Add(new IecParameter(n.Trim(), type, d, edge));
                }
            }
        }

        var joined = string.Join(";", all);
        return new IecPou(name, kind, null, returnType, parameters, HasInitialValues(joined), Types(joined));
    }

    private sealed record Decl(IReadOnlyList<string> Names, string Type, int? Length, int Lower);

    private static IEnumerable<Decl> Declarations(string body)
    {
        foreach (var part in body.Split(';'))
        {
            var m = Declaration.Match(part);
            if (!m.Success) continue;
            var names = m.Groups["names"].Value.Split(',').Select(n => n.Trim()).ToList();
            var type = Regex.Replace(m.Groups["type"].Value, @"\s+", "");
            if (m.Groups["dims"].Success)
            {
                if (IecArray.Parse($"ARRAY[{m.Groups["dims"].Value}] OF {type}") is not { } array) continue;
                // one dimension: element type + bounds; several: the whole array text (IecScope.MapType parses it)
                yield return array.Dimensions is [var d] ? new Decl(names, type, d.Length, d.Lower) : new Decl(names, array.ToString(), null, 0);
            }
            else
            {
                yield return new Decl(names, type, null, 0);
            }
        }
    }

    private static bool HasInitialValues(string declarations) => declarations.Contains(":=") || Pointer.IsMatch(declarations);

    /// <summary>Type of every declaration <c>a, b : [ARRAY[..] OF] T [:= …]</c>.</summary>
    private static List<string> Types(string declarations) =>
        [.. declarations.Split(';').Select(d => DeclaredType.Match(d)).Where(m => m.Success).Select(m => m.Groups[1].Value)];
}
