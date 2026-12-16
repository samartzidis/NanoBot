namespace NanoBot;

/// <summary>
/// Every phrase NanoBot speaks with its offline voice, as precomputed IPA, so speaking them does not
/// need espeak-ng at run time (see <c>LocalTtsService.SpeakIpaAsync</c>).
/// To add or change one, run: <c>espeak-ng -q --ipa -v en-gb-x-rp "&lt;text&gt;"</c>
/// </summary>
public static class IpaPhrases
{
    public const string ImReady = "aɪɐm ɹˈɛdi";                       // I am ready
    public const string PictureReceived = "pˈɪktʃə ɹɪsˈiːvd";         // Picture received
    public const string Restarting = "ɹɪstˈɑːtɪŋ";                    // Restarting
    public const string TurningOff = "tˈɜːnɪŋ maɪsˈɛlf ˈɒf";          // Turning myself off
    public const string Updating = "ʌpdˈeɪtɪŋ";                       // Updating
    public const string UpdateFailed = "ˈʌpdeɪt fˈeɪld";              // Update failed
    public const string UpdateAvailable = "ˈʌpdeɪt ɐvˈeɪləbəl";       // Update available
    public const string PleaseSetUpNetwork = "plˈiːz sˈɛt ˌʌp nˈɛtwɜːk"; // Please set up network (said before the WiFi PIN at start-up, in place of "I am ready")
    public const string Connected = "kənˈɛktɪd";                      // Connected
    public const string ConnectionFailed = "kənˈɛkʃən fˈeɪld";        // Connection failed
    public const string ConnectionReset = "kəˈnɛkʃən ɹɪsˈɛt";         // Connection reset (said when the button has been held 5 s; letting go forgets the saved WiFi networks and starts WiFi setup)

    /// <summary>The numbers zero to ten, indexed by value.</summary>
    public static readonly IReadOnlyList<string> Numbers =
    [
        "zˈiəɹəʊ", // zero
        "wˈɒn",    // one
        "tˈuː",    // two
        "θɹˈiː",   // three
        "fˈɔː",    // four
        "fˈaɪv",   // five
        "sˈɪks",   // six
        "sˈɛvən",  // seven
        "ˈeɪt",    // eight
        "nˈaɪn",   // nine
        "tˈɛn"     // ten
    ];
}
