using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Builtins;
using Takt.Compiler.IR;
using Takt.Compiler.Symbols;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>Built-in string methods; their run-time behaviour is in tests/Integration/test_stringmethods.py.</summary>
public class StringMethodTests : SemanticTestBase
{
    [Theory]
    [InlineData("Left", "2147483648")]
    [InlineData("Right", "4294967295")]
    public void Large_unsigned_count_is_limited_before_signed_conversion(string method, string count)
    {
        string Code(string n) => "t=s." + method + "(" + n + ");";
        var body = Takt(Ok(Prog(Code(count) + Code("2"), "string[16] s; string[16] t;")), "Count").Body;
        var values = body.OfType<IrAssign>().Select(a => IrPrinter.Expr(a.Value)).ToArray();
        Assert.DoesNotContain(values, value => value.Contains(count, StringComparison.Ordinal));
        Assert.Contains(values, value => value.Contains("2:int", StringComparison.Ordinal));
    }

    private static IrFunction Takt(Compilation compilation, string name)
    {
        var result = XProBackend.Build(compilation, name);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!.Functions.Single(f => f.Name == "P.Takt");
    }

    private static IEnumerable<IrStringOp> Operations(IrFunction function, string name) =>
        function.Body.OfType<IrAssign>().Select(a => a.Value).OfType<IrStringOp>().Where(o => o.Function == name);

    [Theory]
    [InlineData("\"ABCDE\".IndexOf(\"A\") == 0 && \"ABCDE\".IndexOf(\"C\") == 2 && \"ABCDE\".IndexOf(\"X\") == -1")]
    [InlineData("\"ABCDE\".IndexOf(\"\") == 0 && \"\".IndexOf(\"\") == 0 && \"\".IndexOf(\"A\") == -1 && \"abc\".IndexOf(\"B\") == -1")]
    [InlineData("\"ABC\".Contains(\"BC\") && !\"ABC\".Contains(\"bc\") && \"\".Contains(\"\") && \"ABC\".StartsWith(\"\")")]
    [InlineData("\"ABC\".StartsWith(\"AB\") && !\"ABC\".StartsWith(\"ABCD\") && \"ABC\".EndsWith(\"BC\") && \"\".EndsWith(\"\")")]
    [InlineData("\"ABCDE\".Left(2).EndsWith(\"AB\") && \"ABCDE\".Left(99).Length == 5 && \"ABCDE\".Left(0).IsEmpty")]
    [InlineData("\"ABCDE\".Right(2).StartsWith(\"DE\") && \"ABCDE\".Right(99).Length == 5 && \"\".Right(1).IsEmpty")]
    [InlineData("\"ABCDE\".Substring(1, 3).IndexOf(\"BCD\") == 0 && \"ABCDE\".Substring(9, 1).IsEmpty && \"ABCDE\".Substring(3, 9).Length == 2")]
    [InlineData("\"AB\".Insert(1, \"x\").IndexOf(\"AxB\") == 0 && \"AB\".Insert(99, \"x\").EndsWith(\"Bx\")")]
    [InlineData("\"ABCDE\".Remove(1, 2).IndexOf(\"ADE\") == 0 && \"ABCDE\".Remove(9, 9).Length == 5")]
    [InlineData("\"ABCDE\".Replace(1, 2, \"xyz\").IndexOf(\"AxyzDE\") == 0 && \"ABCDE\".Replace(5, 0, \"!\").EndsWith(\"E!\")")]
    [InlineData("\"kůň\".Right(2).IndexOf(\"ň\") == 1 && \"a\\r\\n\".EndsWith(\"\\r\\n\")")]
    public void Constant_operands_are_evaluated_at_compile_time(string condition) =>
        Ok(Prog("", top: $"static assert({condition});"));

    [Theory]
    [InlineData("n = s.indexOf(\"a\");", "TK1007", "indexOf")]
    [InlineData("s = s.Left(-1);", "TK2071", "-1")]
    [InlineData("s = s.Substring(0, -2);", "TK2071", "-2")]
    [InlineData("s = s.Left(\"1\");", "TK2001", "\"1\"")]
    [InlineData("n = s.IndexOf(1);", "TK2001", "1)")]
    [InlineData("n = s.Left;", "TK1006", "Left")]
    [InlineData("b = s.Truncated;", "TK1007", "Truncated")]
    [InlineData("n = s.Trim();", "TK1007", "Trim")]
    public void Invalid_member_uses_are_reported(string body, string code, string at)
    {
        var source = Prog(body, "string[10] s; int n; bool b;");
        Expect(source, code, at);
    }

