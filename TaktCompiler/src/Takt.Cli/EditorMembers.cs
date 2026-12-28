using System.Text.RegularExpressions;
using Takt.Compiler;
using Takt.Compiler.Builtins;
using Takt.Compiler.Project;
using Takt.Compiler.Symbols;
using Takt.Interop.Mosaic;
using Takt.Syntax;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Cli;

/// <summary>
/// Editor queries over the current buffers and the saved project's compiler catalog.
/// </summary>
public static class EditorMembers
{
    public sealed record Parameter(string Type, string Name);
    public sealed record Overlay(string FilePath, string Text);
    public sealed record DeclarationLocation(string FilePath, int Line, int Column, int EndLine, int EndColumn);

    public sealed record Member(string Name, string Kind, string Signature, string ReturnType, IReadOnlyList<Parameter> Parameters,
        string Documentation, string? Availability, string? TargetNote, DeclarationLocation? Declaration = null,
        bool Callable = false, bool Iec = false, bool ReadOnly = false);

    public sealed record Use(int Start, int End, string ReceiverType, Member Member);
    public sealed record SymbolUse(int Start, int End, Member Member);
    public sealed record EditorDiagnostic(string Code, string Message, string Severity, int Start, int End);
    public sealed record ProcessAttribute(string Name, int? Process, bool Available);
    public sealed record TaskDeclaration(string Name, int Process, string FilePath, int Line, int Column, int EndLine, int EndColumn);

    /// <param name="Analyzed">False when the text does not parse, so that nothing is known about it.</param>
    /// <param name="ReceiverType">Type before the dot at the requested offset, or null.</param>
    public sealed record Result(bool Analyzed, string? ReceiverType, IReadOnlyList<Member> Members, IReadOnlyList<Use> Uses)
    {
        public IReadOnlyList<ProcessAttribute> ProcessAttributes { get; init; } = [];
        public IReadOnlyList<TaskDeclaration> Tasks { get; init; } = [];
        public IReadOnlyList<SymbolUse> Symbols { get; init; } = [];
        public IReadOnlyList<EditorDiagnostic> Diagnostics { get; init; } = [];

        /// <summary>Attributes, device profiles and segments of the shared web / Home Assistant export (D-088).</summary>
        public EditorExports.Catalog? Export { get; init; }
    }

    private static readonly Result Unknown = new(false, null, [], []);

    private static readonly string[] Endings = [";", ")", ");", "))", "));", ") {}", ")) {}", "]", "];", "]);"];

    public static IReadOnlyList<Member> Catalog() => [.. BuiltinMembers.All.Select(m => Describe(m, null))];

