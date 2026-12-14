using Glasstake.Cli;
using Glasstake.Direct.Inspect;
using Glasstake.Direct.Launch;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Wave 7, I4: mask suggestions without option-list noise, with bits and optional value-dependent labels (dogfood
/// F38, P21); inspect launches like a run and says so (F31, P17). No desktop needed.
/// </summary>
public class InspectPolishTests
{
    private const string Benchmark = "Benchmark";
    private const string Generator = "Password Generator";

    private static ElementInfo Element(string type, string? id, string? name, string window, string[] path, int y = 10, int x = 10, int height = 16) =>
        new(id, name, type, null, path, new Box(x, y, 120, height), window);

    /// <summary>
    /// 7-Zip's benchmark as F38 saw it: two readings, the version label, and the dictionary-size combo box whose list
    /// holds 29 fixed sizes ("256 KB" … "4 GB" here, shortened).
    /// </summary>
    private static List<ElementInfo> SevenZip()
    {
        string[] dialog = ["Window#:Benchmark"];
        string[] combo = ["Window#:Benchmark", "ComboBox#102:Dictionary size"];
        string[] list = [.. combo, "List#:"];

        var elements = new List<ElementInfo>
        {
            Element("Text", "1021", "12 345 KB/s", Benchmark, dialog),
            Element("Text", "1022", "4321 MIPS", Benchmark, dialog, y: 30),
            Element("Text", "105", "7-Zip 24.08 (x64)", Benchmark, dialog, y: 50),
            Element("ComboBox", "102", "32 MB", Benchmark, dialog, y: 70),
            Element("Edit", null, "32 MB", Benchmark, combo, y: 70)
        };

        foreach (var size in new[] { "256 KB", "1 MB", "16 MB", "32 MB", "64 MB", "1 GB", "4 GB" })
            elements.Add(Element("ListItem", null, size, Benchmark, list, y: 90));

        return elements;
    }

    /// <summary>
    /// KeePassXC's password generator (F38): entropy reading, strength bar, quality label, plus fixed labels.
    /// </summary>
    private static List<ElementInfo> KeePassXc()
    {
        string[] dialog = ["Window#:Password Generator"];

        return
        [
            new("toolbar", "Toolbar", "ToolBar", null, ["Window#:dogfood.kdbx - KeePassXC"], new Box(0, 0, 1000, 800), "dogfood.kdbx - KeePassXC"),
            Element("Text", "entropyLabel", "Entropy: 131.40 bit", Generator, dialog, y: 120),
            Element("ProgressBar", "entropyProgressBar", null, Generator, dialog, y: 140),
            Element("Text", "strengthLabel", "Password Quality: Excellent", Generator, dialog, y: 120, x: 300),
            Element("Text", "lengthLabel", "Length:", Generator, dialog, y: 200),
            Element("Text", "charactersLabel", "Character Types", Generator, dialog, y: 240),
            Element("Text", "aboutLabel", "Mode: Advanced", Generator, dialog, y: 400),
            Element("Text", "versionLabel", "KeePassXC 2.7.9", Generator, dialog, y: 420)
        ];
    }

    [Fact]
    public void Items_of_a_combo_box_are_fixed_choices_not_readings()
    {
        var masks = MaskSuggestions.Suggest(SevenZip());

        //F38: 29 of 41 suggestions were the dictionary sizes. Now only the readings remain; the version label stays out.
        Assert.Equal(new[] { "1021", "1022" }, masks.Select(s => s.AutomationId));
        Assert.All(masks, m => Assert.False(m.Optional));
    }

    [Fact]
    public void A_plain_list_of_single_values_is_an_option_list_but_a_data_list_is_not()
    {
        string[] list = ["Window#:Options", "List#:Sizes"];
        var options = new[] { "256 KB", "512 KB", "1 MB" }.Select(s => Element("ListItem", null, s, "Options", list)).ToList();

        Assert.All(options, o => Assert.True(MaskSuggestions.IsFixedChoice(o, options)));
        Assert.Empty(MaskSuggestions.Suggest(options));

        //Two items are too few to call it an option list; a file list shows more than a value per item.
        Assert.Equal(2, MaskSuggestions.Suggest(options.Take(2).ToList()).Count);

        string[] files = ["Window#:7-Zip", "List#:Files"];
        var data = new[] { "report.pdf 12 KB", "notes.txt 1 KB", "photo.jpg 2 MB" }.Select(s => Element("ListItem", null, s, "7-Zip", files)).ToList();
        Assert.Equal(3, MaskSuggestions.Suggest(data).Count);
    }

    [Theory]
    [InlineData("Entropy: 131.40 bit", "measurement")]
    [InlineData("131.40 bits", "measurement")]
    [InlineData("8 bits", "measurement")]
    [InlineData("128 bit", "measurement")]
    [InlineData("100 Mbit/s", "measurement")]
    public void Bits_are_a_unit(string text, string kind) =>
        Assert.Equal(kind, MaskSuggestions.Classify(text)?.Kind);

    [Theory]
    [InlineData("Notepad++ v8.6.9 (64 bit)")]
    [InlineData("Notepad++ v8.6.9 (64-bit)")]
    [InlineData("32 bits")]
    [InlineData("7-Zip 24.08 (x64)")]
    [InlineData("KeePassXC 2.7.9")]
    public void Architectures_and_version_labels_stay_unmasked(string text) =>
        Assert.Null(MaskSuggestions.Classify(text));

    [Fact]
    public void A_quality_label_and_a_strength_bar_are_optional_suggestions_next_to_the_entropy()
    {
        var masks = MaskSuggestions.Suggest(KeePassXc());

        Assert.Equal(new[] { "entropyLabel", "entropyProgressBar", "strengthLabel" }, masks.Select(s => s.AutomationId));

        var entropy = masks[0];
        Assert.Equal("measurement", entropy.Kind);
        Assert.False(entropy.Optional);

        var bar = masks[1];
        Assert.Equal("progress", bar.Kind);
        Assert.True(bar.Optional);
        Assert.Equal(new Locator("entropyProgressBar", ControlType: "ProgressBar", Window: Generator), bar.Mask.Element);

        var quality = masks[2];
        Assert.Equal("dependent", quality.Kind);
        Assert.True(quality.Optional);
        Assert.Equal("Password Quality: Excellent", quality.Value);
        Assert.Contains("Entropy: 131.40 bit", quality.Reason);
        Assert.Equal(new Locator("strengthLabel", ControlType: "Text", Window: Generator), quality.Mask.Element);
    }

    [Fact]
    public void A_state_label_far_from_any_value_is_not_suggested()
    {
        //"Mode: Advanced" sits 260 px below the entropy and bar: a setting, not a reading's verdict.
        var masks = MaskSuggestions.Suggest(KeePassXc());

        Assert.DoesNotContain(masks, m => m.AutomationId == "aboutLabel");
        Assert.True(MaskSuggestions.IsStateLabel(KeePassXc()[6]));
        Assert.False(MaskSuggestions.IsStateLabel(KeePassXc()[4]), "\"Length:\" has nothing after its colon");
        Assert.False(MaskSuggestions.IsStateLabel(KeePassXc()[1]), "a label with digits is a value itself");
    }

    [Fact]
    public void The_text_report_marks_optional_suggestions()
    {
        var elements = KeePassXc().Select(s => new InspectedElement(s, true, false)).ToList();
        var text = InspectFormat.ToText(Inspector.Build(9, "KeePassXC", elements, masks: true));

        Assert.Contains("Suggested element masks (3, 2 optional)", text);
        Assert.Contains("""Text "Password Quality: Excellent" #strengthLabel in "Password Generator": optional, dependent,""", text);
        Assert.Contains("""Text "Entropy: 131.40 bit" #entropyLabel in "Password Generator": measurement,""", text);

        var json = InspectFormat.ToJson(Inspector.Build(9, "KeePassXC", elements, masks: true));
        Assert.Contains("\"optional\": true", json);
    }

    [Theory]
    [InlineData(LaunchMode.ShellToken, "shell's token")]
    [InlineData(LaunchMode.ShellParent, "shell as its parent")]
    [InlineData(LaunchMode.RestrictedToken, "basic-user token")]
    [InlineData(LaunchMode.Normal, "not elevated")]
    public void The_launch_line_says_how_the_app_was_started(LaunchMode mode, string part)
    {
        var line = InspectLaunch.Describe(mode, IntegrityLevel.Medium, null);

        Assert.Contains(part, line);
        Assert.Contains("Medium integrity", line);
        Assert.Contains("as a shot list run starts it", line);
        Assert.False(InspectLaunch.IsWarning(line));
    }

    [Fact]
    public void An_elevated_launch_is_a_warning_in_the_report()
    {
        var line = InspectLaunch.Describe(LaunchMode.Elevated, IntegrityLevel.High, null);
        Assert.True(InspectLaunch.IsWarning(line));

        var failed = InspectLaunch.Describe(LaunchMode.Elevated, IntegrityLevel.High, LaunchPolicy.Warning(true, LaunchMode.Elevated, ["ShellToken: denied (5)"]));
        Assert.Contains("ShellToken: denied (5)", failed);

        var report = Inspector.Build(9, "notepad++", [new InspectedElement(Element("Button", "1", "OK", "Notepad++", ["Window#:Notepad++"]))]) with { Launch = line };
        var text = InspectFormat.ToText(report);
        Assert.Contains("! " + line, text);

        var normal = InspectFormat.ToText(report with { Launch = InspectLaunch.Describe(LaunchMode.ShellToken, IntegrityLevel.Medium, null) });
        Assert.Contains(Environment.NewLine + "Launched with the shell's token", normal);

        //A saved report keeps the line when rebuilt; an attached app has none.
        Assert.Equal(line, Inspector.Rebuild(InspectFormat.FromJson(InspectFormat.ToJson(report))).Launch);
        Assert.DoesNotContain("Launched", InspectFormat.ToText(report with { Launch = null }));
    }

    [Fact]
    public void The_cli_passes_elevated_to_a_launched_app_only()
    {
        Assert.True(InspectCommand.Parse(["app.exe", "--elevated"]).Request.Elevated);
        Assert.Null(InspectCommand.Parse(["app.exe"]).Request.Elevated);
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["--attach", "notepad++", "--elevated"]));
        Assert.Throws<ArgumentException>(() => InspectCommand.Parse(["--report", "r.json", "--elevated"]));
    }
}

