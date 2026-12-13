using System.IO;
using Glasstake.Direct.Setup;
using Xunit;

namespace Glasstake.Direct.Tests;

/// <summary>
/// Amir's rule for secrets (B4): <c>${env:NAME}</c> only in the setup and in the text a filmed step types into a
/// password field. Anything else is refused when the shot list is loaded. No desktop needed except the last test.
/// </summary>
public class SecretRulesTests
{
    private static ShotList List(params ShotStep[] steps) => new()
    {
        Name = "sign-in",
        App = new AppTarget("App.exe", null, "Invoices"),
        Steps = [new ShotStep("open", ShotAction.Launch), .. steps]
    };

    private static string Refused(ShotList list) => Assert.Throws<InvalidDataException>(list.Validate).Message;

    [Theory]
    [InlineData("PasswordBox", null, null)]
    [InlineData(null, "Password", null)]
    [InlineData(null, "Kennwort:", null)]
    [InlineData(null, "Passwort", null)]
    [InlineData("txtPwd", null, null)]
    [InlineData("LoginField", null, "PasswordBox")]
    [InlineData(null, "Passphrase", null)]
    public void Secret_may_be_typed_into_a_password_field_of_a_filmed_step(string? id, string? name, string? className)
    {
        List(new ShotStep("pw", ShotAction.Type, new Locator(id, name, "Edit", className), "${env:APP_TEST_PASSWORD}")).Validate();
    }

    [Fact]
    public void Secret_password_field_is_also_recognized_from_the_baseline_snapshot()
    {
        var snapshot = new ElementSnapshot("Field3", null, "Edit", "PasswordBox", ["Window"], new Box(0, 0, 10, 10), "Sign in");
        List(new ShotStep("pw", ShotAction.Type, new Locator("Field3", Snapshot: snapshot), "${env:APP_TEST_PASSWORD}")).Validate();
    }