    [Fact]
    public void A_discarded_result_and_a_wrong_argument_count_are_errors()
    {
        var compilation = Compile(Prog("s.Insert(0, \"x\"); s = s.Left(); s = s.Left(count: 1);", "string[10] s;"));
        Assert.Equal(3, compilation.Diagnostics.Count(d => d.IsError));
    }

    [Fact]
    public void Methods_reuse_the_IEC_instructions_with_limited_zero_based_positions()
    {
        var function = Takt(Ok(Prog("""
            r = s.Left(i);
            r = s.Right(u);
            r = s.Substring(i, i);
            s = s.Insert(i, t);
            s = s.Remove(i, i);
            s = s.Replace(i, i, t);
            n = s.IndexOf(t);
            b = s.Contains(t) && s.StartsWith("a") && s.EndsWith(t);
            n = s.Length + s.IndexOf(t);
            """, "string[10] s; string[10] t; string[40] r; int i; uint u; int n; bool b;")), "StringMethodOps");

        foreach (var name in new[] { "LEFT", "RIGHT", "MID", "INSERT", "DELETE", "REPLACE" })
            Assert.All(Operations(function, name), op => Assert.True(op.ZeroBased));
        Assert.Contains(function.Body.OfType<IrAssign>(), a => a.Value is IrBinary { Left: IrStringSuffix });
    }

    [Fact]
    public void A_distinct_destination_is_written_directly_and_an_overlapping_one_through_a_temporary()
    {
        var function = Takt(Ok(Prog("r = s.Left(2); s = s.Insert(0, \"x\");", "string[10] s; string[40] r;")), "StringInPlace");
        var left = Assert.Single(function.Body.OfType<IrAssign>(), a => a.Value is IrStringOp { Function: "LEFT" });
        Assert.IsType<IrFieldPlace>(left.Target);
        var insert = Assert.Single(function.Body.OfType<IrAssign>(), a => a.Value is IrStringOp { Function: "INSERT" });
        Assert.IsType<IrLocalPlace>(insert.Target);
    }

    [Fact]
    public void The_receiver_is_captured_before_an_argument_with_a_call_and_each_is_evaluated_once()
    {
        var function = Takt(Ok(Prog("n = items[Pick()].IndexOf(Rewrite());",
            """
            string[10][2] items;
            int n;
            int Pick() { return 0; }
            string[10] Rewrite() { items[0] = "x"; return "y"; }
            """)), "StringOrder");
        var body = function.Body.ToList();
        Assert.Single(body.OfType<IrAssign>(), a => a.Value is IrCall { Function: "P.Pick" });
        var capture = body.FindIndex(s => s is IrAssign { Target: IrLocalPlace { Type: IrStringType }, Value: IrLoad });
        var rewrite = body.FindIndex(s => s is IrAssign { Value: IrCall { Function: "P.Rewrite" } });
        Assert.True(capture >= 0 && capture < rewrite, "the receiver text must be copied before Rewrite() runs");
    }

    [Fact]
    public void Tracked_methods_keep_the_flag_and_report_results_above_the_largest_string()
    {
        var function = Takt(Ok(Prog("""
            m = m.Insert(i, m);
            m = a.Replace(0, 1, m);
            lost = m.Left(1).Truncated;
            m = a.Left(3);
            """, "string[255 tracked] m; string[10] a; bool lost; int i;")), "StringTracked");

        // both results may exceed 255 bytes: composed from the head, the insertion and the tail, and the tracked
        // concatenation sets the flag from their lengths
        Assert.Empty(Operations(function, "INSERT").Concat(Operations(function, "REPLACE")));
        Assert.Equal(2, function.Body.OfType<IrAssign>().Count(a => a.Value is IrStringConcat { IsTracked: true, Parts.Length: 3 }));
        // the head of a tracked text keeps its Truncated flag
        Assert.Contains(Operations(function, "LEFT"), op => op.Type is IrStringType { IsTracked: true });
    }

