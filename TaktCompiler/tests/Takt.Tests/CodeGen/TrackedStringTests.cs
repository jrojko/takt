using Takt.Backend.XPro;
using Takt.Compiler.IR;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

public class TrackedStringTests : SemanticTestBase
{
    [Fact]
    public void String_properties_use_byte_lengths_and_fold_known_capacity()
    {
        var compilation = Ok(Prog("""
            size = messages[Pick()].Length;
            space = messages[Pick()].FreeSpace;
            empty = messages[Pick()].IsEmpty;
            full = messages[Pick()].IsFull;
            cap = messages[Pick()].Capacity;
            """, """
            string[5][2] messages;
            int size;
            int space;
            int cap;
            bool empty;
            bool full;
            int Pick() { return 0; }
            """, """
            static assert("kůň".Length == 3 && "kůň".Capacity == 3);
            static assert("kůň".IsFull && "kůň".FreeSpace == 0 && "".IsEmpty);
            """));
        var result = XProBackend.Build(compilation, "StringProperties");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Equal(4, body.OfType<IrAssign>().Count(s => s.Value is IrCall { Function: "P.Pick" }));
        Assert.Contains(body.OfType<IrAssign>(), s => s.Target is IrFieldPlace { Field: "cap" }
            && s.Value is IrConst { Value: 5L });
    }

    [Fact]
    public void Tracked_copy_and_append_emit_flags_and_append_at_the_existing_terminator()
    {
        var compilation = Ok(Prog("""
            a = "123456";
            b = a;
            b += "ABC";
            b += a;
            a += a;
            b += Rewrite();
            loss = b.Truncated;
            b = "Hello";
            """, """
            Small a;
            string[20 tracked] b;
            string[5] plain;
            bool loss;
            string[5] Rewrite() { b = "changed"; return "Q"; }
            """, """
            alias Small = string[5 tracked];
            static assert(sizeof(Small) == 7 && sizeof(string) == 81);
            """));
        var result = XProBackend.Build(compilation, "TrackedCopies");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("string[7] a", result.Text);
        Assert.Contains("string[6] plain", result.Text);
        Assert.Contains("encode the Truncated flag in bit 0", result.Text);
        Assert.Contains("address of the existing terminator", result.Text);
        var body = result.Module!.Functions.Single(f => f.Name == "P.Takt").Body;
        Assert.Single(body.OfType<IrAppendStringLiteral>());
        var copies = body.OfType<IrAppendStringVariable>().ToArray();
        Assert.Equal(3, copies.Length);
        Assert.IsType<IrFieldPlace>(copies[0].Source);
        Assert.IsType<IrLocalPlace>(copies[1].Source);
        var rewrite = Assert.Single(body.OfType<IrAssign>(), s => s.Value is IrCall { Function: "P.Rewrite" });
        var restore = Assert.Single(body.OfType<IrAssign>(), s => s.Target is IrFieldPlace { Field: "b" }
            && s.Value is IrLoad { Place: IrLocalPlace });
        Assert.True(body.IndexOf(rewrite) < body.IndexOf(restore) && body.IndexOf(restore) < body.IndexOf(copies[2]));
        Assert.Contains(body.OfType<IrAssign>(), s => s.Target is IrFieldPlace { Field: "loss" }
            && s.Value is IrStringOp { Function: "TRUNCATED" });
    }

    [Fact]
    public void Tracked_values_cross_calls_and_array_elements_but_cannot_be_exported()
    {
        var compilation = Ok(Prog("""
            Item[2] local = ["123456", "12345"];
            buffer[i] = Copy(local[i]);
            buffer[i] += buffer[i].Left(2);
            ordinary = (string)(buffer[i]);
            """, """
            Item[2] buffer;
            string ordinary;
            int i;
            Item Copy(Item source) { return source; }
            """, "alias Item = string[5 tracked];"));
        var result = XProBackend.Build(compilation, "TrackedCalls");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("1, 49, 50, 51, 52, 53, 0, 0, 49, 50, 51, 52, 53, 0", result.Text);
        Assert.Contains("read the tracked string flag byte", result.Text);
        Assert.Contains("SLFT", result.Text);

        Assert.NotEmpty(Compile(Prog("bool loss = ordinary.Truncated;", "string[5] ordinary;")).Diagnostics);
        Assert.NotEmpty(Compile(Prog("Use(ref ordinary);", """
            string[5] ordinary;
            void Use(ref string[5 tracked] value) {}
            """)).Diagnostics);
        Assert.NotEmpty(Compile(Prog("", top: """
            struct Payload { string[5 tracked] text; }
            [IecExport] type Published { Payload payload; }
            """)).Diagnostics);
    }
}
