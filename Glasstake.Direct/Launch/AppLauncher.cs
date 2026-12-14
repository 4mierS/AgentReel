using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Glasstake.Direct.Launch;

/// <param name="Process">The started app (its id is the root of the process family that Glasstake follows).</param>
/// <param name="Mode">How it was started.</param>
/// <param name="Integrity">Its integrity level right after the start (null when it could not be read).</param>
/// <param name="Warning">Set when the app runs elevated although Glasstake tried to start it as a normal user.</param>
/// <param name="Fallbacks">The earlier ways that did not work, each "Way: why (Win32 error)", when the app was started
/// by a later one (dogfood P26); empty when the first way worked or none was needed.</param>
public sealed record LaunchedApp(Process Process, LaunchMode Mode, IntegrityLevel? Integrity, string? Warning, IReadOnlyList<string>? Fallbacks = null)
{
    /// <summary>
    /// One line on why the app was not started by the first way, or null (<see cref="LaunchPolicy.FallbackNote"/>).
    /// </summary>
    public string? FallbackNote => LaunchPolicy.FallbackNote(Mode, Fallbacks ?? []);
}

/// <summary>
/// Starts a shot list's app the way a user would: with a medium-integrity token, also when Glasstake itself runs
/// elevated (an elevated CI runner such as GitHub's windows-latest, or a console opened "as administrator"). Otherwise
/// the app inherits Glasstake's High integrity, behaves differently and shows "[Administrator]" in its title.
/// Tried in order: a copy of the shell's (explorer's) token through CreateProcessWithTokenW; the shell as the new
/// process's parent (PROC_THREAD_ATTRIBUTE_PARENT_PROCESS); Glasstake's own token as a basic-user token (administrator
/// group deny-only, Medium label). When none works the app is started as before, elevated, with a warning.
/// The app is started suspended, its <see cref="Process"/> taken, then resumed, so its id is known before it runs.
/// Setup commands are not started here: they keep Glasstake's token, as they prepare files and settings; an app that
/// is to be filmed is started by the list's launch (also for setup steps), never by a setup command (docs/dogfood.md, P13).
/// </summary>
public static class AppLauncher
{
    /// <summary>
    /// Starts the app of <paramref name="app"/> (its path must exist). <paramref name="warn"/> gets the warning of a
    /// launch that stayed elevated against the plan (default: standard error, so it shows in CI logs and the MCP
    /// client's server log without touching the JSON-RPC pipe). <paramref name="note"/> gets the line on earlier ways
    /// that failed when a later one worked (<see cref="LaunchedApp.FallbackNote"/>; default: standard error too), so a
    /// run's log says why it used, for example, the basic-user token instead of the shell's (dogfood P26).
    /// </summary>
    public static LaunchedApp Start(AppTarget app, Action<string>? warn = null, Action<string>? note = null)
    {
        Action<string> report = warn ?? (text => Console.Error.WriteLine("glasstake: " + text));
        Action<string> inform = note ?? (text => Console.Error.WriteLine("glasstake: " + text));
        var path = app.Path ?? throw new InvalidOperationException("The shot list has no app.path to launch.");
        var folder = Path.GetDirectoryName(path);
        var lower = LaunchPolicy.ShouldLower(Integrity.IsElevated(), app.Elevated, Environment.GetEnvironmentVariable(LaunchPolicy.ElevatedVariable));

        if (!lower)
        {
            var plain = StartPlain(path, app.Arguments, folder);
            return new LaunchedApp(plain, Integrity.IsElevated() ? LaunchMode.Elevated : LaunchMode.Normal, Integrity.Of(plain.Id), null);
        }

        var failures = new List<string>();
        var environment = LaunchPolicy.EnvironmentBlock(Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .Select(s => new KeyValuePair<string, string>((string)s.Key, s.Value as string ?? "")));

        var shell = ShellProcessId(out var shellProblem);

        //Both shell ways need a usable shell; say so for each, so the note names every way that was not taken.
        if (shell == 0)
        {
            failures.Add($"{LaunchMode.ShellToken}: not tried, {shellProblem}");
            failures.Add($"{LaunchMode.ShellParent}: not tried, {shellProblem}");
        }

        var attempts = new List<(LaunchMode Mode, Func<Process?> Start)>();

        if (shell != 0)
        {
            attempts.Add((LaunchMode.ShellToken, () => WithShellToken(shell, path, app.Arguments, folder, environment)));
            attempts.Add((LaunchMode.ShellParent, () => WithShellParent(shell, path, app.Arguments, folder, environment)));
        }

        attempts.Add((LaunchMode.RestrictedToken, () => WithRestrictedToken(path, app.Arguments, folder, environment)));

        foreach (var (mode, start) in attempts)
        {
            try
            {
                if (start() is { } process)
                {
                    var level = Integrity.Of(process.Id);

                    //Started, but not lower (it cannot be, as the shell was checked): say so rather than film a different app.
                    var warning = level >= IntegrityLevel.High ? $"The app was started through {mode} but runs at {level} integrity; its title may show \"[Administrator]\"." : null;

                    if (warning != null)
                        report(warning);

                    var launched = new LaunchedApp(process, mode, level, warning, failures.ToList());

                    if (launched.FallbackNote is { } why)
                        inform(why);

                    return launched;
                }

                failures.Add($"{mode}: no process was started");
            }
            catch (Win32Exception ex)
            {
                failures.Add(LaunchPolicy.Failure(mode, ex.Message, ex.NativeErrorCode, SystemText(ex.NativeErrorCode)));
            }
        }

        var fallback = StartPlain(path, app.Arguments, folder);
        var text = LaunchPolicy.Warning(true, LaunchMode.Elevated, failures);
        report(text!);
        return new LaunchedApp(fallback, LaunchMode.Elevated, Integrity.Of(fallback.Id), text, failures);
    }

