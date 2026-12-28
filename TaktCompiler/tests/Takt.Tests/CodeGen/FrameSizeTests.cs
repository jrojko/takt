using System.Text.RegularExpressions;
using Takt.Backend.XPro;
using Takt.Compiler;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using Takt.Tests.Semantics;

namespace Takt.Tests.CodeGen;

/// <summary>
/// The size of a frame: every <c>LINK</c> takes only the leading members of the frame structure which its method uses
/// (the system stack of the K series overflowed in StringMethods).
/// </summary>
public class FrameSizeTests : SemanticTestBase
{
    private static XProBackend.Result Build(Compilation compilation, string name = "Frames")
    {
        var result = XProBackend.Build(compilation, name, new XProOptions(Generator: "takt-test"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return result;
    }

    private static XProBackend.Result Project(string name, TargetPlatform? target = null)
    {
        var project = TaktProject.Load(TestUtil.RepoPath("tests", "verify", $"{name}.taktproj"));
        var (sources, catalog, diagnostics) = ProjectLoader.Load(project);
        var (compilation, errors) = Compilation.FromSources(sources, catalog,
            new CompilationOptions(target ?? project.Target) { Defines = project.Defines, RealComparisons = project.RealComparisons, Export = project.Export });
        Assert.True(compilation is not null && !compilation.HasErrors, string.Join("\n", diagnostics.Concat(errors)));
        return Build(compilation!, name);
    }

    /// <summary>All frame structures (full and leading parts): name → member declarations.</summary>
    private static Dictionary<string, string[]> Structs(string text) =>
        Regex.Matches(text, @"^#struct (\S+__(?:temp|frame\d+)__)\b[^\r\n]*\r\n((?:  [^\r\n]*\r\n)+)", RegexOptions.Multiline)
            .ToDictionary(
                m => m.Groups[1].Value,
                m => m.Groups[2].Value.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split(';')[0].Trim().TrimEnd(',')).ToArray());

    private static string Link(string text, string label)
    {
        var match = Regex.Match(text, $@"\r\n{Regex.Escape(label)}:\r\n LINK (\S+)");
        Assert.True(match.Success, $"{label} not emitted");
        return match.Groups[1].Value;
    }

    private static string MemberName(string declaration) => declaration.Split(' ')[^1];

    [Fact]
    public void A_method_without_locals_allocates_nothing_next_to_one_with_strings()
    {
        var text = Build(Ok(Prog("worker.Long(); worker.Plain();", "Worker worker;", """
            type Worker
            {
                string[200] label;
                int count;
                void Long() { string[200] copy = label; label = copy; }
                void Plain() { count = 1; }
            }
            """))).Text!;
        Assert.Equal("0", Link(text, "M_Worker_Plain"));
        Assert.Equal("__SizeOf(T_Worker__temp__)", Link(text, "M_Worker_Long"));
        Assert.DoesNotContain("__frame", text);
    }

    [Fact]
    public void Scalars_come_first_so_that_a_method_pays_only_for_them()
    {
        var text = Build(Ok(Prog("worker.Long(); worker.Short();", "Worker worker;", """
            type Worker
            {
                string[200] label;
                int count;
                int Read() { return count; }
                void Long() { string[200] copy = label; int[4] values; int index = count; values[index] = Read(); label = copy; }
                void Short() { int one = count; count = one; }
            }
            """))).Text!;
        var structs = Structs(text);
        var frame = structs["T_Worker__temp__"];
        // single values (also the address of values[index]), then arrays, then strings – although Long() declares its
        // string first
        Assert.Equal(["dint Worker_Long_index", "pointer Worker_Long___t0", "dint[4] Worker_Long_values",
            "string[201] Worker_Long_copy"], frame);
        Assert.Equal("__SizeOf(T_Worker__frame1__)", Link(text, "M_Worker_Short"));
        Assert.Equal(frame[..1], structs["T_Worker__frame1__"]);
        Assert.Equal("__SizeOf(T_Worker__temp__)", Link(text, "M_Worker_Long"));
    }

    [Fact]
    public void The_frame_ends_after_the_last_used_member_even_with_unused_ones_before_it()
    {
        var text = Build(Ok(Prog("worker.First(); worker.Second();", "Worker worker;", """
            type Worker
            {
                int count;
                void First() { int a = count; count = a; }
                void Second() { float b = (float)count; count = (int)b; }
            }
            """))).Text!;
        // Second() uses only the second member, but offsets are fixed by the structure: it needs both
        Assert.Equal(2, Structs(text)["T_Worker__temp__"].Length);
        Assert.Equal("__SizeOf(T_Worker__frame1__)", Link(text, "M_Worker_First"));
        Assert.Equal("__SizeOf(T_Worker__temp__)", Link(text, "M_Worker_Second"));
    }

    [Fact]
    public void Methods_which_need_the_same_part_declare_it_once()
    {
        var text = Build(Ok(Prog("worker.Long(); worker.First(); worker.Second();", "Worker worker;", """
            type Worker
            {
                string[40] label;
                int count;
                void Long() { string[40] copy = label; int a = count; count = a; label = copy; }
                void First() { int b = count; count = b; }
                void Second() { int c = count; count = c; }
            }
            """))).Text!;
        Assert.Single(Regex.Matches(text, "#struct T_Worker__frame1__"));
        Assert.Equal("__SizeOf(T_Worker__frame1__)", Link(text, "M_Worker_First"));
        Assert.Equal("__SizeOf(T_Worker__frame1__)", Link(text, "M_Worker_Second"));
    }

    [Fact]
    public void An_exported_adapter_keeps_the_whole_frame_of_the_st_compiler_for_methods_with_locals()
    {
        var result = Build(Ok("""
            [IecExport] type Fb
            {
                int count;
                void Takt() { Long(); Short(); Empty(); }
                void Long() { int first = count; int second = first + 1; count = second; }
                void Short() { int a = count; count = a; }
                void Empty() { count = 0; }
            }
            """ + Prog("")));
        var adapter = result.IecAdapters!;
        // the ST compiler declares the structure of VAR_TEMP, so no part of it can be named
        Assert.DoesNotContain("__frame", adapter);
        Assert.Matches(@"M_Fb_Short:\r?\n LINK __SizeOf\(Fb__temp__\)", adapter);
        Assert.Matches(@"M_Fb_Empty:\r?\n LINK 0 ", adapter);
    }

    [Theory]
    [InlineData(TargetPlatform.F2)]
    [InlineData(TargetPlatform.K)]
    public void StringMethods_allocates_no_frame_for_Once_and_Index(TargetPlatform target)
    {
        var text = Project("StringMethods", target).Text!;
        Assert.Equal("0", Link(text, "M_Main_Once"));
        Assert.Equal("0", Link(text, "M_Main_Index"));
        Assert.Equal("__SizeOf(P_Main__temp__)", Link(text, "M_Main_Takt"));
    }

    public static TheoryData<string> VerifyPrograms()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(TestUtil.RepoPath("tests", "verify"), "*.taktproj").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name != "IoImport") data.Add(name);   // needs imported variables and has no locals
        }

        return data;
    }

    /// <summary>The property which keeps the memory safe: no method addresses a member behind its LINK.</summary>
    [Theory]
    [MemberData(nameof(VerifyPrograms))]
    public void No_method_addresses_a_frame_member_behind_its_LINK(string name)
    {
        var text = Project(name).Text!;
        var structs = Structs(text);
        foreach (Match pou in Regex.Matches(text, @"^#pou \S+\r\n.*?^#endpou", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var full = Structs(pou.Value).SingleOrDefault(s => s.Key.EndsWith("__temp__", StringComparison.Ordinal)).Value ?? [];
            var members = full.Select(MemberName).ToArray();
            foreach (var (key, part) in Structs(pou.Value)) Assert.Equal(full[..part.Length], structs[key]);

            foreach (Match method in Regex.Matches(pou.Value, @"^ LINK (\S+)(.*?)^RET", RegexOptions.Multiline | RegexOptions.Singleline))
            {
                var size = method.Groups[1].Value;
                var allocated = size == "0" ? 0 : structs[Regex.Match(size, @"^__SizeOf\((\S+)\)$").Groups[1].Value].Length;
                var code = Regex.Replace(method.Groups[2].Value, ";[^\r\n]*", "");
                for (var i = allocated; i < members.Length; i++)
                {
                    Assert.False(Regex.IsMatch(code, $@"(?<![\w~]){Regex.Escape(members[i])}(?!\w)"),
                        $"{name}: {members[i]} lies behind LINK {size}");
                }
            }
        }
    }
}
