using System.IO;
using Glasstake.Direct.Registry;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// glasstake.json: parsing, paths relative to the file, and validation with clear errors. No desktop needed.
/// </summary>
public class RegistryTests
{
    private static readonly string File = Path.Combine(Path.GetTempPath(), "repo", "docs", VideoRegistry.FileName);

    private static VideoRegistry Parse(string json) => VideoRegistry.Parse(json, File);

    private static IReadOnlyList<string> Errors(string json) => Assert.Throws<RegistryException>(() => Parse(json)).Errors;

    [Fact]
    public void A_registry_is_read_with_defaults_and_paths_relative_to_the_file()
    {
        var registry = Parse("""
            {
              // Comments and trailing commas are fine.
              "version": 1,
              "app": { "path": "../build/App.exe", "arguments": "--demo" },
              "videos": [
                { "id": "export-pdf", "shotList": "videos/export-pdf", },
                {
                  "id": "invoice",
                  "title": "Write an invoice",
                  "shotList": "videos/invoice",
                  "baseline": "baselines/invoice",
                  "appVersion": "2.4.1",
                  "publishedAt": "2026-12-01T10:00:00Z",
                  "publish": { "target": "docs-repo", "path": "docs/invoice.mp4", "branch": "docs" },
                  "approval": "auto-below-threshold",
                  "visualThreshold": 2.5,
                  "masks": [ { "x": 10, "y": 0, "width": 80, "height": 20 }, { "step": "save", "x": 0, "y": 0, "width": 5, "height": 5 } ],
                  "blockRelease": true
                }
              ]
            }
            """);

        var folder = Path.GetDirectoryName(File)!;
        var plain = registry.Videos[0];
        var full = registry.Videos[1];

        Assert.Equal(Path.GetFullPath(File), registry.File);
        Assert.Equal((ApprovalMode.Always, false, null, null), (plain.Approval, plain.BlockRelease, plain.VisualThreshold, plain.Masks));
        Assert.Equal("export-pdf", plain.DisplayName);
        Assert.Equal(Path.Combine(folder, "videos", "export-pdf"), registry.ShotListFolder(plain));
        Assert.Equal(Path.Combine(folder, "videos", "export-pdf", "baseline"), registry.BaselineFolder(plain));
        Assert.Equal(Path.Combine(folder, "baselines", "invoice"), registry.BaselineFolder(full));

        Assert.Equal(ApprovalMode.AutoBelowThreshold, full.Approval);
        Assert.Equal(2.5, full.VisualThreshold);
        Assert.True(full.BlockRelease);
        Assert.Equal("2.4.1", full.AppVersion);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), full.PublishedAt);
        Assert.Equal(("docs-repo", "docs/invoice.mp4"), (full.Publish!.Target, full.Publish.Path));
        Assert.Equal("docs", full.Publish.Settings!["branch"].GetString());
        Assert.Equal([null, "save"], full.Masks!.Select(s => s.Step));
        Assert.Equal(80, full.Masks![0].Width);
    }

    [Fact]
    public void The_registry_app_replaces_the_shot_lists_app()
    {
        var registry = Parse("""{ "app": { "path": "../build/App.exe" }, "videos": [ { "id": "a", "shotList": "a" } ] }""");
        var list = new ShotList { Name = "a", App = new AppTarget("Old.exe", "--old", "Invoices"), Steps = [new ShotStep("open", ShotAction.Launch)] };

        var app = registry.WithApp(list).App;

        Assert.Equal(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(File)!, "..", "build", "App.exe")), app.Path);
        Assert.Equal(("--old", "Invoices"), (app.Arguments, app.WindowTitle));
        Assert.Same(list, Parse("""{ "videos": [ { "id": "a", "shotList": "a" } ] }""").WithApp(list));
    }

    [Fact]
    public void Every_problem_is_listed_with_where_it_is()
    {
        var errors = Errors("""
            {
              "version": 2,
              "colour": "blue",
              "videos": [
                { "shotList": "a" },
                { "id": "a b", "shotList": "b" },
                { "id": "dup", "shotList": "c" },
                { "id": "DUP", "shotList": "d" },
                { "id": "nolist" },
                { "id": "limits", "shotList": "e", "visualThreshold": 150, "masks": [ { "x": 0, "y": 0, "width": 0, "height": 4 } ] },
                { "id": "auto", "shotList": "f", "approval": "auto-below-threshold" },
                { "id": "typo", "shotlist": "g", "publish": { "path": "x" } }
              ]
            }
            """);

        Assert.Contains(errors, a => a.StartsWith("version: 2 is not supported", StringComparison.Ordinal));
        Assert.Contains("colour: unknown property (check the spelling; the schema is in docs/registry.md).", errors);
        Assert.Contains("videos[0].id: required.", errors);
        Assert.Contains(errors, a => a.StartsWith("videos[1] \"a b\".id: use letters, digits", StringComparison.Ordinal));
        Assert.Contains("videos[3] \"DUP\".id: used by another video already.", errors);
        Assert.Contains(errors, a => a.StartsWith("videos[4] \"nolist\".shotList: required", StringComparison.Ordinal));
        Assert.Contains("videos[5] \"limits\".visualThreshold: must be a percentage from 0 to 100.", errors);
        Assert.Contains(errors, a => a.StartsWith("videos[5] \"limits\".masks[0]:", StringComparison.Ordinal));
        Assert.Contains("videos[6] \"auto\".approval: \"auto-below-threshold\" needs a visualThreshold.", errors);
        Assert.Contains(errors, a => a.StartsWith("videos[7] \"typo\".shotlist: unknown property", StringComparison.Ordinal));
        Assert.Contains("videos[7] \"typo\".publish.target: required when publish is set.", errors);
        Assert.Equal(12, errors.Count);
    }

    [Theory]
    [InlineData("""{ "videos": [] }""", "videos: the registry lists no videos.")]
    [InlineData("""{ }""", "videos: the registry lists no videos.")]
    [InlineData("""{ "videos": [ { "id": "a", "shotList": "a", "blockRelease": "yes" } ] }""", "not valid at videos[0].blockRelease")]
    [InlineData("""{ "videos": [ { "id": "a", "shotList": "a", "approval": "sometimes" } ] }""", "not valid at videos[0].approval")]
    [InlineData("""{ "videos": [ """, "not valid")]
    [InlineData("""null""", "the file is empty.")]
    public void Broken_files_are_refused_with_a_reason(string json, string expected)
    {
        var error = Assert.Throws<RegistryException>(() => Parse(json));

        Assert.Contains(error.Errors, a => a.StartsWith(expected, StringComparison.Ordinal));
        Assert.StartsWith("glasstake.json is not valid:\n  - ", error.Message);
    }

    [Fact]
    public void Load_takes_a_file_or_its_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        try
        {
            Assert.Throws<FileNotFoundException>(() => VideoRegistry.Load(folder));

            System.IO.File.WriteAllText(Path.Combine(folder, VideoRegistry.FileName), """{ "videos": [ { "id": "a", "shotList": "a" } ] }""");

            Assert.Equal(Path.Combine(folder, VideoRegistry.FileName), VideoRegistry.Load(folder).File);
            Assert.Equal(Path.Combine(folder, "a"), VideoRegistry.Load(Path.Combine(folder, VideoRegistry.FileName)).ShotListFolder(VideoRegistry.Load(folder).Videos[0]));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_sample_registry_points_at_the_invoice_shot_list()
    {
        var registry = VideoRegistry.Load(Path.Combine(RepoRoot(), "samples", VideoRegistry.FileName));
        var video = Assert.Single(registry.Videos);

        Assert.Equal("invoice-export", video.Id);

        var list = ShotList.Load(registry.ShotListFolder(video));
        Assert.Equal("invoice-export", list.Name);
    }

    internal static string RepoRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (System.IO.File.Exists(Path.Combine(folder.FullName, "Glasstake.sln")))
                return folder.FullName;

        throw new InvalidOperationException("Glasstake.sln not found above " + AppContext.BaseDirectory);
    }
}
