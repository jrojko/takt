using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Takt.Compiler.Project;
using Takt.Interop.Mosaic;
using File = System.IO.File;

namespace Takt.Tests.CodeGen;

/// <summary>D-111: the web packed by <c>takt mosaic-verify</c>.</summary>
public sealed class WebPackageTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("takt-web-").FullName;

    public WebPackageTests()
    {
        Put("P.taktproj", """{ "name": "P", "web": "web", "export": { "webDirectory": "SendRoot/WWW" } }""");
        Put("web/site.json", """
            {
              "schemaVersion": 1, "title": "Dům \"A\"", "defaultPage": "b", "displays": [ 1 ],
              "pages": [ "pages/b.json", "pages/a.json" ], "navigation": [ { "page": "a" } ],
              "libraries": [ "widgets/dum", "shared:spolecne" ], "assets": { "plan": "assets/plan.jpeg", "2": "assets/x.png" }, "end": 1.5
            }
            """);
        Put("web/pages/a.json", """{ "id": "a", "body": [ { "type": "widget", "widget": "dum.outer" }, { "type": "widget", "widget": "other.none" } ] }""");
        Put("web/pages/b.json", """{ "id": "b", "cases": { "10": "x", "text": "y", "2": "z", "01": "w" } }""");
        Put("web/widgets/dum/outer.json", """{ "body": { "type": "detail", "variants": { "switch": "spolecne.inner" } } }""");
        Put("web/widgets/dum/unused.json", """{ }""");
        Put("web/shared/spolecne/inner.json", """{ "body": { "text": "a\tb\u007f" } }""");
        Put("web/assets/plan.jpeg", "obrázek");
        Put("web/assets/x.png", "x");
    }

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void Packs_used_pages_widgets_and_images_in_the_form_of_the_web_designer()
    {
        var files = WebPackage.Create(Project())!.Files.ToDictionary(f => f.Name, f => f.Content);
        Assert.Equal(["A0000001.PNG", "A0000002.JPG", "TKLIVE.GZ", "TKLIVE.HTM", "TKLIVE.JS", "TKSTYLE.CSS"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("obrázek", Encoding.UTF8.GetString(files["A0000002.JPG"]));
        const string Json = """
            {"site":{"schemaVersion":1,"title":"D\u016fm \"A\"","defaultPage":"b","pages":["pages/b.json","pages/a.json"],"navigation":[{"page":"a"}],
            "libraries":["widgets/dum","shared:spolecne"],"assets":{"2":"A0000001.PNG","plan":"A0000002.JPG"},"end":1.5},
            "pages":[["a",{"id":"a","body":[{"type":"widget","widget":"dum.outer"},{"type":"widget","widget":"other.none"}]}],
            ["b",{"id":"b","cases":{"2":"z","10":"x","text":"y","01":"w"}}]],
            "widgets":[["dum.outer",{"body":{"type":"detail","variants":{"switch":"spolecne.inner"}}}],["spolecne.inner",{"body":{"text":"a\tb\u007f"}}]]}
            """;
        var script = Encoding.UTF8.GetString(files["TKLIVE.JS"]);
        Assert.StartsWith("globalThis.TaktWebProject = " + Json.ReplaceLineEndings("") + ";\n(() => {", script);

        using var unpacked = new MemoryStream();
        using (var gzip = new GZipStream(new MemoryStream(files["TKLIVE.GZ"]), CompressionMode.Decompress)) gzip.CopyTo(unpacked);
        Assert.Equal(files["TKLIVE.JS"], unpacked.ToArray());
        var page = Encoding.UTF8.GetString(files["TKLIVE.HTM"]);
        Assert.Contains($"var v = \"{Version(files["TKLIVE.JS"])}\"", page);
        Assert.Contains($"TKSTYLE.CSS?v={Version(files["TKSTYLE.CSS"])}\"", page);
    }

    [Fact]
    public void A_new_package_replaces_the_old_one_but_not_the_start_page_of_another_web()
    {
        var target = Path.Combine(dir, "SendRoot", "WWW");
        WebPackage.Create(Project())!.Write(target);
        var index = Path.Combine(target, "INDEX.HTM");
        Assert.Contains("url=TKLIVE.HTM", File.ReadAllText(index));
        Put("web/pages/b.json", """{ "id": "b", "title": "zmena" }""");
        Assert.Contains(index, WebPackage.Create(Project())!.Write(target));
        Assert.Contains("\"zmena\"", File.ReadAllText(Path.Combine(target, "TKLIVE.JS")));
        File.WriteAllText(index, "WebMaker");
        Assert.DoesNotContain(index, WebPackage.Create(Project())!.Write(target));
        Assert.Equal("WebMaker", File.ReadAllText(index));
    }

    [Theory]
    [InlineData("web/pages/a.json", """{ "id": "b" }""", "duplicate page 'b'")]
    [InlineData("web/pages/b.json", """{ "id": "c" }""", "defaultPage")]
    [InlineData("web/pages/b.json", "{ \"id\": ", "pages/b.json")]
    [InlineData("web/pages/a.json", """{ "id": "a", "type": "widget", "widget": "dum.missing" }""", "widgets/dum/missing.json")]
    [InlineData("web/widgets/dum/outer.json", """{ "body": { "type": "widget", "widget": "spolecne.missing" } }""", "webShared")]
    [InlineData("web/site.json", """{ "schemaVersion": 2 }""", "schemaVersion")]
    [InlineData("web/site.json", """{ "schemaVersion": 1, "pages": [ "../P.json" ] }""", "invalid path")]
    [InlineData("web/site.json", """{ "schemaVersion": 1 }""", "\"pages\"")]
    public void A_broken_web_names_the_file(string file, string content, string message)
    {
        Put(file, content);
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => WebPackage.Create(Project())).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "cs", "Načítám webový projekt…")]
    [InlineData("\"language\": \"cs\",", "cs", "Načítám webový projekt…")]
    [InlineData("\"language\": \"en\",", "en", "Loading the web project…")]
    public void The_page_follows_the_language_of_the_web(string key, string language, string loading)
    {
        Put("web/site.json", File.ReadAllText(Path.Combine(dir, "web", "site.json")).Replace("\"schemaVersion\": 1,", $"\"schemaVersion\": 1, {key}"));
        var files = WebPackage.Create(Project())!.Files.ToDictionary(f => f.Name, f => Encoding.UTF8.GetString(f.Content));
        Assert.Contains($"<html lang=\"{language}\">", files["TKLIVE.HTM"]);
        Assert.Contains(loading, files["TKLIVE.HTM"]);
        Assert.Equal(key != "", files["TKLIVE.JS"].Contains($"\"language\":\"{language}\"", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_without_web_or_target_folder_packs_nothing()
    {
        Put("P.taktproj", """{ "name": "P", "web": "web" }""");
        Assert.Null(WebPackage.Create(Project()));
        Put("P.taktproj", """{ "name": "P", "export": { "webDirectory": "W" } }""");
        Assert.Null(WebPackage.Create(Project()));
        Put("P.taktproj", """{ "name": "P", "web": "planned", "export": { "webDirectory": "W" } }""");
        Assert.Null(WebPackage.Create(Project()));
        Directory.Move(Path.Combine(dir, "web", "shared"), Path.Combine(dir, "knihovny"));
        Put("P.taktproj", """{ "name": "P", "web": "web", "webShared": "knihovny", "export": { "webDirectory": "W" } }""");
        Assert.NotNull(WebPackage.Create(Project()));
    }

    [Fact]
    public void Command_line_options_keep_the_folders_of_the_project()
    {
        Put("P.taktproj", """{ "name": "P", "web": "web", "webShared": "s", "export": { "webDirectory": "W", "haDirectory": "H", "webBindings": "full" } }""");
        var project = Project().WithCommandLine(null, [], [], ["X"]);
        Assert.Equal(["X"], project.Defines);
        Assert.Equal(("web", "s", "W", "H"), (project.Web, project.WebShared, project.ExportWebDirectory, project.ExportHaDirectory));
    }

    private TaktProject Project() => TaktProject.Load(Path.Combine(dir, "P.taktproj"));

    private static string Version(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content))[..12];

    private void Put(string path, string content)
    {
        var file = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