    /// <summary>
    /// Without <paramref name="offset"/>: the uses of built-in members in the edited file. With it (the position just
    /// after a dot): also the members available on the receiver; the text there may be incomplete.
    /// </summary>
    public static Result Analyze(string? filePath, string text, TaktProject? project, int? offset,
        string? mode = null, IReadOnlyList<Overlay>? overlays = null)
    {
        var options = new CompilationOptions(project?.Target ?? TargetPlatform.F2)
        {
            IncludeEditorSymbols = true,
            Defines = project?.Defines ?? [],
            RealComparisons = project?.RealComparisons ?? RealComparisonMode.Ieee,
            Export = project?.Export ?? Takt.Compiler.Exports.ExportOptions.Default,
            Contracts = Takt.Compiler.Exports.EntityContracts.Load(project?.ResolveContracts() ?? []),
            StringLiteralEncoding = project?.StringLiteralEncoding,
            OccupiedIecProcesses = project is null ? new HashSet<int>() : ProjectLoader.OccupiedIecProcesses(project),
        };
        var attributes = ProgramProcesses.Attributes.Select(attribute => new ProcessAttribute(
            attribute.Key, attribute.Value, ProgramProcesses.IsAvailable(options.Target, attribute.Value ?? ProgramProcesses.FirstTask))).ToArray();
        var export = EditorExports.For(options.Export, options.Contracts);
        var unknown = Unknown with { ProcessAttributes = attributes, Export = export };
        var sources = new List<SourceText>();
        var catalog = Takt.Compiler.Iec.IecCatalog.Empty;
        var editedName = filePath ?? "<editor>";
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (project is not null && filePath is not null)
        {
            var (loaded, projectCatalog, _) = ProjectLoader.Load(project);
            catalog = projectCatalog;
            editedName = Path.GetRelativePath(project.Directory, filePath);
            var open = new Dictionary<string, string>(pathComparer);
            foreach (var overlay in overlays ?? [])
                if (overlay is { FilePath: { Length: > 0 }, Text: not null } && Path.IsPathFullyQualified(overlay.FilePath))
                    open[Path.GetFullPath(overlay.FilePath)] = overlay.Text;
            foreach (var source in loaded)
            {
                var absolute = Path.GetFullPath(source.FilePath, project.Directory);
                if (!pathComparer.Equals(absolute, Path.GetFullPath(filePath)))
                    sources.Add(open.TryGetValue(absolute, out var buffer) ? new SourceText(source.FilePath, buffer) : source);
            }
        }

        var defines = options.GetPreprocessorDefines();
        if (offset is { } at)
        {
            if (at < 0 || at > text.Length) return unknown;
            var probed = Probe(editedName, text, at, mode == "scope", defines);
            if (probed is null) return unknown;
            text = probed;
        }

        var current = new SourceText(editedName, text);
        sources.Add(current);
        var parsed = sources.Select(source => (Source: source, Exact: SyntaxParser.Parse(source, defines))).ToArray();
        var units = parsed.Select(item => item.Exact.Root ??
            Repair(item.Source, item.Exact, defines, item.Source == current ? offset : null).Root).ToArray();
        var currentDiagnostics = parsed[^1].Exact.Diagnostics;
        if (units[^1] is null) return unknown with { Diagnostics = Diagnostics(currentDiagnostics) };

        var compilation = Compilation.Create(units.OfType<Syntax.Ast.CompilationUnit>(), catalog, options);
        foreach (var source in sources) compilation.SourceTexts[source.FilePath] = source.Content;

        var members = new List<Member>();
        string? receiver = null;
        var tasks = compilation.ProcessMethods.Where(entry => entry.IsTask).Select(entry =>
        {
            var span = entry.Method.Location;
            var path = project is null ? span.FilePath : Path.GetFullPath(span.FilePath, project.Directory);
            return new TaskDeclaration(entry.Method.Name, entry.Process, path,
                span.StartLine, span.StartColumn, span.EndLine, span.EndColumn);
        }).ToArray();
        if (offset is not null && compilation.EditorProbeTasks is { } taskReceiver)
        {
            receiver = taskReceiver;
            if (taskReceiver == ProgramProcesses.TasksName)
                members.AddRange(tasks.Select(task => new Member(task.Name, "property", task.Name, "task", [],
                    $"Native task P{task.Process}", null, null)));
            else
                members.AddRange([
                    new("Enable", "method", "Enable()", "void", [], "Enable native scheduling.", null, null),
                    new("Disable", "method", "Disable()", "void", [], "Disable native scheduling.", null, null),
                    new("Enabled", "property", "Enabled", "bool", [], "Read the native activation bit.", null, null),
                ]);
        }
        else if (offset is not null && compilation.EditorProbeSignal)
        {
            // checked first: the generic probe of the receiver would see the plain bool value of the signal
            receiver = BuiltinMembers.SignalReceiver;
            members.AddRange(BuiltinMembers.Signal.Select(m => Describe(m, null)));
        }
        else if (offset is not null && compilation.EditorProbe is var (type, isStatic))
        {
            receiver = type.DisplayName;
            members.AddRange(BuiltinMembers.For(type, isStatic).Select(m => Describe(m, type.DisplayName)));
        }

        else if (offset is not null && compilation.EditorProbeJson)
        {
            receiver = BuiltinMembers.JsonReceiver;
            members.AddRange(BuiltinMembers.Json.Select(m => Describe(m, null)));
        }
        else if (offset is not null && compilation.EditorProbeCycle)
        {
            receiver = BuiltinMembers.CycleReceiver;
            members.AddRange(BuiltinMembers.Cycle.Select(m => Describe(m, null)));
        }

        var known = mode == "scope" ? compilation.EditorScopeSymbols : compilation.EditorProbeSymbols;
        members.AddRange(known.Select(SymbolMember));
        if (mode == "scope" && offset is not null && known.Count == 0)
            members.AddRange(compilation.GlobalNamespace.Members.Where(symbol => !symbol.Name.StartsWith('<')).Select(SymbolMember));

        // positions of a probed text differ from the editor text, so uses are reported for unchanged text only
        var uses = offset is not null ? [] : compilation.BuiltinMemberUses
            .Where(u => u.Span.FilePath == editedName)
            .DistinctBy(u => u.Span.StartOffset)
            .OrderBy(u => u.Span.StartOffset)
            .Select(u => new Use(u.Span.StartOffset, u.Span.EndOffset, u.ReceiverType, Describe(u.Member, u.ReceiverType)))
            .ToList();
        var symbols = offset is not null ? [] : compilation.EditorSymbolUses
            .Where(use => use.Span.FilePath == editedName)
            .DistinctBy(use => (use.Span.StartOffset, use.Span.EndOffset))
            .OrderBy(use => use.Span.StartOffset)
            .Select(use => new SymbolUse(use.Span.StartOffset, use.Span.EndOffset, SymbolMember(use.Symbol))).ToArray();
        var diagnostics = currentDiagnostics;
        // A partial project can answer symbol queries, but missing ASTs would create false semantic errors.
        if (offset is null && parsed.All(item => item.Exact.Success))
            diagnostics = [.. diagnostics, .. compilation.Diagnostics.Where(d => d.Span.FilePath == editedName)];

        return new Result(true, receiver, members.DistinctBy(member => (member.Name, member.Signature)).ToArray(), uses)
        {
            ProcessAttributes = attributes,
            Export = export,
            Tasks = tasks,
            Symbols = symbols,
            Diagnostics = offset is null ? Diagnostics(diagnostics) : [],
        };

        Member SymbolMember(Symbol symbol)
        {
            var details = EditorSymbolDetails.Describe(symbol);
            var span = symbol is NamespaceSymbol ns ? ns.EditorDeclarationLocation : symbol.Location;
            DeclarationLocation? declaration = null;
            if (span.StartLine > 0 && !string.IsNullOrEmpty(span.FilePath) && !span.FilePath.StartsWith('<'))
            {
                var path = project is null ? span.FilePath : Path.GetFullPath(span.FilePath, project.Directory);
                if (Path.IsPathFullyQualified(path))
                    declaration = new(path, span.StartLine, span.StartColumn, span.EndLine, span.EndColumn);
            }
            return new Member(symbol.Name, details.Kind, details.Signature, details.Type,
                details.Parameters.Select(p => new Parameter(p.Type, p.Name)).ToArray(), details.Documentation, null, null, declaration,
                Callable: details.Callable,
                Iec: symbol is IecFunctionSymbol or IecFbTypeSymbol or IecVariableSymbol or IecFbMemberSymbol or
                    IecContainerSymbol or StructFieldSymbol { Owner.IsIec: true },
                ReadOnly: symbol is ConstantSymbol or VariableSymbol { IsWritable: false });
        }

        EditorDiagnostic[] Diagnostics(IEnumerable<Diagnostic> items) => offset is not null ? [] : items.Select(d =>
            new EditorDiagnostic(d.Code, d.Message, d.Severity.ToString().ToLowerInvariant(),
                Math.Clamp(d.Span.StartOffset, 0, text.Length), Math.Clamp(d.Span.EndOffset, 0, text.Length))).ToArray();
    }