/// <summary>
/// P17 on a real desktop: inspect starts the WPF sample through AppLauncher, like a shot list run. On the elevated CI
/// runner the app must run at medium integrity; not elevated, it is a plain child. Windows CI only.
/// </summary>
[Collection("Desktop")]
public class InspectLaunchSampleTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly string SampleApp = System.IO.Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    [DesktopFact]
    public async Task Inspect_launches_the_app_like_a_run()
    {
        int id;

        //The player's way on this machine: ShotPlayer.LaunchAsync calls AppLauncher.Start with the list's app (P26).
        var player = AppLauncher.Start(new AppTarget(SampleApp, null, "Glasstake Sample"), output.WriteLine, output.WriteLine);
        output.WriteLine($"Player: {player.Mode}, {player.Integrity}; {player.FallbackNote ?? "first way worked"}");
        Kill(player.Process);

        using (var inspector = await AppInspector.OpenAsync(new InspectRequest(SampleApp)))
        {
            id = inspector.ProcessId;
            var note = inspector.LaunchNote;
            output.WriteLine($"Inspect: {note}");

            Assert.NotNull(note);
            Assert.False(InspectLaunch.IsWarning(note!), note);

            //P26: inspect takes the player's way, and a fallback says why the earlier ways failed.
            Assert.Equal(player.Mode, inspector.LaunchMode);

            if (player.FallbackNote != null)
                Assert.Contains("earlier ways did not work: ", note);

            if (Integrity.IsElevated())
            {
                Assert.True(Integrity.Of(id) is { } level && level <= IntegrityLevel.Medium, $"the app runs at {Integrity.Of(id)} integrity: {note}");
                Assert.DoesNotContain("not elevated", note);
            }
            else
            {
                Assert.Contains("not elevated", note);
            }

            Assert.DoesNotContain(inspector.Uia.WindowTitles(), t => t.Contains("[Administrator]", StringComparison.Ordinal));
        }

        //Dispose closed the launched app (its windows, else the process).
        var watch = System.Diagnostics.Stopwatch.StartNew();

        while (Running(id) && watch.ElapsedMilliseconds < 10_000)
            await Task.Delay(200);

        Assert.False(Running(id));
    }

    private static void Kill(System.Diagnostics.Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);

            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            //Gone meanwhile.
        }
    }

    private static bool Running(int id)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
