namespace Takt.Tests.Semantics;

/// <summary>
/// 3. Semantic tests – one test per semantic error. Each case: source, expected code and the text
/// at which the diagnostic must start (line/column are derived from it).
/// </summary>
public class SemanticErrorTests : SemanticTestBase
{
    [Theory]
    [InlineData("foreach(int v in a){return v;}")]
    [InlineData("switch(g){case true: foreach(int v in a){return v;} default: return 4;}")]
    public void Fixed_nonempty_foreach_returns_on_its_first_iteration(string body)
    {
        string Code(string loop) => Prog("int y=F(false);", "int F(bool g){int[2] a=[7,8];" + loop + "}");
        Ok(Code(body));
        foreach (var statement in new[] { "break;", "continue;", "if(g)return v;" })
            Assert.Contains(Compile(Code("foreach(int v in a){" + statement + "}")).Diagnostics, d => d.Code == "TK4001");
    }

    private const string Light = """
        interface ISwitchable { bool IsOn(); void Off(); }
        type Light : ISwitchable
        {
            in bool button;
            out bool relay;
            bool state;
            bool IsOn() { return state; }
            void Off() { state = false; }
            void Takt() { relay = state; }
        }
        """;

    public sealed class ErrorCases : TheoryData<string, string, string, string, int>
    {
        public void Add(string name, string source, string code, string at) => Add(name, source, code, at, 1);
    }

