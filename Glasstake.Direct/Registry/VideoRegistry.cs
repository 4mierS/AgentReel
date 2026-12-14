using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Glasstake.Direct.Registry;

/// <summary>
/// The videos a customer has published, as listed in <c>glasstake.json</c> in their repository: per video the shot
/// list that films it, its baseline and how a new take gets approved and published. <c>glasstake check</c> walks this
/// list on every release. Paths are relative to the registry file. Schema: docs/registry.md.
/// </summary>
public sealed record VideoRegistry
{
    public const string FileName = "glasstake.json";
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>
    /// The app every video plays, unless the command line overrides it. Its path is relative to the registry file.
    /// When missing, each shot list's own app is used.
    /// </summary>
    public RegistryApp? App { get; init; }

    public IReadOnlyList<RegisteredVideo> Videos { get; init; } = [];

    /// <summary>
    /// Full path of the registry file (set by <see cref="Load"/>).
    /// </summary>
    [JsonIgnore]
    public string File { get; init; } = Path.GetFullPath(FileName);

    /// <summary>
    /// The folder relative paths are resolved against.
    /// </summary>
    [JsonIgnore]
    public string Folder => Path.GetDirectoryName(File)!;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) }
    };

    /// <summary>
    /// Loads and validates a registry. <paramref name="path"/> is the file or a folder that holds glasstake.json.
    /// </summary>
    /// <exception cref="FileNotFoundException">No registry there.</exception>
    /// <exception cref="RegistryException">It is not valid JSON or breaks the schema; lists every problem.</exception>
    public static VideoRegistry Load(string path)
    {
        var file = Path.GetFullPath(path);

        if (Directory.Exists(file))
            file = Path.Combine(file, FileName);

        if (!System.IO.File.Exists(file))
            throw new FileNotFoundException($"There is no video registry at '{file}'. Create a {FileName} (see docs/registry.md) or pass its path.", file);

        return Parse(System.IO.File.ReadAllText(file), file);
    }

    /// <param name="file">Where the text came from: relative paths in it are resolved against its folder.</param>
    public static VideoRegistry Parse(string json, string file)
    {
        var name = Path.GetFileName(file);
        VideoRegistry? registry;

        try
        {
            registry = JsonSerializer.Deserialize<VideoRegistry>(json, Json);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line ? $" (line {line + 1})" : "";
            var field = string.IsNullOrEmpty(ex.Path) || ex.Path == "$" ? "" : $" at {ex.Path.TrimStart('$', '.')}";
            throw new RegistryException(file, [$"not valid{field}{where}: {FirstSentence(ex.Message)}"]);
        }

        if (registry == null)
            throw new RegistryException(file, ["the file is empty."]);

        registry = registry with { File = Path.GetFullPath(file) };
        var errors = registry.Validate();

        return errors.Count == 0 ? registry : throw new RegistryException(file, errors);

        static string FirstSentence(string message)
        {
            var end = message.IndexOf(". ", StringComparison.Ordinal);
            return end < 0 ? message : message[..(end + 1)];
        }
    }

    private static readonly Regex IdPattern = new("^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Every schema problem, each prefixed with where it is (<c>videos[1] "export-pdf".shotList: …</c>). Files are not
    /// looked at: a missing shot list breaks only that video, at check time.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (Version != CurrentVersion)
            errors.Add($"version: {Version} is not supported; this Glasstake reads version {CurrentVersion}.");

        Unknowns(errors, "", Unknown);

        if (App != null)
        {
            Unknowns(errors, "app.", App.Unknown);

            if (App.Path != null && string.IsNullOrWhiteSpace(App.Path))
                errors.Add("app.path: must not be empty; leave it out to use each shot list's app.");
        }

        if (Videos == null || Videos.Count == 0)
        {
            errors.Add("videos: the registry lists no videos.");
            return errors;
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < Videos.Count; i++)
        {
            var video = Videos[i];

            if (video == null)
            {
                errors.Add($"videos[{i}]: must be an object.");
                continue;
            }

            var at = string.IsNullOrWhiteSpace(video.Id) ? $"videos[{i}]." : $"videos[{i}] \"{video.Id}\".";

            if (string.IsNullOrWhiteSpace(video.Id))
                errors.Add(at + "id: required.");
            else if (!IdPattern.IsMatch(video.Id))
                errors.Add(at + "id: use letters, digits, '.', '-' and '_' only (it names the video's report folder).");
            else if (!ids.Add(video.Id))
                errors.Add(at + "id: used by another video already.");

            if (string.IsNullOrWhiteSpace(video.ShotList))
                errors.Add(at + "shotList: required (the shot list folder, relative to the registry).");

            if (video.Baseline != null && string.IsNullOrWhiteSpace(video.Baseline))
                errors.Add(at + "baseline: must not be empty; leave it out to use the shot list's baseline folder.");

            if (video.VisualThreshold is { } threshold && (double.IsNaN(threshold) || threshold < 0 || threshold > 100))
                errors.Add(at + "visualThreshold: must be a percentage from 0 to 100.");

            if (video.Approval == ApprovalMode.AutoBelowThreshold && video.VisualThreshold == null)
                errors.Add(at + "approval: \"auto-below-threshold\" needs a visualThreshold.");

            if (!Enum.IsDefined(video.Approval))
                errors.Add(at + "approval: use \"always\" or \"auto-below-threshold\".");

            if (video.Publish != null && string.IsNullOrWhiteSpace(video.Publish.Target))
                errors.Add(at + "publish.target: required when publish is set.");

            for (var m = 0; m < (video.Masks?.Count ?? 0); m++)
            {
                var mask = video.Masks![m];

                if (mask == null)
                    errors.Add(at + $"masks[{m}]: must be an object.");
                else
                {
                    Unknowns(errors, at + $"masks[{m}].", mask.Unknown);

                    if (mask.ToVisual().Problem() is { } problem)
                        errors.Add(at + $"masks[{m}]: {problem}.");
                }
            }

            Unknowns(errors, at, video.Unknown);
        }

        return errors;
    }

    private static void Unknowns(List<string> errors, string at, Dictionary<string, JsonElement>? unknown)
    {
        foreach (var key in unknown?.Keys ?? Enumerable.Empty<string>())
            errors.Add($"{at}{key}: unknown property (check the spelling; the schema is in docs/registry.md).");
    }

    /// <summary>
    /// A path from the registry, made absolute against the registry's folder.
    /// </summary>
    public string Resolve(string path) => Path.GetFullPath(Path.Combine(Folder, path));

    public string ShotListFolder(RegisteredVideo video) => Resolve(video.ShotList);

    /// <summary>
    /// The video's baseline folder: <c>baseline</c> if set, else the shot list folder's <c>baseline/</c>.
    /// </summary>
    public string BaselineFolder(RegisteredVideo video) =>
        video.Baseline != null ? Resolve(video.Baseline) : Path.Combine(ShotListFolder(video), ShotListStore.BaselineFolder);

    /// <summary>
    /// The shot list with the registry's app (if any) in place of its own.
    /// </summary>
    public ShotList WithApp(ShotList list) => App == null ? list : list with
    {
        App = list.App with
        {
            Path = App.Path == null ? list.App.Path : Resolve(App.Path),
            Arguments = App.Arguments ?? list.App.Arguments,
            WindowTitle = App.WindowTitle ?? list.App.WindowTitle
        }
    };
}

