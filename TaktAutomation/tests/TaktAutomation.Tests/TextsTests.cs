using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Mosaic.Client;
using Xunit;

namespace TaktAutomation.Tests;

internal static class EnglishTexts
{
    /// <summary>The tests expect English; the variable also applies to the processes they start.</summary>
    [ModuleInitializer]
    internal static void Set() => Environment.SetEnvironmentVariable(Texts.Variable, "en");
}

/// <summary>Texts in two languages: the English text is the key (Texts.cs, i18n.h of the Bridge).</summary>
public class TextsTests
{
    private static string Repository([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));

    private static IEnumerable<string> Sources(string folder, params string[] extensions) =>
        Directory.EnumerateFiles(Path.Combine(Repository(), folder), "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f)) && !Regex.IsMatch(f, @"\\(obj|bin)\\"));

    [Fact]
    public void Version_IsTheSameInTheProgramTheHelpAndTheFile()
    {
        var file = typeof(Known).Assembly.GetName().Version!.ToString(3);
        Assert.Equal(file, Known.Version);
        var help = Regex.Matches(File.ReadAllText(Path.Combine(Repository(), "TaktAutomation", "src", "TaktAutomation", "Program.cs")), @"^\s+TaktAutomation (\d+\.\d+\.\d+)\s*$", RegexOptions.Multiline);
        Assert.Equal([file, file], help.Select(m => m.Groups[1].Value));
    }

    /// <summary>Keys of all Tr("…"), Tr($"…") and TrW("…") of a source file.</summary>
    internal static IEnumerable<string> Keys(string source)
    {
        foreach (Match m in Regex.Matches(source, @"\bTrW?\(\s*(\$?)"""))
        {
            bool interpolated = m.Groups[1].Length > 0;
            var key = new StringBuilder();
            int hole = 0;
            for (int i = m.Index + m.Length; source[i] != '"'; i++)
            {
                if (source[i] == '\\') key.Append(source[++i]);
                else if (interpolated && source[i] == '{' && source[i + 1] == '{') { key.Append('{'); i++; }
                else if (interpolated && source[i] == '}' && source[i + 1] == '}') { key.Append('}'); i++; }
                else if (interpolated && source[i] == '{') { key.Append('{').Append(hole++).Append('}'); i = EndOfHole(source, i); }
                else key.Append(source[i]);
            }
            yield return key.ToString();
        }
    }

    private static int EndOfHole(string s, int i)
    {
        for (int depth = 0; ; i++)
        {
            if (s[i] == '"')
            {
                bool interpolated = s[i - 1] == '$';
                for (i++; s[i] != '"'; i++)
                    if (s[i] == '\\') i++;
                    else if (interpolated && s[i] == '{') i = EndOfHole(s, i);
            }
            else if (s[i] == '\'') i = s.IndexOf('\'', i + (s[i + 1] == '\\' ? 3 : 2));
            else if (s[i] == '{') depth++;
            else if (s[i] == '}' && --depth == 0) return i;
        }
    }

    private static string Holes(string text) => string.Join(' ', Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Order());

    private static void Check(IReadOnlyCollection<string> keys, IReadOnlyDictionary<string, string> czech)
    {
        Assert.True(keys.Count > 100);
        Assert.Empty(keys.Where(k => !czech.ContainsKey(k)));
        Assert.Empty(czech.Keys.Except(keys));
        Assert.Empty(czech.Where(t => Holes(t.Key) != Holes(t.Value)).Select(t => t.Key));
    }

    [Fact]
    public void EveryText_HasACzechVersion() =>
        Check(Sources(@"TaktAutomation\src", ".cs").SelectMany(f => Keys(File.ReadAllText(f))).ToHashSet(), Texts.CzechTexts);

    [Fact]
    public void EveryBridgeText_HasACzechVersion()
    {
        var table = File.ReadAllText(Path.Combine(Repository(), @"TaktBridge\src\texts_cs.h"));
        var czech = Regex.Matches(table, @"^\{""((?:\\.|[^""\\])*)"", ""((?:\\.|[^""\\])*)""\},", RegexOptions.Multiline)
            .ToDictionary(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"), m => Regex.Replace(m.Groups[2].Value, @"\\(.)", "$1"));
        var keys = Sources(@"TaktBridge\src", ".h", ".cpp", ".inl").SelectMany(f => Keys(File.ReadAllText(f))).ToHashSet();
        Check(keys, czech);
        // The Bridge converts some texts to the code page of Windows; English must survive any of them.
        Assert.Empty(keys.Where(k => k.Any(c => c > 126)));
    }

    [Fact]
    public void Help_HasTheSameOptionsInBothLanguages()
    {
        var source = File.ReadAllText(Path.Combine(Repository(), @"TaktAutomation\src\TaktAutomation\Program.cs"));
        string[] Options(string name) => Regex.Matches(Regex.Match(source, "string " + name + " = \"\"\"(.*?)\"\"\"", RegexOptions.Singleline).Groups[1].Value, "--[a-z][a-z-]+")
            .Select(m => m.Value).Distinct().Order().ToArray();
        Assert.True(Options("UsageEnglish").Length > 15);
        Assert.Equal(Options("UsageEnglish"), Options("UsageCzech"));
    }

    [Theory]
    [InlineData("cs", "en", 0x0409, true)]
    [InlineData("en", "cs", 0x0405, false)]
    [InlineData(null, "cs", 0x0409, true)]
    [InlineData("", "en", 0x0405, false)]
    [InlineData("de", null, 0x0405, true)]     // an unknown value is ignored
    [InlineData(null, "de", 0x0409, false)]
    [InlineData(null, null, 0x041B, true)]     // Slovak
    [InlineData(null, null, 0x0407, false)]
    public void Language_VariableThenSettingsThenWindows(string? variable, string? settings, int windows, bool czech)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, settings is null ? "{}" : $$"""{"schemaVersion":1,"language":"{{settings}}"}""");
            Assert.Equal(czech, Texts.ChooseCzech(variable, file, (ushort)windows));
            Assert.Equal(settings == "de", Texts.InvalidChoices(file).Any());
            File.WriteAllText(file, "{");
            Assert.False(Texts.ChooseCzech(null, file, 0x0409));   // a broken file must not stop hooks
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Tr_ReplacesHolesOnce_AndDropsTheContext()
    {
        var name = "{1}";
        Assert.Equal("Usage: {1} <directory>", Texts.Tr($"Usage: {name} <directory>"));
        Assert.Equal("none", Texts.Tr("none##n"));
        Assert.Equal("7 ms", Texts.Tr($"{7} ms"));
        Assert.Equal("007 {x}", Texts.Tr($"{7:000} {{x}}"));
    }
}
