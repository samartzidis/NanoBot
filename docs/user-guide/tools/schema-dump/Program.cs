// Prints the settings form schema as NanoBot's api/Configuration/GetSchema returns it, so the screenshots show
// the real form. Mirrors ConfigurationController.GetSchema; keep the two in step.
using System.Reflection;
using NanoBot.Configuration;
using NanoWakeWord;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

var nanoBot = typeof(AppConfig).Assembly;

// ConfigSchemaGenerator is internal
var generator = nanoBot.GetType("NanoBot.Util.ConfigSchemaGenerator", throwOnError: true)!;
var schema = generator.GetMethod("GetSchema")!.MakeGenericMethod(typeof(AppConfig)).Invoke(null, null)!;
var json = JsonConvert.DeserializeObject<JObject>(schema.ToString()!)!;

// The model and voice lists are internal fields of AppConfig
var config = new AppConfig();
string[] List(string field) =>
    (string[])typeof(AppConfig).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(config)!;

var appProperties = (JObject)json["properties"]!;
var agentProperties = (JObject)appProperties["Agents"]!["items"]!["properties"]!;
agentProperties["SpeechSynthesisVoiceName"]!["enum"] = JArray.FromObject(List("OpenAiVoiceNames"));
appProperties["OpenAiModel"]!["enum"] = JArray.FromObject(List("OpenAiModels"));
appProperties["PowerOpenAiModel"]!["enum"] = JArray.FromObject(List("PowerOpenAiModels"));

// As NanoBot does at start-up: extract the wake word models next to the program (NanoBot's own, and the
// library's, which the wake word engine extracts when it starts), then list them
nanoBot.ExtractModels();
typeof(WakeWordUtil).Assembly.ExtractModels();
var wakeWords = WakeWordUtil.GetModels();
if (wakeWords == null || !wakeWords.Any())
    throw new InvalidOperationException("No wake word models found.");
agentProperties["WakeWord"]!["enum"] = JArray.FromObject(wakeWords);

// To the file named on the command line (dotnet run's own output can share the console), else the console
var text = json.ToString(Formatting.Indented);
if (args.Length > 0)
    File.WriteAllText(args[0], text);
else
    Console.WriteLine(text);
