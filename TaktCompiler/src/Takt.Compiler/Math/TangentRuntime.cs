using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler;

/// <summary>One shared code body per real type; ordinary calls participate in depth analysis and dead-code elimination.</summary>
internal static class TangentRuntime
{
    public const string FileName = "<takt-tangent-runtime>";
    public const string SingleFunction = "taktMathTanReal";
    public const string DoubleFunction = "taktMathTanLreal";

    public static SourceText Source()
    {
        using var stream = typeof(TangentRuntime).Assembly.GetManifestResourceStream("Takt.Compiler.Math.TangentRuntime.takt.in")
            ?? throw new InvalidOperationException("The tangent runtime is missing from the compiler.");
        using var reader = new StreamReader(stream);
        var template = reader.ReadToEnd().ReplaceLineEndings("\n");
        string Specialize(string type, string function) => template.Replace("$type", type).Replace("$function", function);
        var table = """
            // floor(2/pi * 2^1200), base 4096, least significant digit first; four zero digits on each side.
            const int[108] taktMathTwoOverPi = [
                0, 0, 0, 0, 3195, 1135, 816, 1376, 3336, 2261, 287, 1531,
                3067, 3750, 658, 2213, 2551, 115, 2877, 3863, 3045, 3198, 1978, 1874,
                2605, 1534, 1694, 1014, 3910, 2932, 2825, 636, 3791, 871, 3949, 1745,
                2570, 2229, 3857, 3826, 2063, 89, 4062, 2431, 4088, 945, 2344, 3039,
                3979, 2117, 1180, 927, 851, 920, 470, 921, 3649, 1527, 1716, 1794,
                2460, 2126, 2884, 747, 1525, 2083, 3816, 2675, 297, 459, 3563, 4065,
                540, 3353, 2569, 750, 1609, 3584, 3538, 1060, 3642, 582, 439, 3158,
                3771, 2749, 355, 4069, 65, 1081, 2364, 2393, 2914, 3085, 1245, 3923,
                2001, 629, 2556, 338, 3652, 1764, 2435, 2607, 0, 0, 0, 0
            ];
            """;
        return new SourceText(FileName, table + "\n\n" + Specialize("float", SingleFunction) + "\n" + Specialize("double", DoubleFunction));
    }

    public static CompilationUnit Parse(SourceText source)
    {
        var result = SyntaxParser.Parse(source, []);
        return result.Root ?? throw new InvalidOperationException(
            $"The tangent runtime does not parse: {string.Join(Environment.NewLine, result.Diagnostics)}");
    }
}
