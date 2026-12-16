# NanoBot

<img src="logo.png" alt="NanoBot Logo" height="240"/>

[![Release](https://img.shields.io/github/v/release/samartzidis/NanoBot)](https://github.com/samartzidis/NanoBot/releases/latest) [![Build](https://img.shields.io/github/actions/workflow/status/samartzidis/NanoBot/build.yml?branch=main&label=build)](https://github.com/samartzidis/NanoBot/actions/workflows/build.yml) [![License: MIT](https://img.shields.io/github/license/samartzidis/NanoBot)](../LICENSE)

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white) ![OpenAI](https://img.shields.io/badge/OpenAI-Realtime_API-000000) ![ONNX Runtime](https://img.shields.io/badge/ONNX_Runtime-local_AI-005CED?logo=onnx&logoColor=white) ![React](https://img.shields.io/badge/React-18-20232A?logo=react&logoColor=61DAFB) ![Raspberry Pi](https://img.shields.io/badge/Raspberry_Pi-Zero_2_W-A22846?logo=raspberrypi&logoColor=white) ![Orange Pi](https://img.shields.io/badge/Orange_Pi-Zero_2W-F07B00)

**NanoBot** is a **real-time** AI chat robot oriented for **teaching assistance**. It can help with challenging questions on a wide range of subjects and serve as a live encyclopedia.

Based on OpenAI's GPT-Realtime family of models, it maintains a highly responsive live conversational experience with the user. It can be interrupted by the user (barge-in) multiple times while speaking and accurately hold the live conversational state context.

It is optimised to run efficiently on the small CPU and RAM resources of the `Raspberry Pi Zero 2 W` and similar cheap Linux oriented embedded devices. It can also run on desktop (Windows and Linux) for development.

It includes several custom plug-ins to enhance its AI capabilities (calculators, web search, memories etc.). It locally runs an [ONNX](https://onnxruntime.ai/) runtime engine with privacy-oriented local models for a fully offline wake-word detection feature, a fully offline voice detection (VAD) feature and offline speech generation capabilities when it needs to generate voice while offline.

[![NanoBot](image-0.png)](image-0.png)

[![System Config](image-2.png "System Config")](image-2.png)

**Real-time chat example:**

https://github.com/user-attachments/assets/f00467bd-f123-4fde-8da9-e328a8ddb24d

## Features

### Fully Local Wake-Word Engine

The wake-word AI engine runs locally on the CPU (for privacy). It includes a set of preconfigured, selectable wake-words (alexa, hey_jarvis, hey_marvin, hey_mycroft) as part of the [NanoWakeWord](https://github.com/samartzidis/NanoWakeWord) engine that was especially developed for NanoBot.

### Fully Local Enterprise-Grade VAD Engine

It uses the local enterprise-grade [Silero](https://github.com/snakers4/silero-vad) Voice Activity Detection (VAD) engine before sending any potential user voice data to OpenAI. This further enhances privacy and also token efficiency.

### Dual AI Model Feature

It uses a realtime-class model for allowing highly responsive user interaction, while it also employs a - selectively self-activated - powerful flagship model (e.g. GPT-6) for assisting in demanding tasks (via the optional PowerAI plugin).

### Self-Controlled RGB-LED Eyes

It self-controls its 2 RGB LEDs for changing eye colours via the board's *GPIO* interface (Raspberry Pi or Orange Pi), based on its status and current interaction with the user.

### Configuration Web Portal

A built-in web page (`http://nanobot` or the robot's IP address) for setting up and managing NanoBot from a phone or PC: device status and graphs, agents (wake word, voice, instructions, plugins), settings, software updates and restart, stored memories, picture upload from the phone camera, and logs.

## Operation

For a step-by-step guide with screenshots, from connecting NanoBot to your WiFi to the first conversation, see the [User Guide](UserGuide.md).

It is activated by user configurable wake words or by pressing the *talk/hangup* button on its head (the press counts when the button is let go).

Holding the button for **5 seconds** (eyes magenta, NanoBot says "Connection reset") and then letting go resets the network: NanoBot deletes every saved WiFi network (NetworkManager profiles, except its own `nanobot-setup`) and starts WiFi setup mode, also while it is connected, so it can be moved to another network.

The speakerphone's volume buttons change the volume in 10 steps; when you stop pressing, NanoBot says the new level (for example "seven"), unless it is speaking at that moment. The volume can also be set by voice, for example "volume 5" or "louder".

#### Eye Colours Legend

- **Off** - The robot is off.
- **White** - The robot is on standby. The standby colour can be changed by voice, for example "eyes blue", or "eyes rainbow" for colours cycling about once a second; it goes back to white when NanoBot restarts.
- **Yellow** - The robot has detected sound activity (**local** noise detection engine activated).
- **Orange** - The robot has detected a configured wake-up word (both **local** VAD and **local** wake word inference engines activated) and is initializing for live conversation.
- **Green** - Live conversation is active. The robot is now listening and is ready to respond (a live Web socket connection is streaming further conversation over the internet to your OpenAI account).
- **Flashing Green** - The robot is talking, using a Peak Level Meter visualisation.
- **Blue** - The robot is invoking one of its internal plug-ins.
- **Magenta** - The robot has no network connection and is in WiFi setup mode (see *Connecting to a New WiFi Network* below), or the button has been held for 5 seconds.
- **Rainbow (cycling colours)** - The robot is updating its software (see *Software Updates* below).
- **Red** - An error has occurred. If it is a transient error, e.g. an external API timeout, it will automatically recover. If not, you may want to inspect the logs (via the management Web-page or the SSH).

#### Connecting to a New WiFi Network

When NanoBot starts without a network connection (e.g. after a move), its eyes turn magenta and it says "Please set up network" and a 4-digit PIN. Join the WiFi network `NanoBot-XXXX` with a phone; the setup page opens by itself (otherwise browse to `http://10.42.0.1/wifi`). Choose your network, enter its password and the PIN: NanoBot says "Connected". Press the button to hear the PIN again, or to bring the setup network back if it has turned off after 5 minutes unused. To change networks while the old one is still in range, hold the button for 5 seconds (this forgets the saved networks).

The setup network is open, so the WiFi password you type crosses the air unencrypted, once.

## Setup

Follow steps 1 to 5 in order; step 2 has one part per board. Later updates are done from the web page (see *Software Updates*).

### Step 1: Build the Hardware

- A **Raspberry Pi Zero 2 W** with a soldered GPIO header (you might as well purchase the Raspberry Pi Zero 2 WH), or alternatively an **Orange Pi Zero 2W** (the 1 GB version is enough; its wiring and preparation differ slightly, see below).
- A **speakerphone** with *acoustic echo cancellation* (AEC), or alternatively a plain USB headset connected directly to the board's USB port. NanoBot uses the first USB sound card automatically, and the volume buttons of most speakerphones work without a driver. For the [*Anker PowerConf S330*](https://www.amazon.co.uk/dp/B09FJ7LWX4) speakerphone in particular, there is an optional driver in the settings that adds its hang-up button and call/mute lights. After changing the speakerphone, restart NanoBot (the *Restart NanoBot* button on the *System* page, or a reboot) so that it uses the new one.
- 5mm round common cathode **RGB LEDs** for the robot eyes.
- A small piece of mini solder-able breadboard such as [this](https://www.amazon.co.uk/dp/B0778G64QZ) for the two eye LED boards, and a Dremel or something similar to cut its copper strips.
- Multicoloured 28AWG (ideally silicone) **cables**.
- For making the custom length connector cables, a kit of several female **Dupont 2.54 mm pitch 1-Pin connectors** such as [these](https://www.amazon.co.uk/dp/B096DC1J3X) and an equivalent crimping tool such as [this one](https://www.amazon.co.uk/dp/B01N4L8QMW).
- A **19mm momentary push-button** to place on the robot's head. E.g. [this one](https://www.amazon.co.uk/dp/B0DB2BYQKW).
- A self tapping **M2 screws**. Specifically: 4x 13mm and 4x 11mm. You can also get one of [these sets](https://www.amazon.co.uk/dp/B09NDMWBC2).
- 6x 220 Ω **resistors** for each one of the 2 RGB LEDs anode (\+) pins.

Printing will take several hours but it's relatively straightforward. Supports are not required but use **brim** (build plate adhesion setting) to prevent warping at the edges. You will also need a regular **epoxy glue** to glue the parts together.

A genuinely at least 2A and 5V power supply to power the board will be needed (micro-USB for the Raspberry Pi Zero 2 W, USB-C for the Orange Pi Zero 2W) (or weird failures will happen during operation if weaker power supply used).

#### Wiring: Eye LED Boards

Each eye is a small piece of stripboard, 4 strips by 5 holes, with the RGB LED soldered on the back and its three 220 Ω resistors on the front. Make two.

![Eye LED board](solderable-breadboard-eyes.svg "Eye LED board")

<table>
  <tr>
    <td align="center"><a href="build-eye-board-cut.jpg"><img src="build-eye-board-cut.jpg" width="400" alt="Stripboard with cut strips"/></a><br/>The stripboard with its strips cut between holes 2 and 3</td>
    <td align="center"><a href="build-eye-boards-resistors.jpg"><img src="build-eye-boards-resistors.jpg" width="400" alt="Eye boards with resistors"/></a><br/>Both eye boards, resistors on the front</td>
  </tr>
  <tr>
    <td align="center"><a href="build-eye-boards-wired.jpg"><img src="build-eye-boards-wired.jpg" width="400" alt="Eye boards with their cables"/></a><br/>The cables, ending in one Dupont connector for the board's header</td>
    <td align="center"><a href="build-inside-head.jpg"><img src="build-inside-head.jpg" width="400" alt="Inside the head"/></a><br/>Inside the head: eye boards in place, button and connector wired to an Orange Pi Zero 2W</td>
  </tr>
</table>

#### Wiring: Raspberry Pi Zero 2 W

- **Ground** (physical **Pin 34**) ⇒ Push **button** terminal 1 (of 2) and to the 2 RGB LED common cathode pins.
- **GPIO 18** (physical **Pin 12**) ⇒ **Red** RGB LED pins via 220 Ω resistors. (Hardware PWM0)
- **GPIO 19** (physical **Pin 35**) ⇒ **Green** RGB LED pins via 220 Ω resistors. (Hardware PWM1)
- **GPIO 16** (physical **Pin 36**) ⇒ **Blue** RGB LED pins via 220 Ω resistors. (Simple GPIO output, no PWM)
- **GPIO 26** (physical **Pin 37**) ⇒ Push **button** terminal 2 (of 2).

[![Pi0 Pinout](pi0-pinout.png "Pi0 Pinout")](pi0-pinout.png)

#### Wiring: Orange Pi Zero 2W

NanoBot also runs on the **Orange Pi Zero 2W** (it is detected automatically from `/proc/device-tree/model`). The wiring is the same as on the Raspberry Pi, except that the red and green LED pins are different (the blue LED and the button are on the same physical pins):

- **Ground** (physical **Pin 34**) ⇒ Push **button** terminal 1 (of 2) and to the 2 RGB LED common cathode pins.
- **PI11** (physical **Pin 32**) ⇒ **Red** RGB LED pins via 220 Ω resistors. (Hardware `PWM1`)
- **PI12** (physical **Pin 33**) ⇒ **Green** RGB LED pins via 220 Ω resistors. (Hardware `PWM2`)
- **PC12** (physical **Pin 36**) ⇒ **Blue** RGB LED pins via 220 Ω resistors. (Simple GPIO output, no PWM)
- **PI16** (physical **Pin 37**) ⇒ Push **button** terminal 2 (of 2).

[![Orange Pi Zero 2W Pinout](orangepi-zero2w-pinout.png "Orange Pi Zero 2W Pinout")](orangepi-zero2w-pinout.png)

### Step 2: Prepare the Board

Follow **one** of the two parts below, for your board.

#### Step 2a: Raspberry Pi Zero 2 W

1. Install the latest [Raspberry Pi OS Lite (64-bit)](https://www.raspberrypi.com/software/operating-systems/) Operating System, at the time of writing: Debian version: 12 (bookworm), on the `Raspberry Pi Zero 2 W` device configuring WiFi network connectivity with internet access. Use the [Raspberry Pi Imager](https://www.raspberrypi.com/software/), and set the hostname to `nanobot` in its settings, so that the web page is at `http://nanobot`.

2. After finishing installation, SSH to the Pi and install the required OS packages via:
   `sudo apt-get install -y libasound2-dev espeak-ng iw`

3. Disable the Raspberry Pi on-board audio functionality and enable the pwm overlay:
   Edit: `/boot/firmware/config.txt`
   Add these lines in the end:

   ```
   dtoverlay=vc4-kms-v3d,noaudio
   dtoverlay=pwm-2chan
   gpu_mem=16
   ```

   (`gpu_mem=16` minimises the memory reserved for the GPU, leaving more RAM for NanoBot.)

4. Edit: `/etc/NetworkManager/NetworkManager.conf` and add the lines:

   ```
   [connection]
   # Values are 0 (use default), 1 (ignore/don't touch), 2 (disable) or 3 (enable).
   wifi.powersave = 2
   ```

5. Reboot.

6. You can now connect the USB sound card to the USB port and use the `alsamixer` command (F6 selects the card, F4 shows the capture controls) to check that it is detected and to set the microphone level. A new speakerphone may start with its microphone at 0, and then NanoBot hears nothing. Save the levels with `sudo alsactl store`. No other sound configuration is needed: NanoBot uses the first USB sound card by itself.

7. Install the .NET 10 SDK in the `/opt/dotnet10` directory (the SDK includes the .NET and ASP.NET Core runtimes that NanoBot needs):

   ```
   curl -sSL https://dot.net/v1/dotnet-install.sh | sudo TMPDIR=/var/tmp bash /dev/stdin --install-dir /opt/dotnet10 --channel 10.0
   ```

   The installer downloads about 200 MB into the temporary directory, hence `TMPDIR=/var/tmp` (on disk). See also the official guide: https://learn.microsoft.com/en-us/dotnet/iot/deployment.

8. Register the .NET install location system-wide, so that the `NanoBot` executable finds .NET for every user (including `root` and `sudo`) without a `DOTNET_ROOT` environment variable:

   ```
   sudo mkdir -p /etc/dotnet
   echo /opt/dotnet10 | sudo tee /etc/dotnet/install_location
   ```

9. Put the `dotnet` command on the path for every login, at the bottom of `/etc/profile`:

   ```
   echo 'export PATH="/opt/dotnet10:$PATH"' | sudo tee -a /etc/profile
   ```

   Log out and in again, then check with `dotnet --info`.

#### Step 2b: Orange Pi Zero 2W

Use this part instead of *Step 2a* when running on an Orange Pi Zero 2W. The items below assume NanoBot runs as `root` (as in the service file in *Step 4*).

1. Install one of the two supported **Armbian** images for the Zero 2W and configure WiFi network connectivity with internet access:

   - **Ubuntu 26.04 "resolute"**, Minimal (CLI), or
   - **Debian 13 "trixie"**, Minimal (CLI).

   *Hint:* on a fresh Armbian image you can SSH in with the default login `root` / `1234`. The first login forces you to set a new root password and offers to create a regular user, so create `pi` there. Make sure a user named `pi` exists and is allowed to use `sudo` (create it with `sudo adduser pi && sudo usermod -aG sudo pi` if the image has none). The remaining steps are done over SSH.

   Name the board `nanobot`, so that the web page is at `http://nanobot`: run `sudo hostnamectl set-hostname nanobot` and replace the old name with `nanobot` in `/etc/hosts`.

2. Install the required OS packages:
   `sudo apt-get update && sudo apt-get install -y libasound2-dev espeak-ng gpiod iw curl ca-certificates`
   NanoBot talks to the GPIO chip through **libgpiod 2.x** (the library file `libgpiod.so.3`, Debian package `libgpiod3`). Check with: `ldconfig -p | grep gpiod`, and install `libgpiod3` if it is missing. NanoBot uses `/dev/gpiochip1`: on this board `gpiochip0` is the small 32-line PL bank and `gpiochip1` (`300b000.pinctrl`) is the main 288-line controller (check with `gpiodetect`).

3. Make sure the hardware PWM outputs for the red and green LEDs (`PWM1` on PI11 and `PWM2` on PI12) are enabled in the device-tree overlay configuration. When enabled, the directory `/sys/class/pwm/pwmchip0` exists; if it does, skip this step. Otherwise edit `/boot/armbianEnv.txt` and make sure the `overlays=` line lists `pwm1-pi11 pwm2-pi12` (add the line if there is none), for example:

   ```
   overlay_prefix=sun50i-h616
   overlays=pwm1-pi11 pwm2-pi12
   ```

   The available overlays are the files `/boot/dtb/allwinner/overlay/sun50i-h616-pwm*.dtbo`. The change takes effect after the reboot in item 6.

4. Disable WiFi power saving, which otherwise causes network drops while the device is idle. If the image uses NetworkManager (`/etc/NetworkManager` exists), create the file `/etc/NetworkManager/conf.d/99-nanobot-wifi.conf` with the content:

   ```
   [connection]
   # Values are 0 (use default), 1 (ignore/don't touch), 2 (disable) or 3 (enable).
   wifi.powersave = 2
   ```

   On images without NetworkManager skip this step.

5. Connect the USB speakerphone (or sound card) and check that it is listed by `aplay -l`. No sound configuration is needed: NanoBot uses the first USB sound card by itself and leaves the on-board audio alone. Do not create an `/etc/asound.conf`; a default device defined there overrides NanoBot's choice.
   Then run `alsamixer`, press F6 to select the USB card and F4 for the capture controls, and set the microphone level. A new speakerphone may start with its microphone at 0, and then NanoBot hears nothing. Save the levels with `sudo alsactl store`.

6. Reboot (`sudo reboot`), then check that the directory `/sys/class/pwm/pwmchip0` exists (item 3).

7. Install the .NET 10 SDK in the `/opt/dotnet10` directory (the SDK includes the .NET and ASP.NET Core runtimes that NanoBot needs):

   ```
   curl -sSL https://dot.net/v1/dotnet-install.sh | sudo TMPDIR=/var/tmp bash /dev/stdin --install-dir /opt/dotnet10 --channel 10.0
   ```

   The installer downloads about 200 MB into the temporary directory, hence `TMPDIR=/var/tmp` (on disk, since `/tmp` can be a small RAM disk).

8. Register the .NET install location system-wide, so that the `NanoBot` executable finds .NET for every user (including `root` and `sudo`) without a `DOTNET_ROOT` environment variable:

   ```
   sudo mkdir -p /etc/dotnet
   echo /opt/dotnet10 | sudo tee /etc/dotnet/install_location
   ```

9. Put the `dotnet` command on the path for every login, at the bottom of `/etc/profile`:

   ```
   echo 'export PATH="/opt/dotnet10:$PATH"' | sudo tee -a /etc/profile
   ```

   Log out and in again, then check with `dotnet --info`.

### Step 3: Prepare WiFi Setup Mode

For both boards. When NanoBot starts without a network connection (e.g. after it was moved), it starts its own WiFi network where you can choose a new one from a phone (see *Connecting to a New WiFi Network* under *Operation*). Without these steps it cannot start that network.

WiFi setup mode needs NetworkManager (the default on Raspberry Pi OS and Armbian) and runs only on the Raspberry Pi and the Orange Pi. It is on by default; to turn it off, set `"WifiSetupEnabled": false` in `appsettings.user.json`. To prepare the device:

1. Install `dnsmasq-base`, which NetworkManager uses to hand out addresses on the setup network (do **not** install the full `dnsmasq` package, which starts a conflicting system service):
   `sudo apt-get install -y dnsmasq-base`

2. Make phones open the setup page by themselves, by answering every name lookup on the setup network with NanoBot's address. Create the file `/etc/NetworkManager/dnsmasq-shared.d/nanobot-captive.conf` with the content:

   ```
   address=/#/10.42.0.1
   ```

3. Optional, only if neither `iptables` nor `nft` is installed (check with `command -v iptables nft`, as on the Armbian images): tell NetworkManager not to set up firewall rules for the setup network (it does not share an internet connection anyway). Without this the setup network still works; NetworkManager just logs `iptables: error executing command` warnings. Create the file `/etc/NetworkManager/conf.d/98-nanobot-firewall.conf` with the content:

   ```
   [main]
   firewall-backend=none
   ```

4. Make sure the WiFi country is set (`iw reg get` must not show `country 00`); on the Raspberry Pi set it with `sudo raspi-config` (*Localisation Options* -\> *WLAN Country*). The setup network cannot start without it.

5. Restart NetworkManager: `sudo systemctl restart NetworkManager`.

Notes:

- Only start-up is checked: if the network drops while NanoBot is running, it reconnects when the network is back and does not start its setup network. To change networks, hold the button for 5 seconds (or restart NanoBot where none of the saved networks is in range).

- NanoBot creates two NetworkManager profiles of its own: `nanobot-setup` (the setup network, never started automatically by NetworkManager) and, briefly while trying a network, `nanobot-candidate`. A network chosen on the setup page is saved under its own name, replacing older profiles for the same network only once the new password has worked. Other saved networks are left alone, until the button is held for 5 seconds: that deletes every saved WiFi profile except `nanobot-setup`.

- On Armbian/Ubuntu images NetworkManager stores the saved networks as netplan files (`/etc/netplan/90-NM-*.yaml`); do not edit them by hand while NanoBot manages WiFi.

- A phone with *Private DNS* turned on may not open the setup page by itself; browse to `http://10.42.0.1/wifi`.

- With NanoBot on its setup network you can still reach it over SSH from a laptop joined to that network: `ssh pi@10.42.0.1`.

- A board connected by ethernet counts as online and never starts the setup network.

### Step 4: Install NanoBot

NanoBot runs as `root`. This gives it access to the GPIO pins, the LED PWM outputs, the speakerphone buttons and lights (`/dev/input` and hidraw), the web port 80, WiFi setup (`nmcli`) and shutdown/reboot without any further permission setup. Note that the management web page has no login, so anyone on the local network can use it.

1. Download the latest `NanoBot-<version>-net10.0-linux-arm64.tar.gz` from the [releases page](https://github.com/samartzidis/NanoBot/releases) (e.g. copy its link and run `wget <link>` on the board) and extract it into `/opt/NanoBot`:

   ```
   sudo mkdir -p /opt/NanoBot
   sudo tar -xzf NanoBot-*-linux-arm64.tar.gz -C /opt/NanoBot
   ```

   The folder belongs to `root`, like the service that runs from it, so only `root` can change the program NanoBot runs. Use `sudo` to edit files there (e.g. `sudo nano /opt/NanoBot/appsettings.user.json`).

2. Check if NanoBot works when running from the console by running: `cd /opt/NanoBot && sudo ./NanoBot` (press Ctrl\+C to stop it). Once the service is installed, stop it first (`sudo systemctl stop NanoBot`), since only one NanoBot can use the microphone, the LEDs and port 80 at a time.

3. Now install NanoBot as a service. Create and edit the file `/etc/systemd/system/NanoBot.service` with the following content:

   ```
   [Unit]
   Description=NanoBot service
   After=network-online.target
   Wants=network-online.target
   StartLimitIntervalSec=0
   
   [Service]
   ExecStart=/opt/NanoBot/NanoBot
   WorkingDirectory=/opt/NanoBot/
   Restart=on-failure
   RestartSec=5
   
   [Install]
   WantedBy=default.target
   ```

   With no `User=` line, the service runs as `root`. The service finds .NET through `/etc/dotnet/install_location` (see *Step 2*), so it needs no `DOTNET_ROOT` setting.

4. Enable and start the `NanoBot` service:

   ```
   sudo systemctl daemon-reload
   sudo systemctl enable NanoBot.service
   sudo systemctl start NanoBot
   ```

Always run NanoBot as `root` (by the service or with `sudo`). The files it creates in its directory (logs, `memories.json`, `appsettings.user.json`) belong to `root`, so running it without `sudo` fails to write them.

When NanoBot runs as a service, the *System* page has a *Restart NanoBot* button, which restarts the service (`systemctl restart`) without SSH.

### Step 5: First Configuration

With the service running, open the web page at `http://<board name>` (e.g. `http://nanobot`) or the board's IP address (from your router's device list), on a phone or PC:

1. **System** page: enter your **OpenAI API Key** (from https://platform.openai.com/api-keys), turn on the *Anker PowerConf S330 Driver* if you use that speakerphone and want its hang-up button and call/mute lights, and click **Save**. For web search, an agent can use the *OpenAI Web Search* plug-in, which needs nothing more, or the *Firecrawl Web Search* plug-in, which also needs a Firecrawl API key here.
2. **Agents** page: add an agent, give it a name, pick its **wake word** and **voice**, enable the plug-ins you want and click **Save**.
3. Say the wake word (or press the button): the eyes turn orange, then green, and you can talk.

## Software Updates

Each release on the [GitHub releases page](https://github.com/samartzidis/NanoBot/releases) has a bundle named `NanoBot-<version>-<framework>-linux-arm64.tar.gz` (for example `NanoBot-1.2.0-net10.0-linux-arm64.tar.gz`); the first installation is described in *Step 4: Install NanoBot*.

Once NanoBot runs as the `NanoBot` service, it can update itself: the *Software update* card at the top of the *System* page has a *Check for updates* button, which shows the latest release and its notes and, on the robot, offers to install it. While it installs, the eyes cycle through the rainbow colours and NanoBot says "Updating", then it restarts with the new version. Your settings (`appsettings.*.json`) and memories (`memories.json`) are kept; everything else in `/opt/NanoBot` is replaced by the new version, so the logs start afresh and files you added there by hand are not carried over. The previous version is kept, complete, in `/opt/NanoBot.prev`.

Notes:

- Updating needs about 300 MB of free disk space (the download, the unpacked files and the new copy).

- The new version is prepared in `/opt/NanoBot.new` and swapped in at the end, so a power cut during an update leaves either the old or the new version complete. Only if it hits the instant of the swap is `/opt/NanoBot` missing; then finish the swap over SSH with `sudo mv /opt/NanoBot.new /opt/NanoBot` (or put the old version back with `sudo mv /opt/NanoBot.prev /opt/NanoBot`) and reboot.

- An update is offered only if the .NET runtime it was built for is installed (`net10.0` needs the .NET 10 ASP.NET Core runtime). A release for a newer .NET version shows what to install first.

- The updater's log: `sudo journalctl -u nanobot-update`. If the new version does not start, put the previous one back over SSH:

  ```
  sudo systemctl stop NanoBot
  sudo rm -rf /opt/NanoBot && sudo mv /opt/NanoBot.prev /opt/NanoBot
  sudo systemctl start NanoBot
  ```

- Only newer releases can be installed from the page; the check asks the GitHub API, which allows 60 checks an hour per internet connection.

## License

NanoBot is licensed under the [MIT license](../LICENSE).

## Disclaimer

This software and documentation are provided "as-is" without any warranties, express or implied, including but not limited to warranties of merchantability, fitness for a particular purpose, or non-infringement. The authors and contributors shall not be liable for any damages, including but not limited to direct, indirect, incidental, special, consequential, or punitive damages arising out of the use or inability to use this software or documentation, even if advised of the possibility of such damages.

Use of this software is at your own risk. The authors and contributors assume no responsibility for any damage, injury, or loss that may result from the use, misuse, or inability to use this software or the associated hardware components.

NanoBot is not a toy and is not designed for children. It must only be used under adult supervision. NanoBot uses a third-party AI service (OpenAI) whose responses may be inaccurate, inappropriate or harmful. You are responsible for your own OpenAI account and for complying with OpenAI's terms and any data-protection laws that apply to you.

## Acknowledgements

The NanoBot [NanoWakeWord](https://github.com/samartzidis/NanoWakeWord) wake-word detection engine is powered by the [ONNX Runtime](https://onnxruntime.ai/) and was based on the [openWakeWord](https://github.com/dscripka/openWakeWord) project.

The NanoBot 3d printable shell was remixed from the _Wee-bo_ robot model by _Sparrows89_.
