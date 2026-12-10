using System.Text.RegularExpressions;

namespace NanoBot.Util;

public static class SystemdUtil
{
    public const string SystemctlPath = "/usr/bin/systemctl";

    private static readonly Lazy<string> OwnServiceUnitLazy = new(FindOwnServiceUnit);

    /// <summary>
    /// The systemd service NanoBot runs in (e.g. "NanoBot.service"), or null when it is not
    /// running as a service (started by hand, or not on Linux). Read once from its own cgroup.
    /// </summary>
    public static string OwnServiceUnit => OwnServiceUnitLazy.Value;

    // /proc/self/cgroup holds e.g. "0::/system.slice/NanoBot.service"
    private static string FindOwnServiceUnit()
    {
        if (!OperatingSystem.IsLinux())
            return null;

        try
        {
            foreach (var line in File.ReadLines("/proc/self/cgroup"))
            {
                var path = line[(line.LastIndexOf(':') + 1)..];
                var unit = path[(path.LastIndexOf('/') + 1)..];
                if (unit.EndsWith(".service", StringComparison.Ordinal) && Regex.IsMatch(unit, @"^[A-Za-z0-9@._\-]+$"))
                    return unit;
            }
        }
        catch (Exception)
        {
            // no cgroup information: treat as not running under systemd
        }
        return null;
    }
}
