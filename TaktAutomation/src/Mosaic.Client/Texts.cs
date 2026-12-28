using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Mosaic.Client;

/// <summary>
/// Texts for the user. The source holds the English text, which is also the key of its Czech version in TextsCs.cs; a text
/// without a Czech version stays English. "text##context" tells apart equal English texts with different translations.
/// TaktBridge has the same rules in src/i18n.h.
/// </summary>
public static partial class Texts
{
    public const string Variable = "TAKT_AUTOMATION_LANGUAGE";
    public const string SettingsKey = "language";

    public static bool Czech { get; set; }

    public static string Tr([ConstantExpected] string text) => Find(text);

    /// <summary>For interpolated texts: the key has {0}, {1}… in place of the values, in their order.</summary>
    public static string Tr(ref TextBuilder text) => text.ToString();

    /// <summary>The environment variable, then "language" of settings.json, then the display language of Windows
    /// (Czech for Czech and Slovak, otherwise English). An unknown value is ignored.</summary>
    public static bool ChooseCzech(string? variable, string settingsFile, ushort windowsLanguage) =>
        Parse(variable) ?? Parse(FromSettings(settingsFile)) ?? (windowsLanguage & 0x3FF) is 0x05 or 0x1B;

    public static void Choose(string settingsFile) =>
        Czech = ChooseCzech(Environment.GetEnvironmentVariable(Variable), settingsFile, GetUserDefaultUILanguage());

    public static bool? Parse(string? language) => language switch { "cs" => true, "en" => false, _ => null };

    /// <summary>Values that ChooseCzech ignores (for doctor).</summary>
    public static IEnumerable<(string Source, string Value)> InvalidChoices(string settingsFile)
    {
        foreach (var (source, value) in new[] { (Variable, Environment.GetEnvironmentVariable(Variable)), (Path.GetFileName(settingsFile) + ": " + SettingsKey, FromSettings(settingsFile)) })
            if (!string.IsNullOrEmpty(value) && Parse(value) is null) yield return (source, value);
    }

    private static string? FromSettings(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(SettingsKey, out var l) &&
                   l.ValueKind != JsonValueKind.Null ? l.ToString() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static string Find(string key)
    {
        if (Czech && CzechTexts.TryGetValue(key, out var text)) return text;
        int context = key.IndexOf("##", StringComparison.Ordinal);
        return context < 0 ? key : key[..context];
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    [InterpolatedStringHandler]
    public ref struct TextBuilder(int literalLength, int formattedCount)
    {
        private readonly StringBuilder key = new(literalLength + 3 * formattedCount);
        private readonly List<string> values = new(formattedCount);

        public readonly void AppendLiteral(string text) => key.Append(text);

        public readonly void AppendFormatted<T>(T value, string? format = null)
        {
            key.Append('{').Append(values.Count).Append('}');
            values.Add((value is IFormattable f ? f.ToString(format, null) : value?.ToString()) ?? "");
        }

        /// <summary>Replaces {0}, {1}… in one pass, so that a value may contain braces.</summary>
        public override readonly string ToString()
        {
            var text = Find(key.ToString());
            var result = new StringBuilder(text.Length + 64);
            for (int i = 0; i < text.Length; i++)
            {
                int end = text[i] == '{' ? text.IndexOf('}', i) : -1;
                if (end > i + 1 && int.TryParse(text.AsSpan(i + 1, end - i - 1), out int n) && n < values.Count)
                {
                    result.Append(values[n]);
                    i = end;
                }
                else result.Append(text[i]);
            }
            return result.ToString();
        }
    }
}
