using System.Text;

namespace Takt.Compiler.Symbols;

/// <summary>Windows-1250, the code page of strings in Mosaic (D-050).</summary>
public static class Cp1250
{
    private static readonly Encoding Strict;

    static Cp1250()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Strict = Encoding.GetEncoding(1250, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static string? Decode(byte[] bytes)
    {
        try { return Strict.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    /// <summary>Bytes of <paramref name="text"/>, or null when a character has no CP1250 code.</summary>
    public static byte[]? Encode(string text)
    {
        try
        {
            return Strict.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }
}

/// <summary>Source literal encodings; not a property of a runtime STRING.</summary>
public static class LiteralEncoding
{
    private static readonly string Ascii = new(Enumerable.Range(0, 128).Select(value => (char)value).ToArray());
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static Encoding? Resolve(string name)
    {
        if (name.Equals("utf8", StringComparison.OrdinalIgnoreCase) || name.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
            return Utf8;
        try
        {
            var codePage = name.StartsWith("cp", StringComparison.OrdinalIgnoreCase) ? name[2..] : name;
            if (codePage == "0") return null; // never use the operating system's default
            var provider = CodePagesEncodingProvider.Instance;
            var raw = int.TryParse(codePage, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? number == 0 ? null : provider.GetEncoding(number) ?? Encoding.GetEncoding(number)
                : provider.GetEncoding(name) ?? Encoding.GetEncoding(name);
            if (raw is null) return null;
            if (raw.CodePage == 65001) return Utf8;
            if (!raw.IsSingleByte) return null;
            var strict = (Encoding)raw.Clone();
            strict.EncoderFallback = EncoderFallback.ExceptionFallback;
            strict.DecoderFallback = DecoderFallback.ExceptionFallback;
            return strict.GetBytes(Ascii).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Ascii)) ? strict : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>Exact encoded bytes, held one byte per code unit. Existing CP1250 constants may still use plain text.</summary>
public sealed record ByteString(string Bytes)
{
    public static string? AsBytes(object? value) => value switch
    {
        ByteString encoded => encoded.Bytes,
        string text when Cp1250.Encode(text) is { } bytes => Encoding.Latin1.GetString(bytes),
        _ => null,
    };

    public static byte[] Encode(object value) =>
        AsBytes(value) is { } bytes ? Encoding.Latin1.GetBytes(bytes) : throw new InvalidOperationException("Invalid string constant");

    public static int? LengthOf(object? value) => value switch
    {
        ByteString encoded => encoded.Bytes.Length,
        string text => text.Length, // all legacy CP1250 characters take one byte
        _ => null,
    };

    public override string ToString() => "bytes[" + Convert.ToHexString(Encoding.Latin1.GetBytes(Bytes)) + "]";
}

/// <summary>
/// Codes of the SCNV conversions of the Mosaic ST compiler between STRING and the other types (D-050, experiment X14):
/// <c>SCNV $SSDD</c> with the IEC type code of the source in the high byte and of the target in the low byte; STRING is $30.
/// </summary>
public static class StringConversion
{
    public const int String = 0x30;

    /// <summary>IEC type code of a Takt type that has a STRING conversion, or null.</summary>
    public static int? Code(TypeSymbol type) => type switch
    {
        EnumTypeSymbol e => Code(e.Underlying),
        BuiltinTypeSymbol b => b.Kind switch
        {
            BuiltinKind.Bool => 0x00,
            BuiltinKind.Byte => 0x08,
            BuiltinKind.SByte => 0x09,
            BuiltinKind.UShort => 0x0A,
            BuiltinKind.Short => 0x0B,
            BuiltinKind.UInt => 0x0C,
            BuiltinKind.Int => 0x0D,
            BuiltinKind.Float => 0x1C,
            BuiltinKind.Double => 0x1E,
            BuiltinKind.Word => 0x2A,
            BuiltinKind.DWord => 0x2C,
            BuiltinKind.Date => 0x31,
            BuiltinKind.DateAndTime => 0x32,
            BuiltinKind.Time => 0x33,
            BuiltinKind.TimeOfDay => 0x34,
            _ => null,
        },
        _ => null,
    };
}
