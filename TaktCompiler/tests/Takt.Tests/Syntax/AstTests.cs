using Takt.Syntax;
using Takt.Syntax.Ast;
using static Takt.Tests.TestUtil;

namespace Takt.Tests.Syntax;

/// <summary>3. AST tests: structure, operator precedence, literal values and source positions.</summary>
public class AstTests
{
    private static CompilationUnit House() =>
        SyntaxParser.ParseFile(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.takt")).Root!;

    private static T Decl<T>(IEnumerable<Declaration> decls, string name) where T : Declaration =>
        decls.OfType<T>().Single(d => d.Name.Text == name);

    // --- House.takt structure ---------------------------------------------------

    [Fact]
    public void House_top_level_structure()
    {
        var unit = House();
        Assert.Equal("StdLib", Assert.Single(unit.Usings).Name.FullName);
        var ns = Assert.Single(unit.Namespaces);
        Assert.Equal("Home", ns.Name.FullName);
        Assert.Equal(
            ["InterfaceDeclaration ISwitchable", "TypeDeclaration Light", "TypeDeclaration LightGroup", "ProgramDeclaration House"],
            ns.Declarations.Select(d => $"{d.GetType().Name} {d.Name.Text}"));
    }

    [Fact]
    public void House_interface_and_type_members()
    {
        var ns = House().Namespaces[0];

        var iface = Decl<InterfaceDeclaration>(ns.Declarations, "ISwitchable");
        Assert.Equal(["bool IsOn", "void Off"],
            iface.Methods.Select(m => $"{m.ReturnType?.ToString() ?? "void"} {m.Name}"));

        var light = Decl<TypeDeclaration>(ns.Declarations, "Light");
        Assert.Equal("IecExport", Assert.Single(light.Attributes).Name.FullName);
        Assert.Equal("ISwitchable", Assert.Single(light.Interfaces).FullName);
        Assert.Equal(["in bool button", "out bool relay"],
            light.Members.OfType<PortDeclaration>().Select(p => $"{p.Kind.ToString().ToLowerInvariant()} {p.Type} {p.Name}"));
        Assert.Equal(["state", "previousButton"], light.Members.OfType<FieldDeclaration>().Select(f => f.Name.Text));
        Assert.Equal(["IsOn", "Off", "Takt"], light.Members.OfType<MethodDeclaration>().Select(m => m.Name.Text));

        var group = Decl<TypeDeclaration>(ns.Declarations, "LightGroup");
        var lights = Assert.IsType<PortDeclaration>(group.Members[0]);
        Assert.Equal(PortKind.Ref, lights.Kind);
        Assert.True(lights.Type.IsArray);
        Assert.Null(lights.Type.ArrayLength);
        Assert.Equal("ISwitchable", lights.Type.Name.FullName);
    }

    [Fact]
    public void House_declarative_initializers()
    {
        var house = Decl<ProgramDeclaration>(House().Namespaces[0].Declarations, "House");
        var office = Assert.IsType<FieldDeclaration>(house.Members[0]);
        Assert.Equal("Light", office.Type.Name.FullName);

        var ha = Assert.Single(office.Attributes);
        Assert.Equal("HaLight", ha.Name.FullName);
        Assert.Equal(["Name=\"Pracovna\"", "Id=\"office-main\""],
            ha.Arguments.Select(a => $"{a.Name}={((LiteralExpression)a.Value).Text}"));

        var init = Assert.IsType<ObjectInitializer>(office.Initializer);
        Assert.Equal(["button", "relay"], init.Members.Select(m => m.Name.Text));
        var button = Assert.IsType<ExpressionInitializer>(init.Members[0].Value);
        Assert.Equal("(. (. IO Pracovna) TlacitkoHlavni)", S(button.Expression));

        var allLights = Assert.IsType<FieldDeclaration>(house.Members[1]);
        var lights = Assert.Single(Assert.IsType<ObjectInitializer>(allLights.Initializer).Members);
        var array = Assert.IsType<ArrayInitializer>(lights.Value);
        var element = Assert.IsType<ExpressionInitializer>(Assert.Single(array.Elements));
        Assert.Equal("(AddressOf office)", S(element.Expression));
    }

    [Fact]
    public void House_explicit_takt_call()
    {
        var house = Decl<ProgramDeclaration>(House().Namespaces[0].Declarations, "House");
        var takt = house.Members.OfType<MethodDeclaration>().Single();
        Assert.Equal("Takt", takt.Name.Text);
        Assert.True(takt.Signature.IsVoid);
        Assert.Empty(takt.Signature.Parameters);
        var stmt = Assert.IsType<ExpressionStatement>(Assert.Single(takt.Body.Statements));
        Assert.Equal("(call (. office Takt))", S(stmt.Expression));
    }

    [Fact]
    public void House_foreach_over_reference_array()
    {
        var group = Decl<TypeDeclaration>(House().Namespaces[0].Declarations, "LightGroup");
        var anyOn = group.Members.OfType<MethodDeclaration>().Single(m => m.Name.Text == "AnyOn");
        var loop = Assert.IsType<ForeachStatement>(anyOn.Body.Statements[0]);
        Assert.True(loop.IsRef);
        Assert.Equal("ISwitchable", loop.Type.ToString());
        Assert.Equal("light", loop.Name.Text);
        Assert.Equal("lights", S(loop.Collection));
        var body = Assert.IsType<IfStatement>(loop.Body);
        Assert.Equal("(call (. light IsOn))", S(body.Condition));
        Assert.IsType<ReturnStatement>(body.Then);
    }

    // --- positions ------------------------------------------------------------

    [Fact]
    public void Declaration_positions_are_preserved()
    {
        var unit = House();
        var ns = unit.Namespaces[0];
        var light = Decl<TypeDeclaration>(ns.Declarations, "Light");
        var house = Decl<ProgramDeclaration>(ns.Declarations, "House");
        var office = (FieldDeclaration)house.Members[0];

        Assert.EndsWith("House.takt", unit.FilePath);
        Assert.Equal("11:5-28:6", light.Span.ToShortString());     // from [IecExport] to closing brace
        Assert.Equal("12:10-12:15", light.Name.Span.ToShortString());
        Assert.Equal("50:9-54:11", office.Span.ToShortString());   // attribute .. ';'
        Assert.Equal("51:15-51:21", office.Name.Span.ToShortString());
        Assert.Equal("51:9-51:14", office.Type.Span.ToShortString());
        Assert.Equal("60:9-60:20", ((MethodDeclaration)house.Members[2]).Signature.Span.ToShortString());
    }

    [Fact]
    public void Expression_positions_are_preserved()
    {
        var light = Decl<TypeDeclaration>(House().Namespaces[0].Declarations, "Light");
        var takt = light.Members.OfType<MethodDeclaration>().Single(m => m.Name.Text == "Takt");
        var ifStmt = (IfStatement)takt.Body.Statements[0];
        //            if (button && !previousButton) state = !state;
        //  col 13 ^   17 ^       27 ^
        var and = (BinaryExpression)ifStmt.Condition;
        Assert.Equal("24:17-24:42", and.Span.ToShortString());
        Assert.Equal("24:17-24:23", and.Left.Span.ToShortString());
        Assert.Equal("24:27-24:42", and.Right.Span.ToShortString());
        Assert.Equal("24:28-24:42", ((UnaryExpression)and.Right).Operand.Span.ToShortString());
        Assert.Equal("24:13-24:59", ifStmt.Span.ToShortString());
    }

    [Fact]
    public void Offsets_match_source_text()
    {
        var source = File.ReadAllText(RepoPath("tests", "Takt.Tests", "TestData", "projects", "house", "House.takt"));
        var house = Decl<ProgramDeclaration>(House().Namespaces[0].Declarations, "House");
        var office = (FieldDeclaration)house.Members[0];
        var init = (ObjectInitializer)office.Initializer!;
        var relay = (ExpressionInitializer)init.Members[1].Value;
        Assert.Equal("IO.Pracovna.ReleSvetlo",
            source.Substring(relay.Span.StartOffset, relay.Span.Length));
        Assert.Equal("office", source.Substring(office.Name.Span.StartOffset, office.Name.Span.Length));
    }

    [Fact]
    public void Positions_count_lines_with_crlf_and_lf_identically()
    {
        const string lf = "program P\n{\n    bool x;\n}\n";
        var a = ParseOk(lf);
        var b = ParseOk(lf.Replace("\n", "\r\n"));
        var fa = ((ProgramDeclaration)a.Declarations[0]).Members[0];
        var fb = ((ProgramDeclaration)b.Declarations[0]).Members[0];
        Assert.Equal("3:5-3:12", fa.Span.ToShortString());
        Assert.Equal(fa.Span.ToShortString(), fb.Span.ToShortString());
    }

    // --- expressions ----------------------------------------------------------

    [Theory]
    [InlineData("a || b && c", "(LogicalOr a (LogicalAnd b c))")]
    [InlineData("a && b || c", "(LogicalOr (LogicalAnd a b) c)")]
    [InlineData("a == b != c", "(NotEqual (Equal a b) c)")]
    [InlineData("a < b == c > d", "(Equal (Less a b) (Greater c d))")]
    [InlineData("a + b * c - d", "(Subtract (Add a (Multiply b c)) d)")]
    [InlineData("a / b % c * d", "(Multiply (Remainder (Divide a b) c) d)")]
    [InlineData("(a + b) * c", "(Multiply (Add a b) c)")]
    [InlineData("!a == b", "(Equal (Not a) b)")]
    [InlineData("-a * -b", "(Multiply (Minus a) (Minus b))")]
    [InlineData("!!a", "(Not (Not a))")]
    [InlineData("a = b = c", "(= a (= b c))")]
    [InlineData("a = b || c", "(= a (LogicalOr b c))")]
    [InlineData("&office", "(AddressOf office)")]
    [InlineData("&a.b[1]", "(AddressOf ([] (. a b) 1))")]
    [InlineData("x.y[3].z(1, n: 2, out r, ref q)", "(call (. ([] (. x y) 3) z) 1 n:2 out:r ref:q)")]
    [InlineData("timer(IN: pressed, PT: 500ms)", "(call timer IN:pressed PT:500ms)")]
    [InlineData("f()()", "(call (call f))")]
    [InlineData("IO.Pracovna.ReleSvetlo", "(. (. IO Pracovna) ReleSvetlo)")]
    // D-048: | < ^ < & < equality < relational < shift < additive (C#)
    [InlineData("a | b ^ c & d", "(BitwiseOr a (BitwiseXor b (BitwiseAnd c d)))")]
    [InlineData("a & b == c", "(BitwiseAnd a (Equal b c))")]
    [InlineData("a && b | c", "(LogicalAnd a (BitwiseOr b c))")]
    [InlineData("a | b || c", "(LogicalOr (BitwiseOr a b) c)")]
    [InlineData("a << 1 + b", "(ShiftLeft a (Add 1 b))")]
    [InlineData("a << b < c", "(Less (ShiftLeft a b) c)")]
    [InlineData("a >> b >> c", "(ShiftRight (ShiftRight a b) c)")]
    [InlineData("x | 1 << 31", "(BitwiseOr x (ShiftLeft 1 31))")]
    [InlineData("~a & b", "(BitwiseAnd (BitwiseNot a) b)")]
    [InlineData("~~a", "(BitwiseNot (BitwiseNot a))")]
    [InlineData("m[i, j + 1]", "([] m i (Add j 1))")]
    [InlineData("a ? b : c ? d : e", "(? a b (? c d e))")]
    [InlineData("a || b ? c + 1 : d", "(? (LogicalOr a b) (Add c 1) d)")]
    [InlineData("x = a ? b : c", "(= x (? a b c))")]
    [InlineData("a & &b", "(BitwiseAnd a (AddressOf b))")]
    public void Operator_precedence_and_associativity(string source, string expected) =>
        Assert.Equal(expected, S(ParseExpression(source)));

    [Theory]
    [InlineData("true", LiteralKind.Bool, true)]
    [InlineData("false", LiteralKind.Bool, false)]
    [InlineData("42", LiteralKind.Integer, 42L)]
    [InlineData("4294967295", LiteralKind.Integer, 4294967295L)]
    [InlineData("0x1F", LiteralKind.Integer, 31L)]
    [InlineData("0XdeadBEEF", LiteralKind.Integer, 3735928559L)]
    [InlineData("0xFFFFFFFF", LiteralKind.Integer, 4294967295L)]
    [InlineData("0x0", LiteralKind.Integer, 0L)]
    [InlineData("3.25", LiteralKind.Real, 3.25)]
    [InlineData("500ms", LiteralKind.Time, 500L)]
    [InlineData("5s", LiteralKind.Time, 5_000L)]
    [InlineData("10min", LiteralKind.Time, 600_000L)]
    [InlineData("2h", LiteralKind.Time, 7_200_000L)]
    [InlineData("596h", LiteralKind.Time, 2_145_600_000L)]
    [InlineData("2h30m", LiteralKind.Time, 9_000_000L)]
    [InlineData("1d_2h_3min_4.005s", LiteralKind.Time, 93_784_005L)]
    [InlineData("1.0000000000000s", LiteralKind.Time, 1_000L)]
    [InlineData("\"\"\"C:\\Data\\weather.json\"\"\"", LiteralKind.String, "C:\\Data\\weather.json")]
    [InlineData("\"\"\"{\"name\":\"office\"}\"\"\"", LiteralKind.String, "{\"name\":\"office\"}")]
    [InlineData("\"\"\"\r\n\tfirst\r\n  \r\n\t\tsecond\r\n\t\"\"\"", LiteralKind.String, "first\n\n\tsecond")]
    [InlineData("\"\"\"\n    \"\"\"", LiteralKind.String, "")]
    [InlineData("compact \"\"\" \tA  B \u00a0 C  \"\"\"", LiteralKind.String, "A B \u00a0 C")]
    [InlineData("compact \"\"\"\r\n  A\r\n    B\r\n  \"\"\"", LiteralKind.String, "A B")]
    [InlineData("\"a\\\"b\\\\c\\n\\t\"", LiteralKind.String, "a\"b\\c\n\t")]
    [InlineData("\"Pracovna – světlo\"", LiteralKind.String, "Pracovna – světlo")]
    [InlineData("@1970-01-01", LiteralKind.Date, 0.0)]
    [InlineData("@2026-11-24", LiteralKind.Date, 1795478400.0)]                     // value of the ST compiler (X13)
    [InlineData("@06:32:15.08", LiteralKind.TimeOfDay, 23535080L)]                 // X13
    [InlineData("@00:00", LiteralKind.TimeOfDay, 0L)]
    [InlineData("@23:59:59.999", LiteralKind.TimeOfDay, 86399999L)]
    [InlineData("@2026-11-24T11:38:52.35", LiteralKind.DateAndTime, 1795520332.35)] // X13
    [InlineData("@2106-02-06T23:59", LiteralKind.DateAndTime, 4294943940.0)]
    public void Literal_values(string source, LiteralKind kind, object value)
    {
        var literal = Assert.IsType<LiteralExpression>(ParseExpression(source));
        Assert.Equal(kind, literal.Kind);
        Assert.Equal(value, literal.Value);
        Assert.Equal(source, literal.Text);
    }

    [Fact]
    public void Time_minimum_uses_unary_minus()
    {
        var min = Assert.IsType<UnaryExpression>(ParseExpression("-2147483648ms"));
        Assert.Equal(UnaryOperator.Minus, min.Operator);
        Assert.Equal(2_147_483_648L, Assert.IsType<LiteralExpression>(min.Operand).Value);
    }

    [Fact]
    public void Two_bracket_pairs_give_capacity_and_array_length()
    {
        // D-051: string[20][5] = an array of 5 strings of at most 20 characters
        var p = Assert.IsType<ProgramDeclaration>(Assert.Single(ParseOk("program P { string[20][5] names; int[3] xs; string[8][] r; }").Declarations));
        var fields = p.Members.OfType<FieldDeclaration>().Select(f => f.Type).ToList();
        Assert.Equal((true, (int?)20), fields[0].Inner);
        Assert.True(fields[0].IsArray);
        Assert.Equal(5, fields[0].ArrayLength);
        Assert.Equal("string[20][5]", fields[0].ToString());
        Assert.False(fields[1].Inner.Present);
        Assert.Equal(3, fields[1].ArrayLength);
        Assert.Equal((true, (int?)8), fields[2].Inner);
        Assert.Null(fields[2].ArrayLength);
    }

    // --- statements -----------------------------------------------------------

    [Fact]
    public void Dangling_else_binds_to_nearest_if()
    {
        var outer = Assert.IsType<IfStatement>(ParseStatements("if (a) if (b) x = 1; else x = 2;").Single());
        Assert.Null(outer.Else);
        var inner = Assert.IsType<IfStatement>(outer.Then);
        Assert.NotNull(inner.Else);
    }

    [Fact]
    public void For_statement_variants()
    {
        var stmts = ParseStatements(
            "for (int i = 0; i < 8; i = i + 1) x = i;" +
            "for (;;) break;" +
            "for (i = 0, j = 1; ; i = i + 1, j = j * 2) continue;");

        var f1 = Assert.IsType<ForStatement>(stmts[0]);
        var declaration = Assert.Single(f1.Declarations);
        Assert.Equal("i", declaration.Name.Text);
        Assert.Equal("int", declaration.Type.ToString());
        Assert.Equal("(Less i 8)", S(f1.Condition!));
        Assert.Equal("(= i (Add i 1))", S(Assert.Single(f1.Iterators)));

        var f2 = Assert.IsType<ForStatement>(stmts[1]);
        Assert.Empty(f2.Declarations);
        Assert.Empty(f2.InitExpressions);
        Assert.Null(f2.Condition);
        Assert.Empty(f2.Iterators);
        Assert.IsType<BreakStatement>(f2.Body);

        var f3 = Assert.IsType<ForStatement>(stmts[2]);
        Assert.Equal(["(= i 0)", "(= j 1)"], f3.InitExpressions.Select(S));
        Assert.Null(f3.Condition);
        Assert.Equal(2, f3.Iterators.Length);
        Assert.IsType<ContinueStatement>(f3.Body);
    }

    [Fact]
    public void Local_variables_including_ref_and_arrays()
    {
        var stmts = ParseStatements("int a; ref int b = &a; float[3] c = [1.0, 2.0, 3.0]; bool d = a > 0;");
        var a = Assert.IsType<LocalVariableStatement>(stmts[0]);
        Assert.False(a.IsRef);
        Assert.Null(a.Initializer);
        var b = Assert.IsType<LocalVariableStatement>(stmts[1]);
        Assert.True(b.IsRef);
        var c = Assert.IsType<LocalVariableStatement>(stmts[2]);
        Assert.Equal(3, c.Type.ArrayLength);
        Assert.Equal(3, Assert.IsType<ArrayInitializer>(c.Initializer).Elements.Length);
        Assert.IsType<LocalVariableStatement>(stmts[3]);
    }

    [Fact]
    public void While_return_and_nested_block()
    {
        var stmts = ParseStatements("while (x > 0) { x = x - 1; } { return; } return x;");
        Assert.IsType<WhileStatement>(stmts[0]);
        var block = Assert.IsType<BlockStatement>(stmts[1]);
        Assert.Null(Assert.IsType<ReturnStatement>(Assert.Single(block.Statements)).Value);
        Assert.Equal("x", S(Assert.IsType<ReturnStatement>(stmts[2]).Value!));
    }

    // --- declarations -----------------------------------------------------------

    [Fact]
    public void Globals_externs_functions_and_enums()
    {
        var unit = ParseOk("""
            global bool emergencyStop;
            global retain int restartCount = 5;
            extern bool ExistingAlarmState;
            int Max(int a, int b) { if (a > b) return a; return b; }
            void Swap(ref int a, out int b, in int c) { }
            enum Mode { Off, Manual = 1, Auto, }
            """);
        var d = unit.Declarations;

        var stop = Assert.IsType<GlobalDeclaration>(d[0]);
        Assert.False(stop.IsRetain);
        Assert.Null(stop.Initializer);

        var restart = Assert.IsType<GlobalDeclaration>(d[1]);
        Assert.True(restart.IsRetain);
        Assert.Equal("5", ((LiteralExpression)((ExpressionInitializer)restart.Initializer!).Expression).Text);

        Assert.Equal("ExistingAlarmState", Assert.IsType<ExternDeclaration>(d[2]).Name.Text);

        var max = Assert.IsType<FunctionDeclaration>(d[3]);
        Assert.Equal("int", max.Signature.ReturnType!.ToString());
        Assert.Equal(["a", "b"], max.Signature.Parameters.Select(p => p.Name.Text));

        var swap = Assert.IsType<FunctionDeclaration>(d[4]);
        Assert.Equal([ParameterMode.Ref, ParameterMode.Out, ParameterMode.In],
            swap.Signature.Parameters.Select(p => p.Mode));

        var mode = Assert.IsType<EnumDeclaration>(d[5]);
        Assert.Equal(["Off", "Manual=1", "Auto"],
            mode.Items.Select(i => i.Value is null ? i.Name.Text : $"{i.Name}={i.Value}"));
    }

    [Fact]
    public void Attribute_sections_are_flattened_in_order()
    {
        var unit = ParseOk("program P { [Public, PublicApi][HaLight(Name = \"x\", 3)] bool a; }");
        var field = ((ProgramDeclaration)unit.Declarations[0]).Members[0];
        Assert.Equal(["Public", "PublicApi", "HaLight"], field.Attributes.Select(a => a.Name.FullName));
        var args = field.Attributes[2].Arguments;
        Assert.Equal("Name", args[0].Name!.Text);
        Assert.Null(args[1].Name);
    }

    [Fact]
    public void Type_with_multiple_and_qualified_interfaces()
    {
        var unit = ParseOk("type T : A, B.C { }");
        Assert.Equal(["A", "B.C"], ((TypeDeclaration)unit.Declarations[0]).Interfaces.Select(i => i.FullName));
    }

    // --- case sensitivity (spec § 2.1, parser part) -------------------------------

    [Fact]
    public void Identifiers_keep_their_case_and_differ_only_by_case()
    {
        var unit = SyntaxParser.ParseFile(RepoPath("tests", "case-sensitivity", "valid-identifiers.takt")).Root!;
        var house = (ProgramDeclaration)unit.Declarations[0];
        Assert.Equal(["state", "State"], house.Members.OfType<FieldDeclaration>().Select(f => f.Name.Text));
        Assert.Equal(["Takt", "takt"], house.Members.OfType<MethodDeclaration>().Select(m => m.Name.Text));
    }
}
