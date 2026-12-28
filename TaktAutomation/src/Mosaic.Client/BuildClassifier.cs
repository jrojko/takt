using System.Text.Json;

namespace Mosaic.Client;

/// <summary>Per-Mosaic qualification table. Values change only after a measurement.</summary>
public sealed record MosaicProfile(bool GuiBoundaryQualified, bool SimulatorDeploy)
{
    /// <summary>Conservative default (unknown or only accepted Mosaic.exe).</summary>
    public static readonly MosaicProfile V1 = new(GuiBoundaryQualified: false, SimulatorDeploy: false);

    private static readonly Dictionary<string, MosaicProfile> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        // Mosaic 2026.1(3): the simulator operations are qualified by X-4, the GUI build boundary by X-2 together with the
        // Bridge changes of M5 and the rules 8a, 10a and 10b (6.2)
        ["51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966"] = V1 with { GuiBoundaryQualified = true, SimulatorDeploy = true },
    };

    /// <summary>Profile for a Mosaic.exe hash; unknown (accepted) hashes get the most conservative V1 profile.</summary>
    public static MosaicProfile For(string? mosaicSha256) => mosaicSha256 is not null && Table.TryGetValue(mosaicSha256, out var p) ? p : V1;
}

/// <summary>Classification result. Outcome running is non-terminal.</summary>
public sealed record Classification(string Outcome, string? Reason, string? CompilerOutcome, int Rule)
{
    public bool IsTerminal => Outcome != Outcomes.Running;
}

public static class Outcomes
{
    public const string Running = "running", Unknown = "unknown", Cancelled = "cancelled", Rejected = "rejected",
        IntegrationFailed = "integrationFailed", CompileFailed = "compileFailed", Succeeded = "succeeded";

    /// <summary>compilerOutcome of a build the gate did not let compile.</summary>
    public const string NotRun = "notRun";
}

/// <summary>
/// The only classification implementation: a pure function (BuildFacts, MosaicProfile) → outcome. Rules are
/// evaluated in order, the first match wins.
/// </summary>
public static class BuildClassifier
{
    private static readonly HashSet<string> RejectReasons = ["toolFailed", "rootNotAllowed", "untrusted", "nestedBuild", "projectConflict", "postBuildRunning", "hostVeto"];

    public const uint S_OK = 0, S_FALSE = 1;

    public static Classification Classify(BuildFacts f, MosaicProfile profile, bool mosaicRunning = true)
    {
        // 1, 2
        if (f.Phase != "done")
            return mosaicRunning ? new(Outcomes.Running, null, null, 1) : new(Outcomes.Unknown, "mosaicExited", Outcomes.Unknown, 2);
        var c = ClassifyCompiler(f, profile);
        if (c.CompilerOutcome != Outcomes.Succeeded) return c;
        // 12
        if (f.PostBuild.Ran && PostBuildFailed(f.PostBuild))
            return new(Outcomes.IntegrationFailed, "postBuildFailed", Outcomes.Succeeded, 12);
        // 13
        return new(Outcomes.Succeeded, null, Outcomes.Succeeded, 13);
    }

    /// <summary>
    /// Rules 3–11 without the phase and post-build rules: the compiler outcome. Used by the host in phase afterBuild, where
    /// the facts are still in phase postBuild.
    /// </summary>
    public static Classification ClassifyCompiler(BuildFacts f, MosaicProfile profile)
    {
        var g = f.Gate;
        if (g.Decision == "deny")
        {
            if (g.Reason == "cancelled") return new(Outcomes.Cancelled, "cancelled", Outcomes.NotRun, 3);
            if (RejectReasons.Contains(g.Reason)) return new(Outcomes.Rejected, g.Reason, Outcomes.NotRun, 4);
            return new(Outcomes.IntegrationFailed, g.Reason, Outcomes.NotRun, 5);
        }
        bool api = f.Origin == "api";
        if (api)
        {
            if (f.Compile is null) return new(Outcomes.Unknown, "compileHresult", Outcomes.Unknown, 7);
            var hr = f.Compile.HresultValue;
            // 6: a compile error returns S_FALSE and errors >= 1 (X-1); messages of an allowing gate are not counted (X-1c)
            if (hr == S_FALSE || f.Compile.Errors > 0) return new(Outcomes.CompileFailed, "compileErrors", Outcomes.CompileFailed, 6);
            // 7
            if (hr != S_OK) return new(Outcomes.Unknown, "compileHresult", Outcomes.Unknown, 7);
        }
        else if (!profile.GuiBoundaryQualified)
        {
            // 8
            return new(Outcomes.Unknown, "guiBoundaryUnqualified", Outcomes.Unknown, 8);
        }
        // 8a: FALSE after every failed GUI compilation, also after an error behind the link and after "Storno" (X-2)
        else if (f.ProgramCompiledOk == false) return new(Outcomes.CompileFailed, "compileErrors", Outcomes.CompileFailed, 8);
        // 9
        if (!f.Callbacks.Link) return new(Outcomes.Unknown, "noLinkSignal", Outcomes.Unknown, 9);
        // 10
        if (!f.Callbacks.End || !IsArtifactFresh(f)) return new(Outcomes.Unknown, "artifactNotFresh", Outcomes.Unknown, 10);
        // 10a: here only null is left (false is rule 8a); no signal is no success
        if (!api && f.ProgramCompiledOk != true) return new(Outcomes.Unknown, "noCompiledSignal", Outcomes.Unknown, 10);
        // 10b (Z-59): without a newly written .pch Mosaic may have crashed after the .prg
        if (!api && !IsPchWritten(f)) return new(Outcomes.Unknown, "artifactNotFresh", Outcomes.Unknown, 10);
        // 11
        return new(Outcomes.Succeeded, null, Outcomes.Succeeded, 11);
    }

    /// <summary>Fresh ⇔ after.exists ∧ after.writerFree ∧ (¬before.exists ∨ after.mtime ≠ before.mtime) ∧ epochAtStart = epochAtEnd.</summary>
    public static bool IsArtifactFresh(BuildFacts f)
    {
        var a = f.Artifact.After;
        var b = f.Artifact.Before;
        if (a is null || !a.Exists || a.WriterFree != true) return false;
        if (b is not null && b.Exists && a.MtimeValue == b.MtimeValue) return false;
        return f.Project.EpochAtStart == f.Project.EpochAtEnd;
    }

    /// <summary>Newly written .pch ⇔ after.exists ∧ (¬before.exists ∨ after.mtime ≠ before.mtime); a missing fact is "not written".</summary>
    public static bool IsPchWritten(BuildFacts f) =>
        f.Pch is { After: { Exists: true } after, Before: { } before } && (!before.Exists || after.MtimeValue != before.MtimeValue);

    /// <summary>Post-build failed: host error, non-zero exit, missing result, or result.phaseOutcome = failed.</summary>
    public static bool PostBuildFailed(FactsPostBuild p)
    {
        if (!p.Ran) return false;
        if (!string.IsNullOrEmpty(p.Error) || p.HostExitCode is not 0 || p.Result is null || p.Result.Value.ValueKind != JsonValueKind.Object) return true;
        return p.Result.Value.TryGetProperty("phaseOutcome", out var o) && o.ValueKind == JsonValueKind.String && o.GetString() == "failed";
    }
}
