# APEX ChatD

[![Windows build](https://github.com/Tor-del/APEX-ChatD/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Tor-del/APEX-ChatD/actions/workflows/ci.yml?query=branch%3Amain)
[![Latest release](https://img.shields.io/github/v/release/Tor-del/APEX-ChatD)](https://github.com/Tor-del/APEX-ChatD/releases/latest)
[![Platform: Windows x64](https://img.shields.io/badge/platform-Windows%20x64-0078D4)](https://github.com/Tor-del/APEX-ChatD/releases/latest)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](TwitchChatAgent.csproj)

[Русская документация](README.ru.md) · [Windows x64 installer](https://github.com/Tor-del/APEX-ChatD/releases/latest)

APEX Chatd is a Windows tray app for your Twitch chat. It can display chat in a desktop overlay, publish a local browser source for OBS, and read messages aloud.

## Install and update

Update prompts appear only while the main application window has focus. When the app is minimized,
hidden in the tray, or in the background, the prompt waits until you return to the application.

Download either x64 installer from [GitHub Releases](https://github.com/Tor-del/APEX-ChatD/releases). The file ending in `-edge-tts-x64.exe` includes the optional Edge TTS plugin. To run without installing, extract the matching `APEX-Chatd-Portable-*.zip` and open `APEX Chatd.exe`. It includes the .NET runtime and offers an option to start minimized when you sign in to Windows. Your preferences and Twitch session are stored separately in `%LOCALAPPDATA%\TwitchChatAgent`.

The GitHub installer includes the GitHub Updater plugin with automatic checks enabled by default. Select **Check for updates** on the **Updates** tab for a manual check. For an Inno Setup installation, **Install** downloads and verifies the update, closes APEX Chatd, and launches the new version after installation. **Remind me later** postpones the prompt for 24 hours. **Skip this version** hides automatic reminders for that version. A manual check still shows available updates.

After an upgrade from 1.18.0 or later, **Roll back to the previous version** reinstalls the exact previous GitHub release and restarts the app. Your preferences and Twitch session are retained.

### Twitch badges in OBS

Under **OBS → Message style**, enable **Show Twitch badges** and choose **All** or
**Channel badges only**. The latter includes subscriptions and channel support, while hiding
global, event, and system badges. In this mode, **Also show system badges** (off by default)
adds moderator, broadcaster, VIP, artist, and Twitch staff badges. **All** shows every badge regardless of this checkbox.
Badges appear before usernames, scale with the text, and participate in OBS effects.
Changes apply to visible messages without reloading the browser source. Badges are disabled
by default, including when upgrading. Unavailable images are skipped. This setting only affects OBS.
**Test message** includes local sample channel, system, and global badges to preview the options offline.

## Connect Twitch

Upgrading to 1.20.22 requires signing in to Twitch once because the app now uses a new Public Client ID. There is no need to create tokens manually.

1. On the **Twitch** tab, select **Connect Twitch** and authorize access in your browser with your channel account.
2. The app requests chat and moderation permissions. It renews the Twitch access token while running, stores the session with Windows DPAPI, and restores it on startup. Reconnect if Twitch revokes access or the session can no longer be renewed.

If the connection drops unexpectedly, save the status text from the Twitch tab and `%LOCALAPPDATA%\TwitchChatAgent\twitch-diagnostics.log` (including `.previous` if present). The log records timestamps, authorization stages, HTTP codes and error types without tokens, account names or chat messages.

If a sign-in code appears and the browser does not open, use the **Open in browser** or **Copy link** icon in the notice below the code.

Use **Refresh Twitch permissions** if you previously connected without moderation access. When permitted, **Delete** removes the message from Twitch and from the app's chat views and speech queue.

## Overlay and OBS

- In **Overlay**, enable the always-on-top desktop window and use **Set overlay position** to move, resize, and pin it. You can limit visibility to times when the channel is live.
- In **OBS**, start the local server and add `http://127.0.0.1:17891/chat` as a Browser Source on the same computer. **Copy link** adds an identifier after `#`, keeping the server page address unchanged. Appearance and messages update automatically; you do not need to replace the URL after changing settings or restarting the app. Previously copied links containing `?` still work. The browser preview opens the same page with the live chat.
- Configure font, colors, opacity, corner radius, message limit, expiration, and chat direction separately for each view. OBS also supports an image or a looping muted video as its background.
- The OBS source uses three.js and requires WebGL 2. Add entrance, exit, and movement effects to animate the chat, or add chromatic aberration, glitch, and scanlines under **Post-processing**.

## Speech and controls

Add voice profiles using Windows voices, ElevenLabs, an OpenAI-compatible speech endpoint, or a TTS plugin. The installer with Edge TTS offers it as an optional plugin, selected by default. The [Edge TTS releases](https://github.com/Tor-del/APEX-ChatD-Plugin-EdgeTTS/releases/latest) also provide a separately installable ZIP. Double-click a profile or select **Edit** to open its settings. Use the checkbox on the left to enable a voice for chat. Use the die icon on the right to include it in random selection and automatic voice assignments. The **Enable** or **Disable** and **Random** or **Not random** buttons below the list perform the same actions for the selected voice. A voice excluded from random selection can still be assigned manually and used through an existing assignment. If the random pool is empty, only messages with an active voice assignment are read.

For **ElevenLabs**, select **Add** on the **Voices** tab and choose **ElevenLabs**. Enter an API key with text-to-speech and voice read permissions, then select **Load account voices** and choose a voice, or enter a Voice ID manually. Voice read permission is unnecessary for manual entry. The default model is `eleven_multilingual_v2`; you can select another model or enter its ID. Select **Listen**, then save the profile. Synthesis, including samples, uses your ElevenLabs account quota. The key is protected with Windows DPAPI. Speed ranges from −30% to +20%; the app applies audio effects after synthesis.

For an **OpenAI-compatible TTS server**, enter the full speech URL (for example, `http://127.0.0.1:5050/v1/audio/speech`) and an API key if required. Select **Load models** and choose a model that supports text to speech; the service may also list other models. Then select **Load voices**. For a standard speech URL, the app tries `/v1/audio/voices`, followed by `/v1/voices` if the route is unavailable, preserving proxy prefixes and URL query parameters. Set **Voice list URL** for a custom catalog. For direct `https://api.openai.com/v1/audio/speech`, the app shows built-in voices from OpenAI's documentation for the selected model. Both model and voice allow manual entry when a service does not provide catalogs. If your server supports the `language` parameter, choose a Qwen3-TTS language code in **Language (optional)** or enter a value your server accepts. Leave the field empty to use the server default. To send server-specific options, select **Add special parameters** and enter a JSON object such as `{"instructions":"Speak slowly"}`. Its properties are sent at the top level of the request. Use the voice settings for model, input text, voice, response format, speed, and language. Clearing the checkbox keeps the JSON in the profile and disables sending it. Listen to a sample before saving.

Use **PCM** under **Server audio format** when your server returns raw 24 kHz, 16-bit, little-endian mono audio. Leave speed at 0% if your PCM endpoint expects a request without the `speed` field.

In **Voices**, turn on **Assign a voice to each user** to see the list of Twitch users and their saved voices. Select a user, choose an enabled profile with an available provider, and click **Assign** to change their voice. Use **Remove assignment** for one user or **Clear list** for everyone. A new voice is chosen when the user's next message enters the speech queue. Assignments survive app restarts. If an assigned voice is disabled or its provider is unavailable, speech temporarily uses another voice while keeping the assignment.

Set speed, an audio preset, pitch, and formants on each profile. Volume and the output device apply to all profiles. URLs are excluded from spoken messages, and messages starting with `!` are skipped by default. **Controls** lets you assign global shortcuts for pause or resume, skip, and clear queue. Use **Test message** on the Twitch tab to exercise the chat and speech pipeline without connecting a channel.

Speech removes decorative symbols and Unicode emoji. Messages with no letters or numbers left, such as `[] !!!`, are skipped. If synthesis fails, the queue tries another eligible voice and skips the message when its attempts are exhausted. Each synthesis attempt has an eight-second limit, and a failed voice is temporarily set aside. Enable **Allow an extra attempt to read a message** for one additional attempt. Once audio starts, it can finish playing.

## Interface language

Russian and English are built in. To add a language, place a UTF-8 JSON file named after its language tag, such as `fr.json`, in `%LOCALAPPDATA%\TwitchChatAgent\Locales` and restart APEX Chatd. Use a `name` field for the language name and a `strings` object for translations. XAML labels use keys from `Labels` in [Ui.cs](Ui.cs). Messages from code use their original Russian text as the key. The [Russian README](README.ru.md#язык-интерфейса) includes an example.

## Plugins

Use **Plugins → Add plugin** to install a ZIP. Enable the plugin and select **Restart app**. All plugins are stored in the `Plugins` folder next to the EXE. Use **Open folder** to open it. On upgrade from older versions, packages from the user folder and the old `BundledPlugins` folder are copied here automatically, preserving enabled and disabled states. Original files remain available for rollback. App updates replace the plugins included in the distribution and preserve other packages and explicitly disabled states. Plugin settings and data remain in `%LOCALAPPDATA%\TwitchChatAgent`. The list shows which releases APEX Chatd has reviewed and explains compatibility errors. Assign shortcuts for active plugin commands under **Controls → Plugin shortcuts**. For plugins that provide a release URL, **Check for update** checks for a newer version and can open its release page. See the [plugin SDK and packaging guide](Plugins/README.md).

## Build from source

Use the .NET 10 SDK on Windows.

```powershell
dotnet run --project TwitchChatAgent.csproj
```

To rebuild the bundled OBS script and create the installer with Inno Setup 6.7:

```powershell
npm ci --prefix WebEffects
npm run build --prefix WebEffects
.\installer\build.ps1 -Compiler "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

The installer is written to `bin/Setup`. GitHub Actions packages Windows builds on branch pushes and pull requests. Pushing a tag such as `v1.18.0` that matches the project version also publishes the installer to Releases.

## Credits

Created by [Tor-del](https://github.com/Tor-del) with support from OpenAI Codex. The [Vendor](Vendor) directory contains the third-party notices and source for components adapted from LazySkald.
