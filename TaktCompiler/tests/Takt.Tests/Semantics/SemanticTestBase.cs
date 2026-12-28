using Takt.Compiler;
using Takt.Compiler.Iec;
using Takt.Interop.Mosaic;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Semantics;

/// <summary>Helpers for semantic tests: compile snippets against the test IEC catalog.</summary>
public abstract class SemanticTestBase
{
    private static readonly Lazy<IecCatalog> CatalogLazy = new(() => IecCatalog.Merge(
    [
        MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "StdLib_fixture.mlb")),
        MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "SysLib_fixture.mlb")),
        MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "ConvertLib_fixture.mlb")),
        MlbReader.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "ToStringLib_fixture.mlb")),
        SymbolCatalogFile.ReadFile(RepoPath("tests", "Takt.Tests", "TestData", "iec", "io.symbols.json")),
    ]));

    /// <summary>
    /// StdLib fixture (R_TRIG, F_TRIG, CTU, TON, IS_INVALID_REAL, ADD_TIME, ADD_DT_TIME, SUB_DT_DT, CONCAT_DATE_TOD),
    /// SysLib fixture (GetDateTime), ConvertLib (STRING_TO_UPPER, STRING_TO_LOWER, STRING_TO_INT_EX), ToStringLib (DINT_TO_STRINGF) + I/O + IEC globals.
    /// </summary>
    protected static IecCatalog Catalog => CatalogLazy.Value;

    protected const string File = "test.takt";

    protected static Compilation Compile(string source, IecCatalog? catalog = null, CompilationOptions? options = null)
    {
        var (compilation, diagnostics) = Compilation.FromSources([new SourceText(File, source)], catalog ?? Catalog, options);
        Assert.True(compilation is not null, "syntax errors:\n" + string.Join("\n", diagnostics));
        return compilation!;
    }

    /// <summary>Asserts the program is free of errors and warnings.</summary>
    protected static Compilation Ok(string source, IecCatalog? catalog = null)
    {
        var c = Compile(source, catalog);
        Assert.True(c.Diagnostics.Count == 0, "unexpected diagnostics:\n" + string.Join("\n", c.Diagnostics));
        return c;
    }

    /// <summary>
    /// Asserts that diagnostic <paramref name="code"/> is reported at the <paramref name="occurrence"/>-th
    /// occurrence of <paramref name="at"/> in the source (line and column are derived from the text).
    /// </summary>
    protected static Diagnostic Expect(string source, string code, string at, int occurrence = 1, IecCatalog? catalog = null)
    {
        var c = Compile(source, catalog);
        var offset = -1;
        for (var i = 0; i < occurrence; i++)
        {
            offset = source.IndexOf(at, offset + 1, StringComparison.Ordinal);
            Assert.True(offset >= 0, $"marker '{at}' (occurrence {occurrence}) not found in source");
        }

        var line = 1 + source[..offset].Count(ch => ch == '\n');
        var column = offset - (source.LastIndexOf('\n', Math.Max(0, offset - 1)) + 1) + 1;
        if (offset > 0 && source[offset - 1] == '\n') column = 1;

        var match = c.Diagnostics.FirstOrDefault(d => d.Code == code && d.Span.StartLine == line && d.Span.StartColumn == column);
        Assert.True(match is not null,
            $"expected {code} at {line}:{column} ('{at}'), got:\n" + string.Join("\n", c.Diagnostics));
        return match!;
    }

    /// <summary>Program skeleton: <c>program P { members; void Takt() { body } }</c> plus top-level declarations.</summary>
    protected static string Prog(string body, string members = "", string top = "") => $$"""
        {{top}}
        program P
        {
            {{members}}
            void Takt()
            {
                {{body}}
            }
        }
        """;
}
