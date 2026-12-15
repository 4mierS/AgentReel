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

    /// <summary>
    /// The brand this video uses: the one its style.json names, else the user's default brand; null for none.
    /// </summary>
    public Brand? Brand() => Brands.Load(VideoStyle.BrandOf(Folder) ?? Brands.DefaultName, Folder);

    /// <summary>
    /// The look to start from when a video has none yet: the default brand's look (named in it, so later brand changes
    /// reach it), else Glasstake's default look.
    /// </summary>
    public VideoStyle NewStyle() =>
        Brands.Load(Brands.DefaultName) is { Look: { } look } ? look with { Brand = Brands.DefaultName } : VideoStyle.Default;

    /// <summary>
    /// The overlay defaults of the brand <paramref name="recording"/> uses; null for none (Glasstake's defaults).
    /// Never throws: a broken brand or style file counts as none.
    /// </summary>
    public static OverlayStyle? OverlaysOf(Recording recording)
    {
        try
        {
            return Of(recording).Brand()?.Overlays;
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The overlay defaults of the brand shot list <paramref name="shotList"/> uses.
    /// </summary>
    public static OverlayStyle? OverlaysOfShotList(string shotList, ShotListStore? store = null)
    {
        try
        {
            return ForShotList(shotList, store).Brand()?.Overlays;
        }
        catch (Exception ex) when (ex is ArgumentException or System.IO.IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
