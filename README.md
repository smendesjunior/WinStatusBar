<h1 align="center">WinStatusBar</h1>

<p align="center">
  <b>Your AIs, your PC, one bar.</b><br>
  A native Windows 11 command bar that talks to Claude, Codex, Gemini, Copilot, Qira and local models,<br>
  runs real automations on your PC straight from the bar, plugs every AI into Codex, and keeps your quotas and hardware in sight.
</p>

<p align="center">
  <a href="https://github.com/smendesjunior/WinStatusBar/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/smendesjunior/WinStatusBar?label=download&color=2ea44f"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="WinUI 3" src="https://img.shields.io/badge/UI-WinUI%203-4B9CD3">
</p>

<p align="center">
  <img src="docs/screenshots/reel.webp" alt="Animated tour of WinStatusBar: the agent glowing while Claude Code works, the agent menu, Codex and Claude quotas, a request typed in the Ask box, the live CPU panel, the bar over Codex and File Explorer, and light mode (personal items blurred)">
</p>

<p align="center">
  <img src="docs/screenshots/bar-left.png" alt="Left side of the bar: AI agent, Codex, Claude and Gemini quotas, current task and the Ask your AI box">
  <img src="docs/screenshots/bar-right.png" alt="Right side of the bar: network, CPU, RAM, GPU, battery and shortcuts">
</p>

<p align="center"><sub>Docked at the top of the screen like a native Windows AppBar. The animation and screenshots show the Portuguese (Brazil) interface; English, Spanish, French, Japanese and Simplified Chinese are included.</sub></p>

## Why WinStatusBar

| | |
|---|---|
| ⚡ **Commands straight from the bar** | Type what you need — "rename these files", "fill this Excel sheet", "install this app" — and the bar's executor does it on your PC with built-in, self-checking actions. |
| 🪙 **Fewer tokens per task** | Ready-made actions return short, verified results, and the bar remembers the steps that already worked on your PC, so the AI plans less and spends less. Context, Web and Edit start the way you set them. |
| 🔄 **Models always in sync** | One click re-reads every configured AI and updates the models available in the bar and the Office add-in. |
| 📊 **Quotas and agents at a glance** | 5-hour and weekly limits, API spending and the task each agent is running right now. |
| 🖥️ **Hardware panels** | CPU, GPU, RAM, network and battery panels with live charts, temperatures and End task. |
| 🛡️ **Silent, safe updates** | Updates install by themselves from GitHub Releases, verified by SHA-256, with no prompts and no administrator rights. |

## Feels like part of Windows

The bar blends into whatever is below it. Over a maximized window it takes on that window's title bar, so the app and the bar read as one surface; over the wallpaper it turns transparent, and each part picks light or dark text for contrast.

<table>
  <tr>
    <td width="50%" align="center"><b>Over Codex</b><br><img src="docs/screenshots/integration-codex.png" alt="WinStatusBar above a maximized Codex window, matching its title bar (personal items blurred)"></td>
    <td width="50%" align="center"><b>Over Claude</b><br><img src="docs/screenshots/integration-claude.png" alt="WinStatusBar above a maximized Claude window, matching its title bar (personal items blurred)"></td>
  </tr>
  <tr>
    <td width="50%" align="center"><b>Over File Explorer</b><br><img src="docs/screenshots/integration-explorer.png" alt="WinStatusBar above a maximized File Explorer window, matching its Mica tab bar (personal folders blurred)"></td>
    <td width="50%" align="center"><b>Light mode · desktop with the CPU panel open</b><br><img src="docs/screenshots/integration-desktop-light.png" alt="WinStatusBar in light mode, transparent over the wallpaper, with the CPU detail panel open"></td>
  </tr>
</table>

## Install

