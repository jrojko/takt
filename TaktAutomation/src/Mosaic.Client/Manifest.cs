using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mosaic.Client;

/// <summary>Result of a manifest write. ArtifactState: ok | existing | superseded | missing.</summary>
public sealed record ManifestResult(string? ManifestFile, string ArtifactState, string? Sha256 = null, long? Size = null, string? Path = null);

/// <summary>
/// Build manifest. Written only for compilerOutcome succeeded, through a temporary file and a rename; an
/// existing manifest of the same buildId is never overwritten. The newest 200 manifests are kept.
/// </summary>
public static class ManifestWriter
{
    public const int Retain = 200;

    public static string DefaultBuildsDir =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaktAutomation", "builds");

    public static string PathFor(string buildsDir, string buildId) => System.IO.Path.Combine(buildsDir, buildId + ".json");

    /// <summary>Reads an existing manifest (null when there is none or it is unreadable).</summary>
    public static JsonObject? TryRead(string buildsDir, string buildId)
    {
        var p = PathFor(buildsDir, buildId);
        try { return File.Exists(p) ? JsonNode.Parse(File.ReadAllBytes(p)) as JsonObject : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static ManifestResult Write(string buildsDir, BuildFacts f, string instanceId, string mosaicSha256, string mosaicVersion)
    {
        if (f.BuildId.Length == 0 || f.BuildId.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(Tr("invalid buildId"), nameof(f));
        var target = PathFor(buildsDir, f.BuildId);
        if (TryRead(buildsDir, f.BuildId) is { } existing) return FromExisting(target, existing);

        var after = f.Artifact.After;
        if (after is null || !after.Exists) return new(null, "missing");
        string sha;
        long size;
        try
        {
            // 1. open read-only sharing, 2. size + mtime = artifact.after, 3. SHA-256, 4. size + mtime again
            using var fs = new FileStream(f.Artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Matches(fs, f.Artifact.Path, after)) return new(null, "superseded");
            sha = Convert.ToHexStringLower(SHA256.HashData(fs));
            if (!Matches(fs, f.Artifact.Path, after)) return new(null, "superseded");
            size = fs.Length;
        }
        catch (FileNotFoundException) { return new(null, "missing"); }
        catch (IOException) { return new(null, "superseded"); }   // a writer has the file open

        var doc = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["buildId"] = f.BuildId,
            ["instanceId"] = instanceId,
            ["origin"] = f.Origin,
            ["mode"] = f.Mode,   // standard (Přeložit / Compile) or full (Přeložit vše); null for a GUI build
            ["createdAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["compilerOutcome"] = Outcomes.Succeeded,
            ["mosaic"] = new JsonObject { ["version"] = mosaicVersion, ["sha256"] = mosaicSha256 },
            ["project"] = new JsonObject
            {
                ["groupPath"] = f.Project.GroupPath,
                ["projectName"] = f.Project.ProjectName,
                ["projectDir"] = f.Project.ProjectDir,
                ["projectEpoch"] = f.Project.EpochAtEnd,
            },
            ["artifacts"] = new JsonArray(new JsonObject
            {
                ["role"] = "program",
                ["path"] = f.Artifact.Path,
                ["size"] = size,
                ["sha256"] = sha,
                ["mtime"] = FileTimeIso(after.MtimeValue),
            }),
        };
        // size of the program code reported by the compile window (Bridge 0.6.6); omitted when Mosaic did not show it
        if (f.CodeBytes is { } code) ((JsonObject)((JsonArray)doc["artifacts"]!)[0]!)["codeBytes"] = code;
        // M4: the symbol file of the same build (simulator.read, 12.3.3); omitted when there is none
        if (Symbols(SymbolsPath(f.Project.ProjectDir, f.Project.ProjectName), after.MtimeValue) is { } symbols)
            ((JsonArray)doc["artifacts"]!).Add(symbols);
        Directory.CreateDirectory(buildsDir);
        var tmp = target + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, doc.ToJsonString(MosaicJson.Indented), new UTF8Encoding(false));
        try { File.Move(tmp, target, overwrite: false); }
        catch (IOException)
        {
            // written concurrently by another .NET process (host or client): keep the existing one
            try { File.Delete(tmp); } catch (IOException) { }
            if (TryRead(buildsDir, f.BuildId) is { } other) return FromExisting(target, other);
            throw;
        }
        Prune(buildsDir);
        return new(target, "ok", sha, size, f.Artifact.Path);
    }

    public static string SymbolsPath(string projectDir, string projectName) =>
        System.IO.Path.Combine(projectDir, "Sysgen", projectName + ".map");

    /// <summary>
    /// The "symbols" artifact, hashed like the program. Mosaic writes the .map just before the .prg of the same build, so
    /// a .map newer than the program belongs to a later build and is left out (reading by name is then refused).
    /// </summary>
    private static JsonObject? Symbols(string path, ulong programMtime)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = fs.Length;
            var written = File.GetLastWriteTimeUtc(path);
            if ((ulong)written.ToFileTimeUtc() > programMtime) return null;
            var sha = Convert.ToHexStringLower(SHA256.HashData(fs));
            if (fs.Length != length || File.GetLastWriteTimeUtc(path) != written) return null;
            return new JsonObject
            {
                ["role"] = "symbols", ["path"] = path, ["size"] = length, ["sha256"] = sha,
                ["mtime"] = FileTimeIso((ulong)written.ToFileTimeUtc()),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The artifact of a role in a manifest (null when missing).</summary>
    public static JsonObject? Artifact(JsonObject manifest, string role) =>
        (manifest["artifacts"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => a["role"]?.GetValue<string>() == role);

    private static ManifestResult FromExisting(string path, JsonObject m)
    {
        var a = (m["artifacts"] as JsonArray)?.FirstOrDefault() as JsonObject;
        return new(path, "existing", a?["sha256"]?.GetValue<string>(), a?["size"]?.GetValue<long>(), a?["path"]?.GetValue<string>());
    }

    private static bool Matches(FileStream fs, string path, FileStateFacts after) =>
        fs.Length == after.Size && (ulong)File.GetLastWriteTimeUtc(path).ToFileTimeUtc() == after.MtimeValue;

    public static string FileTimeIso(ulong filetime) =>
        DateTime.FromFileTimeUtc((long)filetime).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    public static void Prune(string buildsDir, int retain = Retain)
    {
        try
        {
            foreach (var f in new DirectoryInfo(buildsDir).GetFiles("*.json").OrderByDescending(x => x.LastWriteTimeUtc).Skip(retain))
                f.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
