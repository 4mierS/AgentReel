using System.Diagnostics;
using System.IO;

namespace Glasstake.Direct.Registry;

/// <summary>
/// The version of the build a check plays, so check.md and the pull request say which release a re-shot take shows
/// ("1.0.0 → 1.1.0" with the registry's <c>appVersion</c>, the version of the published take).
/// </summary>
public static class AppVersions
{
    /// <summary>
    /// Set by a release pipeline that knows its version better than the exe does (or whose app has none).
    /// </summary>
    public const string Variable = "GLASSTAKE_APP_VERSION";

    /// <summary>
    /// <see cref="Variable"/>, else the product version of the app the shot list launches (else its file version);
    /// null when none is known (the list attaches to a running window, the exe has no version).
    /// </summary>
    public static string? Of(ShotList list, Func<string, string?>? environment = null)
    {
        var given = (environment ?? Environment.GetEnvironmentVariable)(Variable);
        return !string.IsNullOrWhiteSpace(given) ? given.Trim() : FromFile(list.App.Path);
    }

    /// <summary>
    /// The product version of a file (without "+build metadata"), else its file version; null for none or 0.0.0.0.
    /// </summary>
    public static string? FromFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return Clean(info.ProductVersion) ?? Clean(info.FileVersion);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// "1.2.0+abc123" → "1.2.0"; empty and all-zero versions → null.
    /// </summary>
    public static string? Clean(string? version)
    {
        var text = version?.Split('+')[0].Trim();

        if (string.IsNullOrEmpty(text) || text.Trim('0', '.', ',', ' ').Length == 0)
            return null;

        return text;
    }
}
