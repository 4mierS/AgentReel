using System.Text.RegularExpressions;

namespace Glasstake.Direct.Setup;

/// <summary>
/// Secrets of a shot list (test account passwords, database keys) come only from environment variables, referenced by
/// name as <c>${env:APP_TEST_PASSWORD}</c>. The shot list stores the reference, never the value. This class resolves
/// references while a run plays and remembers every value it handed out, so anything the run writes (run.json, drift
/// reports, errors, command output) can be masked with <see cref="Mask"/>. Step texts shown to people (captions, guide
/// steps, the approval window) hide the reference itself with <see cref="Hide"/>.
/// </summary>
public sealed partial class Secrets(Func<string, string?>? lookup = null)
{
    /// <summary>
    /// What a secret value is replaced with in anything written or shown.
    /// </summary>
    public const string Masked = "•••";

    private const string Prefix = "${env:";

    private readonly Func<string, string?> _lookup = lookup ?? Environment.GetEnvironmentVariable;
    private readonly HashSet<string> _values = new(StringComparer.Ordinal);

    [GeneratedRegex(@"\$\{env:([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Reference();

    /// <summary>
    /// True when the text references an environment variable.
    /// </summary>
    public static bool HasReference(string? text) => text != null && text.Contains(Prefix, StringComparison.Ordinal);

    /// <summary>
    /// The variable names the text references, in order, without repeats.
    /// </summary>
    public static IReadOnlyList<string> Names(string? text) =>
        text == null ? [] : Reference().Matches(text).Select(s => s.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// Null when every <c>${env:</c> in the text is a complete reference; else the reason, for validation.
    /// </summary>
    public static string? Malformed(string? text)
    {
        if (!HasReference(text))
            return null;

        var rest = Reference().Replace(text!, "");
        return rest.Contains(Prefix, StringComparison.Ordinal) ? "a secret reference must look like ${env:NAME} (letters, digits and _; not starting with a digit)" : null;
    }

    /// <summary>
    /// The text with every reference shown as <see cref="Masked"/>: for captions, guides and step descriptions, which
    /// people read and which must not even hint at the variable.
    /// </summary>
    public static string? Hide(string? text) => HasReference(text) ? Reference().Replace(text!, Masked) : text;

    /// <summary>
    /// Whether any value was handed out by this instance (then outputs need <see cref="Mask"/>).
    /// </summary>
    public bool Any => _values.Count > 0;

    /// <summary>
    /// The text with every reference replaced by its environment variable's value. A missing variable fails with its
    /// name (never a value), so a pipeline log says which secret to configure.
    /// </summary>
    /// <exception cref="SetupException">A referenced variable is not set.</exception>
    public string Resolve(string text)
    {
        if (!HasReference(text))
            return text;

        var missing = Names(text).Where(w => string.IsNullOrEmpty(_lookup(w))).ToList();

        if (missing.Count > 0)
            throw new SetupException($"The environment variable{(missing.Count == 1 ? "" : "s")} {string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} not set. Secrets of a shot list come only from the environment (the pipeline's secret store).");

        return Reference().Replace(text, match =>
        {
            var value = _lookup(match.Groups[1].Value)!;
            _values.Add(value);
            return value;
        });
    }

    /// <summary>
    /// The text with every value this instance resolved replaced by <see cref="Masked"/>, longest first so a value that
    /// contains another is masked whole.
    /// </summary>
    public string? Mask(string? text)
    {
        if (string.IsNullOrEmpty(text) || _values.Count == 0)
            return text;

        foreach (var value in _values.OrderByDescending(o => o.Length))
            text = text.Replace(value, Masked, StringComparison.Ordinal);

        return text;
    }
}

/// <summary>
/// The setup of a shot list could not run: a missing secret, a command that failed, a path that may not be deleted.
/// It is an <see cref="InvalidOperationException"/>, so the player reports it like any other failed step.
/// </summary>
public sealed class SetupException(string message) : InvalidOperationException(message);

/// <summary>
/// Where a shot list may use secret references (Amir's rule, 2026-12-13): <c>${env:NAME}</c> only in the setup (setup
/// commands, and the text a setup step types or sends) and in the text a filmed <c>type</c> step types into a password
/// field, which shows dots instead of the value. Anywhere else the value would end up in the video, a caption, a guide
/// or a window title, or the reference would never be resolved, so the shot list is refused when it is loaded.
/// <para>A password field is recognized from its locator here (automation id, name or class name such as
/// <c>PasswordBox</c>); the player checks again on the live element (UI Automation's IsPassword) before it types.</para>
/// </summary>
public static class SecretRules
{
    /// <summary>
    /// Words in a locator that mark a password field. Narrower than the setup's list (token, API key, PIN fields are
    /// often plain text boxes that would show the value on screen).
    /// </summary>
    private static readonly HashSet<string> PasswordWords = new(StringComparer.OrdinalIgnoreCase) { "password", "passwort", "kennwort", "passphrase", "passcode", "pwd" };

    /// <summary>
    /// True when the locator names a password field (by automation id, name or class name, or the same of its
    /// baseline snapshot).
    /// </summary>
    public static bool IsPasswordField(Locator? target)
    {
        if (target == null)
            return false;

        var texts = new[] { target.AutomationId, target.Name, target.ClassName, target.Snapshot?.AutomationId, target.Snapshot?.Name, target.Snapshot?.ClassName };
        return texts.SelectMany(SetupRules.Words).Any(PasswordWords.Contains);
    }

    /// <summary>
    /// Every place in the list that uses a secret reference where it is not allowed, as "where: why" texts. Empty when
    /// the list follows the rule.
    /// </summary>
    public static IReadOnlyList<string> Refused(ShotList list)
    {
        var refused = new List<string>();

        void Field(string where, string? text)
        {
            if (Secrets.HasReference(text))
                refused.Add(where);
        }

        Field("name", list.Name);
        Field("description", list.Description);
        Field("app.path", list.App.Path);
        Field("app.arguments", list.App.Arguments);
        Field("app.windowTitle", list.App.WindowTitle);

        foreach (var step in list.Steps)
        {
            Fields($"step '{step.Id}'", step);

            if (Secrets.HasReference(step.Text) && !(step.Action == ShotAction.Type && IsPasswordField(step.Target)))
                refused.Add($"step '{step.Id}' text (a filmed step may type a secret only into a password field" +
                            (step.Action == ShotAction.Type ? "; its target does not look like one" : $"; this is a {step.Action.ToString().ToLowerInvariant()} step") + ")");
        }

        //Setup steps are not filmed: their text may use secrets, nothing else of them is resolved.
        foreach (var step in list.Setup?.Steps ?? [])
            Fields($"setup step '{step.Id}'", step);

        return refused;

        void Fields(string at, ShotStep step)
        {
            Field($"{at} caption", step.Caption);
            Locate($"{at} target", step.Target);
            Locate($"{at} expect.appears", step.Expect?.Appears);
            Field($"{at} expect.windowTitle", step.Expect?.WindowTitle);
        }

        void Locate(string at, Locator? target)
        {
            if (target != null && new[] { target.AutomationId, target.Name, target.ControlType, target.ClassName, target.Window }.Any(Secrets.HasReference))
                refused.Add(at);
        }
    }

    /// <summary>
    /// The error for a list that breaks the rule, or null.
    /// </summary>
    public static string? Problem(ShotList list)
    {
        var refused = Refused(list);

        return refused.Count == 0
            ? null
            : $"Secrets (${{env:NAME}}) are only allowed in \"setup\" (commands and the text of setup steps) and in the text a filmed \"type\" step types into a password field. Refused: {string.Join("; ", refused)}. " +
              "Move the sign-in into the setup, or type the secret into the password field only.";
    }

    /// <summary>
    /// The player's last check before typing a secret into a filmed step's element: null when it may, else why not.
    /// </summary>
    public static string? CannotType(bool isPasswordField, string element) => isPasswordField
        ? null
        : $"Refused to type a secret into {element}: it is not a password field, so the video would show the value. Type secrets in \"setup\" steps, or only into password fields.";
}
