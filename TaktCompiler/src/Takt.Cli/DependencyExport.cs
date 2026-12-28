using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Takt.Compiler;
using Takt.Compiler.Analysis;
using Takt.Syntax.Text;

namespace Takt.Cli;

internal static class DependencyExport
{
    private sealed record Position(int Line, int Character);
    private sealed record Location(string File, Position Start, Position End);
    private sealed record Snapshot(string File, string Sha256);
    private sealed record SequenceStep(string Kind, string Label, Location? Source, string? SiteId,
        IReadOnlyList<string>? EdgeIds, SequenceStep[]? Steps, string? Condition);

    public static void Write(string filename, IReadOnlyList<string> projectFiles, IEnumerable<string> configurationFiles,
        Compilation? compilation, DependencyGraph? graph, string sourceRoot)
    {
        // Embedded runtime units have no disk file for the editor to hash or navigate to.
        var files = compilation?.SourceTexts.Where(pair => !compilation.IsBuiltInSource(pair.Key))
            .Select(pair => new Snapshot(Resolve(pair.Key), Hash(pair.Value))).ToArray() ?? [];
        var configuration = configurationFiles.Distinct(StringComparer.Ordinal).ToArray();
        filename = Path.GetFullPath(filename);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (projectFiles.Concat(configuration).Concat(files.Select(file => file.File)).Contains(filename, pathComparer))
            throw new ArgumentException("The dependency graph output must be separate from the analyzed input files.");
        var payload = new
        {
            projectId = projectFiles.FirstOrDefault(),
            projectFiles,
            configurationFiles = configuration,
            files,
            analysis = new
            {
                status = graph is null ? "unavailable" : graph.IsComplete && graph.GeneratedEntriesAvailable ? "complete" : "incomplete",
                hasSynchronousCycles = graph is null ? (bool?)null : graph.Cycles.Count > 0,
                generatedEntriesAvailable = graph?.GeneratedEntriesAvailable ?? false,
                depthUnit = "targetCallFrames",
                target = compilation?.Options.Target.ToString(),
                limitBasis = compilation?.Options.Target == TargetPlatform.K ? "verifiedSafeDepth" : "measuredDepth",
            },
            nodes = graph?.Nodes.Select(node => new
            {
                node.Id, node.Kind, node.Name, source = Range(node.Source), node.CallFrames,
                node.InstanceId, node.InstancePath, node.Type, node.TypeKind, node.DeclarationId, node.Opaque, node.Template,
                depth = graph.KnownDepths.TryGetValue(node.Id, out var depth) ? (int?)depth : null,
                depthComplete = graph.KnownDepths.ContainsKey(node.Id) && !graph.UnboundedDepths.Contains(node.Id),
            }).ToArray() ?? [],
            edges = graph?.Edges.Select(edge => new
            {
                edge.Id, edge.From, edge.To, edge.Kind, edge.Synchronous, source = Range(edge.Source),
                edge.Conditional, edge.Possible, edge.SiteId, edge.Order,
            }).ToArray() ?? [],
            entryPoints = graph?.EntryPoints ?? [],
            cycles = graph?.Cycles ?? [],
            depthResults = graph?.DepthResults ?? [],
            sequenceBodies = compilation is not null && graph is not null
                ? DependencySequence.Build(compilation, graph).Select(body => new { body.OwnerId, steps = body.Steps.Select(Sequence).ToArray() }).ToArray()
                : [],
            diagnostics = graph?.Diagnostics.Select(item => new
            {
                item.Diagnostic.Code, item.Diagnostic.Message, severity = item.Diagnostic.Severity.ToString().ToLowerInvariant(),
                source = Range(item.Diagnostic.Span), item.Classification, item.EdgeIds, item.CycleId,
            }).ToArray() ?? [],
        };
        // Structural sequence bodies nest groups and arrays for every source branch.
        const int maxDepth = 1024;
        var json = new JsonSerializerOptions(JsonSerializerOptions.Web) { MaxDepth = maxDepth };
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, json)));
        var document = JsonSerializer.SerializeToElement(payload, json);
        Directory.CreateDirectory(Path.GetDirectoryName(filename)!);
        var temporary = filename + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temporary))
            using (var writer = new Utf8JsonWriter(output, new JsonWriterOptions { MaxDepth = maxDepth }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                writer.WriteString("revision", revision);
                foreach (var property in document.EnumerateObject()) property.WriteTo(writer);
                writer.WriteEndObject();
            }
            File.Move(temporary, filename, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

        string Resolve(string file) => Path.GetFullPath(file, sourceRoot);
        Location? Range(SourceSpan span) => string.IsNullOrEmpty(span.FilePath) || span.StartLine < 1
            || compilation?.IsBuiltInSource(span.FilePath) == true ? null :
            new(Resolve(span.FilePath), new(span.StartLine - 1, span.StartColumn - 1), new(span.EndLine - 1, span.EndColumn - 1));
        SequenceStep Sequence(DependencySequenceStep step) =>
            new(step.Kind, step.Label, Range(step.Source), step.SiteId, step.EdgeIds, step.Steps?.Select(Sequence).ToArray(), step.Condition);
    }

    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
