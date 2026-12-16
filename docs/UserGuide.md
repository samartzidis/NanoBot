# NanoBot User Guide

This guide takes you from a NanoBot that has just been switched on to your first conversation with it. It assumes NanoBot is already built and its software installed (see the [README](README.md) for that).

You need:

- NanoBot and its power supply (5 V, at least 2 A).
- A phone (or a laptop with WiFi).
- The name and password of your home WiFi network.
- An **OpenAI API key**. Create one at <https://platform.openai.com/api-keys>. NanoBot uses your own OpenAI account, so its conversations are billed to that account; add some credit to it first.

## 1\. Connect NanoBot to your WiFi

The first time NanoBot starts, it does not know your WiFi network yet. It then starts a WiFi network of its own, so that you can tell it which network to join.

1. Plug NanoBot in and wait a minute or two. Its eyes turn **magenta** and it says *"Please set up network"*, followed by a **4-digit PIN** (said twice). Note the PIN down.

2. On your phone, open the WiFi settings and join the network named **`NanoBot-XXXX`** (the last four characters differ from robot to robot). It has no password. If your phone warns that this network has no internet, choose to stay connected.

3. The **WiFi setup** page opens by itself. If it does not, open a browser and go to **`http://10.42.0.1/wifi`**.

4. Tap your home network in the list, enter its **password** and the **PIN** NanoBot said, then tap **Connect**.

   <img src="user-guide/wifi-setup.png" alt="WiFi setup page" width="320"/>

5. NanoBot leaves its own network and joins yours, so your phone disconnects from `NanoBot-XXXX`. When it has connected, NanoBot says *"Connected"* and its eyes turn **white**. Your phone goes back to your home WiFi by itself.

   <img src="user-guide/wifi-connecting.png" alt="Connecting page" width="320"/>

NanoBot remembers the network. Next time it starts, it connects by itself and says *"I am ready"*.

**If something goes wrong:**

- **You missed the PIN:** press the button on NanoBot's head, and it says the PIN again.
- **NanoBot says "Connection failed"** (for example, the password was wrong): join `NanoBot-XXXX` again. The setup page shows what went wrong, and you can try again with the same PIN.
- **The setup network has gone:** it turns itself off after 5 minutes without use. Press NanoBot's button to bring it back.
- **The PIN is no longer accepted:** after 5 wrong PINs, NanoBot makes up a new one and says it.
- **Your network is not in the list:** move NanoBot closer to the router and restart it (unplug it and plug it back in). The Raspberry Pi Zero 2 W only sees 2.4 GHz networks, so if your router has a separate 5 GHz network, choose the 2.4 GHz one. Hidden networks are not supported.
- **The setup page does not open on its own:** go to `http://10.42.0.1/wifi` in the browser. Phones with *Private DNS* turned on often need this.
- **NanoBot joined the wrong network, or you want to start over:** hold the button on its head for 5 seconds, then let go (see *Moving NanoBot to another network*).

## 2\. Open NanoBot's web page

With your phone or computer back on your home WiFi, open a browser and go to **`http://nanobot`**. If that does not work, find NanoBot's IP address in your router's list of connected devices and go to `http://<that address>` (for example `http://192.168.1.42`).

The **Home** page shows that NanoBot is running, and how strong its WiFi signal is:

<img src="user-guide/home.png" alt="Home page" width="700"/>

Anyone on your home network can open this page; it has no password.

## 3\. Enter your OpenAI API key

1. Click **System** at the top of the page and scroll down to **Settings**.
2. Paste your key into **OpenAI API Key**.
3. Click **Save**.

Do this before creating an agent: until the key is saved, the **Save** button on the Agents page stays greyed out.

<img src="user-guide/system-settings.png" alt="Settings on the System page" width="700"/>

The other settings can stay as they are. A few you may want later:

- **Main AI Model** and **Power AI Model**: the models NanoBot uses. The defaults are a good balance of speed and cost; *Model prices* opens OpenAI's price list.
- **Firecrawl API Key**: only needed for the *Firecrawl Web Search* plug-in (the *OpenAI Web Search* plug-in needs no extra key).
- **Anker PowerConf S330 Driver**: tick this only if you use that speakerphone, for its hang-up button and lights.
- **Night Mode**: turns the eyes off after some time without use.

## 4\. Create an agent

An *agent* is a personality NanoBot answers as: its name, the word that wakes it up, its voice, and what it is allowed to do.

1. Click **Agents** at the top of the page, then the **\+** next to *Agents*. A new agent appears in the list; click it if its fields are not shown.
2. Fill in:
   - **Name**: any name, for example *Jarvis*.
   - **Instructions** (optional): how it should behave, for example: *"You are a friendly teaching assistant. YYour owner and the person talking to you is Emanuela. You help her educate herself and learn things. Use MUST use British English spellings. Our geographic location is London, UK. Occasionally make silly sounds relevant to  what you are saying to make the conversation more fun for Emanuela."*
   - **Wake Word**: the word you say to start a conversation. Choose one of *alexa*, *constantina*, *hey_anna*, *hey_jarvis*, *hey_marvin* or *hey_mycroft*.
   - **Speech Synthesis Voice Name**: the voice it speaks with (for example *marin*).
   - The **plug-ins** it may use. A good start is Calculator, Date/Time, Memory, Power AI and OpenAI Web Search.
3. Click **Save**.

<img src="user-guide/agents.png" alt="Agents page" width="700"/>

