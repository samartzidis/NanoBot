// A fake NanoBot backend for the user guide screenshots: answers the web UI's API calls with made-up data.
// Each response mirrors the TypeScript interface named beside it in ui/src; when one of those (or the C#
// type behind it) changes shape, change it here too. Requests it does not know are reported by
// screenshots.mjs, and a page that waits for one shows a loading spinner in its screenshot.

const VERSION = '1.3.0';

// What a shot can switch through its "state" (see shots.json); every shot starts from these values.
export const defaultState = {
  setupMode: false,   // WiFi setup mode (the /wifi page)
  wifiError: null,    // Network/Status lastError
  // OpenAI API key. Set by default, as after step 3 of the guide: without it every settings form is invalid
  // (the key is required), so the Agents page's Save button is disabled.
  apiKey: 'sk-proj-EXAMPLE-0000-replace-with-your-own-key',
  agents: 0,          // how many example agents the Agents page lists (0 or 1)
};

const exampleAgent = {
  Disabled: false,
  Name: 'Jarvis',
  Instructions: 'You are a friendly teaching assistant. Keep your answers short.',
  WakeWord: 'hey_jarvis_v0.1',
  WakeWordThreshold: 0.7,
  WakeWordTriggerLevel: 3,
  SpeechSynthesisVoiceName: 'marin',
  SpeechSpeed: 1.0,
  CalculatorPluginEnabled: true,
  DateTimePluginEnabled: true,
  MemoryPluginEnabled: true,
  PowerAIPluginEnabled: true,
  WebSearchPluginEnabled: false,
  OpenAIWebSearchPluginEnabled: true,
};

// MemoryConfig.tsx MemoryDto: what the Memory plug-in saves (it picks the keys itself)
const daysAgo = days => new Date(Date.UTC(2026, 11, 14 - days, 9 + days, 30)).toISOString();
const exampleMemories = [
  { key: 'user_birthday', content: "The user's birthday is on 3 May.", createdAt: daysAgo(9), updatedAt: daysAgo(9), accessCount: 2, lastAccessedAt: daysAgo(1), hasEmbedding: true },
  { key: 'favourite_subject', content: 'Science, especially space and the planets. Wants to learn how rockets work and what black holes are, and is planning a school project about Mars with a model of its two moons, Phobos and Deimos, and a timeline of the rovers that have landed there.', createdAt: daysAgo(6), updatedAt: daysAgo(6), accessCount: 4, lastAccessedAt: daysAgo(0), hasEmbedding: true },
  { key: 'reading_book', content: 'Currently reading "The Hobbit", up to chapter 7.', createdAt: daysAgo(4), updatedAt: daysAgo(2), accessCount: 1, lastAccessedAt: daysAgo(2), hasEmbedding: true },
  { key: 'times_tables', content: 'Practising the 7 and 8 times tables this week.', createdAt: daysAgo(1), updatedAt: daysAgo(1), accessCount: 0, lastAccessedAt: null, hasEmbedding: true },
];

// Returns handle(method, path, state): the response body (object, or a string sent as is), or undefined
// for a request it does not know. `schema` is the settings schema text from schema-dump.
export function createFakeBackend(schema) {
  let statusCalls = 0;

  // SystemStatusCards.tsx SystemStatus; values wobble a little so the history charts have a shape
  const systemStatus = () => {
    statusCalls++;
    const w = Math.sin(statusCalls / 2);
    return {
      supported: true,
      wifi: { interface: 'wlan0', ssid: 'HomeNetwork', signalDbm: Math.round(-54 + 3 * w), linkQuality: 70, rating: 'good' },
      memory: { usedMb: 268 + Math.round(10 * w), totalMb: 416, availableMb: 148, swapUsedMb: 12, swapTotalMb: 512 },
      cpuTemperatureCelsius: 47.5 + 2 * w,
      temperatures: [{ name: 'cpu', celsius: 47.5 + 2 * w }],
      uptimeSeconds: 2 * 3600 + 17 * 60 + statusCalls * 5,
      disk: { usedGb: 4.1, totalGb: 14.6, freeGb: 10.5 },
      // null on the first request, like the real one
      cpuUsagePercent: statusCalls < 2 ? null : 18 + 9 * Math.abs(Math.sin(statusCalls)),
    };
  };

  // AppConfig, as ConfigurationController.GetSettings serialises it
  const settings = state => ({
    ConsoleDebugMode: false,
    NightModeEnabled: false,
    NightModeIdleTimeoutMinutes: 10,
    OpenAiApiKey: state.apiKey || null,
    OpenAiModel: 'gpt-realtime-2.1-mini',
    PowerOpenAiModel: 'gpt-6-luna',
    FirecrawlApiKey: null,
    Instructions: null,
    SessionTimeoutMinutes: 15,
    ConversationInactivityTimeoutSeconds: 10,
    MemoryServiceMaxMemories: 100,
    PlaybackVolume: null,
    WakeWordSilenceSampleAmplitudeThreshold: 800,
    WifiSetupEnabled: true,
    WifiSetupOfflineGraceSeconds: 10,
    S330Enabled: false,
    Agents: state.agents > 0 ? [exampleAgent] : [],
  });

  return (method, path, state) => {
    switch (`${method} ${path}`) {
      case 'GET /api/System/Version': return { version: VERSION };
      // MaintenanceCard.tsx ServiceInfo
      case 'GET /api/System/Service': return { canRestart: true, reason: null, instanceId: 'screenshots' };
      case 'GET /api/System/GetStatus': return systemStatus();
      // SoftwareUpdateCard.tsx UpdateStatus
      case 'GET /api/Update/Status': return {
        currentVersion: VERSION, latest: null, updateAvailable: false, canInstall: false, cannotInstallReason: null,
        lastChecked: null, checkError: null, state: 'Idle', downloadedBytes: 0, totalBytes: 0, error: null,
      };
      case 'GET /api/Configuration/GetSchema': return schema;
      case 'GET /api/Configuration/GetSettings': return settings(state);
      // WifiSetup.tsx WifiStatus and WifiNetwork
      case 'GET /api/Network/Status': return { setupMode: state.setupMode, ssid: 'NanoBot-A1B2', lastError: state.wifiError, connecting: false };
      case 'GET /api/Network/Networks': return [
        { ssid: 'HomeNetwork', signal: 82, secured: true },
        { ssid: 'HomeNetwork-Guest', signal: 64, secured: true },
        { ssid: 'Neighbour-WiFi', signal: 38, secured: true },
        { ssid: 'CoffeeShop', signal: 20, secured: false },
      ];
      case 'POST /api/Network/Connect': return { accepted: true };
      // MemoryConfig.tsx MemoryListResponse and MemoryStatsResponse
      case 'GET /api/Memory': return { totalCount: exampleMemories.length, memories: exampleMemories };
      case 'GET /api/Memory/stats': return {
        totalMemories: exampleMemories.length,
        totalSizeBytes: 3 * 1024 + 412,
        memoriesWithEmbeddings: exampleMemories.length,
        oldestMemory: exampleMemories[0].createdAt,
        newestMemory: exampleMemories.at(-1).createdAt,
        mostAccessedCount: 4,
        averageAccessCount: 1.75,
        recentlyAccessed: 3,
      };
      // ImageUpload.tsx: only the status matters
      case 'POST /api/Conversation/Image': return { };
      default: return undefined;
    }
  };
}
