using Glasstake.Direct.Inspect;
using Glasstake.Direct.Launch;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Wave 8, I5: optional mask suggestions for generated values that are not shown as text (dogfood F49, P28), and the
/// launch line that says why a later way was used (F50, P26). No desktop needed.
/// </summary>
public class InspectGeneratedTests
{
    private const string KeePassXc = "KeePassXC";
    private const string Widget = "MainWindow.centralwidget.stackedWidget.pagePasswordGenerator.passwordGeneratorWidget";

    private static ElementInfo Element(string type, string? id, string? name, Box bounds, string[]? path = null, string window = KeePassXc) =>
        new(id, name, type, null, path ?? ["Window#:" + window], bounds, window);

    /// <summary>
    /// KeePassXC 2.7.9's generator as D5 dumped it (run 49411682372, 4-Tools-Password-Generator): the generated password
    /// is a Group "Generated password" holding a nameless line edit with the same bounds, the entropy label 17 px below.
    /// </summary>
    private static List<ElementInfo> Generator()
    {
        string[] widget = ["Window#:KeePassXC", "Group#" + Widget + ":"];
        string[] group = [.. widget, "Group#" + Widget + ".editNewPassword:Generated password"];
        string[] edit = [.. group, "Edit#" + Widget + ".editNewPassword.passwordEdit:"];

        return
        [
            Element("Text", Widget + ".strengthLabel", "Password Quality: Excellent", new Box(69, 232, 149, 21), widget),
            Element("Text", Widget + ".entropyLabel", "Entropy: 115.07 bit", new Box(550, 232, 103, 21), widget),
            Element("Group", Widget + ".editNewPassword", "Generated password", new Box(69, 186, 584, 29), widget),
            Element("Edit", Widget + ".editNewPassword.passwordEdit", null, new Box(69, 186, 584, 29), group),
            Element("CheckBox", null, "Toggle Password (Ctrl+H)", new Box(627, 191, 22, 18), edit),
            Element("ProgressBar", Widget + ".entropyProgressBar", null, new Box(69, 221, 584, 5), widget),
            Element("Button", Widget + ".buttonGenerate", null, new Box(659, 186, 33, 29), widget)
        ];
    }

    [Fact]
    public void The_generated_password_next_to_the_entropy_is_an_optional_suggestion()
    {
        var masks = MaskSuggestions.Suggest(Generator());

        //D5 had the entropy, the quality label and the bar (F49); the password group is the fourth hand mask.
        var generated = Assert.Single(masks, m => m.Kind == "generated");
        Assert.Equal(Widget + ".editNewPassword", generated.AutomationId);
        Assert.Equal("Group", generated.ControlType);
        Assert.True(generated.Optional);
        Assert.True(generated.Finds);
        Assert.Contains("Entropy: 115.07 bit", generated.Reason);
        //The main window is not named, as in D5's dump of the other KeePassXC suggestions.
        Assert.Equal(new Locator(Widget + ".editNewPassword", ControlType: "Group"), generated.Mask.Element);

        //The line edit inside it is covered by the group, not suggested twice.
        Assert.DoesNotContain(masks, m => m.AutomationId == Widget + ".editNewPassword.passwordEdit");
        Assert.Equal(4, masks.Count);
        Assert.Single(masks, m => !m.Optional);
    }

    [Fact]
    public void A_password_field_without_an_entropy_reading_is_not_suggested()
    {
        //The unlock dialog and the entry editor: the password is typed by the shot list (a secret), nothing generated.
        List<ElementInfo> unlock =
        [
            Element("Edit", "editPassword", null, new Box(100, 200, 300, 25)),
            Element("Group", "passwordWidget", "Password", new Box(100, 200, 300, 25)),
            Element("ProgressBar", "qualityBar", null, new Box(100, 228, 300, 5)),
            Element("Text", "label", "Enter master key", new Box(100, 170, 300, 20))
        ];

        Assert.DoesNotContain(MaskSuggestions.Suggest(unlock), m => m.Kind == "generated");
    }

    [Fact]
    public void An_entropy_reading_far_away_or_in_another_window_does_not_count()
    {
        List<ElementInfo> far =
        [
            Element("Group", "editNewPassword", "Generated password", new Box(69, 186, 584, 29)),
            Element("Text", "entropyLabel", "Entropy: 115.07 bit", new Box(550, 400, 103, 21))
        ];

        List<ElementInfo> other =
        [
            Element("Group", "editNewPassword", "Generated password", new Box(69, 186, 584, 29)),
            Element("Text", "entropyLabel", "Entropy: 115.07 bit", new Box(550, 220, 103, 21), window: "Password Generator")
        ];

        Assert.DoesNotContain(MaskSuggestions.Suggest(far), m => m.Kind == "generated");
        Assert.DoesNotContain(MaskSuggestions.Suggest(other), m => m.Kind == "generated");
    }

