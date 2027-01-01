using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Snipium.Platform.Windows.Native;

namespace Snipium.Platform.Windows.Hotkeys;

/// <summary>
/// Tells whether the window in front belongs to a program with more rights than Snipium, such as
/// one run as administrator. Windows sends none of that window's keys to our keyboard hook.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class ElevatedForeground
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int ERROR_ACCESS_DENIED = 5;

    private static readonly int Own = LevelOf((uint)Environment.ProcessId) ?? 0;

    public static bool OutranksUs(nint hwnd)
    {
        if (hwnd == 0) return false;
        if (User32.GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == 0 || pid == Environment.ProcessId) return false;
        return LevelOf(pid) > Own;
    }

    /// <summary>The process's integrity level; int.MaxValue when Windows won't let us look, which
    /// is itself the sign of a program with more rights. Null when the process is gone.</summary>
    private static int? LevelOf(uint pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == 0) return DeniedOrGone();
        try
        {
            if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return DeniedOrGone();
            try
            {
                // A TOKEN_MANDATORY_LABEL followed by its SID; 128 bytes is ample for both.
                var buffer = stackalloc byte[128];
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, 128, out _)) return null;
                var sid = *(nint*)buffer;
                return *GetSidSubAuthority(sid, (uint)(*GetSidSubAuthorityCount(sid) - 1));
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static int? DeniedOrGone() => Marshal.GetLastPInvokeError() == ERROR_ACCESS_DENIED ? int.MaxValue : null;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(nint token, int kind, byte* buffer, int length, out int needed);

    [LibraryImport("advapi32.dll")]
    private static partial byte* GetSidSubAuthorityCount(nint sid);

    [LibraryImport("advapi32.dll")]
    private static partial int* GetSidSubAuthority(nint sid, uint index);
}
