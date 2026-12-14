using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glasstake.Direct.Visual;

/// <summary>
/// One step's frame: the whole app window right after the step's action, once the UI settled.
/// </summary>
/// <param name="StepId">The shot list step.</param>
/// <param name="File">PNG file name, relative to the steps folder.</param>
/// <param name="Width">Frame width in pixels.</param>
/// <param name="Height">Frame height in pixels.</param>
/// <param name="TimeMs">When the frame was taken, in milliseconds since the run started.</param>
public sealed record StepFrame(string StepId, string File, int Width, int Height, long TimeMs)
{
    /// <summary>
    /// Where the elements of the element masks that apply to the step were in this frame (<see cref="ElementMasks"/>);
    /// null when no element mask applied. Older steps.json files have none.
    /// </summary>
    public IReadOnlyList<MaskElement>? Elements { get; init; }
}

/// <summary>
/// Per-step frames of a played or filmed run, in the shared format: <c>&lt;folder&gt;/steps/&lt;step-id&gt;.png</c> plus
/// <c>&lt;folder&gt;/steps/steps.json</c> (<c>[{ "stepId", "file", "width", "height", "timeMs", "elements"? }]</c>;
/// <c>elements</c> lists the bounds of element masks as <c>{ "mask", "bounds"?, "note"? }</c>). A baseline keeps
/// them in <c>baseline/steps/</c>, a drift check in its run folder's <c>steps/</c>; <see cref="VisualDrift"/> compares two
/// such sets step by step.
/// </summary>
public sealed class StepFrames
{
    public const string FolderName = "steps";
    public const string IndexFile = "steps.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    private readonly List<StepFrame> _frames = [];

    /// <param name="folder">The folder that holds (or will hold) the <c>steps/</c> subfolder, e.g. a shot list's
    /// <c>baseline/</c> or a run folder.</param>
    public StepFrames(string folder)
    {
        Folder = Path.Combine(folder, FolderName);
    }

    /// <summary>
    /// The <c>steps/</c> folder itself.
    /// </summary>
    public string Folder { get; }

    public IReadOnlyList<StepFrame> Frames => _frames;

    public StepFrame? this[string stepId] => _frames.LastOrDefault(f => string.Equals(f.StepId, stepId, StringComparison.Ordinal));

    /// <summary>
    /// The baseline frames of a shot list: <c>&lt;shot list folder&gt;/baseline/steps/</c>.
    /// </summary>
    public static StepFrames BaselineOf(string shotListFolder) => new(Path.Combine(shotListFolder, ShotListStore.BaselineFolder));

    /// <summary>
    /// True when <paramref name="folder"/> has a <c>steps/steps.json</c>.
    /// </summary>
    public static bool Exist(string folder) => File.Exists(Path.Combine(folder, FolderName, IndexFile));

    /// <summary>
    /// Reads <c>steps/steps.json</c> under <paramref name="folder"/>; empty when there is none.
    /// </summary>
    public static StepFrames Load(string folder)
    {
        var frames = new StepFrames(folder);
        var index = Path.Combine(frames.Folder, IndexFile);

        if (File.Exists(index))
            frames._frames.AddRange(JsonSerializer.Deserialize<List<StepFrame>>(File.ReadAllText(index), Json) ?? []);

        return frames;
    }

    /// <summary>
    /// Clears the <c>steps/</c> folder, so frames of steps that were removed from the list do not linger.
    /// </summary>
    public void Reset()
    {
        if (Directory.Exists(Folder))
            Directory.Delete(Folder, true);

        _frames.Clear();
    }

    /// <summary>
    /// Saves a step's frame as <c>&lt;step-id&gt;.png</c> and updates steps.json (a step played twice keeps the last).
    /// </summary>
    /// <param name="elements">The bounds of the step's element masks in this frame, if any applied.</param>
    public StepFrame Add(string stepId, Picture frame, long timeMs, IReadOnlyList<MaskElement>? elements = null)
    {
        var name = FileNameOf(stepId);
        frame.Save(Path.Combine(Folder, name));

        _frames.RemoveAll(r => string.Equals(r.StepId, stepId, StringComparison.Ordinal));
        var entry = new StepFrame(stepId, name, frame.Width, frame.Height, timeMs) { Elements = elements is { Count: > 0 } ? elements : null };
        _frames.Add(entry);
        SaveIndex();
        return entry;
    }

    public Picture Read(StepFrame frame) => Picture.Load(PathOf(frame));

    public string PathOf(StepFrame frame) => Path.Combine(Folder, frame.File);

    public void SaveIndex()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, IndexFile), JsonSerializer.Serialize(_frames, Json));
    }

    /// <summary>
    /// A file name for a step id (characters a file name cannot hold become '_').
    /// </summary>
    public static string FileNameOf(string stepId) => string.Concat(stepId.Select(s => Path.GetInvalidFileNameChars().Contains(s) ? '_' : s)) + ".png";
}
