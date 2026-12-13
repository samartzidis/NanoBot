using System.ComponentModel.DataAnnotations;
using System.ComponentModel;

namespace NanoBot.Configuration;

public class AgentConfig
{
    internal const string DefaultWakeWord = "alexa_v0.1";

    [Description("Agent disabled.")]
    public bool Disabled { get; set; }

    [Required]
    [Description("Agent name.")]
    public string Name { get; set; }
    
    [Description("Additional instructions/prompt for the agent. Optional.")]
    public string Instructions { get; set; }

    [Description("Temperature controls the randomness of the completion. The higher the temperature, the more random the completion. Optional.")]
    public float? Temperature { get; set; }

    [Required]
    [Description("User word that wakes up the agent. This is not arbitrary. It needs to be one of the pre-installed wake word models.")]
    [DefaultValue(DefaultWakeWord)]
    public string WakeWord { get; set; } = DefaultWakeWord;

    [Description("Wake word trigger threshold (0.1 - 0.9). Lower number increases sensitivity, higher number reduces false detections. Defaults to: '0.7'.")]
    [Range(0, 10, ErrorMessage = $"{nameof(WakeWordThreshold)} must be a float value between '0.1' and '0.9'.")]
    [DefaultValue(0.7f)]
    public float WakeWordThreshold { get; set; } = 0.7f;
    
    [Description("Wake word trigger level (1 - 10). Lower number increases sensitivity, higher number reduces false detections. Defaults to: '3'.")]
    [Range(1, 10, ErrorMessage = $"{nameof(WakeWordTriggerLevel)} must be an integer value between '1' and '10'. Defaults to: '3'.")]
    [DefaultValue(3)]
    public int WakeWordTriggerLevel { get; set; } = 3;

    [Required]
    [Description($"Speech synthesis voice name. E.g. 'marin'.")]
    public string SpeechSynthesisVoiceName { get; set; } = "marin";

    [Description("Speech speed multiplier (0.25 - 1.5). Lower values slow down speech, higher values speed it up. Defaults to: '1.0'.")]
    [Range(0.25, 1.5)]
    [DefaultValue(1.0f)]
    public float SpeechSpeed { get; set; } = 1.0f;

    #region Plugins
    [DisplayName("Calculator Plug-in")]
    [Description("Provides a set of calculator functions for accurate mathematical operations.")]
    public bool CalculatorPluginEnabled { get; set; }

    [DisplayName("Date/Time Plug-in")]
    [Description("Provides functions to retrieve the current date and time, defaulting to the system's local time zone.")]
    public bool DateTimePluginEnabled { get; set; }

    [DisplayName("Memory Plug-in")]
    [Description("Provides functions to save, retrieve, search, and manage persistent memories for the agent.")]
    public bool MemoryPluginEnabled { get; set; }

    [DisplayName("Power AI Plug-in")]
    [Description("Provides access to a powerful chat completion model for complex reasoning, math, grammar corrections, and detailed analysis.")]
    public bool PowerAIPluginEnabled { get; set; }

    [DisplayName("Firecrawl Web Search Plug-in")]
    [Description("Provides functions to search the web and read web pages (requires a Firecrawl API key). Not used when the OpenAI Web Search Plug-in is also enabled.")]
    public bool WebSearchPluginEnabled { get; set; }

    [DisplayName("OpenAI Web Search Plug-in")]
    [Description("Answers questions from the web with OpenAI's web search, using the Power AI Model (needs only the OpenAI API key; about 1 cent per search plus tokens).")]
    public bool OpenAIWebSearchPluginEnabled { get; set; }
    #endregion Plugins
}