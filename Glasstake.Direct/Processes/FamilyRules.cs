namespace Glasstake.Direct.Processes;

/// <summary>
/// A running process as the family rules see it.
/// </summary>
/// <param name="Started">Creation time (UTC); null when Windows did not tell (access denied).</param>
/// <param name="ImagePath">Full path of its executable; null when Windows did not tell.</param>
public sealed record ProcessInfo(int Id, int ParentId, DateTime? Started, string? ImagePath);

/// <summary>
/// Which processes belong to an app: the process Glasstake launched or attached to, and the helpers it started itself.
/// Pure functions, so the rules are testable without Windows.
/// </summary>
/// <remarks>
/// Real apps show some dialogs from a second process: 7-Zip File Manager (7zFM.exe) runs its benchmark and its
/// archive operations in 7zG.exe. A shot list must find their windows, and the run must close them afterwards, or the
/// leftover processes lock the app's folder against an update (docs/dogfood.md, F6 and F10).
/// </remarks>
public static class FamilyRules
{
    /// <summary>
    /// The family of <paramref name="root"/> in a process table: the root, then its descendants (children, their
    /// children, ...) that
    /// <list type="bullet">
    /// <item>started after their parent (a parent id can be a reused id of a process that ended long ago), and</item>
    /// <item>run an executable from the root's folder or below (the app's own helpers; not a browser, an editor or a
    /// console host the app happened to start, which a cleanup must never kill).</item>
    /// </list>
    /// A descendant whose start or path Windows would not tell is left out, and so are its own children.
    /// </summary>
    /// <param name="details">Start time and path of a process id from the table; called only for candidates, since
    /// asking Windows costs a process handle each.</param>
    public static IReadOnlyList<ProcessInfo> Members(ProcessInfo root, IEnumerable<(int Id, int ParentId)> table, Func<int, ProcessInfo?> details)
    {
        var children = table.Where(w => w.Id != w.ParentId && w.Id != 0).ToLookup(l => l.ParentId, l => l.Id);
        var members = new List<ProcessInfo> { root };
        var seen = new HashSet<int> { root.Id };
        var queue = new Queue<ProcessInfo>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();

            foreach (var id in children[parent.Id])
            {
                if (!seen.Add(id) || details(id) is not { } child)
                    continue;

                if (!StartedAfter(child, parent) || !SameApp(root.ImagePath, child.ImagePath))
                    continue;

                members.Add(child);
                queue.Enqueue(child);
            }
        }

        return members;
    }

    /// <summary>
    /// True when <paramref name="child"/> can be a child of <paramref name="parent"/>: it was started at or after it.
    /// Unknown times are not trusted.
    /// </summary>
    public static bool StartedAfter(ProcessInfo child, ProcessInfo parent) =>
        child.Started is { } started && parent.Started is { } parentStarted && started >= parentStarted;

    /// <summary>
    /// True when <paramref name="childImage"/> lies in the folder of <paramref name="rootImage"/> or below it.
    /// </summary>
    public static bool SameApp(string? rootImage, string? childImage)
    {
        if (string.IsNullOrEmpty(rootImage) || string.IsNullOrEmpty(childImage))
            return false;

        var folder = FolderOf(rootImage);
        var child = FolderOf(childImage);

        return folder.Length > 0 && (string.Equals(child, folder, StringComparison.OrdinalIgnoreCase) ||
                                     child.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The folder of a Windows path, with forward slashes turned into backslashes and no trailing separator.
    /// Written by hand rather than with <see cref="Path"/>, so the rules behave the same when tested off Windows.
    /// </summary>
    private static string FolderOf(string path)
    {
        var normal = path.Replace('/', '\\').TrimEnd('\\');
        var last = normal.LastIndexOf('\\');
        return last <= 0 ? "" : normal[..last];
    }

    /// <summary>
    /// The members of a family known earlier that are still running: the same id with the same start time (an id
    /// alone could have been reused by an unrelated process meanwhile).
    /// </summary>
    public static IReadOnlyList<ProcessInfo> StillRunning(IEnumerable<ProcessInfo> known, Func<int, ProcessInfo?> details) =>
        known.Where(w => details(w.Id) is { } now && now.Started != null && now.Started == w.Started).ToList();
}