Download **`WinStatusBar-Setup.exe`** from the [latest release](https://github.com/smendesjunior/WinStatusBar/releases/latest) and run the three-step wizard. It installs the bar for the current user without administrator rights. The installer is unsigned, so Windows may show a SmartScreen warning on first use.

Read the [privacy policy](#privacy) for details on clipboard history, active window context, AI providers and how to control what gets saved or shared.

The [WinGet submission](https://github.com/microsoft/winget-pkgs/pull/475540) is under review. Once the package appears in the catalog, you can install it with the following command.

```
winget install winstatusbar
```

<p align="center"><img src="docs/screenshots/setup.png" width="480" alt="Setup wizard, step 1: what WinStatusBar is, what the installation does and the Install button"></p>

**Requirements:** Windows 10 (19041) or Windows 11, 64-bit. The .NET runtime and Windows App SDK are bundled; the Microsoft Edge WebView2 Runtime is installed automatically if it is missing.

---

## Ask your AI from anywhere

One box at the center of the bar talks to **Claude Code, Codex, Gemini, Google Antigravity, Microsoft Copilot, Lenovo Qira, local models (Ollama)** or your own API key. The active window is attached as context, so you can ask about what is on screen without copying anything. Switch AI, model or reasoning level mid-conversation without losing the thread.

<p align="center"><img src="docs/screenshots/chat.png" width="760" alt="Chat panel with the AI selector, project, model, context chip and the Context, Web and Edit toggles"></p>

### Actions for the current selection

Open the panel with your shortcut (Alt + Space by default) to center it, or click the bar to open it at the top of the screen. With **Context** on, select files in Explorer, highlight text or select a slide, then open **Actions**. Manually attached files take priority over Explorer selections. Choose a category such as **PDF**, **Word** or **PowerPoint**. Categories that match the selection appear first. You can also search by task or app and use **Create action** to save your own instruction.

File conversions such as combining PDFs and creating a PDF from images run locally. Turn on **Edit** to make changes. For tasks that need AI, the panel follows the current provider setting, including automatic selection. Direct editing depends on the active application's Windows accessibility or automation support. Some actions require the desktop executor, an installed application or a compatible media codec.

## Run commands on your PC, right from the bar

Turn on **Edit** and ask. The bar's executor works the same way for every AI, with ready-made actions that check their own result:

- **Files and folders** — create, rename in bulk, move, convert, organize.
- **Office** — Word, Excel and PowerPoint through COM, without clicking around.
- **Windows and apps** — open, focus, type, press controls by name, read the active window.
- **System** — settings, services, registry, printing, downloads, app installs with winget and PowerShell when needed.

Every step is verified before the next one, results come back as short text instead of long dumps, and paths that already worked on your PC are remembered and reused. The AI plans less, finishes in fewer rounds and spends fewer tokens. The executor keeps your Windows permissions; anything that needs administrator rights still asks through UAC.

## Codex, supercharged

- **One-click model sync** — **Check and update models** refreshes the models available to the bar and the Office add-in.
- **Fix AI problems** — one button checks and repairs Ollama, Qira and the bar integrations, and tells you exactly what still needs a login.
- **Follow Codex from the bar** — current task, progress and 5-hour/weekly quotas without opening Codex.
- **Continue via the API** — Codex conversations stopped by quota continue through your OpenAI API key.

## Every AI at a glance

See which agent is working, what it is doing right now and how much of each plan is left — Codex, Claude Code, Gemini, Copilot, Qira and local AI side by side. The bar can follow the busiest agent automatically.

<p align="center"><img src="docs/screenshots/agent.png" width="560" alt="Agent menu with Codex, Claude Code, Gemini, Copilot, Lenovo Qira and local AI, each with status and quota rings"></p>

## Quotas without opening a browser

Five-hour and weekly windows, reset times, per-product usage and, for the OpenAI API, tokens, spending and requests.

<table>
  <tr>
    <td width="65%"><img src="docs/screenshots/codex-quotas.png" alt="Codex quotas with 5-hour and weekly windows and OpenAI API usage charts"></td>
    <td width="35%"><img src="docs/screenshots/claude-quotas.png" alt="Claude quotas with 5-hour and weekly windows and usage per product"></td>
  </tr>
</table>

## Hardware at a glance

Click any metric for a live panel in the style of Task Manager: usage history, temperatures (when the PC exposes sensors), top apps with **End task**, memory composition, GPU engines, Wi-Fi, Bluetooth, hotspot and a speed test.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/cpu.png" alt="CPU panel with usage chart, temperature, specs and top apps"></td>
    <td width="50%"><img src="docs/screenshots/network.png" alt="Network panel with Wi-Fi, Bluetooth, hotspot, speed test and traffic chart (network names and addresses blurred)"></td>
  </tr>
</table>

## And more

- **Clipboard history and emoji picker** in a floating acrylic bar. Press Win+V to browse or search by content, title or source app. Press F2 to name any card and Space to preview it. Pinned cards appear only in the Pinned tab.
- **Optional AI titles** for new copies use the lightweight model selector from Choose for me. Enable them per PC in Clipboard settings. The provider may receive the source app and a filtered text sample (up to 160 characters), a domain, a filename or image dimensions. Filtering may miss sensitive data. Older items require an explicit request on each card.
- **Settings › Updates** shows the installed version, a **Check for updates** button and what changed in each version.

## Updates

The installed bar checks [GitHub Releases](https://github.com/smendesjunior/WinStatusBar/releases) every 15 minutes and updates itself silently: it downloads the new installer, verifies its size and SHA-256 against the release manifest and reinstalls in the background — no prompts, no administrator rights.

## Privacy

**WinStatusBar privacy policy** · This policy covers the Windows app, the per-user installer and the integrations included in version 2.17.0. The publisher is Sidney Junior. For privacy questions, contact [the publisher by email](mailto:s.mendesjunior@outlook.com). Please leave out passwords, API keys, clipboard contents and private documents.

### What runs on your PC

The bar reads system and application information to show hardware usage, battery history, network activity, running applications and AI account status. Depending on the panel, it can read adapter names, process and file names, installed applications, account labels, usage limits and timestamps. Connection history is off by default. If you enable it, the bar keeps up to 100 entries from the last 24 hours on this PC. Each entry records the connection type and start and end times. Its export and clear controls are in the Network panel.

The Claude Code hook collector sends event metadata, such as the tool name, file name and a short description, to the bar over a local named pipe restricted to your Windows user account.

The application keeps preferences, caches, diagnostics and an installation record under `%LOCALAPPDATA%\WinStatusBar`. Logs and diagnostic reports can include file paths, identifiers and error details. Review anything you choose to share with support. The installation record is local. Setup also writes technical logs in the Windows temporary folder.

### Clipboard history

**Clipboard history is enabled by default.** It can retain copied text, formatted content, links, images, paths, copies of files, the source application and timestamps. Its separate storage folder is `%APPDATA%\Windows Clipmanager`. The default item limit is 500. There is no default age limit. Pinned items are exempt from automatic cleanup. The storage limit for unpinned media applies to images and file copies.

You can pause or disable capture, exclude applications, turn off image or file capture, adjust backup and retention limits, and remove individual items. Clearing history preserves pinned items. Unpin or remove those items separately. Some password managers are excluded by default, but filtering cannot recognize every sensitive item. Pause capture before copying confidential material.

**Automatic AI naming requires a separate choice on each PC.** When enabled, it can send the source app, item type and a filtered excerpt of up to 160 text characters, a domain, a file name or image dimensions to a configured assistant. Naming does not send the image or file contents. Disable naming to stop future naming requests. Choosing an item as an attachment in a chat is a separate action and may transmit its contents.

### AI requests and connected services

When you use chat, the bar may include your prompt, previous messages, attachments and relevant context from the active window. Context can include the application, window title, file path, selected text, files or slides, and content captured for the requested task. Active file detection and web search are enabled by default for supported workflows. Check the selected context and destination before sending. You can change settings for automatic context, history and integrations. Editing and local commands have their own permission controls.

The chosen model, automatic routing and enabled features determine the recipients. These may include OpenAI, Anthropic, Google, Microsoft, Lenovo, DeepSeek, xAI, a custom API endpoint or a local model service such as Ollama. Account panels can contact providers in the background to refresh sign-in, usage, limits and credits. Optional summaries, titles and helper tasks can create additional requests. Local models may run on this device, but a custom endpoint, web search, connector or tool may still use a network service.

Configured connectors and plugins can access or change data in linked services under your account permissions. The bar allows supported connector requests automatically by default. Review or disable this access before using connected accounts. External tools, web sessions and providers have their own privacy, retention and deletion controls. Removing a local chat does not remove a provider's copy.

### Saved conversations, settings and credentials

**Saving chat history and backing up preferences are enabled by default.** When personal OneDrive is available, the default conversation folder is `OneDrive\WinStatusBar\Conversas`. Otherwise it is `%LOCALAPPDATA%\WinStatusBar\conversas`. You can change the history folder or stop saving messages. Stored conversations and associated files may include questions, model responses, file references and private context. A folder managed by a sync service can upload its contents to that service and make them available to other signed-in devices.

The settings backup uses personal OneDrive when available. It can include preferences, account labels, project identifiers and paths. The common copy and per-installation copies can retain earlier versions. You can disable settings backup separately from conversation history. Turning off either option does not erase existing files. Delete unwanted conversations in the app and review the current and previous folders, backups, recycle bins and any cloud version history.

WinStatusBar stores the API keys it manages in Windows Credential Manager on this PC. These keys are separate from preference backups. Authenticated requests use the credential for the configured service. Check custom service addresses before saving credentials. WebView2 profiles can store cookies and login state, and external command-line tools maintain their own authentication data. Sign out, remove saved keys and revoke access at the provider to invalidate credentials. Protect your Windows account and synced folders. Do not assume a local file is encrypted just because it is stored in your profile.

### Connectivity and removal

The installer and updater may contact Microsoft for the WebView2 runtime and GitHub for releases. An installation configured to use a local update source reads that folder. Network speed tests use Cloudflare test endpoints and generated data. Automatic speed tests are enabled by default and can be turned off. Network services receive connection information such as IP address and request time.

Uninstalling can remove the application's local data folder or preserve it when requested. The separate clipboard folder, custom history folders, synced files, credentials, provider records, logs and files you exported may remain. Review these locations and the relevant service accounts separately. If you contact the publisher about data you shared directly, identify the request without including additional sensitive data.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows (x64).

```
dotnet test tests/WinStatusBar.Tests/WinStatusBar.Tests.csproj -c Release
powershell -File tools/build-release.ps1 -SandboxTest
```

`tools/build-release.ps1` runs the tests, publishes the app (self-contained), packs it into a single installer and, without `-SandboxTest`, publishes the release to GitHub.

| Project | Purpose |
|---|---|
| `src/WinStatusBar` | WinUI 3 app: the bar, panels, chat and settings |
| `src/WinStatusBar.Core` | Collectors and logic without UI (metrics, AI integrations, updates) |
| `src/WinStatusBar.Collector` | Minimal collector called by Claude Code hooks |
| `src/WinStatusBar.Sensors` | Temperature sensor reader |
| `src/WinStatusBar.Automation` | Desktop automation helper |
| `src/WinStatusBar.CodexIAs` | Local model service used by the Office add-in |
| `src/WinStatusBar.Setup` | Per-user installer and uninstaller with the 3-step wizard |

## Changelog

See [CHANGELOG.en.md](CHANGELOG.en.md).

---

<sub>© 2026 Sidney Junior. All rights reserved. Claude, Codex, ChatGPT, Gemini, Antigravity, Copilot, Qira, Ollama, Windows and other names belong to their respective owners; WinStatusBar is not affiliated with these companies.</sub>
