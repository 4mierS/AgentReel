using System.IO;

namespace Glasstake.Direct.Registry;

/// <summary>
/// Runs every check on every registered video, one after the other (they share the desktop), and classifies each
/// video. A video that cannot be checked is marked broken; the others are still checked.
/// </summary>
/// <param name="checks">The checks to run on each video, in order (today: <see cref="StructuralCheck"/>).</param>
public sealed class RegistryCheck(IReadOnlyList<IVideoCheck> checks)
{
    /// <summary>
    /// Applied to each shot list after the registry's app, e.g. the command line's <c>--app</c>.
    /// </summary>
    public Func<ShotList, ShotList>? Prepare { get; init; }

    /// <summary>
    /// The version of the build a video's shot list plays (its prepared app); default <see cref="AppVersions.Of"/>.
    /// Shown next to the registry's <c>appVersion</c> (the published take's) as "1.0.0 → 1.1.0".
    /// </summary>
    public Func<ShotList, string?>? Version { get; init; }

    /// <summary>
    /// Called before each video is checked (progress output).
    /// </summary>
    public Action<RegisteredVideo>? Starting { get; init; }

    /// <param name="output">The check's folder; each video gets its own subfolder named by its id.</param>
    /// <param name="only">Check just these ids (all when null or empty).</param>
    public async Task<CheckResult> RunAsync(VideoRegistry registry, string output, IReadOnlyCollection<string>? only = null, CancellationToken token = default)
    {
        Directory.CreateDirectory(output);

        var videos = registry.Videos.Where(w => only == null || only.Count == 0 || only.Contains(w.Id, StringComparer.OrdinalIgnoreCase)).ToList();

        if (only is { Count: > 0 })
        {
            var unknown = only.Where(w => !registry.Videos.Any(a => string.Equals(a.Id, w, StringComparison.OrdinalIgnoreCase))).ToList();

            if (unknown.Count > 0)
                throw new ArgumentException($"The registry has no video {string.Join(", ", unknown.Select(s => $"'{s}'"))}.");
        }

        var results = new List<VideoResult>();

        foreach (var video in videos)
        {
            token.ThrowIfCancellationRequested();
            Starting?.Invoke(video);
            results.Add(await CheckAsync(registry, video, output, token));
        }

        return new CheckResult(registry.File, DateTime.Now, results);
    }

    private async Task<VideoResult> CheckAsync(VideoRegistry registry, RegisteredVideo video, string output, CancellationToken token)
    {
        var reasons = new List<CheckReason>();
        var reports = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<string>();

        string? version = null;

        VideoResult Result() => new(video.Id, video.Title, CheckResult.Classify(reasons), reasons, reports, warnings, video.BlockRelease, null, version, video.AppVersion);

        var folder = registry.ShotListFolder(video);
        var baseline = registry.BaselineFolder(video);
        ShotList list;

        try
        {
            //Element masks must be known while the app plays, so their bounds are saved with every step frame.
            list = VisualCheck.WithMasks(Load(registry, folder), video);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or UnauthorizedAccessException)
        {
            reasons.Add(new CheckReason("registry", VideoStatus.Broken, "shot-list", $"The shot list in '{video.ShotList}' cannot be read: {ex.Message}"));
            return Result();
        }

        if (video.Baseline != null && !Directory.Exists(baseline))
        {
            reasons.Add(new CheckReason("registry", VideoStatus.Broken, "no-baseline", $"The baseline folder '{video.Baseline}' does not exist."));
            return Result();
        }

        version = VersionOf(list);
        var videoOut = Path.Combine(output, video.Id);
        Directory.CreateDirectory(videoOut);
        var context = new VideoCheckContext(registry, video, list, folder, baseline, videoOut);

        foreach (var check in checks)
        {
            try
            {
                var outcome = await check.CheckAsync(context, token);
                reasons.AddRange(outcome.Reasons);

                if (outcome.Report != null && File.Exists(outcome.Report))
                    reports[check.Source] = Path.GetRelativePath(output, outcome.Report).Replace('\\', '/');

                if (outcome.Warning != null)
                    warnings.Add(outcome.Warning);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reasons.Add(new CheckReason(check.Source, VideoStatus.Broken, "error", $"The check could not run: {ex.Message}"));
            }
        }

        return Result();
    }

    private string? VersionOf(ShotList list)
    {
        try
        {
            return (Version ?? (l => AppVersions.Of(l)))(list);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The video's shot list as the check plays it: the registry's app, then <see cref="Prepare"/>.
    /// </summary>
    public ShotList Load(VideoRegistry registry, string shotListFolder)
    {
        if (!File.Exists(Path.Combine(shotListFolder, ShotList.FileName)))
            throw new FileNotFoundException($"there is no {ShotList.FileName} in '{shotListFolder}'.");

        var list = registry.WithApp(ShotList.Load(shotListFolder));
        return Prepare == null ? list : Prepare(list);
    }
}
