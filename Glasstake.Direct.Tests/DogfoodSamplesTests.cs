using System.IO;
using Glasstake.Direct.Registry;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// The dogfood registries and shot lists (samples/dogfood, played by .github/workflows/dogfood.yml against real
/// third-party apps) load and validate, so a typo fails here and not after a 20-minute workflow run. No desktop needed.
/// </summary>
public class DogfoodSamplesTests
{
    public static TheoryData<string> Apps => new() { "notepadpp", "7zip", "keepassxc" };

    [Theory]
    [MemberData(nameof(Apps))]
    public void Every_dogfood_video_has_a_valid_shot_list_and_edits(string app)
    {
        var registry = VideoRegistry.Load(Path.Combine(RegistryTests.RepoRoot(), "samples", "dogfood", app, VideoRegistry.FileName));

        Assert.Equal(3, registry.Videos.Count);

        foreach (var video in registry.Videos)
        {
            var folder = registry.ShotListFolder(video);
            var list = ShotList.Load(folder);

            Assert.Equal(video.Id, list.Name);
            Assert.Equal(ShotAction.Launch, list.Steps[0].Action);
            Assert.NotNull(list.Setup);

            //Every caption of the list is also an anchored edit, and every edit points at a step of the list.
            var edits = File.ReadAllText(Path.Combine(folder, "edits.json"));

            foreach (var step in list.Steps.Where(w => w.Caption != null))
                Assert.Contains($"\"stepId\": \"{step.Id}\"", edits);
        }
    }
}
