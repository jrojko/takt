using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mosaic.Client;

/// <summary>
/// Build result as returned by the CLI and later by MCP: classification, diagnostics, artifact and manifest.
/// </summary>
public static class BuildReport
{
    /// <summary>
    /// Classifies the facts and, for compilerOutcome succeeded, writes the manifest when it does not exist yet (ch. 9:
    /// "Mosaic.Client při klasifikaci"). <paramref name="writeManifest"/> = false only reads an existing manifest.
    /// </summary>
    public static (JsonObject Report, Classification Classification) Create(BuildFacts f, InstanceInfo? instance, bool mosaicRunning,
                                                                          string? buildsDir = null, bool writeManifest = true, int maxItems = int.MaxValue)
    {
        buildsDir ??= ManifestWriter.DefaultBuildsDir;
        var profile = MosaicProfile.For(instance?.MosaicSha256);
        var c = BuildClassifier.Classify(f, profile, mosaicRunning);
        ManifestResult? m = null;
        if (c.CompilerOutcome == Outcomes.Succeeded)
        {
            // Write returns an existing manifest unchanged ("existing") and never overwrites it
            if (writeManifest && instance is not null)
                m = ManifestWriter.Write(buildsDir, f, instance.InstanceId, instance.MosaicSha256, instance.MosaicVersion);
            else if (ManifestWriter.TryRead(buildsDir, f.BuildId) is not null)
                m = ManifestWriter.Write(buildsDir, f, "", "", "");
        }
        var diags = DiagnosticsParser.FromFacts(f);
        var items = new JsonArray(diags.Take(maxItems).Select(d => MosaicJson.ToNode(d)).ToArray());
        var hooks = new JsonArray();
        AddHooks(hooks, f.Gate.Result, "beforeCompile");
        AddHooks(hooks, f.PostBuild.Result, "afterSuccessfulBuild");
        long? durationMs = null;
        if (DateTime.TryParse(f.StartedAt, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var s) &&
            DateTime.TryParse(f.EndedAt, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var e))
            durationMs = (long)(e - s).TotalMilliseconds;
        var report = new JsonObject
        {
            ["buildId"] = f.BuildId,
            ["operationId"] = f.OperationId,
            ["origin"] = f.Origin,
            ["mode"] = f.Mode,
            ["outcome"] = c.Outcome,
            ["reason"] = c.Reason,
            ["compilerOutcome"] = c.CompilerOutcome,
            ["project"] = new JsonObject
            {
                ["groupPath"] = f.Project.GroupPath,
                ["projectName"] = f.Project.ProjectName,
                ["projectDir"] = f.Project.ProjectDir,
            },
            ["diagnostics"] = new JsonObject
            {
                ["errors"] = diags.Count(d => d.Severity == "error"),
                ["warnings"] = diags.Count(d => d.Severity == "warning"),
                ["items"] = items,
            },
            ["artifact"] = m?.Sha256 is not null ? new JsonObject { ["path"] = m.Path ?? f.Artifact.Path, ["size"] = m.Size, ["sha256"] = m.Sha256 } : null,
            ["codeBytes"] = f.CodeBytes,
            ["manifestFile"] = m?.ManifestFile,
            ["hooks"] = hooks,
            ["durationMs"] = durationMs,
        };
        if (m is not null && m.ArtifactState is "superseded" or "missing") report["artifactState"] = m.ArtifactState;
        return (report, c);
    }

    private static void AddHooks(JsonArray hooks, JsonElement? result, string phase)
    {
        if (result is not { ValueKind: JsonValueKind.Object } r || !r.TryGetProperty("hooks", out var hs) || hs.ValueKind != JsonValueKind.Array) return;
        foreach (var h in hs.EnumerateArray())
        {
            if (JsonNode.Parse(h.GetRawText()) is not JsonObject o) continue;
            o["phase"] = phase;
            hooks.Add(o);
        }
    }
}
