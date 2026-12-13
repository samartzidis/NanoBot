using System.Runtime.InteropServices;

namespace NanoBot.Util;

/// <summary>
/// CPU time counters on Windows via GetSystemTimes.
/// </summary>
internal static class WindowsCpu
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    /// <summary>
    /// Returns the idle and total CPU time of all cores since boot, in 100 ns units. Kernel time
    /// includes idle time, so the total is kernel plus user.
    /// </summary>
    public static (ulong Idle, ulong Total) GetTimes()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        return ((ulong)idle, (ulong)(kernel + user));
    }
}
