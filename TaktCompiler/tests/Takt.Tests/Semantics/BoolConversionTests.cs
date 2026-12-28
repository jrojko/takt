using Takt.Backend.XPro;

namespace Takt.Tests.Semantics;

public class BoolConversionTests : SemanticTestBase
{
    [Fact]
    public void Explicit_bool_conversion_is_identity_without_allowing_numeric_conversions()
    {
        var compilation = Ok(Prog("""
            static assert((bool)true);
            static assert(!(bool)false);
            result = (bool)input;
            """, "bool input; bool result;"));
        var result = XProBackend.Build(compilation, "BoolConversion");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));

        Expect(Prog("result = (bool)1;", "bool result;"), "TK2023", "(bool)1");
        Expect(Prog("result = (int)true;", "int result;"), "TK2023", "(int)true");
    }
}
