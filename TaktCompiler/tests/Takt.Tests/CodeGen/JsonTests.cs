using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.IR;
using Takt.Syntax;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// Reading and serialization of JSON (J01–J10). The behaviour of the scanner and of the generated code at run time is in
/// tests/Integration/test_json.py.
/// </summary>
public class JsonTests : SemanticTestBase
{
    [Theory]
    [InlineData("Load()")]
    [InlineData("msg")]
    public void Json_message_is_captured_before_index(string input)
    {
        var c = Ok(Prog("bool ok=json.tryGet(" + input + ",\"a\",out arr[Pick()]);",
            "string[48] msg; int[2] arr; int Pick(){msg=\"{}\";return 0;} string Load(){return msg;}"));
        var body = Build(c, "Order").Functions.Single(f => f.Name.EndsWith(".Takt", StringComparison.Ordinal)).Body;
        var text = string.Join("\n", body.OfType<IrAssign>().Select(a => IrPrinter.Expr(a.Value)));
        var first = text.IndexOf(input == "msg" ? "msg" : "Load", StringComparison.Ordinal);
        Assert.True(first >= 0 && first < text.IndexOf("Pick", StringComparison.Ordinal), text);
    }

    private const string Types = """
        enum Mode : byte { Off = 0, Auto = 2 }
        [Flags] enum Bits : byte { A = 1, B = 2 }
        typedef int Percent;
        struct Wind
        {
            [JsonName("spd")] [JsonFormat("F2")] float speed;
            string[12] direction;
        }
        struct Weather
        {
            [JsonName("temp")] [JsonFormat("F1")] float temperature;
            int humidity;
            bool raining;
            Mode mode;
            Percent share;
            Wind wind;
            short[3] history;
            [JsonIgnore] bool valid;
        }
        struct Plain { float value; }
        struct Matrix { int[2, 2] cells; }
        """;

    private const string Members = """
        string[255] message; string[255 tracked] tracked; string[10] name; string[20 tracked] label;
        float temperature; double precise; int speed; sbyte small; byte tiny; ushort wordValue; uint big; bool flag;
        short[4] values; int count; sbyte narrow; Mode mode; Bits bits; Percent share;
        Weather weather; Weather[2] stations; Plain plain; Matrix matrix; int i; int[2, 2] cells;
        int position;
        """;

    private static string Source(string body) => Prog(body, Members, top: Types);

    private static IrModule Build(Compilation compilation, string name)
    {
        var result = XProBackend.Build(compilation, name);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result.Module!;
    }

    private const string Everything = """
        flag = json.parse(message, {
            "temperature": out temperature,
            "wind": { "speed": out speed, "gust"?: out precise = 1.5 },
            "raining"?: out flag = true,
            "small": out small, "tiny": out tiny, "word": out wordValue, "big": out big,
            "values"?: out values, count: out count,
            "name"?: out name = "none",
            "label"?: out label,
            "bits"?: out bits, "mode"?: out mode = Mode.Auto,
            "share"?: out share = (Percent)5,
        });
        JsonError error = json.error;
        position = json.errorPosition;
        if (json.tryGet(tracked, "sensors[2].temperature", out values[i])) i = 0;
        flag = json.tryGet(message, "[\"a.b\"][0]", out stations[i].history[i]);
        flag = json.deserialize(message, out weather);
        flag = json.deserialize(message, out stations);
        flag = json.deserialize(message, out stations[i]);
        flag = json.parse(message + "", { "i": out i, "v": out values[i], "w": out weather.wind });
        flag = json.parse(message, { "list": out stations, count: out count });
        tracked = json.serialize(weather);
        message = json.serialize(stations[i].wind);
        message = json.serialize(weather.history);
        """;

