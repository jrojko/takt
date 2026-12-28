using System.Globalization;
using Takt.Compiler.Exports;
using Takt.Syntax;
using Takt.Syntax.Ast;

namespace Takt.Tests;

internal static class TestUtil
{
    private static readonly Lazy<string> RepoRootLazy = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Takt.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (Takt.slnx) not found.");
    });

    public static string RepoRoot => RepoRootLazy.Value;

    /// <summary>A path under the compiler folder (TaktCompiler).</summary>
    public static string RepoPath(params string[] parts) => Path.Combine([RepoRoot, .. parts]);

    /// <summary>A path under the shared examples of the repository (next to TaktCompiler).</summary>
    public static string ExamplePath(params string[] parts) => Path.Combine([Path.GetFullPath(Path.Combine(RepoRoot, "..", "examples")), .. parts]);

    /// <summary>A resolved catalog whose direct commands also have an address, R20000 + 8 × id (mosaic-verify takes them from the map).</summary>
    public static ExportCatalog WithDirectAddresses(this ExportCatalog catalog) => catalog.Commands is null ? catalog : catalog with
    {
        Commands = catalog.Commands with
        {
            Table = [.. catalog.Commands.Table.Select(c => c.Direct is not { } direct ? c : c with
            {
                Direct = direct with { Register = "R", Address = 20000 + 8 * c.Id, Bit = direct.Values[0].Type == "BOOL" ? 0 : null },
            })],
        },
    };

    /// <summary>Parses <paramref name="source"/> and asserts that it is free of diagnostics.</summary>
    public static CompilationUnit ParseOk(string source, string file = "test.takt")
    {
        var result = SyntaxParser.Parse(source, file);
        Assert.True(result.Diagnostics.Count == 0,
            "Unexpected diagnostics:\n" + string.Join("\n", result.Diagnostics));
        Assert.NotNull(result.Root);
        return result.Root!;
    }

    /// <summary>Parses a single expression by wrapping it into a method body.</summary>
    public static Expression ParseExpression(string expression)
    {
        var unit = ParseOk($"program P {{ void Takt() {{ {expression}; }} }}");
        var program = (ProgramDeclaration)unit.Declarations.Single();
        var method = (MethodDeclaration)program.Members.Single();
        return ((ExpressionStatement)method.Body.Statements.Single()).Expression;
    }

    /// <summary>Parses statements inside a method body.</summary>
    public static IReadOnlyList<Statement> ParseStatements(string statements)
    {
        var unit = ParseOk($"program P {{ void Takt() {{ {statements} }} }}");
        var program = (ProgramDeclaration)unit.Declarations.Single();
        return ((MethodDeclaration)program.Members.Single()).Body.Statements;
    }

    /// <summary>S-expression of an expression tree without spans – compact assertions.</summary>
    public static string S(Expression e) => e switch
    {
        NameExpression n => n.Name.Text,
        LiteralExpression l => l.Text,
        UnaryExpression u => $"({u.Operator} {S(u.Operand)})",
        BinaryExpression b => $"({b.Operator} {S(b.Left)} {S(b.Right)})",
        AssignmentExpression a => $"(= {S(a.Target)} {S(a.Value)})",
        MemberAccessExpression m => $"(. {S(m.Target)} {m.Member.Text})",
        IndexExpression i => $"([] {S(i.Target)} {string.Join(" ", new[] { i.Index }.Concat(i.MoreIndices).Select(S))})",
        ConditionalExpression c => $"(? {S(c.Condition)} {S(c.WhenTrue)} {S(c.WhenFalse)})",
        CallExpression c => $"(call {S(c.Target)}{string.Concat(c.Arguments.Select(a => " " + Arg(a)))})",
        _ => throw new InvalidOperationException(e.GetType().Name),
    };

    private static string Arg(Argument a) => a.Kind switch
    {
        ArgumentKind.Named => $"{a.Name!.Text}:{S(a.Value)}",
        ArgumentKind.Out => $"out:{S(a.Value)}",
        ArgumentKind.Ref => $"ref:{S(a.Value)}",
        _ => S(a.Value),
    };

    /// <summary>Runs <paramref name="action"/> with the given current (UI) culture.</summary>
    public static T WithCulture<T>(string culture, Func<T> action)
    {
        var (oldCulture, oldUi) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = oldCulture;
            CultureInfo.CurrentUICulture = oldUi;
        }
    }
}
