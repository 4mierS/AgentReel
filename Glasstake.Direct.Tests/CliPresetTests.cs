using System.IO;
using Glasstake.Cli;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// --preset (A1's export presets) on the command line: accepted where something is exported, refused elsewhere and
/// for unknown names, before any app is started.
/// </summary>
public class CliPresetTests
{
    public CliPresetTests() => Program.WriteJobSummary = false;

    [Fact]
    public void Preset_is_parsed_and_checked_before_anything_runs()
    {
        Assert.Equal("help-center", Options.Parse(["--preset", "help-center"]).Preset);

        var folder = Path.Combine(Path.GetTempPath(), "glasstake-preset-" + Guid.NewGuid().ToString("N"));

        //Unknown preset, preset without --reshoot, and commands that export nothing.
        Assert.Equal(Program.Error, Program.Main(["check", folder, "--reshoot", "--preset", "cinema"]));
        Assert.Equal(Program.Error, Program.Main(["check", folder, "--preset", "youtube"]));
        Assert.Equal(Program.Error, Program.Main(["drift", folder, "--preset", "youtube"]));
        Assert.Equal(Program.Error, Program.Main(["film", folder, "--preset", "youtube"]));
        Assert.Equal(Program.Error, Program.Main(["reshoot", folder, "--export", "a.mp4", "--preset", "nope"]));

        Program.CheckPreset(Options.Parse(["--preset", "gif-docs"]), true);
        Assert.Throws<ArgumentException>(() => Program.CheckPreset(Options.Parse(["--preset", "gif-docs"]), false));
    }
}
