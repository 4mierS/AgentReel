using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Glasstake.Direct.Processes;

/// <summary>
/// The processes of one app: the one Glasstake launched (or attached to) and the helper processes it started from its
/// own folder (<see cref="FamilyRules"/>). Members found once are remembered, so a helper whose parent has exited is
/// still known when the run ends and can be closed.
/// </summary>
public sealed class ProcessFamily
{
    /// <summary>
    /// How long a list of members is reused before the process table is read again. UI Automation calls ask for the
    /// family many times a second; a new helper is seen within this time.
    /// </summary>
    private const int RefreshMs = 250;

    private readonly object _lock = new();
    private readonly Dictionary<int, ProcessInfo> _known = [];
    private ProcessInfo? _root;
    private IReadOnlyList<int> _ids;
    private long? _refreshedAt;

    public ProcessFamily(int rootId)
    {
        RootId = rootId;
        _ids = [rootId];
    }

    public int RootId { get; }

    /// <summary>
    /// The ids of the family's running processes, the root first. Read again at most every <see cref="RefreshMs"/>.
    /// </summary>
    public IReadOnlyList<int> Ids()
    {
        lock (_lock)
        {
            //Never read yet, or read too long ago. (A long.MinValue start would overflow the subtraction.)
            if (_refreshedAt is not { } last || Environment.TickCount64 - last >= RefreshMs)
                Refresh();

            return _ids;
        }
    }

    /// <summary>
    /// True when <paramref name="processId"/> is one of the family's processes.
    /// </summary>
    public bool Contains(int processId) => Ids().Contains(processId);

    /// <summary>
    /// Reads the process table now and adds new members.
    /// </summary>
    public void Refresh()
    {
        lock (_lock)
        {
            _refreshedAt = Environment.TickCount64;

            try
            {
                var table = ProcessTable.Read();
                var parents = table.GroupBy(g => g.Id).ToDictionary(d => d.Key, d => d.First().ParentId);

                //The root's start and path are kept from the first read: its children still point to its id after it
                //exited, and they are found through it.
                _root ??= ProcessTable.Details(RootId, 0);

                if (_root == null)
                {
                    _ids = [RootId];
                    return;
                }

                foreach (var member in FamilyRules.Members(_root, table, id => ProcessTable.Details(id, parents.GetValueOrDefault(id))))
                    _known.TryAdd(member.Id, member);

                //Known members still running with the same start time (an id alone may have been reused meanwhile).
                var alive = FamilyRules.StillRunning(_known.Values, id => ProcessTable.Details(id, 0)).Select(s => s.Id).ToHashSet();
                _ids = alive.Contains(RootId) ? [RootId, .. alive.Where(w => w != RootId)] : alive.Count > 0 ? alive.ToList() : [RootId];
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or DllNotFoundException or EntryPointNotFoundException)
            {
                //No process table (not Windows): the root alone.
                _ids = [RootId];
            }
        }
    }

    /// <summary>
    /// After the app was closed: waits up to <paramref name="waitMs"/> for the family's other processes to end on their
    /// own (a helper often ends with its window), then kills those still running. Returns what had to be killed, as
    /// "7zG.exe (1234)", so the caller can report it.
    /// </summary>
    public IReadOnlyList<string> CloseLeftovers(int waitMs = 2000)
    {
        List<ProcessInfo> known;

        lock (_lock)
        {
            Refresh();
            known = _known.Values.ToList();
        }

        var watch = Stopwatch.StartNew();
        IReadOnlyList<ProcessInfo> left;

        while ((left = FamilyRules.StillRunning(known, id => ProcessTable.Details(id, 0))).Count > 0 && watch.ElapsedMilliseconds < waitMs)
            Thread.Sleep(100);

        var killed = new List<string>();

        foreach (var process in left)
        {
            try
            {
                using var running = Process.GetProcessById(process.Id);

                //The id could have been reused in the last moment.
                if (running.StartTime.ToUniversalTime() != process.Started)
                    continue;

                running.Kill();
                killed.Add($"{Path.GetFileName(process.ImagePath)} ({process.Id})");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                //Gone meanwhile, or not ours to end.
            }
        }

        return killed;
    }
}

/// <summary>
/// The Windows process table: every process with its parent (one Toolhelp snapshot), and on request one process's
/// start time and executable path.
/// </summary>
internal static partial class ProcessTable
{
    private const uint SnapProcess = 0x2;
    private const uint QueryLimitedInformation = 0x1000;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32First(IntPtr snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool Process32Next(IntPtr snapshot, ProcessEntry* entry);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(IntPtr process, uint flags, char* name, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(IntPtr process, out uint code);

    private const uint StillActive = 259;

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Every running process with its parent's id.
    /// </summary>
    public static unsafe List<(int Id, int ParentId)> Read()
    {
        var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);

        if (snapshot == InvalidHandle || snapshot == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            var list = new List<(int, int)>();
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };

            for (var more = Process32First(snapshot, &entry); more; more = Process32Next(snapshot, &entry))
                list.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));

            return list;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    /// <summary>
    /// Start time and executable of a process; null when it is gone or Windows refuses (another user's or a protected
    /// process).
    /// </summary>
    public static unsafe ProcessInfo? Details(int id, int parentId)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, (uint)id);

        if (handle == IntPtr.Zero)
            return null;

        try
        {
            if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
                return null;

            //A process that has ended but whose handle someone still holds keeps answering; it is not running. (The exit
            //time of GetProcessTimes is undefined while a process runs, so the exit code tells.)
            if (!GetExitCodeProcess(handle, out var code) || code != StillActive)
                return null;

            var buffer = stackalloc char[1024];
            var size = 1024u;
            var path = QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;

            return new ProcessInfo(id, parentId, DateTime.FromFileTimeUtc(creation), path);
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
