using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Project;
using Takt.Compiler.Symbols;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class StringEncodingTests : SemanticTestBase
{
    [Fact]
    public void Mixed_encodings_preserve_bytes_in_constant_folding_and_xpro()
    {
        var c = Ok(Prog(""""
            cp = cp1250"Č";
            utf = utf8"Č😀";
            west = cp1252"é";
            cy = cp1251"Ж";
            utf = utf8$"Č={number}";
            utf += utf8"""é""";
            """", "string cp; string utf; string west; string cy; int number;",
            """
            static assert((cp1250"Č" + utf8"Č").Length == 3);
            static assert((cp1250"Č" + utf8"Č").IndexOf(utf8"Č") == 1);
            static assert(utf8"Č".Left(1).Length == 1);
            static assert(utf8"Č" != cp1250"Č");
            static assert(utf8$"Č={cp1250"Č"}".Length == 4);
            static assert(ascii"OK" == "OK");
            """));
        var result = XProBackend.Build(c, "StringEncoding");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        foreach (var bytes in new[] { "200,0", "196,140,240,159,152,128,0", "233,0", "198,0", "196,140,61,0", "195,169,0" })
            Assert.Contains(" = " + bytes + "\r\n", result.Text!.ReplaceLineEndings("\r\n"));
    }

    [Fact]
    public void Project_default_is_used_only_when_no_prefix_overrides_it()
    {
        var c = Compile(Prog("", top: """
            static assert("Č".Length == 2);
            static assert(cp1250"Č".Length == 1);
            static assert($"Č{cp1250"Č"}".Length == 3);
            """), options: new CompilationOptions { StringLiteralEncoding = "utf-8" });
        Assert.Empty(c.Diagnostics);
        Ok(Prog("", top: """static assert("Č".Length == 1);"""));

        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".taktproj");
        try
        {
            System.IO.File.WriteAllText(file, """{"stringLiteralEncoding":"windows-1252"}""");
            var p = TaktProject.Load(file).WithCommandLine(null, [], []);
            Assert.Equal("windows-1252", p.StringLiteralEncoding);
            System.IO.File.WriteAllText(file, """{"stringLiteralEncoding":"utf-16"}""");
            Assert.Throws<InvalidDataException>(() => TaktProject.Load(file));
        }
        finally { System.IO.File.Delete(file); }
    }

    [Theory]
    [InlineData("output = utf8\"AČČ\";", "utf8\"AČČ\"")]
    [InlineData("output = cp1252\"Č\";", "cp1252\"Č\"")]
    [InlineData("output = utf16\"A\";", "utf16\"A\"")]
    [InlineData("output = cp0\"A\";", "cp0\"A\"")]
    public void Invalid_or_oversize_encoded_literals_are_rejected(string body, string at)
    {
        Expect(Prog(body, "string[3] output;"), "TK2030", at);
    }

    [Theory]
    [InlineData("LEN(s)")]
    [InlineData("left(s, 1)")]
    [InlineData("RIGHT(s, 1)")]
    [InlineData("MID(s, 1, 1)")]
    [InlineData("INSERT(s, s, 1)")]
    [InlineData("DELETE(s, 1, 1)")]
    [InlineData("REPLACE(s, s, 1, 1)")]
    [InlineData("FIND(s, s)")]
    [InlineData("CONCAT(s, s)")]
    public void Iec_string_aliases_are_not_builtins(string call)
    {
        Expect(Prog($"var value = {call};", "string s;"), "TK1002", call);
    }
}