    /// <summary>Replaces the member name at <paramref name="offset"/> by the probe and completes the statement.</summary>
    private static string? Probe(string filePath, string text, int offset, bool scope, IReadOnlyCollection<string> defines)
    {
        var end = offset + Regex.Match(text[offset..], @"^[A-Za-z0-9_]*").Length;
        var head = text[..offset] + Compilation.EditorProbeName;
        var newline = text.IndexOf('\n', end);
        var nextLine = newline < 0 ? "" : text[newline..];
        var candidates = new[] { head + text[end..], head + ";" + text[end..] }
            .Concat(Endings.Select(ending => head + ending + nextLine));
        if (scope)
        {
            candidates = candidates.Concat([
                head + " __taktEditorVariable;" + text[end..],
                text[..offset] + "typedef " + Compilation.EditorProbeName + " __taktEditorType;" + text[end..],
            ]);
        }

        foreach (var candidate in candidates)
        {
            if (Valid(candidate)) return candidate;
            var closed = CloseIncompleteTail(candidate);
            if (closed != candidate && Valid(closed)) return closed;
        }

        // Try the probe at the cursor with a one-line syntax error elsewhere in the buffer.
        foreach (var candidate in candidates.Take(2))
        {
            var source = new SourceText(filePath, candidate);
            var result = SyntaxParser.Parse(source, defines);
            var repaired = Repair(source, result, defines, offset);
            if (repaired.Root is not null) return repaired.Text;
        }
        return null;

        bool Valid(string candidate) => SyntaxParser.Parse(new SourceText(filePath, candidate), defines).Success;
    }

