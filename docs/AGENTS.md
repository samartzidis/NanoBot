# Notes for AI agents working on the docs

## User guide (`UserGuide.md`)

For people who have a built NanoBot with its software installed but are not technical: the steps from first power-on (WiFi setup) to the first conversation. Keep it short and practical: no SSH, no file paths on the board, no developer terms. The build and installation belong in `README.md`.

Every statement must match the code. Check against it before writing, in particular:

- Spoken phrases: `NanoBot/IpaPhrases.cs` (the comment beside each constant is the text).
- WiFi setup behaviour (PIN, 5-minute idle timeout, 5 wrong PINs): `NanoBot/Services/WifiProvisioningService.cs`.
- Setting labels: the `[DisplayName]` attributes in `NanoBot/Configuration/AppConfig.cs` and `AgentConfig.cs`. What the System page shows: `ui/src/appUiSchema.ts`.
- Wake words: the models in the NanoWakeWord package, as listed by the schema dump below (run it from an empty output folder: a build folder's `models` can hold leftovers from older versions).
- Eye colours: `GpioDeviceService` and the README's *Eye Colours Legend*.
- What the plug-ins do and when NanoBot asks first: the instructions each plug-in adds in `NanoBot/Util/RealtimeAgentFactory.cs`, and the `[Description]` of each tool in `NanoBot/Plugins/`.
- Pictures: how many are kept (`UploadedImageStore`) and when they are forgotten (`SystemService`: `IsRealtimeAgentSessionExpired`, `MaxRealtimeAgentAge`, `DisposeRealtimeAgent`, `ResetSession`).

## Screenshots (`user-guide/*.png`)

They are made by `user-guide/tools/screenshots.mjs`, never by hand and never from a real NanoBot: the settings form shows the OpenAI API key in plain text.

```
node docs/user-guide/tools/screenshots.mjs                 # all of them, about a minute
node docs/user-guide/tools/screenshots.mjs agents.png      # only some
```

It needs `ui/node_modules` (`npm install` in `ui/`), the .NET 10 SDK and Chrome or Edge (or `CHROME_PATH`). It runs the web UI from `ui/` with Vite and photographs it in headless Chrome at twice the size of the page (sharp on high-density screens). It writes only the PNGs, and leaves nothing running.

- `tools/shots.json`: one entry per image: viewport (phone, desktop or wide; phones get touch emulation, so the page's `(pointer: fine)` checks behave as on a phone), fake state, page, steps (click a button or list item by its text, or `css:<selector>`; type into a field by its label; `picture`: hand the page's file picker a made-up picture; sleep), and the clip.
- `tools/fake-backend.mjs`: answers the UI's API calls with made-up data (network names, PIN 4821, the `sk-proj-EXAMPLE-...` key, the *Jarvis* agent, four memories). Each response names the TypeScript interface it mirrors; when an API changes shape, change it here too.
- `tools/fake-pictures.mjs`: the made-up pictures for the `picture` step (a maths worksheet on a table), drawn on a canvas inside the page. Never use a real photo or document.
- `tools/schema-dump/`: a console program that prints the settings form schema the way `ConfigurationController.GetSchema` does, from the real `AppConfig`, so the forms in the shots always match the code. Keep it in step with `GetSchema`.

After a run:

1. Read the warnings at the end: API calls the fake backend did not answer, and errors in the page. Either one usually shows up as a loading animation or an empty area in a shot.
2. Look at every image. A greyed-out **Save** on a settings page means the fake settings fail the schema (for example a required setting is empty).
3. Only fake data may appear in the images: no real network names, keys, IP addresses or people's names.

To check a UI change at other window sizes, run the tool with its own shot list and output folder: `SHOTS_JSON=<file> SHOTS_OUT=<folder> node docs/user-guide/tools/screenshots.mjs` (same format as `shots.json`; the guide's images are not touched).

A new screenshot: add an entry to `shots.json`, add any API it calls to `fake-backend.mjs`, and refer to it from `UserGuide.md` with `<img src="user-guide/<file>" width="320"/>` (phone) or `width="700"` (desktop).
