using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public sealed class MultipleDeclarationTests : SemanticTestBase
{
    [Fact]
    public void Shared_declarations_generate_the_same_code_as_separate_declarations()
    {
        const string grouped = """
            namespace Defaults { global int low = 1, high = 2; }
            struct Limits { int min, max; }
            type Light { readonly int step = 1, limit = 10; int level; }

            program P
            {
                Light kitchen = { level = 4 }, livingRoom, bedroom = { level = 6 };
                Limits bounds;

                void Takt()
                {
                    int a = kitchen.level, b = a + bedroom.level, c;
                    int[2] x = [1, 2], y = [3, 4];
                    c = x[0] + y[0];
                    livingRoom.level = b + c + Defaults.low + Defaults.high;
                    bounds.min = livingRoom.step;
                    bounds.max = bedroom.limit;
                }
            }
            """;

        var separate = grouped
            .Replace("low = 1, high", "low = 1; global int high")
            .Replace("int min, max", "int min; int max")
            .Replace("step = 1, limit", "step = 1; readonly int limit")
            .Replace("}, livingRoom, bedroom", "}; Light livingRoom; Light bedroom")
            .Replace("kitchen.level, b", "kitchen.level; int b")
            .Replace("bedroom.level, c", "bedroom.level; int c")
            .Replace("[1, 2], y", "[1, 2]; int[2] y");

        Assert.Equal(BuildIr(separate), BuildIr(grouped));
    }

    [Fact]
    public void For_header_locals_are_initialized_left_to_right_and_visible_in_the_loop()
    {
        var program = Prog("for (int i = start, j = i + 1; i < j; i++) result = j;",
            "int start; int result;");
        var module = BuildModule(program);
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;
        var assignments = body.OfType<IrAssign>().ToList();
        var first = assignments.FindIndex(a => a is
            { Target: IrLocalPlace { Name: "i" }, Value: IrLoad { Place: IrFieldPlace { Field: "start" } } });
        var second = assignments.FindIndex(a => a is
            { Target: IrLocalPlace { Name: "j" }, Value: IrBinary { Op: IrBinaryOp.Add,
                Left: IrLoad { Place: IrLocalPlace { Name: "i" } }, Right: IrConst n } } && Convert.ToInt64(n.Value) == 1);
        var use = assignments.FindIndex(a => a is
            { Target: IrFieldPlace { Field: "result" }, Value: IrLoad { Place: IrLocalPlace { Name: "j" } } });
        Assert.True(first >= 0 && first < second && second < use, IrPrinter.Print(module));
    }

    [Fact]
    public void Second_name_cannot_redeclare_the_first_one()
    {
        Expect(Prog("int count, count;"), "TK1011", "count", occurrence: 2);
    }

    private static IrModule BuildModule(string source)
    {
        var result = XProBackend.Build(Ok(source), "MultipleDeclaration");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!;
    }

    private static string BuildIr(string source)
    {
        // Source comments intentionally preserve the original spelling, unlike executable IR.
        return string.Join('\n', IrPrinter.Print(BuildModule(source)).Split('\n')
            .Where(line => !line.StartsWith("  # ", StringComparison.Ordinal)));
    }
}