    private static string CloseIncompleteTail(string text)
    {
        var tokens = Regex.Replace(text, "\"\"\"[\\s\\S]*?\"\"\"|\"(?:\\\\.|[^\"\\\\\\r\\n])*\"|//[^\\r\\n]*|/\\*[\\s\\S]*?\\*/", "");
        var open = new Stack<char>();
        foreach (var c in tokens)
        {
            if (c is '(' or '[' or '{') open.Push(c);
            else if (c is ')' or ']' or '}')
            {
                if (!open.TryPop(out var previous) || (previous, c) is not (('(', ')') or ('[', ']') or ('{', '}')))
                    return text;
            }
        }
        if (open.Count == 0 || open.Count > 16) return text;
        var tail = new System.Text.StringBuilder("\n");
        var last = tokens.TrimEnd().LastOrDefault();
        foreach (var delimiter in open)
        {
            if (delimiter == '{' && last is not (';' or '}' or '{')) tail.Append(';');
            last = delimiter switch { '(' => ')', '[' => ']', _ => '}' };
            tail.Append(last);
        }
        return text + tail;
    }

    /// <summary>Recover isolated invalid lines without shifting the original symbol offsets.</summary>
    private static (Syntax.Ast.CompilationUnit? Root, string Text) Repair(SourceText source, ParseResult result,
        IReadOnlyCollection<string> defines, int? protectedOffset)
    {
        var text = source.Content;
        for (var attempt = 0; attempt < 4 && result.Root is null; attempt++)
        {
            var position = result.Diagnostics.FirstOrDefault(d => d.IsError)?.Span.StartOffset ?? text.Length;
            if (position < 0 || position >= text.Length) break;
            var start = position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1;
            var end = text.IndexOf('\n', position);
            if (end < 0) end = text.Length;
            var line = text[start..end];
            if (protectedOffset >= start && protectedOffset < end || line.Contains('{') || line.Contains('}') ||
                line.Contains("/*", StringComparison.Ordinal) || line.Contains("*/", StringComparison.Ordinal) ||
                line.Contains("\"\"\"", StringComparison.Ordinal) || line.TrimStart().StartsWith('#') ||
                string.IsNullOrWhiteSpace(line)) break;
            text = text[..start] + new string(line.Select(c => c == '\r' ? c : ' ').ToArray()) + text[end..];
            result = SyntaxParser.Parse(new SourceText(source.FilePath, text), defines);
        }
        return (result.Root, text);
    }

    private static Member Describe(BuiltinMember member, string? receiverType)
    {
        string Type(string name) => name == "T" ? receiverType ?? member.ReceiverName : name;
        return new Member(member.Name, member.Kind.ToString().ToLowerInvariant(), member.Signature(receiverType), Type(member.ResultType),
            [.. member.Parameters.Select(p => new Parameter(Type(p.Type), p.Name))], member.Documentation, member.Availability,
            member.TargetNote);
    }
}
