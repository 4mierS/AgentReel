using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing;
using Glasstake.Editing.Shots;
using ModelContextProtocol;
using Xunit;
using DirectBox = Glasstake.Direct.Box;

namespace Glasstake.Mcp.Tests;

/// <summary>
/// Caption proposals (Q1): the agent proposes a new caption for a changed step, the user reviews a version of the take
/// with it, and only a kept review changes edits.json and the shot list. Synthetic take in its own recording store and
/// a shot list store of its own, no desktop, no Studio.
/// </summary>
public sealed class CaptionProposalTests : IDisposable
{
    private const int Width = 160;
    private const int Height = 100;

    private readonly string _folder = Path.Combine(Path.GetDirectoryName(TestFolders.Recordings)!, "Captions-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ShotListStore _store;

    public CaptionProposalTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new ShotListStore(Path.Combine(_folder, "ShotLists"));
    }

    private static ShotList List() => new()
    {
        Name = "export-png",
        App = new AppTarget(@"C:\Apps\Invoices.exe"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch, Caption: "Open the app"),
            new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", "Customer", "Edit"), "Acme Corp", Caption: "Enter the customer"),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", "Export", "Button"))
        ]
    };

    private static ShotEdits Edits() => new(
    [
        new AnchoredEdit("caption-open", AnchorKind.Caption, new StepAnchor("open", EndStepId: null), "Open the app"),
        new AnchoredEdit("caption-customer", AnchorKind.Caption, new StepAnchor("customer", EndStepId: "export"), "Enter the customer"),
        new AnchoredEdit("hl", AnchorKind.Highlight, new StepAnchor("export"), FollowElement: true)
    ]);

    private static ShotTake Take() => new("export-png", new DateTime(2026, 12, 13), new DirectBox(0, 0, Width, Height),
    [
        new TakeStep("open", ShotAction.Launch, StepStatus.Done, 0, 400),
        new TakeStep("customer", ShotAction.Type, StepStatus.Done, 400, 800, new DirectBox(20, 20, 60, 16), Drift.Changed),
        new TakeStep("export", ShotAction.Click, StepStatus.Done, 800, 1200, new DirectBox(100, 60, 40, 16))
    ]);

    [Fact]
    public void A_proposal_lists_only_real_changes_in_step_order()
    {
        var proposal = CaptionProposal.Build(List(), Edits(), new Dictionary<string, string>
        {
            ["export"] = "Click Export",
            ["customer"] = " Enter the client ",
            ["open"] = "Open the app"
        }, "take");

        Assert.Equal(
        [
            new ProposedCaption("customer", "caption-customer", "Enter the customer", "Enter the client"),
            new ProposedCaption("export", null, null, "Click Export")
        ], proposal.Changes);

        Assert.Equal("The Customer box is called Client now.\nCaption on step \"customer\": \"Enter the customer\" → \"Enter the client\"\nCaption on step \"export\": new \"Click Export\"",
            proposal.Summary("The Customer box is called Client now."));
    }

    [Fact]
    public void Unknown_steps_empty_captions_and_no_change_are_refused()
    {
        Assert.Contains("no step \"nope\"", Assert.Throws<ArgumentException>(() => CaptionProposal.Build(List(), Edits(), new Dictionary<string, string> { ["nope"] = "x" }, "take")).Message);
        Assert.Throws<ArgumentException>(() => CaptionProposal.Build(List(), Edits(), new Dictionary<string, string> { ["customer"] = " " }, "take"));
        Assert.Throws<ArgumentException>(() => CaptionProposal.Build(List(), Edits(), new Dictionary<string, string> { ["customer"] = "Enter the customer" }, "take"));
        Assert.Throws<ArgumentException>(() => CaptionProposal.Build(List(), Edits(), new Dictionary<string, string>(), "take"));
    }

    [Fact]
    public void Applying_rewords_the_anchored_caption_and_the_shot_list_and_nothing_else()
    {
        var proposal = CaptionProposal.Build(List(), Edits(), new Dictionary<string, string> { ["customer"] = "Enter the client", ["export"] = "Click Export" }, "take");

        var edits = proposal.ApplyTo(Edits());
        Assert.Equal(["Open the app", "Enter the client", null], edits.Edits.Select(s => s.Text));
        Assert.Equal(Edits().Edits[1] with { Text = "Enter the client" }, edits.Edits[1]);
        Assert.Equal(Edits().Edits[2], edits.Edits[2]);

        var list = proposal.ApplyTo(List());
        Assert.Equal(["Open the app", "Enter the client", "Click Export"], list.Steps.Select(s => s.Caption));
    }

    [Fact]
    public async Task Proposing_makes_a_review_version_and_changes_nothing_until_the_user_keeps_it()
    {
        using var recordings = TestFolders.OwnStore();
        var (take, folder) = Setup();
        var editsBefore = File.ReadAllText(Path.Combine(folder, ShotEdits.FileName));
        var listBefore = File.ReadAllText(Path.Combine(folder, ShotList.FileName));

        var (review, proposal) = await CaptionTools.ProposeAsync(take, new Dictionary<string, string> { ["customer"] = "Enter the client" }, "The Customer box is called Client now.", _store);

        //A version of the take, with the proposed caption burned in; the take and the shot list stay as they were.
        var edit = ReviewFiles.ReadEdit(review.Folder)!;
        Assert.NotNull(edit);
        Assert.Equal("propose_captions", edit.Tool);
        Assert.Equal(take.Id, edit.OriginalId);
        Assert.Contains(edit.Marks, m => m.Kind == "caption" && m.Label == "Enter the client");
        Assert.DoesNotContain(edit.Marks, m => m.Label == "Enter the customer");
        Assert.Contains(edit.Marks, m => m.Kind == "highlight");

        Assert.Equal(ProposalState.Pending, CaptionProposal.Load(review.Folder)!.State);
        Assert.Equal(proposal.Changes, CaptionProposal.Load(review.Folder)!.Changes);
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));
        Assert.Equal(listBefore, File.ReadAllText(Path.Combine(folder, ShotList.FileName)));

        //Still pending: nothing.
        Assert.Equal(ProposalState.Pending, CaptionTools.Decide(proposal, "pending", review.Folder, _store).State);
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));

        //Kept: edits.json and the shot list get the new caption, once.
        var applied = CaptionTools.Decide(proposal, "accepted", review.Folder, _store);
        Assert.Equal(ProposalState.Applied, applied.State);
        Assert.Equal("Enter the client", ShotEdits.Load(folder).Edits.Single(s => s.Id == "caption-customer").Text);
        Assert.Equal("Enter the client", _store.Load("export-png").Steps.Single(s => s.Id == "customer").Caption);
        Assert.Equal(ProposalState.Applied, CaptionProposal.Load(review.Folder)!.State);

        var applyAgain = CaptionTools.Decide(CaptionProposal.Load(review.Folder)!, "accepted", review.Folder, _store);
        Assert.Equal(applied.Decided, applyAgain.Decided);
    }

    [Theory]
    [InlineData("rejected")]
    [InlineData("feedback")]
    public async Task A_rejected_proposal_or_feedback_changes_nothing(string verdict)
    {
        using var recordings = TestFolders.OwnStore();
        var (take, folder) = Setup();
        var editsBefore = File.ReadAllText(Path.Combine(folder, ShotEdits.FileName));
        var listBefore = File.ReadAllText(Path.Combine(folder, ShotList.FileName));

        var (review, proposal) = await CaptionTools.ProposeAsync(take, new Dictionary<string, string> { ["customer"] = "Enter the client" }, "Renamed.", _store);
        var decided = CaptionTools.Decide(proposal, verdict, review.Folder, _store);

        Assert.Equal(ProposalState.Rejected, decided.State);
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));
        Assert.Equal(listBefore, File.ReadAllText(Path.Combine(folder, ShotList.FileName)));

        //A later "accepted" does not apply a rejected proposal.
        Assert.Equal(ProposalState.Rejected, CaptionTools.Decide(decided, "accepted", review.Folder, _store).State);
        Assert.Equal(editsBefore, File.ReadAllText(Path.Combine(folder, ShotEdits.FileName)));
    }

    [Fact]
    public async Task Bad_proposals_are_refused_with_a_message_for_the_agent()
    {
        using var recordings = TestFolders.OwnStore();
        var (take, _) = Setup();

        Assert.Contains("no step", (await Assert.ThrowsAsync<McpException>(() => CaptionTools.ProposeAsync(take, new Dictionary<string, string> { ["refresh"] = "x" }, "Why.", _store))).Message);
        await Assert.ThrowsAsync<McpException>(() => CaptionTools.ProposeAsync(take, new Dictionary<string, string> { ["customer"] = "Enter the customer" }, "Why.", _store));
        await Assert.ThrowsAsync<McpException>(() => CaptionTools.ProposeAsync(take, new Dictionary<string, string> { ["customer"] = "New" }, " ", _store));
    }

    /// <summary>
    /// The shot list with its edits.json in the test's shot list store, and a raw take of it (12 frames of 100 ms) in the
    /// current recording store.
    /// </summary>
    private (Recording Take, string ShotListFolder) Setup()
    {
        _store.Save(List());
        var folder = _store.FolderOf("export-png");
        Edits().Save(folder);

        var take = new Recording(RecordingStore.FolderOf("Take " + Guid.NewGuid().ToString("N")[..8])) { Width = Width, Height = Height };
        Directory.CreateDirectory(take.Folder);

        for (var n = 0; n < 12; n++)
        {
            var pixels = new byte[Width * Height * 4];

            for (var i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(n * 20), 80, 120, 255);

            var path = Path.Combine(take.Folder, $"{n}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, Width * 4)));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            take.Frames.Add(new RecordedFrame(path, 100) { Index = n });
        }

        take.Save();
        Take().Save(take.Folder);
        return (Recording.Load(take.Folder)!, folder);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }
}
