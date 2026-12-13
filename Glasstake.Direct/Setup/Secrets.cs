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
