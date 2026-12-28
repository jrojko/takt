using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// D-067: a temporary written by one statement and used as a whole by the next one is not stored: the value goes where the
/// temporary was read. A temporary which is read in another way, or twice, stays.
/// </summary>
public sealed class ForwardTemporaryTests : SemanticTestBase
{
    private const string Members = "bool a; bool b; bool y; int n; int m; int Next() { return n + 1; }";

    private static string Code(string statement, string members = Members)
    {
        var result = XProBackend.Build(Ok(Prog(statement, members, "")), "Forward", new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var text = result.Text!;
        var start = Regex.Match(text, @"(?m)^M_P_Takt:|^P_Takt:|^\w*_Takt:").Index;
        return text[start..];
    }

    private static int Temporaries(string code) => Regex.Matches(code, @"(?m)^\s+WRY\s+\S*___t\d+").Count;

    [Fact]
    public void An_edge_stored_in_a_member_is_not_stored_in_a_temporary_first()
    {
        var code = Code("y = rising(a);");

        Assert.Equal(0, Temporaries(code));
        Assert.Matches(@"(?s)LETX\s+\S+.*?WRX?\s+y", code);
    }

    [Fact]
    public void A_condition_which_is_a_stored_value_is_tested_directly()
    {
        var code = Code("if (rising(a)) { y = true; }");

        Assert.Equal(0, Temporaries(code));
        Assert.Matches(@"LETX\s+\S+[^\n]*\n\s+JMC", code);
    }

    [Fact]
    public void A_local_variable_receives_the_value_directly()
    {
        var code = Code("bool e = rising(a); y = e;");

        Assert.Equal(0, Temporaries(code));
    }

    [Fact]
    public void A_temporary_used_as_a_part_of_an_expression_stays()
    {
        var code = Code("y = rising(a) || rising(b);");

        Assert.Equal(2, Temporaries(code));
    }

    [Fact]
    public void A_call_whose_result_is_stored_in_an_element_is_still_evaluated_before_the_index()
    {
        // the target of an element is not a plain place: the value is computed first, as before
        var code = Code("values[Next() % 2] = Next();", Members + " int[2] values;");

        Assert.True(Temporaries(code) >= 1);
    }
}
