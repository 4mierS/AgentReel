using Glasstake.Direct.Processes;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Which processes belong to an app (U1, P9): pure rules over a process table, no Windows needed.
/// </summary>
public class ProcessFamilyTests
{
    private static readonly DateTime T0 = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

    private static ProcessInfo P(int id, int parent, int startedSeconds, string? path) => new(id, parent, T0.AddSeconds(startedSeconds), path);

    private static IReadOnlyList<int> Members(ProcessInfo root, params ProcessInfo[] others)
    {
        var all = new[] { root }.Concat(others).ToDictionary(d => d.Id);
        return FamilyRules.Members(root, all.Values.Select(s => (s.Id, s.ParentId)), id => all.GetValueOrDefault(id)).Select(s => s.Id).ToList();
    }

    [Fact]
    public void A_helper_from_the_apps_folder_belongs_to_it()
    {
        //7-Zip File Manager starts 7zG.exe for its benchmark (docs/dogfood.md F6).
        var root = P(100, 4, 0, @"C:\Program Files\7-Zip\7zFM.exe");

        Assert.Equal([100, 200], Members(root, P(200, 100, 5, @"C:\Program Files\7-Zip\7zG.exe")));
    }

    [Fact]
    public void Grandchildren_and_subfolders_count_too()
    {
        var root = P(100, 4, 0, @"C:\Apps\Tool\tool.exe");

        Assert.Equal([100, 200, 300], Members(root, P(200, 100, 1, @"C:\Apps\Tool\bin\worker.exe"), P(300, 200, 2, @"c:\apps\tool\helper.exe")));
    }

    [Fact]
    public void A_program_from_elsewhere_is_not_the_apps_and_never_gets_killed()
    {
        //A browser the app opened for a help link, the console host Windows adds, a sibling folder with a similar name.
        var root = P(100, 4, 0, @"C:\Apps\Tool\tool.exe");

        Assert.Equal([100], Members(root,
            P(200, 100, 1, @"C:\Program Files\Browser\browser.exe"),
            P(201, 100, 1, @"C:\Windows\System32\conhost.exe"),
            P(202, 100, 1, @"C:\Apps\Tool2\tool.exe"),
            P(203, 200, 2, @"C:\Apps\Tool\tool.exe")));
    }

    [Fact]
    public void A_reused_parent_id_does_not_adopt_an_older_process()
    {
        //Process 200 claims 100 as its parent, but started before 100: its real parent ended long ago and 100 is a
        //reused id.
        var root = P(100, 4, 10, @"C:\Apps\Tool\tool.exe");

        Assert.Equal([100], Members(root, P(200, 100, 3, @"C:\Apps\Tool\worker.exe")));
    }

    [Fact]
    public void Unknown_start_or_path_is_left_out()
    {
        var root = P(100, 4, 0, @"C:\Apps\Tool\tool.exe");

        Assert.Equal([100], Members(root, new ProcessInfo(200, 100, null, @"C:\Apps\Tool\worker.exe"), new ProcessInfo(201, 100, T0.AddSeconds(1), null)));
    }

    [Fact]
    public void A_cycle_in_the_table_ends()
    {
        var root = P(100, 300, 0, @"C:\Apps\Tool\tool.exe");

        Assert.Equal([100, 200, 300], Members(root, P(200, 100, 1, @"C:\Apps\Tool\a.exe"), P(300, 200, 2, @"C:\Apps\Tool\b.exe")));
    }

    [Theory]
    [InlineData(@"C:\A\app.exe", @"C:\A\helper.exe", true)]
    [InlineData(@"C:\A\app.exe", @"C:\A\sub\helper.exe", true)]
    [InlineData(@"C:\A\app.exe", @"C:/A/helper.exe", true)]
    [InlineData(@"C:\A\app.exe", @"C:\AB\helper.exe", false)]
    [InlineData(@"C:\A\app.exe", @"C:\helper.exe", false)]
    [InlineData(@"app.exe", @"helper.exe", false)]
    [InlineData(null, @"C:\A\helper.exe", false)]
    public void Same_app_means_the_roots_folder_or_below(string? root, string? child, bool expected) =>
        Assert.Equal(expected, FamilyRules.SameApp(root, child));

    [Fact]
    public void Still_running_needs_the_same_start_time()
    {
        var helper = P(200, 100, 5, @"C:\A\helper.exe");
        var gone = P(201, 100, 5, @"C:\A\other.exe");
        var reused = P(202, 100, 5, @"C:\A\third.exe");

        var now = new Dictionary<int, ProcessInfo> { [200] = helper, [202] = reused with { Started = T0.AddSeconds(60) } };
        var left = FamilyRules.StillRunning([helper, gone, reused], id => now.GetValueOrDefault(id));

        Assert.Equal([200], left.Select(s => s.Id));
    }
}
