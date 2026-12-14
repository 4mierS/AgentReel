using System.Runtime.InteropServices;

namespace Glasstake.Direct.Launch;

/// <summary>
/// Mandatory integrity levels of Windows tokens (the relative id of the label's SID).
/// </summary>
public enum IntegrityLevel
{
    Untrusted = 0x0000,
    Low = 0x1000,
    Medium = 0x2000,
    MediumPlus = 0x2100,
    High = 0x3000,
    System = 0x4000
}

/// <summary>
/// Reads integrity level and elevation of processes. An app started by an elevated process inherits High integrity and
/// shows "[Administrator]" in titles of apps that check it; a user's double-click gives Medium.
/// </summary>
public static partial class Integrity
{
    /// <summary>
    /// The level that a relative id from a token label falls into (Medium+ counts as Medium+, anything above System as
    /// System).
    /// </summary>
    public static IntegrityLevel Level(uint rid) => rid switch
    {
        < 0x1000 => IntegrityLevel.Untrusted,
        < 0x2000 => IntegrityLevel.Low,
        < 0x2100 => IntegrityLevel.Medium,
        < 0x3000 => IntegrityLevel.MediumPlus,
        < 0x4000 => IntegrityLevel.High,
        _ => IntegrityLevel.System
    };

    /// <summary>
    /// True when this process runs elevated (an administrator's full token).
    /// </summary>
    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        if (!OpenProcessToken(GetCurrentProcess(), Native.TokenQuery, out var token))
            return false;

        try
        {
            return Elevated(token);
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    /// <summary>
    /// The integrity level of this process.
    /// </summary>
    public static IntegrityLevel? Current()
    {
        if (!OperatingSystem.IsWindows() || !OpenProcessToken(GetCurrentProcess(), Native.TokenQuery, out var token))
            return null;

        try
        {
            return OfToken(token);
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    /// <summary>
    /// The integrity level of a running process; null when it cannot be read (gone, or protected).
    /// </summary>
    public static IntegrityLevel? Of(int processId) => Of(processId, out _);

    /// <summary>
    /// The integrity level of a running process; null when it cannot be read, with the Win32 error of the call that
    /// failed in <paramref name="error"/> (0 when the token was opened but held no label).
    /// </summary>
    public static IntegrityLevel? Of(int processId, out int error)
    {
        error = 0;

        if (!OperatingSystem.IsWindows())
            return null;

        var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, (uint)processId);

        if (process == IntPtr.Zero)
        {
            error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            return null;
        }

        try
        {
            if (!OpenProcessToken(process, Native.TokenQuery, out var token))
            {
                error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return null;
            }

            try
            {
                return OfToken(token);
            }
            finally
            {
                Native.CloseHandle(token);
            }
        }
        finally
        {
            Native.CloseHandle(process);
        }
    }

    internal static unsafe IntegrityLevel? OfToken(IntPtr token)
    {
        //TOKEN_MANDATORY_LABEL: a SID_AND_ATTRIBUTES whose SID follows in the same buffer.
        GetTokenInformation(token, TokenIntegrityLevelClass, null, 0, out var size);

        if (size <= 0)
            return null;

        var buffer = stackalloc byte[size];

        if (!GetTokenInformation(token, TokenIntegrityLevelClass, buffer, size, out _))
            return null;

        var sid = *(IntPtr*)buffer;
        var count = *GetSidSubAuthorityCount(sid);

        if (count == 0)
            return null;

        return Level(*GetSidSubAuthority(sid, (uint)(count - 1)));
    }

    internal static unsafe bool Elevated(IntPtr token)
    {
        uint elevated = 0;
        return GetTokenInformation(token, TokenElevationClass, &elevated, sizeof(uint), out _) && elevated != 0;
    }

    private const int TokenElevationClass = 20;
    private const int TokenIntegrityLevelClass = 25;

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(IntPtr token, int infoClass, void* info, int length, out int returned);

    [LibraryImport("advapi32.dll")]
    private static unsafe partial byte* GetSidSubAuthorityCount(IntPtr sid);

    [LibraryImport("advapi32.dll")]
    private static unsafe partial uint* GetSidSubAuthority(IntPtr sid, uint index);
}
