using System.IO;
using System.Text.Json;
using Glasstake.Cli;
using Glasstake.Direct.Registry;
using Glasstake.Direct.Visual;
using Xunit;
using Box = Glasstake.Direct.Box;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Q1, what docs PR #14 showed: one visual change on several steps is one reason, and check/publish name the version of
/// the checked build. Pure logic, no desktop.
/// </summary>
public sealed class OutputPolishTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "glasstake-q1-" + Guid.NewGuid().ToString("N"));

    public OutputPolishTests() => Program.WriteJobSummary = false;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private static readonly Box[] Toolbar = [new(20, 61, 167, 26), new(530, 61, 90, 26), new(28, 107, 44, 9), new(300, 8, 30, 12)];

    private static CheckReason Looks(string step, IReadOnlyList<Box> areas, string score = "100") =>
        new("visual", VideoStatus.Changed, "looks-different", $"Looks different in {areas.Count} areas (…; score {score} %, threshold 3 %).", step, areas);

    /// <summary>
    /// The reasons of export-png in docs PR #14: two structural ones, and the same four areas on four main-window steps.
    /// </summary>
    private static List<CheckReason> Pr14() =>
    [
        new("structure", VideoStatus.Changed, "changed", "name \"Customer\" → \"Client\".", "customer"),
        new("structure", VideoStatus.Changed, "moved", "moved by +510,0 px.", "export"),
        Looks("open", Toolbar),
        Looks("customer", Toolbar),
        Looks("save", Toolbar, "97"),
        Looks("saved", Toolbar)
    ];

    [Fact]
    public void The_same_areas_on_several_steps_are_one_change()
    {
        var groups = ReasonGroup.Of(Pr14());

        Assert.Equal(3, groups.Count);
        Assert.Equal(["customer"], groups[0].Steps);
        Assert.Equal(["export"], groups[1].Steps);
        Assert.Equal(["open", "customer", "save", "saved"], groups[2].Steps);
        Assert.Equal(Toolbar, groups[2].Areas);
        Assert.Equal("steps `open`, `customer`, `save` and `saved`: looks-different: Looks different in 4 areas (…; score 100 %, threshold 3 %).", groups[2].Describe());
        Assert.Equal("step customer: changed: name \"Customer\" → \"Client\".", groups[0].Describe(false));
    }

    [Fact]
    public void Different_areas_kinds_notes_and_video_wide_reasons_stay_apart()
    {
        var dialog = new Box[] { new(120, 80, 40, 20) };

        var groups = ReasonGroup.Of(
        [
            Looks("open", Toolbar),
            Looks("format", dialog),
            Looks("save", Toolbar),
            new CheckReason("visual", VideoStatus.Changed, "window-size", "The window is 800×600 px instead of 640×480 px.", "open"),
            new CheckReason("visual", VideoStatus.Changed, "window-size", "The window is 800×600 px instead of 640×480 px.", "save"),
            new CheckReason("structure", VideoStatus.Broken, "missing", "Not found.", "refresh"),
            new CheckReason("structure", VideoStatus.Broken, "missing", "Not found.", "print"),
            new CheckReason("structure", VideoStatus.Changed, "missing", "Not found.", "help"),
            new CheckReason("structure", VideoStatus.Broken, "error", "Not found."),
            new CheckReason("structure", VideoStatus.Broken, "error", "Not found.")
        ]);

        Assert.Equal(
        [
            ("looks-different", "open,save"),
            ("looks-different", "format"),
            ("window-size", "open,save"),
            ("missing", "refresh,print"),
            ("missing", "help"),
            ("error", "")
        ], groups.Select(s => (s.Kind, string.Join(",", s.Steps))));
        Assert.Equal("error: Not found.", groups[^1].Describe());
    }

    [Fact]
    public void Check_md_shows_one_line_per_change_and_check_json_keeps_every_step()
    {
        var result = new CheckResult("glasstake.json", DateTime.Now,
        [
            new VideoResult("export-png", "Save an invoice as PNG", VideoStatus.Changed, Pr14(), new Dictionary<string, string>(), [], AppVersion: "1.1.0", PublishedVersion: "1.0.0")
        ]);

        var markdown = result.ToMarkdown();
        Assert.Contains("steps `open`, `customer`, `save` and `saved`: looks-different: Looks different in 4 areas", markdown);
        Assert.Equal(1, Count(markdown, "looks-different"));
        Assert.DoesNotContain("and 1 more", markdown);
        Assert.Contains("| Video | App version | Result | Why |", markdown);
        Assert.Contains("| Save an invoice as PNG (`export-png`) | 1.0.0 → 1.1.0 | 🔄 changed |", markdown);

        using var json = JsonDocument.Parse(result.ToJson());
        var video = json.RootElement.GetProperty("videos")[0];
        Assert.Equal(6, video.GetProperty("reasons").GetArrayLength());
        Assert.Equal(4, video.GetProperty("reasons")[2].GetProperty("areas").GetArrayLength());
        Assert.Equal(167, video.GetProperty("reasons")[2].GetProperty("areas")[0].GetProperty("width").GetInt32());
        Assert.False(video.GetProperty("reasons")[0].TryGetProperty("areas", out _));

        var changes = video.GetProperty("changes");
        Assert.Equal(3, changes.GetArrayLength());
        Assert.Equal(["open", "customer", "save", "saved"], changes[2].GetProperty("steps").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal("1.1.0", video.GetProperty("appVersion").GetString());
        Assert.Equal("1.0.0", video.GetProperty("publishedVersion").GetString());
    }

    [Fact]
    public void Without_versions_check_md_has_no_version_column()
    {
        var result = new CheckResult("glasstake.json", DateTime.Now, [new VideoResult("a", null, VideoStatus.Unchanged, [], new Dictionary<string, string>(), [])]);

        Assert.Contains("| Video | Result | Why |", result.ToMarkdown());
        Assert.Null(result.Videos[0].VersionChange);
    }

    [Theory]
    [InlineData("1.0.0", "1.1.0", "1.0.0 → 1.1.0")]
    [InlineData("1.1.0", "1.1.0", "1.1.0")]
    [InlineData(null, "1.1.0", "1.1.0")]
    [InlineData("1.0.0", null, "1.0.0")]
    [InlineData(null, null, null)]
    public void The_version_change_names_what_is_known(string? published, string? checkedVersion, string? expected) =>
        Assert.Equal(expected, new VideoResult("a", null, VideoStatus.Changed, [], new Dictionary<string, string>(), [], AppVersion: checkedVersion, PublishedVersion: published).VersionChange);

    [Fact]
    public void The_visual_check_gives_its_areas_to_the_reasons()
    {
        var report = new VisualDriftReport(3, 16, [],
        [
            new VisualStep("open", VisualStatus.Changed, 100, 400, Toolbar, "a", "b", "d", "looks different in 4 areas"),
            new VisualStep("save", VisualStatus.SizeChanged, 100, 0, [new Box(0, 0, 800, 600)], "a", "b", "d", "the window is 800×600 px instead of 640×480 px, so its look could not be compared")
        ]);

        var reasons = VisualCheck.Reasons(report);

        Assert.Equal(Toolbar, reasons[0].Areas);
        Assert.Null(reasons[1].Areas);
    }

    [Fact]
    public async Task The_check_records_the_version_of_the_checked_build_and_the_published_one()
    {
        Directory.CreateDirectory(_folder);
        var list = new ShotList { Name = "demo", App = new AppTarget("App.exe"), Steps = [new ShotStep("open", ShotAction.Launch)] };
        list.Save(Path.Combine(_folder, "lists", "demo"));
        var file = Path.Combine(_folder, VideoRegistry.FileName);
        File.WriteAllText(file, """{ "videos": [ { "id": "demo", "shotList": "lists/demo", "appVersion": "1.0.0" }, { "id": "broken", "shotList": "lists/none", "appVersion": "2.0" } ] }""");

        var seen = new List<string?>();
        var check = new RegistryCheck([]) { Version = l => { seen.Add(l.App.Path); return "1.1.0"; } };
        var result = await check.RunAsync(VideoRegistry.Load(file), Path.Combine(_folder, "out"));

        Assert.Equal(("1.1.0", "1.0.0"), (result.Videos[0].AppVersion, result.Videos[0].PublishedVersion));
        Assert.Equal("1.0.0 → 1.1.0", result.Videos[0].VersionChange);
        Assert.Single(seen);

        //A shot list that cannot be read: no checked version, the published one stays.
        Assert.Equal((null, "2.0"), (result.Videos[1].AppVersion, result.Videos[1].PublishedVersion));
    }

    [Fact]
    public void The_app_version_comes_from_the_environment_else_from_the_exe()
    {
        var list = new ShotList { Name = "demo", App = new AppTarget(typeof(VideoRegistry).Assembly.Location), Steps = [new ShotStep("open", ShotAction.Launch)] };

        Assert.Equal("3.2.1", AppVersions.Of(list, name => name == AppVersions.Variable ? " 3.2.1 " : null));

        //Glasstake.Direct.dll carries the repository's version (Directory.Build.props), without "+commit".
        Assert.Equal("0.1.0", AppVersions.Of(list, _ => null));
        Assert.Null(AppVersions.Of(list with { App = new AppTarget(Path.Combine(_folder, "missing.exe")) }, _ => null));
        Assert.Null(AppVersions.Of(list with { App = new AppTarget(WindowTitle: "Invoices") }, _ => null));

        Assert.Equal("1.2.0", AppVersions.Clean("1.2.0+abc123"));
        Assert.Null(AppVersions.Clean("0.0.0.0"));
        Assert.Null(AppVersions.Clean(" "));
    }

    [Fact]
    public async Task App_version_is_a_check_option()
    {
        Assert.Equal("1.1.0", Options.Parse(["--app-version", "1.1.0"]).AppVersion);
        Assert.Throws<ArgumentException>(() => Options.Parse(["--app-version", " "]));

        var folder = Path.Combine(_folder, "list");
        Directory.CreateDirectory(folder);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => Program.RunAsync(["drift", folder, "--app-version", "1.1.0"]));
        Assert.Contains("--app-version", error.Message);
    }

    private static int Count(string text, string part)
    {
        var count = 0;

        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
            count++;

        return count;
    }
}
