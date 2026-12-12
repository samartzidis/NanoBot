using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace NanoBot.Util;

/// <summary>
/// Makes the first USB sound card ALSA's default card for this process, so a speakerphone works
/// without an /etc/asound.conf. It sets ALSA_CARD, which the stock ALSA configuration reads when
/// "default" is opened; the stock default device then shares the microphone (dsnoop) and converts
/// formats (plug) by itself. Everything else keeps opening "default".
/// </summary>
public static partial class AlsaCardSelector
{
    private const string AsoundDir = "/proc/asound";
    private const string AsoundConfFile = "/etc/asound.conf";
    private const string AlsaCardVariable = "ALSA_CARD";

    /// <summary>
    /// Call first thing in Main, before any audio library opens a device. Returns a line to log,
    /// or null when there is nothing to report (not Linux).
    /// </summary>
    public static string Apply()
    {
        if (!PlatformUtil.IsLinuxPlatform())
            return null;

        var existing = Environment.GetEnvironmentVariable(AlsaCardVariable);
        if (!string.IsNullOrEmpty(existing))
            return $"Audio card: {AlsaCardVariable} is already set to '{existing}', keeping it.";

        var card = FindUsbCard();
        if (card == null)
            return "Audio card: no USB sound card found, using the system default.";

        // .NET's Environment.SetEnvironmentVariable does not change the native environment on
        // Linux, and ALSA reads it with getenv, so set it through libc.
        if (setenv(AlsaCardVariable, card.Id, 1) != 0)
            return $"Audio card: could not set {AlsaCardVariable} for card {card.Index} '{card.Id}' (errno {Marshal.GetLastPInvokeError()}), using the system default.";

        return $"Audio card: {card.Index} '{card.Id}' (USB {card.UsbId}).";
    }

    /// <summary>
    /// A warning to log when /etc/asound.conf exists: a default device defined there (as the old
    /// README setup did) overrides the automatic choice. Null when there is no such file.
    /// </summary>
    public static string GetAsoundConfWarning()
    {
        if (!PlatformUtil.IsLinuxPlatform() || !File.Exists(AsoundConfFile))
            return null;

        return $"{AsoundConfFile} exists. If it defines the default sound device, it overrides the automatic choice of the USB sound card; remove it unless you need it.";
    }

    private sealed record UsbCard(int Index, string Id, string UsbId);

    // The lowest-numbered card that has a usbid file (only USB audio cards have one).
    private static UsbCard FindUsbCard()
    {
        try
        {
            if (!Directory.Exists(AsoundDir))
                return null;

            var cards = Directory.GetDirectories(AsoundDir, "card*")
                .Select(dir => (dir, match: CardDirRegex().Match(Path.GetFileName(dir))))
                .Where(t => t.match.Success)
                .Select(t => (t.dir, index: int.Parse(t.match.Groups[1].Value)))
                .OrderBy(t => t.index);

            foreach (var (dir, index) in cards)
            {
                var usbIdFile = Path.Combine(dir, "usbid");
                var idFile = Path.Combine(dir, "id");
                if (!File.Exists(usbIdFile) || !File.Exists(idFile))
                    continue;

                var id = File.ReadAllText(idFile).Trim();
                if (id.Length == 0)
                    continue;

                return new UsbCard(index, id, File.ReadAllText(usbIdFile).Trim());
            }
        }
        catch
        {
            // Unreadable /proc/asound: fall back to the system default.
        }

        return null;
    }

    [GeneratedRegex(@"^card(\d+)$")]
    private static partial Regex CardDirRegex();

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int setenv(string name, string value, int overwrite);
}