/// <param name="Path">The app's exe, relative to the registry file.</param>
public sealed record RegistryApp(string? Path = null, string? Arguments = null, string? WindowTitle = null)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }
}

/// <summary>
/// One published video.
/// </summary>
/// <param name="Id">Stable id: names the report folder and links check results, approvals and publishing.</param>
/// <param name="ShotList">The shot list folder (shotlist.json, edits.json, baseline/), relative to the registry.</param>
/// <param name="Baseline">The published take's baseline folder; default <c>&lt;shotList&gt;/baseline</c>.</param>
/// <param name="AppVersion">The app version the published take shows.</param>
/// <param name="PublishedAt">When the published take went online.</param>
/// <param name="Publish">Where it is published (package C).</param>
/// <param name="Approval">Who approves a new take: always a person (default), or automatically when the visual drift stays below <paramref name="VisualThreshold"/>.</param>
/// <param name="VisualThreshold">Percentage of a step frame that may change before the step counts as changed (visual drift).</param>
/// <param name="Masks">Areas the visual compare ignores (clocks, user names).</param>
/// <param name="BlockRelease">When true, a video that needs a person should block the release (default: never).</param>
public sealed record RegisteredVideo(
    string Id,
    string ShotList,
    string? Title = null,
    string? Baseline = null,
    string? AppVersion = null,
    DateTimeOffset? PublishedAt = null,
    PublishTarget? Publish = null,
    ApprovalMode Approval = ApprovalMode.Always,
    double? VisualThreshold = null,
    IReadOnlyList<RegistryMask>? Masks = null,
    bool BlockRelease = false)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? Id : Title;
}

/// <summary>
/// Where a video is published. Only <c>target</c> is required here; the publishing adapters (package C) read
/// <c>path</c> and any other settings of their own, which are kept as they are.
/// </summary>
/// <param name="Target">The adapter, e.g. <c>docs-repo</c>.</param>
/// <param name="Path">Where the files go in the target, e.g. <c>docs/videos/export.mp4</c>.</param>
public sealed record PublishTarget(string Target, string? Path = null)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Settings { get; init; }
}

public enum ApprovalMode
{
    Always,
    AutoBelowThreshold
}

/// <summary>
/// An area the visual compare ignores: a box in pixels of the step frame, or an element by locator that the mask
/// follows when the layout moves (<see cref="Element"/>).
/// </summary>
/// <param name="Step">Only for this step; all steps when missing.</param>
public sealed record RegistryMask(int X, int Y, int Width, int Height, string? Step = null)
{
    /// <summary>
    /// The element to mask, in the shape of a shot list target; x, y, width and height are left out then.
    /// </summary>
    public Locator? Element { get; init; }

    /// <summary>
    /// Pixels around the element (negative: inside it).
    /// </summary>
    public int Padding { get; init; }

    /// <summary>
    /// What it hides, for the report.
    /// </summary>
    public string? Name { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }

    public Visual.VisualMask ToVisual() => new(X, Y, Width, Height, Step, Name) { Element = Element, Padding = Padding };
}

/// <summary>
/// A registry that cannot be used, with every problem found.
/// </summary>
public sealed class RegistryException(string file, IReadOnlyList<string> errors)
    : Exception($"{System.IO.Path.GetFileName(file)} is not valid:" + string.Concat(errors.Select(s => "\n  - " + s)))
{
    public string File { get; } = file;

    public IReadOnlyList<string> Errors { get; } = errors;
}