    [Theory]
    [InlineData("r = a.Insert(i, b);", "SINS", false)]
    [InlineData("r = a.Replace(i, i, b);", "SREP", false)]
    [InlineData("m = a.Replace(0, 0, b);", "SREP", false)]
    [InlineData("r = c.Insert(i, d);", "SINS", true)]
    [InlineData("r = c.Replace(i, i, d);", "SREP", true)]
    public void INSERT_and_REPLACE_use_the_instruction_only_when_the_result_fits_a_string(string statement, string instruction, bool used)
    {
        var compilation = Ok(Prog(statement,
            "string[255] a; string[255] b; string[155] c; string[100] d; string[255] r; string[255 tracked] m; int i;"));
        var result = XProBackend.Build(compilation, "StringLong");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(used, result.Text!.Split('\n').Any(line => line.TrimStart().StartsWith(instruction, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("one = s.Right(i);", "RIGHT", false)]
    [InlineData("one = s.Remove(i, i);", "DELETE", false)]
    [InlineData("flagged = s.Right(i);", "RIGHT", false)]
    [InlineData("flagged = s.Remove(i, i);", "DELETE", false)]
    [InlineData("one = s.Right(1);", "RIGHT", true)]
    [InlineData("r = s.Right(i);", "RIGHT", true)]
    [InlineData("r = s.Remove(i, i);", "DELETE", true)]
    [InlineData("one = s.Left(i);", "LEFT", true)]
    [InlineData("one = s.Substring(i, i);", "MID", true)]
    public void Right_and_Remove_always_get_room_for_their_whole_result(string statement, string function, bool inPlace)
    {
        var body = Takt(Ok(Prog(statement, "string[10] s; string[10] r; string[1] one; string[1 tracked] flagged; int i;")),
            "StringRoom");
        var operation = Assert.Single(body.Body.OfType<IrAssign>(), a => a.Value is IrStringOp op && op.Function == function);
        var op = (IrStringOp)operation.Value;
        if (inPlace)
        {
            Assert.IsType<IrFieldPlace>(operation.Target);
            return;
        }

        // SRGT keeps the end of a shorter destination and SDEL overruns it: built beside it and copied, which keeps the start
        var room = Assert.IsType<IrStringType>(Assert.IsType<IrLocalPlace>(operation.Target).Type);
        Assert.True(room.Capacity >= 10, $"{op.Function} into string[{room.Capacity}]");
    }

    [Theory]
    // the methods limit their counts to 0 .. the rest of the text themselves
    [InlineData("r = s.Remove(i, i);", false)]
    public void Methods_use_bounded_counts_for_SDEL_and_SREP(string statement, bool replaced)
    {
        var function = Takt(Ok(Prog(statement,
            "string[10] s; string[10] t; string[40] r; string[40 tracked] flagged; int i; short h; sbyte sb; uint u; byte ub; ushort us;")),
            "StringLength");
        // SDEL and SREP stop the simulator for such a length; a negative one is passed as -32768, which removes the rest
        var rest = function.Body.OfType<IrAssign>().Any(a => a.Value is IrConst { Value: -32768L });
        var constant = function.Body.OfType<IrAssign>().Select(a => a.Value).OfType<IrStringOp>()
            .Any(op => op.Arguments.Any(argument => argument is IrConst { Value: -32768L }));
        Assert.Equal(replaced, rest || constant);
    }

    [Fact]
    public void Methods_work_in_aggregations_and_reactive_conditions()
    {
        Takt(Ok(Prog("""
            b = any(items.StartsWith("E"));
            n = count(items.Contains(needle));
            on rising(items[0].Contains("ONLINE")) { n = 1; }
            on changed(items[1].IndexOf("a")) { n = 2; }
            """, "string[10][3] items; string[10] needle; bool b; int n;")), "StringReactive");
    }

    [Fact]
    public void The_catalog_is_the_source_of_member_names_and_records_their_uses()
    {
        var compilation = Ok(Prog("n = s.Length + s.IndexOf(\"a\") + values.GetLength(0); b = r.IsNaN; n = int.MaxValue;",
            "string[10] s; int[3] values; float r; int n; bool b;"));
        Assert.Equal(["Length", "IndexOf", "GetLength", "IsNaN", "MaxValue"],
            compilation.BuiltinMemberUses.Select(u => u.Member.Name));
        Assert.Equal(BuiltinMembers.All.Length, BuiltinMembers.All.Select(m => m.Id).Distinct().Count());

        var plain = new StringTypeSymbol(10);
        Assert.DoesNotContain(BuiltinMembers.For(plain, isStatic: false), m => m.Name == "Truncated");
        Assert.Contains(BuiltinMembers.For(new StringTypeSymbol(10, tracked: true), isStatic: false), m => m.Name == "Truncated");
    }
}