    private static Process StartPlain(string path, string? arguments, string? folder) =>
        Process.Start(new ProcessStartInfo(path, arguments ?? "") { UseShellExecute = false, WorkingDirectory = folder })
        ?? throw new InvalidOperationException($"'{path}' did not start.");

    /// <summary>
    /// The process of the interactive shell (explorer) of this session, if it runs at Medium integrity or lower.
    /// </summary>
    private static int ShellProcessId(out string? problem)
    {
        problem = null;
        var window = Native.GetShellWindow();

        if (window == IntPtr.Zero)
        {
            problem = "no shell window on this desktop (explorer is not running)";
            return 0;
        }

        Native.GetWindowThreadProcessId(window, out var id);

        if (id == 0)
        {
            problem = "the shell window has no process";
            return 0;
        }

        var level = Integrity.Of((int)id, out var error);

        if (level is null or >= IntegrityLevel.High)
        {
            problem = level == null
                ? $"the token of the shell (explorer, process {id}) cannot be read ({LaunchPolicy.ErrorText(error, SystemText(error))})"
                : $"the shell (explorer, process {id}) itself runs at {level} integrity, so its token would start the app elevated";
            return 0;
        }

        return (int)id;
    }

    private static unsafe Process? WithShellToken(int shell, string path, string? arguments, string? folder, string environment)
    {
        var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, (uint)shell);

        if (process == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "the shell process cannot be opened");

        IntPtr token = IntPtr.Zero, primary = IntPtr.Zero;

        try
        {
            if (!Integrity.OpenProcessToken(process, Native.TokenDuplicate | Native.TokenQuery, out token))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "the shell's token cannot be opened");

