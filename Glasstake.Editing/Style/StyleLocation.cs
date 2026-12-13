using Glasstake.Core;
using Glasstake.Direct;
using Glasstake.Editing.Shots;

namespace Glasstake.Editing.Style;

/// <summary>
/// Where the look of a recording is kept: with its shot list when it was filmed from one (every take and version of
/// the shot list shares it, also after a re-shoot), else in the folder of the original recording of its edit chain
/// (every edit of a hand recording shares it).
/// </summary>
/// <param name="Folder">The folder that holds (or would hold) style.json.</param>
/// <param name="ShotList">The shot list's name, null for a hand recording.</param>
public sealed record StyleLocation(string Folder, string? ShotList)
{
    public static StyleLocation Of(Recording recording)
    {
        if (Takes.Of(recording) is { } take)
            return ForShotList(take.Take.ShotList);

        if (ReviewFiles.ReadEdit(recording.Folder)?.OriginalId is { Length: > 0 } originalId)
        {
            var original = RecordingStore.FolderOf(originalId);

            if (System.IO.Directory.Exists(original))
                return new StyleLocation(original, null);
        }

        return new StyleLocation(recording.Folder, null);
    }

    public static StyleLocation ForShotList(string name, ShotListStore? store = null) => new((store ?? new ShotListStore()).FolderOf(name), name);

    public VideoStyle? Load() => VideoStyle.Load(Folder);

    public void Save(VideoStyle style) => style.Save(Folder);

    public bool Delete() => VideoStyle.Delete(Folder);
}