    [Fact]
    public void Secret_typed_into_a_plain_field_of_a_filmed_step_is_refused()
    {
        var message = Refused(List(new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit"), "${env:CUSTOMER}")));

        Assert.Contains("step 'customer' text", message);
        Assert.Contains("password field", message);
        Assert.Contains("setup", message);

        //Token, API key and PIN fields are often plain text boxes: allowed in the setup only.
        Refused(List(new ShotStep("token", ShotAction.Type, new Locator("ApiTokenBox"), "${env:TOKEN}")));
        Refused(List(new ShotStep("pin", ShotAction.Type, new Locator(Name: "PIN"), "${env:PIN}")));

        //Part of the text is enough.
        Refused(List(new ShotStep("user", ShotAction.Type, new Locator("UserBox"), "user-${env:SUFFIX}")));
    }

    [Theory]
    [InlineData(ShotAction.Keys)]
    [InlineData(ShotAction.Select)]
    public void Secret_in_keys_or_select_of_a_filmed_step_is_refused(ShotAction action)
    {
        var message = Refused(List(new ShotStep("x", action, new Locator("PasswordBox"), "${env:APP_TEST_PASSWORD}")));
        Assert.Contains($"this is a {action.ToString().ToLowerInvariant()} step", message);
    }

    [Fact]
    public void Secret_anywhere_else_is_refused()
    {
        var password = new Locator("PasswordBox");

        Assert.Contains("step 'pw' caption", Refused(List(new ShotStep("pw", ShotAction.Type, password, "${env:P}", Caption: "Type ${env:P}"))));
        Assert.Contains("step 'c' target", Refused(List(new ShotStep("c", ShotAction.Click, new Locator(Name: "${env:BUTTON}")))));
        Assert.Contains("step 'c' expect.appears", Refused(List(new ShotStep("c", ShotAction.Click, new Locator("Ok"), Expect: new Expectation(new Locator(Window: "${env:W}"))))));
        Assert.Contains("step 'c' expect.windowTitle", Refused(List(new ShotStep("c", ShotAction.Click, new Locator("Ok"), Expect: new Expectation(WindowTitle: "${env:W}")))));
        Assert.Contains("app.arguments", Refused(List() with { App = new AppTarget("App.exe", "--key ${env:KEY}") }));
        Assert.Contains("app.path", Refused(List() with { App = new AppTarget("${env:APP}") }));
        Assert.Contains("app.windowTitle", Refused(List() with { App = new AppTarget(null, null, "${env:TITLE}") }));
        Assert.Contains("description", Refused(List() with { Description = "for ${env:USER}" }));

        //Every place is listed at once.
        var all = Refused(List(new ShotStep("a", ShotAction.Type, new Locator("UserBox"), "${env:U}"), new ShotStep("b", ShotAction.Click, new Locator("Ok"), Caption: "${env:C}")));
        Assert.Contains("step 'a' text", all);
        Assert.Contains("step 'b' caption", all);
    }

    [Fact]
    public void Secret_in_the_setup_is_allowed_in_commands_and_step_texts_only()
    {
        var setup = new ShotSetup(
            [new SetupCommand("seed", "seed.cmd", "--db ${env:APP_DB_KEY}", "${env:WORK}"), new SetupCommand(Delete: @"C:\data\${env:TENANT}")],
            [
                new ShotStep("user", ShotAction.Type, new Locator("UserBox"), "${env:APP_TEST_USER}"),
                new ShotStep("token", ShotAction.Type, new Locator("ApiTokenBox"), "${env:TOKEN}"),
                new ShotStep("keys", ShotAction.Keys, new Locator("PinPad"), "${env:PIN}")
            ]);

        (List() with { Setup = setup }).Validate();

        var caption = setup with { Steps = [new ShotStep("user", ShotAction.Type, new Locator("UserBox"), "${env:U}", Caption: "as ${env:U}")] };
        Assert.Contains("setup step 'user' caption", Refused(List() with { Setup = caption }));

        var target = setup with { Steps = [new ShotStep("user", ShotAction.Type, new Locator("${env:ID}"), "x")] };
        Assert.Contains("setup step 'user' target", Refused(List() with { Setup = target }));
    }

    [Fact]
    public void Secret_rule_applies_when_a_shot_list_is_loaded_from_its_file()
    {
        var json = """
            {
              "name": "sign-in",
              "app": { "path": "App.exe" },
              "steps": [
                { "id": "open", "action": "launch" },
                { "id": "customer", "action": "type", "target": { "automationId": "CustomerBox" }, "text": "${env:CUSTOMER}" }
              ]
            }
            """;

        var message = Assert.Throws<InvalidDataException>(() => ShotList.FromJson(json)).Message;
        Assert.Contains("Secrets (${env:NAME}) are only allowed", message);
        Assert.Contains("step 'customer' text", message);

        //Lists without secrets and the existing sign-in pattern still load.
        ShotList.FromJson(json.Replace("${env:CUSTOMER}", "Acme Corp"));
        ShotList.FromJson(json.Replace("CustomerBox", "PasswordBox"));
    }

    [Fact]
    public void Secret_player_refuses_to_type_into_a_field_that_is_not_a_password_field()
    {
        Assert.Null(SecretRules.CannotType(true, "Edit \"Password\""));

        var refused = SecretRules.CannotType(false, "Edit \"Customer\"");
        Assert.Contains("Edit \"Customer\"", refused);
        Assert.Contains("not a password field", refused);
    }
}

/// <summary>
/// The player's own check on the live element: a locator that looks like a password field (by its class name) but
/// finds the sample app's plain customer box. The secret must not be typed.
/// </summary>
[Collection("Desktop")]
public class SecretRulesSampleAppTests
{
    private const string Variable = "GLASSTAKE_TEST_NOT_A_PASSWORD";

    [DesktopFact]
    public async Task Secret_is_not_typed_into_a_plain_field_even_when_the_locator_looks_like_a_password_field()
    {
        var app = Path.Combine(AppContext.BaseDirectory, "Glasstake.Direct.SampleApp.exe");
        var list = new ShotList
        {
            Name = "secret-guard",
            App = new AppTarget(app, null, "Glasstake Sample"),
            Steps =
            [
                new ShotStep("open", ShotAction.Launch),
                new ShotStep("customer", ShotAction.Type, new Locator("CustomerBox", ControlType: "Edit", ClassName: "PasswordBox"), "${env:" + Variable + "}")
            ]
        };

        Environment.SetEnvironmentVariable(Variable, "Hunter Two");

        try
        {
            var run = await new ShotPlayer(new ShotRunOptions { StepDelayMs = 50 }).RunAsync(list);
            var step = run.Steps.Single(s => s.StepId == "customer");

            Assert.Equal(StepStatus.Failed, step.Status);
            Assert.Contains("not a password field", step.Error);
            Assert.DoesNotContain("Hunter Two", step.Error);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }
    }
}