    [Fact]
    public void A_field_named_for_something_else_is_not_suggested_next_to_the_entropy()
    {
        List<ElementInfo> elements =
        [
            Element("Edit", "lengthSpinBox", "Length", new Box(69, 250, 100, 25)),
            Element("Group", "keyboardOptions", "Keyboard", new Box(69, 280, 300, 25)),
            Element("Text", "entropyLabel", "Entropy: 115.07 bit", new Box(550, 260, 103, 21))
        ];

        Assert.DoesNotContain(MaskSuggestions.Suggest(elements), m => m.Kind == "generated");
    }

    [Fact]
    public void An_edit_showing_a_random_key_is_an_optional_suggestion()
    {
        List<ElementInfo> elements =
        [
            Element("Edit", "apiKey", "x7$Kq9!mPz2&Lw4R", new Box(10, 10, 300, 25)),
            Element("Edit", "machineId", "3f2504e0-4f89-11d3-9a0c-0305e82c3301", new Box(10, 40, 300, 25)),
            Element("Edit", "path", @"D:\a\AgentReel\dogfood\files", new Box(10, 70, 300, 25)),
            Element("Edit", "name", "Build20261214", new Box(10, 100, 300, 25))
        ];

        var masks = MaskSuggestions.Suggest(elements);

        Assert.Equal(new[] { "apiKey", "machineId" }, masks.Where(w => w.Kind == "generated").Select(s => s.AutomationId));
        Assert.All(masks.Where(w => w.Kind == "generated"), m => Assert.True(m.Optional));
    }

    [Theory]
    [InlineData("x7$Kq9!mPz2&Lw4R")]
    [InlineData("aB3dE6gH9jK2mN5p")]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("{3F2504E0-4F89-11D3-9A0C-0305E82C3301}")]
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")]
    public void Random_looking_text(string text) => Assert.True(MaskSuggestions.LooksRandom(text), text);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Generated password")]
    [InlineData("PasswordGeneratorWidget")]
    [InlineData("Build20261214")]
    [InlineData("dogfood.kdbx")]
    [InlineData(@"D:\a\AgentReel\AgentReel\dogfood")]
    [InlineData("https://example.com/a1B2")]
    [InlineData("user@example.com")]
    [InlineData("v8.6.9-Beta2")]
    [InlineData("Aa1!")]
    [InlineData("1234567890123456")]
    [InlineData("deadbeefcafebabe")]
    [InlineData("Notepad++ v8.6.9 (64 bit)")]
    public void Not_random_looking_text(string? text) => Assert.False(MaskSuggestions.LooksRandom(text), text);

    [Fact]
    public void The_text_report_lists_the_generated_value_as_optional()
    {
        var elements = Generator().Select(s => new InspectedElement(s, true, false)).ToList();
        var text = InspectFormat.ToText(Inspector.Build(9, "KeePassXC", elements, masks: true));

        Assert.Contains("Suggested element masks (4, 3 optional)", text);
        Assert.Contains("optional, generated, holds a generated value", text);
    }

    [Fact]
    public void A_fallback_names_every_earlier_way_and_its_error()
    {
        //What the elevated CI runner most likely shows (P26): the shell runs elevated, so both shell ways are skipped.
        string[] failures =
        [
            "ShellToken: not tried, the shell (explorer, process 7464) itself runs at High integrity, so its token would start the app elevated",
            "ShellParent: not tried, the shell (explorer, process 7464) itself runs at High integrity, so its token would start the app elevated"
        ];

        var note = LaunchPolicy.FallbackNote(LaunchMode.RestrictedToken, failures);
        Assert.Equal("Started the app through RestrictedToken; earlier ways did not work: " + string.Join("; ", failures) + ".", note);

        var line = InspectLaunch.Describe(LaunchMode.RestrictedToken, IntegrityLevel.Medium, null, note);
        Assert.StartsWith("Launched with a basic-user token (administrators denied, Medium integrity), as a shot list run starts it. Started the app through RestrictedToken;", line);
        Assert.False(InspectLaunch.IsWarning(line));

        //A Win32 error per way that was tried.
        Assert.Equal("ShellToken: CreateProcessWithTokenW failed (error 1314, A required privilege is not held by the client.)",
            LaunchPolicy.Failure(LaunchMode.ShellToken, "CreateProcessWithTokenW failed", 1314, "A required privilege is not held by the client."));
        Assert.Equal("ShellParent: CreateProcess with the shell as parent failed (error 5)", LaunchPolicy.Failure(LaunchMode.ShellParent, "CreateProcess with the shell as parent failed", 5));
        Assert.Equal("no Win32 error", LaunchPolicy.ErrorText(0));
    }

    [Fact]
    public void No_fallback_line_when_the_first_way_worked_or_nothing_was_lowered()
    {
        Assert.Null(LaunchPolicy.FallbackNote(LaunchMode.ShellToken, []));
        Assert.Null(LaunchPolicy.FallbackNote(LaunchMode.Normal, ["ShellToken: x"]));
        Assert.Null(LaunchPolicy.FallbackNote(LaunchMode.Elevated, ["ShellToken: x"]));
        Assert.Equal(InspectLaunch.Describe(LaunchMode.ShellToken, IntegrityLevel.Medium, null), InspectLaunch.Describe(LaunchMode.ShellToken, IntegrityLevel.Medium, null, null));
    }
}