    public static ErrorCases Cases => new()
    {
        // ---- TK1xxx names and symbols -------------------------------------------------------
        { "duplicate type", "type A { } type A { }" + Prog(""), "TK1001", "A", 2 },
        { "duplicate member", Prog("", "bool x; int x;"), "TK1001", "x", 2 },
        { "no method overloading", Prog("", "void M() { } void M(int a) { }"), "TK1001", "M", 2 },
        { "duplicate parameter", Prog("", "void M(int a, int a) { }"), "TK1001", "a) {" },
        { "unknown name", Prog("x = 1;"), "TK1002", "x" },
        { "unknown type", Prog("", "Lamp l;"), "TK1003", "Lamp" },
        { "ambiguous using", Prog("", "T t;", "namespace A { type T { } } namespace B { type T { } } using A; using B;"), "TK1004", "T t" },
        { "unknown using", Prog("", "", "using Nowhere;"), "TK1005", "Nowhere" },
        { "type used as value", Prog("x = Light;", "bool x;", Light), "TK1006", "Light;" },
        { "namespace used as value", Prog("x = N;", "bool x;", "namespace N { type T { } }"), "TK1006", "N;" },
        { "member not found", Prog("x = l.missing;", "Light l = { button = a, relay = b }; bool a; bool b; bool x;", Light), "TK1007", "missing" },
        { "extern not in catalog", Prog("", "", "extern bool NotThere;"), "TK1009", "NotThere" },
        { "namespace and type share name", "type Home { } namespace Home { }" + Prog(""), "TK1010", "Home", 2 },
        { "local redeclared", Prog("int a = 1; { int a = 2; }"), "TK1011", "a = 2" },
        { "local shadows parameter", Prog("", "void M(int p) { int p = 1; }"), "TK1011", "p = 1" },
        { "IEC type not representable", Prog("y = WideWord;", "float y;"), "TK1012", "WideWord" },
        { "IEC LREAL is a (double)(D-053)", Prog("y = BigValue;", "float y;"), "TK2001", "BigValue" },
        { "IEC LREAL read as double", Prog("d = BigValue; y = (float)BigValue;", "double d; float y;"), "", "", 0 },

        // ---- TK2xxx types ---------------------------------------------------------------------
        { "constant through an instance", Prog("int n = meter.Limit;", "Meter meter;", "type Meter { const int Limit = 42; }"), "TK2038", "Limit;" },
        { "readonly field in struct", "struct Meter { readonly int n; }" + Prog(""), "TK2040", "n;" },
        { "component as membership value", Prog("bool found = meter in values;", "Meter meter; int[2] values;", "type Meter { int count; }"), "TK2053", "meter in" },
        { "var cannot copy a component", Prog("var copy = meter;", "Meter meter;", "type Meter { int count; }"), "TK2061", "meter;", 2 },
        { "static assertion fails", "static assert(false, \"threshold too high\");" + Prog(""), "TK2034", "static assert" },
        { "static assertion is not constant", Prog("static assert(live);", "bool live;"), "TK2033", "live);" },
        { "constant dependency cycle", "const int A = B; const int B = A;" + Prog(""), "TK2036", "A;" },
        { "constant string capacity", "const string[1] Name = \"ab\";" + Prog(""), "TK2037", "\"ab\"" },
        { "countof requires a fixed array", Prog("int n = countof(value);", "int value;"), "TK2035", "value);" },
        { "static if requires a constant", Prog("static if (live) { }", "bool live;"), "TK2039", "live)" },
        { "readonly array element rejects assignment", Prog("values[0] = 2;", "readonly int[2] values;"), "TK3014", "values[0]" },
        { "readonly string rejects writable port binding",
            Prog("", "readonly string[8] text; Writer writer = { target = &text };", "type Writer { ref string[8] target; }"),
            "TK3003", "&text" },
        { "once requires instance state", "void Setup() { once { } }" + Prog(""), "TK2041", "once" },
        { "falling requires a bool", Prog("bool edge = falling(1);"), "TK2042", "1);" },
        { "changed rejects arrays", Prog("bool differs = changed(values);", "int[2] values;"), "TK2043", "values);" },
        { "int to short loses information", Prog("s = i;", "short s; int i;"), "TK2001", "i;", 2 },
        { "int to float not implicit", Prog("f = i;", "float f; int i;"), "TK2001", "i;", 2 },
        { "bool to int", Prog("i = true;", "int i;"), "TK2001", "true" },
        { "signed and unsigned mix", Prog("i = i + u;", "int i; uint u;"), "TK2002", "i + u" },
        { "bool arithmetic", Prog("i = true + 1;", "int i;"), "TK2002", "true + 1" },
        { "relational on bool", Prog("b = b < b;", "bool b;"), "TK2002", "b < b" },
        { "remainder on float", Prog("f = f % 2.0;", "float f;"), "TK2002", "f % 2.0" },
        { "not on int", Prog("b = !5;", "bool b;"), "TK2003", "!5" },
        { "minus on uint", Prog("u = -u;", "uint u;"), "TK2003", "-u" },
        { "byte constant out of range", Prog("", "byte b = 300;"), "TK2004", "300" },
        { "short constant out of range", Prog("s = 40000;", "short s;"), "TK2004", "40000" },
        { "constant overflow", Prog("i = 2147483647 + 1;", "int i;"), "TK2004", "2147483647 + 1" },
        { "constant pair, int and uint", Prog("i = (int)2147483647 + (uint)1;", "int i;"), "TK2004", "(int)2147483647 + (uint)1" },
        { "constant pair, uint and int", Prog("i = (uint)1 + (int)2147483647;", "int i;"), "TK2004", "(uint)1 + (int)2147483647" },
        { "constant pair, a wider uint", Prog("i = (int)((short)1 - (uint)2);", "int i;"), "TK2004", "(short)1 - (uint)2" },
        { "missing interface method", "interface I { void A(); } type T : I { void B() { } }" + Prog(""), "TK2005", "T :" },
        { "interface signature mismatch", "interface I { bool A(); } type T : I { int A() { return 1; } }" + Prog(""), "TK2006", "A() {" },
        { "base is not an interface", "type B { } type T : B { }" + Prog(""), "TK2007", "B {", 2 },
        // ---- enums (D-046), explicit conversions (D-045), sbyte (D-044) -----------------------
        { "enum accepted", "enum Mode { A, B }" + Prog(""), "", "", 0 },
        { "duplicate enum member", "enum Mode { A, B, A }" + Prog(""), "TK1001", "A }" },
        { "unknown enum member", Prog("m = Mode.C;", "Mode m;", "enum Mode { A, B }"), "TK1007", "C;" },
        { "enum arithmetic", Prog("m = m + 1;", "Mode m;", "enum Mode { A, B }"), "TK2002", "m + 1" },
        { "int to enum implicitly", Prog("m = 1;", "Mode m;", "enum Mode { A, B }"), "TK2001", "1;" },
        { "enum to int implicitly", Prog("i = m;", "Mode m; int i;", "enum Mode { A, B }"), "TK2001", "m;", 2 },
        { "two enums compared", Prog("b = m == n;", "Mode m; Kind n; bool b;", "enum Mode { A } enum Kind { A }"), "TK2002", "m == n" },
        { "enum as index", Prog("x = xs[m];", "Mode m; int[2] xs; int x;", "enum Mode { A, B }"), "TK2020", "m]" },
        { "enum to another enum", Prog("m = (Mode)n;", "Mode m; Kind n;", "enum Mode { A } enum Kind { A }"), "TK2023", "(Mode)n" },
        { "enum underlying float", "enum Mode : float { A }" + Prog(""), "TK2025", "float" },
        { "enum underlying array", "enum Mode : byte[2] { A }" + Prog(""), "TK2025", "byte[2]" },
        { "enum value out of range", "enum Mode : byte { A = 255, B }" + Prog(""), "TK2026", "B }" },
        { "negative enum value in unsigned", "enum Mode : ushort { A = -1 }" + Prog(""), "TK2026", "A = -1" },
        { "bool to int", Prog("i = (int)true;", "int i;"), "TK2023", "(int)true" },
        { "int to bool", Prog("b = (bool)1;", "bool b;"), "TK2023", "(bool)1" },
        { "float to time", Prog("t = (time)f;", "time t; float f;"), "TK2023", "(time)f" },
        { "conversion with two arguments", Prog("i = int(1, 2);", "int i;"), "TK2024", "int(1, 2)" },
        { "conversion with a named argument", Prog("i = int(x: 1);", "int i;"), "TK2024", "int(x: 1)" },
        { "constant out of range in conversion", Prog("b = (byte)300;", "byte b;"), "TK2004", "(byte)300" },
        { "REAL constant out of range in conversion", Prog("s = (sbyte)128.5;", "sbyte s;"), "TK2004", "(sbyte)128.5" },
        { "constant enum conversion out of range", Prog("m = (Mode)256;", "Mode m;", "enum Mode : byte { A }"), "TK2004", "(Mode)256" },
        { "string to int implicitly", Prog("i = (string)1;", "int i;"), "TK2001", "(string)1" },
        { "sbyte to byte implicitly", Prog("b = s;", "sbyte s; byte b;"), "TK2001", "s;", 2 },
        { "sbyte to uint implicitly", Prog("u = s;", "sbyte s; uint u;"), "TK2001", "s;", 2 },
        { "sbyte constant out of range", Prog("", "sbyte s = 128;"), "TK2004", "128" },
        // ---- date, tod, dt (D-047) -------------------------------------------------------------
        { "tod plus tod", Prog("t = a + b;", "tod t; tod a; tod b;"), "TK2002", "a + b" },
        { "time minus tod", Prog("t = x - a;", "time t; time x; tod a;"), "TK2002", "x - a" },
        { "date plus date", Prog("x = a + b;", "dt x; date a; date b;"), "TK2002", "a + b" },
        { "tod compared with time", Prog("b = a < x;", "bool b; tod a; time x;"), "TK2002", "a < x" },
        { "tod compared with dt", Prog("b = a == d;", "bool b; tod a; dt d;"), "TK2002", "a == d" },
        { "dt to date implicitly", Prog("a = d;", "date a; dt d;"), "TK2001", "d;", 2 },
        { "time to tod implicitly", Prog("a = x;", "tod a; time x;"), "TK2001", "x;", 2 },
        { "int to date implicitly", Prog("a = 0;", "date a;"), "TK2001", "0;" },
        { "date to tod", Prog("t = (tod)d;", "tod t; date d;"), "TK2023", "(tod)d" },
        { "tod to dt", Prog("d = (dt)t;", "dt d; tod t;"), "TK2023", "(dt)t" },
        { "float to date", Prog("d = (date)f;", "date d; float f;"), "TK2023", "(date)f" },
        { "date to float", Prog("f = (float)d;", "date d; float f;"), "TK2023", "(float)d" },
        { "date constant out of int range", Prog("i = (int)(@2106-02-06);", "int i;"), "TK2004", "(int)(@2106-02-06)" },
        { "tod in an HA sensor", Prog("", "[HaSensor(Name = \"A\", Id = \"a\")] tod t;"), "TK5011", "HaSensor" },
        // ---- word, dword, bitwise operators (D-048) ---------------------------------------------
        // ---- struct (D-049) ------------------------------------------------------------------
        { "struct with a method", "struct S { int a; void M() { } }" + Prog(""), "TK2028", "M()" },
        { "struct with a port", "struct S { in bool b; }" + Prog(""), "TK2028", "b;" },
        { "struct with an instance field", "type T { } struct S { T t; }" + Prog(""), "TK2028", "T t" },
        { "struct with an interface field", "interface I { } struct S { I i; }" + Prog(""), "TK2028", "I i" },
        { "struct containing itself", "struct S { int a; S s; }" + Prog(""), "TK2011", "S {" },
        { "structs containing each other", "struct A { B b; } struct B { A[2] a; }" + Prog(""), "TK2011", "A {" },
        { "duplicate struct field", "struct S { int a; bool a; }" + Prog(""), "TK1001", "a;", 2 },
        { "struct field array without length", "struct S { int[] a; }" + Prog(""), "TK2012", "int[]" },
        { "unknown field in a struct initializer", Prog("", "S s = { b = 1 };", "struct S { int a; }"), "TK3006", "b = 1" },
        { "field initialised twice", Prog("", "S s = { a = 1, a = 2 };", "struct S { int a; }"), "TK3005", "a = 2" },
        { "non-constant struct field default", "struct S { int a = x; }" + Prog("", "", "global int x;"), "TK3007", "x; }" },
        { "struct member initialised by a variable", Prog("", "S s = t; S t;", "struct S { int a; }"), "TK3007", "t; S" },
        { "unknown struct field", Prog("x = s.b;", "S s; int x;", "struct S { int a; }"), "TK1007", "b;" },
        { "copy between different structs", Prog("s = t;", "S s; T t;", "struct S { int a; } struct T { int a; }"), "TK2001", "t;", 2 },
        { "struct comparison", Prog("b = s == t;", "S s; S t; bool b;", "struct S { int a; }"), "TK2002", "s == t" },
        { "struct arithmetic", Prog("s = s + s;", "S s;", "struct S { int a; }"), "TK2002", "s + s" },
        { "returning a struct", "struct S { int a; }" + Prog("", "S M() { S s; return s; }"), "TK2008", "S M" },
        { "local array of structs", "struct S { int a; }" + Prog("S[2] xs;"), "TK2008", "S[2]" },
        { "local struct with an object initializer", "struct S { int a; }" + Prog("S s = { a = 1 };"), "TK2008", "{ a = 1 }" },
        { "field written through an in port", "struct S { int a; } type T { in S s; void Takt() { s.a = 1; } }" + Prog(""), "TK3014", "s.a" },
        { "field of a foreach copy written", Prog("foreach (S e in xs) e.a = 1;", "S[2] xs;", "struct S { int a; }"), "TK3014", "e.a" },
        { "struct as a bool condition", Prog("if (s) { }", "S s;", "struct S { int a; }"), "TK2013", "s)" },
        { "Public on a struct member", Prog("", "[Public] S s;", "struct S { int a; }"), "TK5009", "Public" },
        { "attribute on a struct field", "struct S { [Flags] int a; }" + Prog(""), "TK5002", "Flags" },
        { "NotPublic on a global", "[NotPublic] global int a;" + Prog(""), "TK5002", "NotPublic" },
        { "Public with PublicOut", "[Public] [PublicOut] global int a;" + Prog(""), "TK5007", "PublicOut" },
        { "NotPublic with Public on a struct field", "struct S { [Public] [NotPublic] int a; }" + Prog(""), "TK5007", "NotPublic" },
        { "names of elements for a scalar", "[Public(\"x\")] global int a;" + Prog(""), "TK5007", "\"x\"" },
        { "names of elements for a struct", "struct S { int a; }[Public(\"x\")] global S s;" + Prog(""), "TK5007", "\"x\"" },
        { "wrong number of names", "[Public(\"a\", \"b\")] global bool[3] arr;" + Prog(""), "TK5007", "Public(" },
        { "names of elements that are not strings", "[Public(1, 2)] global bool[2] arr;" + Prog(""), "TK5007", "1" },
        { "names of elements differ only in case", "[Public(\"a\", \"A\")] global bool[2] arr;" + Prog(""), "TK5006", "arr" },
        { "name of an element collides with a global", "[Public(\"a\", \"b\")] global bool[2] arr; [Public] global int B;" + Prog(""), "TK5006", "B" },
        { "Names is not an enum", "[Public(Names = Nothing)] global bool[2] arr;" + Prog(""), "TK5007", "Names" },
        { "enum with a different number of enumerators", "enum Z { A, B, C }[Public(Names = Z)] global bool[2] arr;" + Prog(""), "TK5007", "Names" },
        { "published member of a struct differs only in case", "struct S { bool a; bool A; }[Public] global S s;" + Prog(""), "TK5006", "s;" },
        { "structs accepted", "struct Pt { byte v; bool m; } struct C { byte up = 1; Pt[2] lim = [{ v = 0 }, { v = 100, m = true }]; float g = 0.5; }"
            + "type T { ref C c; in Pt p; out Pt q; Pt last; void Takt() { last = p; q.v = c.up; c.lim[1].m = !p.m; } }"
            + Prog("t.Takt(); Copy(c, out c2); Bump(ref c.lim[0]); Pt local = c.lim[i]; local.v = 3; c.lim[i] = local; foreach (Pt e in c.lim) n = n + e.v;",
                "C c; C c2 = { up = 7 }; Pt pp; Pt qq; int i; int n; T t = { c = c, p = pp, q = qq };"
                + "void Copy(C a, out C b) { b = a; } void Bump(ref Pt x) { x.v = x.v + 1; }"), "", "", 0 },
        { "word ordering", Prog("b = w < v;", "bool b; word w; word v;"), "TK2002", "w < v" },
        { "word to uint implicitly", Prog("u = w;", "uint u; word w;"), "TK2001", "w;", 2 },
        { "dword to word implicitly", Prog("w = d;", "word w; dword d;"), "TK2001", "d;", 2 },
        { "int to word implicitly", Prog("w = i;", "word w; int i;"), "TK2001", "i;", 2 },
        { "uint to word implicitly", Prog("w = u;", "word w; uint u;"), "TK2001", "u;", 2 },
        { "word constant out of range", Prog("", "word w = 0x10000;"), "TK2004", "0x10000" },
        { "negative constant to dword", Prog("d = -1;", "dword d;"), "TK2004", "-1" },
        { "word & int", Prog("w = w & i;", "word w; int i;"), "TK2002", "w & i" },
        { "int & uint", Prog("i = i & u;", "int i; uint u;"), "TK2002", "i & u" },
        { "float &", Prog("f = f & f;", "float f;"), "TK2002", "f & f" },
        { "bool & int", Prog("b = b & i;", "bool b; int i;"), "TK2002", "b & i" },
        { "~ on bool", Prog("b = ~b;", "bool b;"), "TK2003", "~b" },
        { "~ on float", Prog("f = ~f;", "float f;"), "TK2003", "~f" },
        { "shift of a signed int variable", Prog("i = i << 1;", "int i;"), "TK2002", "i << 1" },
        { "shift of a negative constant", Prog("u = -1 << 2;", "uint u;"), "TK2002", "-1 << 2" },
        { "shift by a float", Prog("u = u >> f;", "uint u; float f;"), "TK2002", "u >> f" },
        { "shift count 32", Prog("u = u << 32;", "uint u;"), "TK2027", "32" },
        { "word index", Prog("x = xs[w];", "word w; int[2] xs; int x;"), "TK2020", "w]" },
        { "word to float", Prog("f = (float)w;", "float f; word w;"), "TK2023", "(float)w" },
        { "word to time", Prog("t = (time)w;", "time t; word w;"), "TK2023", "(time)w" },
        { "word in an HA sensor", Prog("", "[HaSensor(Name = \"A\", Id = \"a\")] word w;"), "TK5011", "HaSensor" },
        { "bitwise accepted", Prog("w = ~w & 0xFF00 | v ^ b; d = w << n | 1 << 31; ok = (d & 0x8000) != 0 & ok | !ok; i = ~i & 0xFF;",
            "word w; word v; byte b; dword d; uint n; bool ok; int i;"), "", "", 0 },
        { "date, tod and dt accepted", Prog("t = (tod)n + 1h; b = d < n && (date)n == d && t >= @06:00;",
            "date d = @2026-11-24; dt n = @2026-11-24T12:00; tod t; bool b;"), "", "", 0 },
        // ---- string[N] (D-050) ---------------------------------------------------------------
        { "string accepted", Prog("s = \"a\" + t + (string)n + t.Left(2); n = s.Length + s.IndexOf(\"x\") + (int)t; b = s == t || s < \"z\"; u = STRING_TO_UPPER(ref w); Set(t, out s);",
            "string[10] s; string t; string w; int n; bool b; uint u; void Set(string[5] a, out string[10] r) { r = a; } string[3] Get() { return t.Left(3); }"), "", "", 0 },
        { "string capacity above 255", Prog("", "string[256] s;"), "TK2029", "string[256]" },
        { "string without capacity", Prog("", "string[] s;"), "TK2029", "string[]" },
        { "literal outside CP1250", Prog("s = \"日本\";", "string s;"), "TK2030", "\"日本\"" },
        { "string plus int", Prog("s = s + 1;", "string s;"), "TK2002", "s + 1" },
        { "string compared with int", Prog("b = s == 1;", "string s; bool b;"), "TK2002", "s == 1" },
        { "int to string implicitly", Prog("s = 1;", "string s;"), "TK2001", "1;" },
        { "string of a struct", Prog("s = (string)p;", "string s; P2 p;", "struct P2 { int a; }"), "TK2023", "(string)p" },
        { "IEC LEN is no longer built in", Prog("n = LEN(n);", "int n;"), "TK1002", "LEN(n)" },
        { "Substring with one argument", Prog("s = s.Substring(1);", "string s;"), "TK4006", "s.Substring(1)" },
        { "ref string of another capacity", Prog("Set(ref s);", "string[10] s; void Set(ref string[20] r) { }"), "TK2001", "s);" },
        { "VAR_IN_OUT without ref", Prog("u = STRING_TO_UPPER(s);", "string s; uint u;"), "TK4007", "s);" },
        { "VAR_IN_OUT string of another capacity", Prog("u = STRING_TO_UPPER(ref s);", "string[20] s; uint u;"), "TK2001", "s);" },
        { "interface method returning a string", "interface I { string M(); }" + Prog(""), "TK2008", "string M" },
        // ---- published strings (D-052) --------------------------------------------------------
        { "published strings accepted", Prog("t = s;", "[Public] string s; [PublicApi] string[10] t; [HaSensor(Name = \"A\", Id = \"a\")] string[20] u;",
            "[Public, HaSensor(Name = \"B\", Id = \"b\")] global string[12] g = \"x\";"), "", "", 0 },
        { "Public on an array of strings", Prog("", "[Public] string[8][2] s;"), "TK5009", "Public" },
        { "text sensor with a unit", Prog("", "[HaSensor(Name = \"A\", Id = \"a\", Unit = \"W\")] string s;"), "TK5007", "Unit" },
        { "text sensor with a state class", Prog("", "[HaSensor(Name = \"A\", Id = \"a\", StateClass = \"measurement\")] string s;"), "TK5007", "StateClass" },
        { "HaSwitch on a string", Prog("", "[HaSwitch(Name = \"A\", Id = \"a\")] string s;"), "TK5011", "HaSwitch" },
        { "string array", Prog("", "S3 x;", "struct S3 { string[4] a; }"), "", "", 0 },
        // ---- double = LREAL (D-053) -------------------------------------------------------------
        { "double accepted", Prog("d = d + i + f + 1.5e-3 + 2E6; d = -d / 3.0; b = d < f; f = (float)d; i = (int)d; u = (uint)d; s = (string)d; d = (double)s;",
            "double d = 0.1; int i; float f; uint u; bool b; string s; double[2] a = [1.0, 2e300];"), "", "", 0 },
        { "double to float implicitly", Prog("f = d;", "double d; float f;"), "TK2001", "d;", 2 },
        { "real literal beyond the REAL range is a double", Prog("f = 1.5e300;", "float f;"), "TK2001", "1.5e300" },
        { "real literal beyond the double range", Prog("d = 1e400;", "double d;"), "TK2004", "1e400" },
        { "constant double to float out of range", Prog("f = (float)(1e300);", "float f;"), "TK2004", "(float)(1e300)" },
        { "remainder of doubles", Prog("d = d % 2.0;", "double d;"), "TK2002", "d % 2.0" },
        { "double to time", Prog("t = (time)d;", "double d; time t;"), "TK2023", "(time)d" },
        // ---- arrays with bounds and several dimensions (D-054), ?: (D-055) ----------------------
        { "bounds and dimensions accepted", Prog("a[i] = a[1] + a[5]; o[-2] = o[2]; m[i, 2] = m[0, 3]; n = 0; foreach (int x in m) n = n + x; s[i] = \"x\"; c[2].v[-1] = 1;",
            "int[1..5] a = [1, 2, 3, 4, 5]; short[-2..2] o; int[3, 4] m = [[1, 2, 3, 4], [5, 6, 7, 8], [9, 10, 11, 12]]; int i; int n; string[4][1..3] s; C[1..2] c;",
            "struct C { int[-1..1] v = [1, 2, 3]; } global float[2, 2] g = [[1.0, 2.0], [3.0, 4.0]];"), "", "", 0 },
        { "index below the lower bound", Prog("x = a[0];", "int[1..5] a; int x;"), "TK2018", "0]" },
        { "index above a dimension", Prog("x = m[3, 0];", "int[3, 4] m; int x;"), "TK2018", "3,", 2 },
        { "one index for two dimensions", Prog("x = m[1];", "int[3, 4] m; int x;"), "TK2031", "m[1]" },
        { "two indices for one dimension", Prog("x = a[1, 2];", "int[5] a; int x;"), "TK2031", "a[1, 2]" },
        { "flat initializer for two dimensions", Prog("", "int[2, 2] m = [1, 2, 3, 4];"), "TK2001", "1," },
        { "row of the wrong length", Prog("", "int[2, 2] m = [[1, 2], [3]];"), "TK3008", "[3]" },
        { "bounds for an array of instances", Prog("", "T[1..2] t;", "type T { void Takt() { } }"), "TK2008", "T[1..2]" },
        { "bounds in a string capacity", Prog("", "string[1..5] s;"), "TK2029", "string[1..5]" },
        { "?: accepted", Prog("i = b ? 1 : 2; f = b ? f : 1; s = b ? \"a\" : t; d = b ? d : 0.5; e = b ? e : @2026-01-01; i = b ? (b ? 1 : 2) : 3;",
            "bool b; int i; float f; string[4] s; string[10] t; double d; dt e;"), "", "", 0 },
        { "?: condition not bool", Prog("i = i ? 1 : 2;", "int i;"), "TK2013", "i ?" },
        { "?: branches without a common type", Prog("i = b ? 1 : true;", "bool b; int i;"), "TK2032", "b ? 1 : true" },
        { "?: on structures", Prog("p = b ? p : p;", "bool b; P2 p;", "struct P2 { int a; }"), "TK2032", "b ? p : p" },
        // ---- arrays of strings string[N][M] (D-051) --------------------------------------------
        { "string arrays accepted", Prog("a[i] = b[0] + \"x\"; n = a[1].Length; foreach (string[8] e in a) n = n + e.Length; c.t[1] = a[i]; string[4][2] l = [\"p\", \"q\"]; l[i] = a[0];",
            "string[8][3] a = [\"x\", \"y\", \"z\"]; string[20][2] b; int i; int n; C c;", "struct C { string[6][2] t = [\"1\", \"2\"]; } global string[5][2] g = [\"a\", \"b\"];"), "", "", 0 },
        { "two dimensions of int", Prog("", "int[2][3] m;"), "TK2008", "int[2][3]" },
        { "string array capacity above 255", Prog("", "string[300][2] m;"), "TK2029", "string[300][2]" },
        { "string array without length", Prog("", "string[20][] m;"), "TK2012", "string[20][]" },
        { "string array as a parameter", Prog("", "void M(string[8][2] p) { }"), "TK2008", "string[8][2]" },
        { "string array element of another type", Prog("a[0] = 1;", "string[8][2] a;"), "TK2001", "1;" },
        { "string array initializer too long", Prog("", "string[8][2] a = [\"x\", \"y\", \"z\"];"), "TK3008", "[\"x\"" },
        { "in parameter not supported", Prog("", "void M(in int a) { }"), "TK2008", "in int a" },
        { "local instance", Prog("Light l;", "", Light), "TK2008", "Light l" },
        { "interface by value", Prog("", "ISwitchable s;", Light), "TK2009", "ISwitchable s" },
        { "interface in-port", "interface I { } type T { in I x; }" + Prog(""), "TK2009", "I x" },
        { "program as member type", "type T { P p; }" + Prog(""), "TK2010", "P p" },
        { "instance cycle", "type A { B b; } type B { A a; }" + Prog(""), "TK2011", "A a" },
        { "field array without length", Prog("", "int[] xs;"), "TK2012", "int[]" },
        { "condition not bool", Prog("if (1) { }"), "TK2013", "1)" },
        { "component copy", Prog("a = b;", "Light a = { button = x, relay = y }; Light b = { button = x, relay = y }; bool x; bool y;", Light), "TK2014", "a = b" },
        { "void as value", Prog("x = M();", "bool x; void M() { }"), "TK2015", "M();" },
        { "duplicate interface", "interface I { } type T : I, I { }" + Prog(""), "TK2016", "I {", 2 },
        { "index non-array", Prog("i = i[0];", "int i;"), "TK2017", "i[0]" },
        { "constant index out of range", Prog("xs[8] = 1;", "int[8] xs;"), "TK2018", "8] = 1" },
        { "foreach ref over values", Prog("foreach (ref int x in xs) { }", "int[4] xs;"), "TK2019", "int x" },
        { "foreach ref array without ref", "interface I { void Off(); } type G { ref I[] items; void M() { foreach (I x in items) x.Off(); } }" + Prog(""), "TK2019", "I x" },
        { "foreach element type", Prog("foreach (short x in xs) { }", "int[4] xs;"), "TK2019", "short x" },
        { "foreach not array", Prog("foreach (int x in i) { }", "int i;"), "TK2019", "i)" },
        { "index not integer", Prog("xs[true] = 1;", "int[4] xs;"), "TK2020", "true]" },
        { "division by zero", Prog("i = 1 / 0;", "int i;"), "TK2022", "1 / 0" },

        // ---- TK3xxx bindings and initialization ------------------------------------------------
        { "unbound out reference", Prog("", "Light office = { button = x }; bool x;", Light), "TK3001", "office" },
        { "unbound references, no initializer", Prog("", "Light office;", Light), "TK3001", "office" },
        { "out bound to a constant", Prog("", "Light l = { button = y, relay = true }; bool y;", Light), "TK3002", "true" },
        { "out bound to an expression", Prog("", "Light l = { button = a, relay = a && b }; bool a; bool b;", Light), "TK3002", "a && b" },
        { "computed input type mismatch", Prog("", "Light l = { button = a + 1, relay = y }; int a; bool y;", Light), "TK2001", "a + 1" },
        { "computed input address", Prog("", "Light l = { button = true, relay = y }; Light m = { button = &l.button, relay = y }; bool y;", Light), "TK3011", "&l.button" },
        { "computed input passed as ref", Prog("Read(ref l.button);", "Light l = { button = true, relay = y }; bool y; void Read(ref bool b) { }", Light), "TK4016", "l.button" },
        { "out bound to read-only input", Prog("", "Light l = { button = x, relay = IO.Pracovna.TlacitkoHlavni }; bool x;", Light), "TK3003", "IO.Pracovna.TlacitkoHlavni" },
        { "binding type mismatch", Prog("", "Light l = { button = i, relay = y }; int i; bool y;", Light), "TK3004", "i," },
        { "interface binding to non-implementer", "interface I { } type X { } type G { ref I[] items; }" + Prog("", "X x; G g = { items = [&x] };"), "TK3004", "&x" },
        { "member initialized twice", Prog("", "Light l = { button = x, button = x, relay = x }; bool x;", Light), "TK3005", "button", 3 },
        { "unknown member in initializer", Prog("", "Light l = { button = x, relay = x, colour = x }; bool x;", Light), "TK3006", "colour" },
        { "non-constant initial value", Prog("", "int a = 1; int b = a;"), "TK3007", "a;" },
        { "array initializer length", Prog("", "int[3] xs = [1, 2];"), "TK3008", "[1, 2]" },
        { "local array initializer length", Prog("int[3] ys = [1, 2];"), "TK3008", "[1, 2]" },
        { "local array initializer not constant", Prog("int a = 1; int[2] ys = [a, 2];"), "TK3007", "a, 2]" },
        { "local array initializer element type", Prog("int[2] ys = [true, 2];"), "TK2001", "true, 2]" },
        { "binding order", "type Src { out bool o; void Takt() { } } type Dst { in bool i; void Takt() { } }" + Prog("", "Dst d = { i = s.o }; Src s = { o = x }; bool x;"), "TK3009", "s.o" },
        { "reference array needs array initializer", "interface I { } type G { ref I[] items; }" + Prog("", "G g = { items = x }; bool x;"), "TK3010", "x }" },
        { "address-of in expression", Prog("y = &x;", "bool x; bool y;"), "TK3011", "&x" },
        { "address-of on expression", Prog("", "Light l = { button = &(a && a), relay = a }; bool a;", Light), "TK3011", "&(a && a)" },
        { "object initializer on scalar", Prog("", "int i = { a = 1 };"), "TK3012", "{ a = 1 }" },
        { "ref local without target", Prog("ref int r;"), "TK3013", "r;" },
        { "assign to in reference", "type T { in bool b; void Takt() { b = true; } }" + Prog(""), "TK3014", "b = true" },
        { "assign to foreach variable", Prog("foreach (int x in xs) x = 1;", "int[4] xs;"), "TK3014", "x = 1" },
        { "assign to IEC output", Prog("t.Q = true;", "TON t;"), "TK3014", "t.Q" },
        { "assign to read-only IO", Prog("IO.Pracovna.TlacitkoHlavni = true;"), "TK3014", "IO.Pracovna" },
        { "assign to literal", Prog("5 = x;", "int x;"), "TK3015", "5 = x" },

        // ---- TK4xxx control flow and calls -------------------------------------------------------
        { "not all paths return", Prog("", "int M(bool b) { if (b) return 1; }"), "TK4001", "M(" },
        { "while(true) without break returns", Prog("", "int M() { while (true) { } }") + "\n// ok", "TK4011", "x-never", 0 },
        { "return value from void", Prog("return 1;"), "TK4002", "1;" },
        { "missing return value", Prog("", "int M() { return; }"), "TK4002", "return;" },
        { "break outside loop", Prog("break;"), "TK4003", "break" },
        { "expression without effect", Prog("x;", "int x;"), "TK4004", "x;", 2 },
        { "arithmetic statement", Prog("x + 1;", "int x;"), "TK4004", "x + 1" },
        { "assignment in condition", Prog("if (a = b) { }", "bool a; bool b;"), "TK4005", "a = b" },
        { "assignment in a parenthesized right-hand side", Prog("a = (b = c);", "int a; int b; int c;"), "TK4005", "b = c" },
        { "argument count", Prog("M(1);", "void M(int a, int b) { }"), "TK4006", "M(1)" },
        { "ref argument without ref", Prog("M(x);", "int x; void M(ref int a) { }"), "TK4007", "x);" },
        { "value argument with ref", Prog("M(ref x);", "int x; void M(int a) { }"), "TK4007", "ref x" },
        { "call of a variable", Prog("x();", "int x;"), "TK4008", "x()" },
        { "call of an instance", Prog("l();", "Light l = { button = x, relay = x }; bool x;", Light), "TK4008", "l()" },
        { "direct recursion", Prog("", "void M() { M(); }"), "TK4009", "M(); }" },
        { "mutual recursion", "int F(int a) { return G(a); } int G(int a) { return F(a); }" + Prog(""), "TK4009", "F(a)" },
        { "two programs", "program A { void Takt() { } }" + Prog(""), "TK4011", "P" },
        { "entry with return value", "program P { int Takt() { return 0; } }", "TK4012", "Takt" },
        { "entry with parameter", "program P { void Takt(int a) { } }", "TK4012", "Takt" },
        { "program with port", "program P { in bool b; void Takt() { } }", "TK4013", "b;" },
        { "FB call positional", Prog("t(x, 500ms);", "TON t; bool x;"), "TK4014", "x," },
        { "FB call unknown input", Prog("t(IN: x, XX: 1);", "TON t; bool x;"), "TK4014", "XX" },
        { "FB call output as input", Prog("t(Q: x);", "TON t; bool x;"), "TK4014", "Q:" },
        { "unknown named argument", Prog("M(c: 1);", "void M(int a) { }"), "TK4015", "c:" },
        { "positional after named", Prog("M(a: 1, 2);", "void M(int a, int b) { }"), "TK4015", "2)" },
        { "ref argument not a variable", Prog("M(ref 5);", "void M(ref int a) { }"), "TK4016", "5)" },

        // ---- TK5xxx attributes and exports ----------------------------------------------------
        { "unknown attribute", Prog("", "[Persistent] int x;"), "TK5001", "Persistent" },
        { "IecExport on program", "[IecExport] program P { void Takt() { } }", "TK5002", "IecExport" },
        { "Public on method", Prog("", "[Public] void M() { }"), "TK5002", "Public" },
        { "IecExport on function", "[IecExport] int F() { return 1; }" + Prog(""), "TK5002", "IecExport" },
        { "IecExport without Takt", "[IecExport] type T { in bool a; }" + Prog(""), "TK5003", "T" },
        { "IecExport with ref member", "[IecExport] type T { ref int r; void Takt() { } }" + Prog(""), "TK5004", "r;" },
        { "IecExport names differ only in case", "[IecExport] type Motor { void Takt() { } } [IecExport] type motor { void Takt() { } }" + Prog(""), "TK5005", "motor" },
        { "IecExport collides with library POU", "[IecExport] type Ton { void Takt() { } }" + Prog(""), "TK5005", "Ton" },
        { "PUBLIC names differ only in case", Prog("", "[Public] bool Temperature; [Public] bool temperature;"), "TK5006", "temperature" },
        { "PUBLIC globals differ only in case", "[Public] global int Count; [Public] global int COUNT;" + Prog(""), "TK5006", "COUNT" },
        { "HaLight missing Id", Prog("", "[HaLight(Name = \"Office\")] Light l = { button = x, relay = x }; bool x;", Light), "TK5007", "HaLight(" },
        { "HaLight non-string", Prog("", "[HaLight(Name = 1, Id = \"a\")] Light l = { button = x, relay = x }; bool x;", Light), "TK5007", "1," },
        { "Public on instance", Prog("", "[Public] Light l = { button = x, relay = x }; bool x;", Light), "TK5009", "Public" },
        { "HaLight Id with upper case", Prog("", "[HaLight(Name = \"O\", Id = \"Office\")] Light l = { button = x, relay = x }; bool x;", Light), "TK5007", "\"Office\"" },
        { "HaSensor unknown argument", Prog("", "[HaSensor(Name = \"T\", Id = \"t\", Color = \"red\")] float t;"), "TK5007", "Color" },
        { "HaSwitch without Name", Prog("", "[HaSwitch(Id = \"s\")] bool s;"), "TK5007", "HaSwitch(" },
        { "HaBinarySensor with a unit", Prog("", "[HaBinarySensor(Name = \"A\", Id = \"a\", Unit = \"W\")] bool b;"), "TK5007", "Unit" },
        { "duplicate HA entity id", Prog("", "[HaSwitch(Name = \"A\", Id = \"x-1\")] bool a; [HaSwitch(Name = \"B\", Id = \"x_1\")] bool b;"), "TK5010", "b;" },
        { "HA id repeated by a second instance", "type Room { [HaSensor(Name = \"T\", Id = \"t\")] float t; }" + Prog("", "Room a; Room b;"), "TK5010", "t; }" },
        { "PUBLIC global and member with the same path", "namespace P { [Public] global bool x; }" + Prog("", "[Public] bool x;"), "TK5006", "x;" },
        { "HaLight on type without bool state", Prog("", "[HaLight(Name = \"A\", Id = \"a\")] T t;", "type T { int state; }"), "TK5011", "HaLight" },
        { "HaLight on a scalar", Prog("", "[HaLight(Name = \"A\", Id = \"a\")] bool t;"), "TK5011", "HaLight" },
        { "HaSwitch on int", Prog("", "[HaSwitch(Name = \"A\", Id = \"a\")] int t;"), "TK5011", "HaSwitch" },
        { "HaSensor on bool", Prog("", "[HaSensor(Name = \"A\", Id = \"a\")] bool t;"), "TK5011", "HaSensor" },
        { "HaSensor on time", "[HaSensor(Name = \"A\", Id = \"a\")] global time t;" + Prog(""), "TK5011", "HaSensor" },
        { "two HA attributes", Prog("", "[HaSwitch(Name = \"A\", Id = \"a\"), HaButton(Name = \"B\", Id = \"b\")] bool t;"), "TK5011", "HaButton" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_error(string name, string source, string code, string at, int occurrence)
    {
        _ = name;
        if (occurrence == 0)
        {
            // Negative control: the construct must NOT produce diagnostics.
            Ok(source);
            return;
        }

        Expect(source, code, at, occurrence);
    }
}
