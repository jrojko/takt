using Takt.Compiler;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Syntax.Diagnostics;

namespace Takt.Backend.XPro;

/// <summary>Compilation → IR → xPRO text. Never called for programs with errors.</summary>
public static class XProBackend
{
    /// <param name="IecAdapters">ST adapters of [IecExport] types (include before the .mos), or null.</param>
    public sealed record Result(IrModule? Module, string? Text, XProNames? Names, IReadOnlyList<Diagnostic> Diagnostics,
        string? IecAdapters = null, string? Declarations = null, string? PublicSt = null, string? Layout = null)
    {
        public bool Success => Text is not null && !Diagnostics.Any(d => d.IsError);

        /// <summary>D-089: offsets of the export root (segments, headers, properties), or null without an export.</summary>
        public Takt.Compiler.Exports.ExportLayout? Export { get; init; }

        /// <summary>O13: what the optional passes did in this build.</summary>
        public OptimizationReport? Optimization => Module?.Optimization;
    }

    public static Result Build(Compilation compilation, string moduleName, XProOptions? options = null)
    {
        var result = Build(compilation, moduleName, options, null);
        // D-107: only the layout shows which commands assign scattered variables. The dispatcher then needs their code: a second pass.
        for (var known = 0; ;)
        {
            var scattered = result.Export?.Commands?.Commands.Where(c => c.DispatchReason == CommandEntry.Scattered)
                .Select(c => (c.Instance, c.Name)).ToHashSet();
            if (scattered is null || scattered.Count <= known) return result;
            known = scattered.Count;
            result = Build(compilation, moduleName, options, scattered);
        }
    }

    private static Result Build(Compilation compilation, string moduleName, XProOptions? options,
        IReadOnlySet<(string Instance, string Name)>? scattered)
    {
        var (module, lowerDiagnostics) = IrLowering.Lower(compilation, moduleName, options?.WebViews, scattered);
        if (module is null)
        {
            return new Result(null, null, null, lowerDiagnostics);
        }

        var reserved = compilation.Iec.Catalog.Pous.Select(p => p.Name)
            .Concat(compilation.Iec.Catalog.Globals.Select(g => g.PlcSymbol))
            .Concat(compilation.Iec.Catalog.Io.Select(g => g.PlcSymbol));
        var withInit = compilation.Iec.Catalog.FunctionBlocksWithInstanceInit();
        var libraryFbInit = new Dictionary<string, bool>(Takt.Compiler.Symbols.IecNameComparer.Instance);
        foreach (var fb in compilation.Iec.Catalog.Pous.Where(p => p.Kind == Takt.Compiler.Iec.IecPouKind.FunctionBlock))
        {
            libraryFbInit.TryAdd(fb.Name, withInit.Contains(fb.Name));
        }

        var emitOptions = (options ?? new XProOptions()) with { LibraryFbInit = libraryFbInit, Optimizations = compilation.Options.Optimizations };
        var output = XProEmitter.Emit(module, emitOptions, reserved);
        var export = output.Export is { } layout ? layout with { Types = TypeLayouts(compilation, module) } : null;
        return new Result(module, output.Text, output.Names, [.. lowerDiagnostics, .. output.Diagnostics], output.IecAdapters,
            output.Declarations, output.PublicSt, output.Layout) { Export = export };
    }

    /// <summary>Block 5: instance size and reference bytes of every device type by the layout rule (D-075), in type name order.</summary>
    private static System.Collections.Immutable.ImmutableArray<Takt.Compiler.Exports.ExportTypeLayout> TypeLayouts(Compilation compilation,
        IrModule module)
    {
        var structs = module.Structs.ToDictionary(s => s.Name, StringComparer.Ordinal);
        var layout = new StructLayout(structs);
        var types = new List<Takt.Compiler.Exports.ExportTypeLayout>();
        foreach (var name in compilation.DeviceExports.Types.Keys.Select(t => t.FullName).Distinct().Order(StringComparer.Ordinal))
        {
            if (!structs.ContainsKey(name)) continue;
            var size = layout.OfInstance(name)?.Size;
            var cells = new List<(string Name, string Type, int Byte, int? Bit)>();
            var pointers = size is not null && layout.Flatten("", new IrStructType(name), 0, cells, (_, f) => f)
                ? cells.Count(c => c.Type == "Pointer") * StructLayout.PointerSize
                : 0;
            types.Add(new Takt.Compiler.Exports.ExportTypeLayout(name, size, pointers));
        }

        return [.. types];
    }
}