You can leave the wake word sensitivity (*Threshold*, *Trigger Level*) and *Speech Speed* at their defaults.

Finally, go to the **System** page and click **Restart NanoBot**, so that it starts listening for the new wake word. It says *"Restarting"*, and *"I am ready"* when it is back.

## 5\. Talk to NanoBot

Say the wake word (for example *"Hey Jarvis"*), or press the button on NanoBot's head. Its eyes turn **orange** and then **green**: now ask your question. You can interrupt NanoBot while it is speaking. When you stop talking for about 10 seconds, it goes back to standby (white eyes).

What the eye colours mean:


|Eyes|Meaning|
|:---|:---|
|White|Standby, waiting for the wake word|
|Yellow|It hears sound|
|Orange|It heard the wake word and is getting ready|
|Green|Listening; flashing green while it speaks|
|Blue|Using one of its plug-ins (for example searching the web)|
|Magenta|No network: WiFi setup is waiting (see step 1); also once you have held the button for 5 seconds (see *Moving NanoBot to another network*)|
|Rainbow|Installing a software update|
|Red|Something went wrong; it usually recovers by itself|

The volume buttons on the speakerphone change the volume, and NanoBot says the new level. You can also say *"volume 5"*, *"louder"* or *"quieter"*.

## What NanoBot can do: the plug-ins

The plug-ins you ticked for an agent on the **Agents** page decide what else it can do besides talking. You don't need to name a plug-in: just ask, and NanoBot uses the right one (its eyes turn blue while it does).


|Plug-in|What it is for|Try saying|Good to know|
|:---|:---|:---|:---|
|Calculator|Exact arithmetic|*"What is 17 times 23?"*||
|Date/Time|Today's date and the time|*"What day is it?"*|Uses NanoBot's own time zone.|
|Memory|Remembering things between conversations|*"Remember that my birthday is on 3 May."* and later *"When is my birthday?"*|It asks before it saves anything. See *Memories* below.|
|Power AI|Hard questions: tricky maths, riddles, grammar, careful explanations|*"Think hard: ..."*, *"Use Power AI"*, or tell it that it is wrong|It asks a bigger model, set by **Power AI Model** on the System page. Answers take a few seconds longer and cost more.|
|OpenAI Web Search|Anything recent: news, opening times, sports results|*"Can you look up today's weather in London?"*|It asks before it searches and tells you which site the answer came from. About 1 cent per search.|
|Firecrawl Web Search|The same, through the Firecrawl service|*(as above)*|Needs a **Firecrawl API Key** on the System page. If both web searches are ticked, NanoBot uses the OpenAI one.|

These work with every agent, without a plug-in:

- **Volume:** *"volume 5"*, *"louder"*, *"what is the volume?"*
- **Eyes:** *"eyes blue"*, *"eyes rainbow"*, *"eyes off"*, *"eyes on"*. The colour goes back to white when NanoBot restarts.
- **Ending a conversation:** *"bye"*, *"stop"* or *"OK, thanks"*.
- **Turning NanoBot off:** *"turn off"*. It says *"Turning myself off"* and shuts down; unplug it and plug it back in to start it again.
- **Pictures:** see *Showing NanoBot a picture* below.

### Memories

The **Memory** page lists everything NanoBot has remembered. You can search it, and delete memories you no longer want: click the bin icon on a memory's row, or tick several and click **Delete Selected**, or **Clear All** to forget everything. Memories are kept when NanoBot restarts. When there are more than the **Memory Service Max Memories** setting on the System page (100 by default), the least used ones are forgotten.

<img src="user-guide/memory.png" alt="Memory page" width="700"/>

## Showing NanoBot a picture

You can show NanoBot a page of homework, a worksheet, a drawing or a photo, and then talk about it.

1. Open NanoBot's web page on your phone and click **Picture** at the top.
2. Click **Take picture** to use the phone's camera, or **Choose from library** for a photo you already have. On a computer you can also drag a picture onto the page, or paste one with Ctrl\+V.
3. The picture appears with a dashed frame around it. To send only part of it, drag the frame's corners.
4. Click **Send**. NanoBot says *"Picture received"* and starts listening, so you can ask straight away: *"Read me question 2"*, *"What is the area of the triangle?"*, *"What is in this photo?"*

<img src="user-guide/picture.png" alt="Picture page" width="320"/>

Good to know:

- Send one picture at a time. For a document of several pages, send each page, then ask about *"page 2"* and so on.
- NanoBot reads each picture once when it arrives, using the **Power AI Model** (this costs a little). It then answers from what it read, and looks at the picture again when the question is about a drawing or a photo.
- NanoBot keeps up to 10 pictures, and only for a while: they are forgotten after 15 minutes without a conversation, at the latest after about 50 minutes, and when you save settings. If NanoBot says it has no pictures, send them again.

## Moving NanoBot to another network

If NanoBot starts somewhere that none of its known networks is in range, it starts WiFi setup by itself: follow step 1. Your settings and agents are kept.

To switch to another network while the old one is still in range (for example a new router), hold the button on NanoBot's head for 5 seconds. Its eyes turn **magenta** and it says *"Connection reset"*; nothing happens until you let go. Then NanoBot forgets every WiFi network it knew, leaves its network and says *"Please set up network"* and a new PIN: follow step 1 from there. Your settings and agents are kept. Holding the button also ends a conversation that is going on.