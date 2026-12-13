using System.IO;
using Glasstake.Direct.Setup;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// The setup part of a shot list, secrets from the environment and the window size: parsing, validation, masking and
/// geometry need no desktop.
/// </summary>
public class SetupTests
{
    private static ShotList Plain() => new()
    {
        Name = "export",
        App = new AppTarget(@"C:\Apps\Invoices.exe", null, "Invoices"),
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", ControlType: "Button"))
        ]
    };

    private static ShotList WithSetup() => Plain() with
    {
        Setup = new ShotSetup(
            [
                new SetupCommand(Delete: @"%APPDATA%\Invoices"),
                new SetupCommand("seed", "seed.cmd", "--db ${env:APP_DB_KEY}", TimeoutMs: 30_000)
            ],
            [
                new ShotStep("user", ShotAction.Type, new Locator("UserBox", ControlType: "Edit"), "${env:APP_TEST_USER}"),
                new ShotStep("password", ShotAction.Type, new Locator("PasswordBox", ControlType: "Edit"), "${env:APP_TEST_PASSWORD}"),
                new ShotStep("sign-in", ShotAction.Click, new Locator(Name: "Sign in", ControlType: "Button"))
            ]),
        Window = new WindowSize(1280, 800, 96)
    };

    private static Secrets Env(params (string Name, string Value)[] values) =>
        new(name => values.FirstOrDefault(f => f.Name == name).Value);

    [Fact]
    public void Setup_and_window_survive_a_json_roundtrip()
    {
        var json = WithSetup().ToJson();
        var back = ShotList.FromJson(json);

        Assert.Equal(json, back.ToJson());
        Assert.Equal(new WindowSize(1280, 800, 96), back.Window);
        Assert.Equal(2, back.Setup!.Commands!.Count);
        Assert.Equal("seed.cmd", back.Setup.Commands[1].Run);
        Assert.Equal("${env:APP_TEST_PASSWORD}", back.Setup.Steps![1].Text);
        Assert.Contains("\"setup\": {", json);
        Assert.Contains("\"window\": {", json);
        Assert.Contains("\"delete\": \"%APPDATA%\\\\Invoices\"", json);
    }

    [Fact]
    public void Setup_parses_from_hand_written_json()
    {
        var list = ShotList.FromJson("""
            {
              "name": "export",
              "app": { "path": "C:\\Apps\\Invoices.exe" },
              "setup": {
                "commands": [ { "run": "cmd.exe", "arguments": "/c reset.cmd", "ignoreExitCode": true } ],
                "steps": [ { "id": "pw", "action": "type", "target": { "automationId": "PasswordBox" }, "text": "${env:APP_TEST_PASSWORD}" } ]
              },
              "window": { "width": 1024, "height": 700 },
              "steps": [ { "id": "open", "action": "launch" } ]
            }
            """);

        Assert.Equal("cmd.exe", list.Setup!.Commands![0].Run);
        Assert.True(list.Setup.Commands[0].IgnoreExitCode);
        Assert.Equal(60_000, list.Setup.Commands[0].TimeoutMs);
        Assert.Equal(ShotAction.Type, list.Setup.Steps![0].Action);
        Assert.Equal(new WindowSize(1024, 700), list.Window);
    }

    [Fact]
    public void Setup_old_shot_lists_without_setup_or_window_stay_as_they_were()
    {
        var json = Plain().ToJson();
        var back = ShotList.FromJson(json);

        Assert.DoesNotContain("\"setup\"", json);
        Assert.DoesNotContain("\"window\"", json);
        Assert.DoesNotContain("folder", json, StringComparison.OrdinalIgnoreCase);
        Assert.Null(back.Setup);
        Assert.Null(back.Window);
        Assert.Equal(json, back.ToJson());
    }

    [Fact]
    public void Setup_load_remembers_the_folder_but_never_saves_it()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-setup-" + Guid.NewGuid().ToString("N"));

        try
        {
            WithSetup().Save(folder);
            var loaded = ShotList.Load(folder);

            Assert.Equal(Path.GetFullPath(folder), loaded.Folder);
            Assert.DoesNotContain(folder, File.ReadAllText(Path.Combine(folder, ShotList.FileName)));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Setup_validation_catches_broken_commands_steps_and_sizes()
    {
        static void Bad(ShotList list, string expected) => Assert.Contains(expected, Assert.Throws<InvalidDataException>(list.Validate).Message);

        Bad(Plain() with { Setup = new ShotSetup([new SetupCommand()]) }, "either \"run\"");
        Bad(Plain() with { Setup = new ShotSetup([new SetupCommand(Run: "a.cmd", Delete: @"C:\x")]) }, "not both");
        Bad(Plain() with { Setup = new ShotSetup([new SetupCommand(Delete: @"C:\x", Arguments: "/q")]) }, "no arguments");
        Bad(Plain() with { Setup = new ShotSetup([new SetupCommand(Run: "a.cmd", TimeoutMs: 0)]) }, "timeoutMs");
        Bad(Plain() with { Setup = new ShotSetup([new SetupCommand(Run: "a.cmd", Arguments: "${env:BROKEN")]) }, "${env:NAME}");
        Bad(Plain() with { Setup = new ShotSetup(Steps: [new ShotStep("open", ShotAction.Pause)]) }, "used twice");
        Bad(Plain() with { Setup = new ShotSetup(Steps: [new ShotStep("x", ShotAction.Click)]) }, "needs a target");
        Bad(Plain() with { Window = new WindowSize(0, 800) }, "window");
        Bad(Plain() with { Window = new WindowSize(1280, 800, 10) }, "dpi");
        Bad(Plain().WithSteps([new ShotStep("t", ShotAction.Type, new Locator("Box"), "${env:1BAD}")]), "${env:NAME}");

        WithSetup().Validate();
    }

    [Fact]
    public void Setup_refuses_a_literal_password_but_takes_an_environment_reference()
    {
        static ShotList Typing(Locator target, string text) => Plain() with { Setup = new ShotSetup(Steps: [new ShotStep("pw", ShotAction.Type, target, text)]) };

        var error = Assert.Throws<InvalidDataException>(Typing(new Locator("PasswordBox"), "hunter2").Validate);
        Assert.Contains("${env:NAME}", error.Message);
        Assert.DoesNotContain("hunter2", error.Message);

        Assert.Throws<InvalidDataException>(Typing(new Locator(Name: "Passwort"), "geheim").Validate);
        Assert.Throws<InvalidDataException>(Typing(new Locator("api_key"), "k-123").Validate);
        Assert.Throws<InvalidDataException>(Typing(new Locator(Name: "PIN:"), "1234").Validate);
        Assert.Throws<InvalidDataException>(Typing(new Locator("AccessTokenField"), "abc").Validate);

        Typing(new Locator("PasswordBox"), "${env:APP_TEST_PASSWORD}").Validate();
        Typing(new Locator("UserBox"), "test-user").Validate();
        Typing(new Locator("SpinnerBox"), "3").Validate();
        Typing(new Locator(Name: "Pinned notes"), "hello").Validate();
    }

    [Fact]
    public void Setup_secrets_resolve_from_the_environment_and_are_masked_afterwards()
    {
        var secrets = Env(("APP_TEST_PASSWORD", "s3cr3t-Pa55"), ("APP_TEST_USER", "tester"));

        Assert.False(secrets.Any);
        Assert.Equal("tester / s3cr3t-Pa55", secrets.Resolve("${env:APP_TEST_USER} / ${env:APP_TEST_PASSWORD}"));
        Assert.True(secrets.Any);
        Assert.Equal("plain", secrets.Resolve("plain"));

        var error = "Edit \"Password\" holds \"s3cr3t-Pa55x\" instead of \"s3cr3t-Pa55\".";
        Assert.Equal("Edit \"Password\" holds \"•••x\" instead of \"•••\".", secrets.Mask(error));
        Assert.Equal("signed in as •••", secrets.Mask("signed in as tester"));
        Assert.Null(secrets.Mask(null));
    }

    [Fact]
    public void Setup_masks_the_longer_secret_first()
    {
        var secrets = Env(("A", "abc"), ("B", "abcdef"));
        secrets.Resolve("${env:A}${env:B}");

        Assert.Equal("x ••• y •••", secrets.Mask("x abcdef y abc"));
    }

    [Fact]
    public void Setup_a_missing_secret_names_the_variable_only()
    {
        var secrets = Env(("APP_TEST_USER", "tester"));
        var error = Assert.Throws<SetupException>(() => secrets.Resolve("${env:APP_TEST_USER}:${env:APP_TEST_PASSWORD}:${env:APP_DB_KEY}"));

        Assert.Contains("APP_TEST_PASSWORD, APP_DB_KEY", error.Message);
        Assert.Contains("are not set", error.Message);
        Assert.DoesNotContain("tester", error.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(error);
    }

    [Fact]
    public void Setup_references_are_hidden_in_step_texts_captions_and_guides()
    {
        Assert.Equal("•••", Secrets.Hide("${env:APP_TEST_PASSWORD}"));
        Assert.Equal("user •••, key •••", Secrets.Hide("user ${env:U}, key ${env:K}"));
        Assert.Equal("plain", Secrets.Hide("plain"));
        Assert.Equal(["U", "K"], Secrets.Names("${env:U} ${env:K} ${env:U}"));

        var step = new ShotStep("pw", ShotAction.Type, new Locator("PasswordBox", ControlType: "Edit"), "${env:APP_TEST_PASSWORD}");
        var text = StepText.Describe(step);

        Assert.Contains("•••", text);
        Assert.DoesNotContain("APP_TEST_PASSWORD", text);
    }

    [Fact]
    public void Setup_window_outer_size_keeps_the_frame()
    {
        //A window of 1296×839 with a client of 1280×800 has 16 px of borders and 39 px of title bar.
        var outer = WindowPlacement.OuterSize(new WindowSize(1024, 700), new Box(100, 50, 1296, 839), new Box(0, 0, 1280, 800));

        Assert.Equal((1040, 739), outer);
    }

    [Fact]
    public void Setup_window_stays_where_it_is_when_it_fits()
    {
        var screens = new[] { new ScreenArea(new Box(0, 0, 1920, 1040), true) };
        var plan = WindowPlacement.Plan((1040, 739), new Box(100, 50, 800, 600), screens, 0, avoidPrimary: true)!;

        Assert.Equal(new Box(100, 50, 1040, 739), plan.Outer);
        Assert.False(plan.Moved);
    }

    [Fact]
    public void Setup_window_is_centered_when_it_would_hang_over_the_edge()
    {
        var screens = new[] { new ScreenArea(new Box(0, 0, 1920, 1040), true) };
        var plan = WindowPlacement.Plan((1040, 739), new Box(1500, 600, 800, 600), screens, 0, avoidPrimary: true)!;

        Assert.Equal(new Box(440, 150, 1040, 739), plan.Outer);
        Assert.False(plan.Moved);
    }

    [Fact]
    public void Setup_window_moves_off_the_primary_screen_when_another_one_fits()
    {
        var screens = new[]
        {
            new ScreenArea(new Box(0, 0, 2560, 1400), true),
            new ScreenArea(new Box(2560, 0, 1920, 1040), false)
        };
        var plan = WindowPlacement.Plan((1040, 739), new Box(100, 50, 800, 600), screens, 0, avoidPrimary: true)!;

        Assert.Equal(1, plan.Screen);
        Assert.True(plan.Moved);
        Assert.Equal(new Box(2560 + 440, 150, 1040, 739), plan.Outer);

        //Without the rule the window stays on its screen.
        Assert.Equal(0, WindowPlacement.Plan((1040, 739), new Box(100, 50, 800, 600), screens, 0, avoidPrimary: false)!.Screen);
    }

    [Fact]
    public void Setup_window_prefers_a_screen_with_the_baseline_scale()
    {
        var screens = new[]
        {
            new ScreenArea(new Box(0, 0, 2560, 1400), true, 144),
            new ScreenArea(new Box(2560, 0, 1920, 1040), false, 144),
            new ScreenArea(new Box(-1920, 0, 1920, 1040), false, 96)
        };

        Assert.Equal(2, WindowPlacement.Plan((1040, 739), new Box(100, 50, 800, 600), screens, 0, avoidPrimary: true, dpi: 96)!.Screen);
    }

    [Fact]
    public void Setup_window_uses_the_only_screen_even_if_it_is_primary()
    {
        //A CI runner has one screen.
        var screens = new[] { new ScreenArea(new Box(0, 0, 1024, 728), true) };

        Assert.Equal(0, WindowPlacement.Plan((1000, 700), new Box(0, 0, 800, 600), screens, 0, avoidPrimary: true)!.Screen);
    }

    [Fact]
    public void Setup_window_too_big_for_every_screen_is_reported()
    {
        var screens = new[] { new ScreenArea(new Box(0, 0, 1024, 728), true), new ScreenArea(new Box(1024, 0, 800, 560), false) };
        var wanted = new WindowSize(1280, 800);

        Assert.Null(WindowPlacement.Plan((1296, 839), new Box(0, 0, 800, 600), screens, 0, avoidPrimary: true));

        var note = WindowPlacement.TooSmallNote(wanted, (1296, 839), screens);
        Assert.Contains("1296×839", note);
        Assert.Contains("1280×800", note);
        Assert.Contains("1024×728", note);
        Assert.Contains("bigger screen", note);
    }

    [Fact]
    public void Setup_window_screen_is_the_one_holding_most_of_it()
    {
        var screens = new[] { new ScreenArea(new Box(0, 0, 1920, 1040), true), new ScreenArea(new Box(1920, 0, 1920, 1040), false) };

        Assert.Equal(1, WindowPlacement.ScreenOf(new Box(1800, 100, 800, 600), screens));
        Assert.Equal(0, WindowPlacement.ScreenOf(new Box(1500, 100, 800, 600), screens));
        Assert.Equal(0, WindowPlacement.ScreenOf(new Box(-5000, 100, 800, 600), screens));
    }

    [Fact]
    public void Setup_window_verdict_says_when_size_or_scale_differ()
    {
        var fitted = WindowPlacement.Verdict(new WindowSize(1280, 800, 96), new WindowSize(1280, 800, 96));
        Assert.Equal(FitStatus.Fitted, fitted.Status);
        Assert.Null(fitted.Note);

        var scaled = WindowPlacement.Verdict(new WindowSize(1280, 800, 96), new WindowSize(1280, 800, 144));
        Assert.Equal(FitStatus.Fitted, scaled.Status);
        Assert.Contains("150 % now, 100 % in the baseline", scaled.Note);

        var limited = WindowPlacement.Verdict(new WindowSize(1280, 800), new WindowSize(1280, 760));
        Assert.Equal(FitStatus.Failed, limited.Status);
        Assert.Contains("1280×760", limited.Note);
    }

    [Fact]
    public void Setup_window_problems_and_setup_failures_reach_the_run_warning()
    {
        Assert.Null(new ShotRun("a", DateTime.Now, 1, [], Window: new WindowFit(FitStatus.Fitted, new WindowSize(10, 10), new WindowSize(10, 10))).Warning);

        var small = new ShotRun("a", DateTime.Now, 1, [], Window: new WindowFit(FitStatus.TooSmall, new WindowSize(10, 10), new WindowSize(5, 5), "The app window needs more."));
        Assert.Equal("The app window needs more.", small.Warning);
        Assert.True(small.Succeeded);

        var setup = new ShotRun("a", DateTime.Now, 1, [new StepResult("open", ShotAction.Launch, StepStatus.Failed, 0, 0)],
            Setup: [new SetupResult("seed", SetupKind.Run, StepStatus.Failed, 0, 5, "run seed.cmd", 3, "Exited with code 3.")]);
        Assert.False(setup.Succeeded);
        Assert.Contains("The setup failed at \"seed\" (run seed.cmd): Exited with code 3.", setup.Warning);
    }

    [Fact]
    public void Setup_baseline_records_the_measured_window_unless_it_could_not_be_fitted()
    {
        var list = Plain();
        var run = new ShotRun("export", DateTime.Now, 1, [], Window: new WindowFit(FitStatus.Measured, null, new WindowSize(624, 341, 96)));

        Assert.Equal(new WindowSize(624, 341, 96), ShotAuthor.WithBaseline(list, run, "baseline").Window);

        //The author asked for 1280×800 but the screen was too small: keep the wish, not what the window had.
        var wished = list with { Window = new WindowSize(1280, 800) };
        var small = run with { Window = new WindowFit(FitStatus.TooSmall, wished.Window, new WindowSize(1000, 700, 96), "too small") };

        Assert.Equal(new WindowSize(1280, 800), ShotAuthor.WithBaseline(wished, small, "baseline").Window);
        Assert.Equal(new WindowSize(1280, 800), ShotAuthor.WithBaseline(wished, run with { Window = null }, "baseline").Window);
    }

    [Fact]
    public void Setup_saving_without_a_window_keeps_the_recorded_one()
    {
        var root = Path.Combine(Path.GetTempPath(), "glasstake-setup-" + Guid.NewGuid().ToString("N"));

        try
        {
            var store = new ShotListStore(root);
            store.Save(Plain() with { Window = new WindowSize(1280, 800, 96) });
            store.SaveKeepingBaselines(Plain());

            Assert.Equal(new WindowSize(1280, 800, 96), store.Load("export").Window);

            store.SaveKeepingBaselines(Plain() with { Window = new WindowSize(1024, 700) });
            Assert.Equal(new WindowSize(1024, 700), store.Load("export").Window);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Setup_never_deletes_roots_system_or_user_folders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var protectedFolders = SetupRules.Protected();

        Assert.NotNull(SetupRules.CannotDelete("Invoices", protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(Path.GetPathRoot(appData)!, protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(home, protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(appData, protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(appData + Path.DirectorySeparatorChar, protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(Path.GetDirectoryName(home)!, protectedFolders));
        Assert.NotNull(SetupRules.CannotDelete(Path.Combine(appData, ".."), protectedFolders));

        Assert.Null(SetupRules.CannotDelete(Path.Combine(appData, "Invoices"), protectedFolders));
        Assert.Null(SetupRules.CannotDelete(Path.Combine(Path.GetTempPath(), "invoices-test"), protectedFolders));
    }

    [Fact]
    public async Task Setup_commands_delete_a_folder_and_stop_at_a_failing_program_with_masked_output()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-setup-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(folder, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");

        var secrets = Env(("GLASSTAKE_TEST_KEY", "k3y-v4lue"));
        var clock = 0L;

        try
        {
            var results = await SetupRunner.RunAsync(
            [
                new SetupCommand("reset", Delete: data),
                new SetupCommand("missing-is-fine", Delete: Path.Combine(folder, "never-there")),
                new SetupCommand("ok", "cmd.exe", "/c echo ready"),
                new SetupCommand("fails", "cmd.exe", "/c echo key ${env:GLASSTAKE_TEST_KEY} rejected & exit 3"),
                new SetupCommand("not-run", "cmd.exe", "/c echo never")
            ], secrets, folder, () => clock += 10);

            Assert.False(Directory.Exists(data));
            Assert.Equal(["reset", "missing-is-fine", "ok", "fails"], results.Select(s => s.Id));
            Assert.Equal([StepStatus.Done, StepStatus.Done, StepStatus.Done, StepStatus.Failed], results.Select(s => s.Status));
            Assert.Equal(0, results[2].ExitCode);

            var failed = results[3];
            Assert.Equal(3, failed.ExitCode);
            Assert.Contains("Exited with code 3", failed.Error);
            Assert.Contains("key ••• rejected", failed.Error);
            Assert.DoesNotContain("k3y-v4lue", failed.Error + failed.What);
            Assert.Contains("${env:GLASSTAKE_TEST_KEY}", failed.What);
            Assert.True(failed.EndMs > failed.StartMs);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Setup_command_runs_a_script_next_to_the_shot_list_and_honors_its_timeout()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "seed.cmd"), "@echo off\r\necho seeded> seeded.txt\r\n");

        try
        {
            var ok = await SetupRunner.RunAsync(new SetupCommand(Run: "seed.cmd"), "seed", new Secrets(_ => null), folder, () => 0);
            Assert.Equal(StepStatus.Done, ok.Status);
            Assert.True(File.Exists(Path.Combine(folder, "seeded.txt")));

            var ignored = await SetupRunner.RunAsync(new SetupCommand(Run: "cmd.exe", Arguments: "/c exit 1", IgnoreExitCode: true), "x", new Secrets(_ => null), folder, () => 0);
            Assert.Equal(StepStatus.Done, ignored.Status);
            Assert.Equal(1, ignored.ExitCode);

            var slow = await SetupRunner.RunAsync(new SetupCommand(Run: "cmd.exe", Arguments: "/c ping -n 30 127.0.0.1 > nul", TimeoutMs: 500), "slow", new Secrets(_ => null), folder, () => 0);
            Assert.Equal(StepStatus.Failed, slow.Status);
            Assert.Contains("did not finish", slow.Error);

            var missing = await SetupRunner.RunAsync(new SetupCommand(Run: "cmd.exe", Arguments: "/c echo ${env:GLASSTAKE_NOT_SET_ANYWHERE}"), "m", new Secrets(_ => null), folder, () => 0);
            Assert.Equal(StepStatus.Failed, missing.Status);
            Assert.Contains("GLASSTAKE_NOT_SET_ANYWHERE", missing.Error);

            var refused = await SetupRunner.RunAsync(new SetupCommand(Delete: "%APPDATA%"), "r", new Secrets(_ => null), folder, () => 0);
            Assert.Equal(StepStatus.Failed, refused.Status);
            Assert.Contains("Not deleted", refused.Error);
        }
        finally
        {
            //A child of the stopped command (ping) can take a moment to go away after the kill and holds the folder
            //as its working directory until then.
            for (var attempt = 0; Directory.Exists(folder); attempt++)
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException) when (attempt < 20)
                {
                    await Task.Delay(250);
                }
            }
        }
    }
}

/// <summary>
/// The setup and the window fit against the real sample app: a setup command and a setup step that types a secret
/// from the environment, then the filmed steps, at a window size the list asks for.
/// </summary>
[Collection("Desktop")]
public class SetupSampleAppTests
{
    private const string SecretVariable = "GLASSTAKE_TEST_CUSTOMER";

    private static readonly string SampleApp = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");

    private static ShotList Invoice(string folder, WindowSize? window) => new()
    {
        Name = "invoice-setup",
        App = new AppTarget(SampleApp, null, "Glasstake Sample"),
        Setup = new ShotSetup(
            [new SetupCommand("marker", "cmd.exe", $"/c echo set> \"{Path.Combine(folder, "setup.txt")}\"")],
            [new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "${env:" + SecretVariable + "}")]),
        Window = window,
        Steps =
        [
            new ShotStep("open", ShotAction.Launch),
            new ShotStep("export", ShotAction.Click, new Locator("ExportButton", ControlType: "Button"), Expect: new Expectation(WindowTitle: "Export")),
            new ShotStep("format", ShotAction.Select, new Locator("FormatBox", ControlType: "ComboBox"), "PNG"),
            new ShotStep("save", ShotAction.Click, new Locator(Name: "Save", ControlType: "Button", Window: "Export")),
            //The file name comes from the customer the setup typed.
            new ShotStep("saved", ShotAction.WaitFor, new Locator(Name: "Saved invoice-acme-corp.png", ControlType: "Text"), Ms: 5000)
        ]
    };

    [DesktopFact]
    public async Task Setup_runs_before_step_1_and_the_window_gets_the_lists_size()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-setup-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable(SecretVariable, "Acme Corp");

        try
        {
            var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50, StepFramesFolder = folder }).RunAsync(Invoice(folder, new WindowSize(720, 450)));

            Assert.True(run.Succeeded, string.Join("\n", run.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}").Concat(run.Setup?.Select(s => $"setup {s.Id}: {s.Status} {s.Error}") ?? [])));
            Assert.True(File.Exists(Path.Combine(folder, "setup.txt")));
            Assert.Equal(["marker", "customer"], run.Setup!.Select(s => s.Id));

            //Setup steps are not filmed: no step frame, no timeline entry.
            Assert.Equal(["open", "export", "format", "save", "saved"], run.Timeline.Select(s => s.StepId));
            Assert.DoesNotContain(Visual.StepFrames.Load(folder).Frames, f => f.StepId == "customer");

            Assert.Equal(FitStatus.Fitted, run.Window!.Status);
            Assert.Equal(720, run.Window.Actual!.Width);
            Assert.Equal(450, run.Window.Actual.Height);

            //run.json never holds the secret.
            var json = System.Text.Json.JsonSerializer.Serialize(run, ShotList.Json);
            Assert.DoesNotContain("Acme Corp", json);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SecretVariable, null);

            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [DesktopFact]
    public async Task Setup_a_missing_secret_stops_the_run_before_filming()
    {
        var folder = Path.Combine(Path.GetTempPath(), "glasstake-setup-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable(SecretVariable, null);

        try
        {
            var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50 }).RunAsync(Invoice(folder, null));

            Assert.False(run.Succeeded);
            Assert.Equal(StepStatus.Failed, run.Setup!.Single(s => s.Id == "customer").Status);
            Assert.Contains(SecretVariable, run.Warning);
            Assert.Equal(StepStatus.Failed, run.Steps[0].Status);
            Assert.All(run.Steps.Skip(1), step => Assert.Equal(StepStatus.Skipped, step.Status));
            Assert.Empty(run.Timeline);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    [DesktopFact]
    public async Task Setup_a_window_too_big_for_the_screen_is_reported_and_the_run_still_plays()
    {
        var list = Invoice(Path.GetTempPath(), new WindowSize(WindowSize.Max, WindowSize.Max)) with { Setup = null };
        list = list.WithSteps([list.Steps[0], new ShotStep("refresh", ShotAction.Click, new Locator("RefreshButton", "Refresh", "Button"))]);

        var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50 }).RunAsync(list);

        Assert.True(run.Succeeded, string.Join("\n", run.Steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}")));
        Assert.Equal(FitStatus.TooSmall, run.Window!.Status);
        Assert.Contains("bigger screen", run.Warning);
        Assert.NotNull(run.Window.Actual);
    }
}