    [Fact]
    public void All_forms_are_accepted_and_build_for_both_targets()
    {
        var source = Source(Everything);
        foreach (var target in new[] { TargetPlatform.F2, TargetPlatform.K })
        {
            var compilation = Compile(source, options: new CompilationOptions(target));
            Assert.DoesNotContain(compilation.Diagnostics, d => d.IsError);
            var module = Build(compilation, "JsonEverything");
            Assert.Contains(module.Functions, f => f.Name.Contains("taktJsonLoad", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Utf8_reading_accepts_unicode_in_mappings_paths_and_struct_keys()
    {
        var source = Prog("""
            ok = json.parse(message, { "😀": out name }, encoding: "utf-8");
            ok = json.tryGet(message, "název", out name, encoding: "UTF8");
            ok = json.deserialize(message, out data, encoding: "utf-8");
            ok = json.parse(message, { "name": out name }, encoding: "windows-1250");
            """, "string[255] message; string[10] name; bool ok; Reading data;",
            top: """struct Reading { [JsonName("😀")] string[10] name; }""");
        var result = XProBackend.Build(Ok(source), "JsonUtf8");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Theory]
    [InlineData("flag = json.parse(message, { \"a\": out name }, encoding: \"cp1251\");")]
    [InlineData("flag = json.tryGet(message, \"a\", out name, encoding: name);")]
    [InlineData("flag = json.deserialize(message, out weather, encoding: 1);")]
    [InlineData("flag = json.deserialize(message, out weather, encoding: ref \"utf-8\");")]
    public void Read_encoding_must_be_a_supported_literal(string body) =>
        Assert.Contains(Compile(Source(body)).Diagnostics, d => d.Code == "TK2078");

    [Theory]
    [InlineData("")]
    [InlineData("message = json $$\"\"\"{\"i\":{{i}}}\"\"\";")]
    [InlineData("message = json.serialize(weather);")]
    public void The_scanner_is_added_only_to_programs_which_read_JSON(string body)
    {
        var compilation = Compile(Source(body));
        var module = Build(compilation, "JsonNone");
        Assert.DoesNotContain(module.Functions, f => f.Name.Contains("taktJson", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("flag = json.parse(message, { });", 0)]
    [InlineData("flag = json.parse(message, { \"a\": speed });", 1)]
    [InlineData("flag = json.parse(message, { a: out speed });", 1)]
    [InlineData("flag = json.parse(message, { \"a\" out speed });", 1)]
    [InlineData("flag = json.parse(message, { \"a\": out values, size: out count });", 1)]
    public void The_grammar_of_a_mapping(string body, int minimumErrors)
    {
        var errors = SyntaxParser.Parse(Source(body)).Diagnostics.Count(d => d.IsError);
        Assert.True(minimumErrors == 0 ? errors == 0 : errors >= minimumErrors);
    }

    [Theory]
    // TK2078: wrong use of an operation
    [InlineData("flag = json.read(message, out i);", "TK2078", "json.read")]
    [InlineData("flag = json.parseAtomic(message, { \"a\": out speed });", "TK2078", "json.parseAtomic")]
    [InlineData("flag = json.parse(message);", "TK2078", "json.parse")]
    [InlineData("flag = json.parse(i, { \"a\": out speed });", "TK2078", "i, {")]
    [InlineData("flag = json.tryGet(message, name, out speed);", "TK2078", "name, out")]
    [InlineData("flag = json.tryGet(message, \"a\", out int x);", "TK2078", "json.tryGet")]
    [InlineData("flag = json.deserialize(message, out speed);", "TK2078", "speed)")]
    [InlineData("message = json.serialize(speed);", "TK2078", "speed)")]
    // TK2079: targets
    [InlineData("flag = json.parse(message, { \"a\": out message.Length });", "TK2079", "message.Length")]
    [InlineData("flag = json.parse(message, { \"a\": out speed, \"b\": out speed });", "TK2079", "speed });")]
    [InlineData("flag = json.parse(message, { \"a\": out weather, \"b\": out weather.humidity });", "TK2079", "weather.humidity")]
    [InlineData("flag = json.parse(message, { \"a\": out values, count: out flag });", "TK2079", "flag });")]
    [InlineData("flag = json.parse(message, { \"a\": out values, count: out values[0] });", "TK2079", "values[0]")]
    // TK2080: types without a representation
    [InlineData("flag = json.deserialize(message, out matrix);", "TK2080", "matrix);")]
    [InlineData("flag = json.tryGet(message, \"a\", out cells);", "TK2080", "cells);")]
    [InlineData("message = json.serialize(plain);", "TK2080", "plain);")]
    // TK2081: mappings
    [InlineData("flag = json.parse(message, { \"a\": out speed, \"a\": out i });", "TK2081", "\"a\": out i")]
    [InlineData("flag = json.parse(message, { \"a\": out speed = 1 });", "TK2081", "1 });")]
    [InlineData("flag = json.parse(message, { \"a\"?: out values = 1 });", "TK2081", "1 });")]
    [InlineData("flag = json.parse(message, { \"a\"?: out speed = i });", "TK2081", "i });")]
    [InlineData("flag = json.parse(message, { \"a\"?: out name = \"01234567890\" });", "TK2081", "\"01234567890\"")]
    [InlineData("flag = json.parse(message, { \"a\": out speed, count: out i });", "TK2081", "i });")]
    // TK2082: paths
    [InlineData("flag = json.tryGet(message, \"\", out speed);", "TK2082", "\"\", out")]
    [InlineData("flag = json.tryGet(message, \"a..b\", out speed);", "TK2082", "\"a..b\"")]
    [InlineData("flag = json.tryGet(message, \"a[*]\", out speed);", "TK2082", "\"a[*]\"")]
    [InlineData("flag = json.tryGet(message, \"a[-1]\", out speed);", "TK2082", "\"a[-1]\"")]
    [InlineData("flag = json.tryGet(message, \"a.\", out speed);", "TK2082", "\"a.\"")]
    public void Invalid_use_is_reported_at_its_position(string body, string code, string at) =>
        Expect(Source(body), code, at);

    [Theory]
    [InlineData("struct S { [JsonName(1)] int a; }", "TK2083")]
    [InlineData("struct S { [JsonName] int a; }", "TK2083")]
    [InlineData("struct S { [JsonFormat(\"F10\")] float a; }", "TK2083")]
    [InlineData("struct S { [JsonFormat(\"F1\")] int a; }", "TK2083")]
    [InlineData("struct S { [JsonIgnore] [JsonName(\"x\")] int a; }", "TK2083")]
    [InlineData("struct S { [JsonName(\"b\")] int a; int b; }", "TK2083")]
    public void Invalid_attributes_of_fields_are_reported(string declaration, string code)
    {
        var compilation = Compile(Prog("", top: declaration));
        Assert.Contains(compilation.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void The_status_of_the_last_read_is_read_only()
    {
        var compilation = Compile(Source("json.errorPosition = 0; json.error = JsonError.None;"));
        Assert.Equal(2, compilation.Diagnostics.Count(d => d.IsError));
    }

    [Fact]
    public void A_symbol_of_the_program_named_json_wins()
    {
        Ok(Prog("flag = json.Length > 0;", "string json; bool flag;"));
    }

    [Fact]
    public void Reading_is_not_allowed_outside_executable_code()
    {
        var compilation = Compile(Prog("", "int a; bool ok = json.tryGet(\"1\", \"a\", out a);"));
        Assert.Contains(compilation.Diagnostics, d => d.IsError);
    }

    [Fact]
    public void Targets_are_assigned_only_after_the_whole_document_was_checked()
    {
        var module = Build(Compile(Source("flag = json.parse(message, { \"a\": out speed, \"b\": out i });")), "JsonAtomicRead");
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body.ToList();

        // the jumps which skip both passes and the second pass come before the first write of a target
        var writes = body.Select((statement, index) => (statement, index))
            .Where(item => item.statement is IrAssign { Target: IrFieldPlace { Field: "speed" or "i" } })
            .Select(item => item.index)
            .ToList();
        Assert.Equal(2, writes.Count);
        var lastCheck = body.FindIndex(s => s is IrEval { Expression: IrCall call } && call.Function.EndsWith("taktJsonRequire", StringComparison.Ordinal)
            && body.IndexOf(s) > 0);
        Assert.True(lastCheck >= 0 && lastCheck < writes[0]);
        Assert.True(body.Take(writes[0]).Count(s => s is IrJumpIfFalse) >= 2);
        Assert.DoesNotContain(body.Skip(writes[0]), s => s is IrEval { Expression: IrCall call }
            && call.Function.EndsWith("taktJsonRequire", StringComparison.Ordinal));
    }

    [Fact]
    public void Reading_does_not_need_temporary_strings_or_copies_of_the_targets()
    {
        var module = Build(Compile(Source("""
            flag = json.parse(message, { "name": out name, "list": out stations });
            """)), "JsonNoCopies");
        var body = module.Functions.Single(f => f.Name == "P.Takt").Body;

        Assert.DoesNotContain(body.OfType<IrAssign>(), a => a.Target is IrLocalPlace { Type: IrStringType or IrStructType or IrArrayType });
    }

    [Fact]
    public void Serialization_is_the_template_of_the_type()
    {
        var compilation = Compile(Source("message = json.serialize(weather);"));
        Assert.DoesNotContain(compilation.Diagnostics, d => d.IsError);
        var module = Build(compilation, "JsonSerialize");
        var parts = module.Functions.Single(f => f.Name == "P.Takt").Body.OfType<IrAssign>()
            .Select(a => a.Value).OfType<IrStringConcat>().ToList();
        Assert.NotEmpty(parts);
        var text = string.Concat(parts.SelectMany(c => c.Parts).OfType<IrConst>().Select(c => c.Value as string));
        Assert.Contains("\"temp\":", text);
        Assert.Contains("\"wind\":{\"spd\":", text);
        Assert.Contains("\"history\":[", text);
        Assert.DoesNotContain("valid", text);
    }

    [Fact]
    public void Editor_support_knows_the_members_of_json()
    {
        var text = Source("flag = json.deserialize(message, out weather); i = json.errorPosition;");
        var result = Takt.Cli.EditorMembers.Analyze(null, text, null, null);
        Assert.Equal(["deserialize", "errorPosition"], result.Uses.Select(u => u.Member.Name));

        var typed = Source("flag = json.");
        var offset = typed.IndexOf("json.", StringComparison.Ordinal) + "json.".Length;
        var completion = Takt.Cli.EditorMembers.Analyze(null, typed, null, offset);
        Assert.Equal("json", completion.ReceiverType);
        Assert.Contains(completion.Members, m => m.Name == "tryGet");
        Assert.Equal(6, completion.Members.Count);
        Assert.DoesNotContain(completion.Members, m => m.Name == "parseAtomic");
    }

    [Fact]
    public void A_message_which_may_not_fit_is_reported_like_a_template()
    {
        var compilation = Compile(Source("name = json.serialize(weather);"));
        Assert.Contains(compilation.Diagnostics, d => d.Code == "TK2075");
    }
}