            if (!Native.DuplicateTokenEx(token, Native.MaximumAllowed, IntPtr.Zero, Native.SecurityImpersonation, Native.TokenPrimary, out primary))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "the shell's token cannot be copied");

            var info = new Native.StartupInfo { Size = sizeof(Native.StartupInfo) };
            var created = new Native.ProcessInformation();

            fixed (char* desktop = "winsta0\\default")
            fixed (char* application = path)
            fixed (char* commandLine = Mutable(LaunchPolicy.CommandLine(path, arguments)))
            fixed (char* directory = folder)
            fixed (char* block = environment)
            {
                info.Desktop = (IntPtr)desktop;

                if (!Native.CreateProcessWithToken(primary, 0, application, commandLine, Native.CreateSuspended | Native.CreateUnicodeEnvironment, block, directory, &info, &created))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessWithTokenW failed");
            }

            return Resume(created);
        }
        finally
        {
            if (primary != IntPtr.Zero)
                Native.CloseHandle(primary);

            if (token != IntPtr.Zero)
                Native.CloseHandle(token);

            Native.CloseHandle(process);
        }
    }

    private static unsafe Process? WithShellParent(int shell, string path, string? arguments, string? folder, string environment)
    {
        var parent = Native.OpenProcess(Native.ProcessCreateProcess, false, (uint)shell);

        if (parent == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "the shell process cannot be opened to start a child");

        var size = IntPtr.Zero;
        Native.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var list = Marshal.AllocHGlobal(size);
        var initialized = false;

        try
        {
            if (!Native.InitializeProcThreadAttributeList(list, 1, 0, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "no attribute list");

            initialized = true;

            if (!Native.UpdateProcThreadAttribute(list, 0, Native.ParentProcessAttribute, &parent, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "the parent cannot be set");

            var info = new Native.StartupInfoEx { StartupInfo = new Native.StartupInfo { Size = sizeof(Native.StartupInfoEx) }, AttributeList = list };
            var created = new Native.ProcessInformation();

            fixed (char* application = path)
            fixed (char* commandLine = Mutable(LaunchPolicy.CommandLine(path, arguments)))
            fixed (char* directory = folder)
            fixed (char* block = environment)
            {
                if (!Native.CreateProcess(application, commandLine, IntPtr.Zero, IntPtr.Zero, false, Native.ExtendedStartupInfoPresent | Native.CreateSuspended | Native.CreateUnicodeEnvironment,
                        block, directory, &info.StartupInfo, &created))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcess with the shell as parent failed");
            }

            return Resume(created);
        }
        finally
        {
            if (initialized)
                Native.DeleteProcThreadAttributeList(list);

            Marshal.FreeHGlobal(list);
            Native.CloseHandle(parent);
        }
    }

    private static unsafe Process? WithRestrictedToken(string path, string? arguments, string? folder, string environment)
    {
        IntPtr own = IntPtr.Zero, restricted = IntPtr.Zero, medium = IntPtr.Zero;

        try
        {
            using var self = Process.GetCurrentProcess();

            if (!Integrity.OpenProcessToken(self.Handle, Native.TokenDuplicate | Native.TokenQuery | Native.TokenAssignPrimary | Native.TokenAdjustDefault, out own))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Glasstake's token cannot be opened");

            //A basic-user token: the administrators group deny-only, privileges dropped (what runas /trustlevel makes)...
            if (!Native.CreateRestrictedToken(own, Native.LuaToken, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out restricted))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "no basic-user token");

            //...plus the Medium label that runas keeps at High (F25). Lowering a label needs no privilege.
            if (!Native.ConvertStringSidToSid("S-1-16-8192", out medium))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "no Medium label SID");

            var label = new Native.MandatoryLabel { Sid = medium, Attributes = Native.GroupIntegrity };

            if (!Native.SetTokenInformation(restricted, Native.TokenIntegrityLevelClass, &label, sizeof(Native.MandatoryLabel) + Native.GetLengthSid(medium)))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "the Medium label cannot be set");

            var info = new Native.StartupInfo { Size = sizeof(Native.StartupInfo) };
            var created = new Native.ProcessInformation();

            fixed (char* application = path)
            fixed (char* commandLine = Mutable(LaunchPolicy.CommandLine(path, arguments)))
            fixed (char* directory = folder)
            fixed (char* block = environment)
            {
                if (!Native.CreateProcessAsUser(restricted, application, commandLine, IntPtr.Zero, IntPtr.Zero, false, Native.CreateSuspended | Native.CreateUnicodeEnvironment, block, directory, &info, &created))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateProcessAsUser with a basic-user token failed");
            }

            return Resume(created);
        }
        finally
        {
            if (medium != IntPtr.Zero)
                Native.LocalFree(medium);

            if (restricted != IntPtr.Zero)
                Native.CloseHandle(restricted);

            if (own != IntPtr.Zero)
                Native.CloseHandle(own);
        }
    }

    /// <summary>
    /// Takes the suspended process as a <see cref="Process"/> (with an open handle, so its exit code stays readable),
    /// then lets it run. A process that cannot be taken is ended, not left suspended.
    /// </summary>
    private static Process Resume(Native.ProcessInformation created)
    {
        try
        {
            Process process;

            try
            {
                process = Process.GetProcessById(created.ProcessId);
                _ = process.Handle;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                Native.TerminateProcess(created.Process, 1);
                throw new Win32Exception(0, "the started process cannot be opened: " + ex.Message);
            }

            if (Native.ResumeThread(created.Thread) == uint.MaxValue)
            {
                var error = Marshal.GetLastWin32Error();
                Native.TerminateProcess(created.Process, 1);
                throw new Win32Exception(error, "the started process cannot be resumed");
            }

            return process;
        }
        finally
        {
            Native.CloseHandle(created.Thread);
            Native.CloseHandle(created.Process);
        }
    }

    /// <summary>
    /// The system's text for a Win32 error (a <see cref="Win32Exception"/> made with its own message keeps only that).
    /// </summary>
    private static string? SystemText(int code) => code == 0 ? null : new Win32Exception(code).Message;

    /// <summary>
    /// CreateProcess may write into the command line, so it gets its own terminated copy.
    /// </summary>
    private static char[] Mutable(string text) => (text + '\0').ToCharArray();
}
