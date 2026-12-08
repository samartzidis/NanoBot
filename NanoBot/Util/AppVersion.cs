using System.Reflection;

namespace NanoBot.Util;

public static class AppVersion
{
    /// <summary>
    /// The full version, e.g. "1.1.0+3f2a9c1..." (the build may append the source commit after a '+').
    /// </summary>
    public static string Full { get; } = Read();

    /// <summary>The version without build metadata, e.g. "1.1.0", for display.</summary>
    public static string Short { get; } = Full.Split('+')[0];

    private static string Read()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppVersion).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "unknown";
    }
}
