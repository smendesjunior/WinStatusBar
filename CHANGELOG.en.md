# WinStatusBar changelog

Notable changes in each released version. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow [Semantic Versioning](https://semver.org/):
- **PATCH** for fixes;
- **MINOR** for new backward-compatible features;
- **MAJOR** for breaking changes.

The build number (UTC date and time) is what the updater compares; the version is for people.

## [2.17.0] - 2027-01-01 · build 20270101190253

### Added

- The Network panel can record up to 100 connection periods over 24 hours. This local history is off by default, excludes network names and addresses, and supports export and deletion.
- About and support now shows the last installation record, pending steps and a new check of WebView2 availability.

### Fixed

- Qira shutdown checks process ownership, honors cancellation and reports pending exits. File actions preserve completed work in their reports when a selected item disappears or a later check fails.
- Refreshing the power panel no longer triggers a settings change. Invalid model durations fall back individually. OneDrive backups can resume after temporary failures while protecting newer changes from another computer.
- Network charts distinguish adapter sets and missing readings. Manual and automatic speed tests coordinate access and count only confirmed uploads. Wi-Fi connection attempts survive reopening the panel.
- Claude retries respect the service deadline. Gemini and Microsoft credit readings verify their context. CPU, GPU, application, battery and clipboard panels distinguish incomplete readings.
- Improved tray recovery, shortcuts, contrast, scaling, usage charts and settings search. Setup checks WebView2 before replacing files and verifies removal steps before reporting success.

### Changed

- Updated Windows App SDK to 2.7.2, Win2D to 1.4.0 and the WebView2 SDK to 1.0.4443.33.

## [2.16.3] - 2026-12-31 · build 20261231122903

### Fixed

- Desktop actions verify the approved file and protect the destination during replacement. Word insertions preserve selected text, and closing a document with unsaved edits is blocked.
- Chat keeps replies tied to their conversation, marks incomplete responses and preserves conflicting copies in history. Media files are checked before opening.
- API keys are scoped to the configured service and endpoint. Codex verifies the session and authorization before starting a paid resume.
- Bars stay open on displays that remain connected. Network reporting distinguishes partial readings, missing responses and idle connections.
- Fixed clipboard history, shortcut handling, process identification, usage indicators and update recovery.
- The outer rainbow glow follows the outline and adjusts to dark backgrounds in apps such as Word and Edge. It stays visible throughout the animation and fades out before reaching the tabs or window title.

## [2.16.1] - 2026-12-30 · build 20261231022258

### Fixed

- The rainbow glow follows the entire pill and extends over the title bar when switching windows. A single layer avoids a seam at the title bar, and the outline stays visible on near-black backgrounds such as Edge's tab strip.

## [2.16.0] - 2026-12-29 · build 20261230024153

### Added
- Task tracking reads the active Antigravity conversation's task.md and checklists in replies from bar chats and actions.

### Fixed
- The activity panel and progress ring follow Codex plan updates even while a fallback is being generated. Completed plans can reach 100% before the response ends.

## [2.15.0] - 2026-12-29 · build 20261229130841

### Added

- CPU, memory, GPU and network charts scroll smoothly from right to left between readings. The numbers and sampling intervals stay the same. Upload and download traces move together.
- Charts follow each display's refresh rate at 59 Hz and above. They target 30 fps on PCs with up to four logical processors or up to 8 GiB of memory available to the app. The same target applies to displays with a lower or unknown refresh rate.

## [2.14.0] - 2026-12-28 · build 20261229025519

### Added

- Each monitor now sets the animation rate for its bar, chat and panels. Continuous effects target 30 fps at 60 Hz and follow the display's own refresh rate above 60 Hz, even when a slower display is connected.
- Rainbow outlines, AI icons, loading indicators and the speed test gauge keep the same motion speed when moving between displays. Hidden windows and collapsed modules stop requesting frames.

## [2.13.2] - 2026-12-28 · build 20261229022051

### Fixed

- Chat shows the current step and result checks in the progress card. Execution plans and intermediate results no longer appear in the answer.
- The desktop executor returns evidence to the model without repeating a completion prompt after each successful batch. It still sends recovery instructions when an action fails or a requested change remains unconfirmed.

## [2.13.1] - 2026-12-23 · build 20261223165710

### Fixed

- Codex chat looks up the plugin catalog when the request includes an `@name` mention. PowerShell syntax and automatic desktop action results no longer trigger the lookup.

## [2.13.0] - 2026-12-22 · build 20261223012848

### Added

- Settings now has a fixed sidebar, tabs by topic and Ctrl+F search. Permissions and plugins have their own page, and accounts are grouped by service.
- The AI picker groups chat, API, app and website options by company and uses the same animations as the Actions menu. A robot with a colorful visor identifies the automatic AI picker.

### Fixed

- The chat frame and message field now have concentric corners, including when a notice is visible.

## [2.12.3] - 2026-12-22 · build 20261223004520

### Fixed

- In chat, double-click selects a word and triple-click selects the entire message or draft.
- The chat window follows the pointer from the first movement when dragging its header.
- The desktop agent finishes a rename request once Windows confirms all selected items. If a web chat goes silent for a minute after a confirmed action, the panel reports the results and flags possible unfinished steps.

## [2.12.2] - 2026-12-22 · build 20261223001651

### Fixed

- Context, Web and Edit keep the Actions accent color while enabled, including when reopening the chat or switching themes.

## [2.12.1] - 2026-12-22 · build 20261223000512

### Fixed

- DeepSeek Chat can now open the sign-in popup and receive the authentication result on the original page. Background chats still block popups.

## [2.12.0] - 2026-12-22 · build 20261222225949

### Added

- DeepSeek Chat connects to the official site in its own browser profile, separate from API access. The panel shares context and returns Windows tool results to the conversation. Images use Windows text recognition.
- Optional Bing search for local AI, Copilot, Qira, Gemini, API and Antigravity. Search is opt-in per provider and conversation. Only the typed question goes to the search engine. Responses using these search results run in read-only mode.

### Fixed

- The panel stays open when another app takes focus during a request. Enabled Context, Web and Edit controls use the Actions accent color.
- Explorer context shows the number of selected items from the active tab, ignores navigation tree highlights and checks the selection again before acting.
- Rename stays in the original directory and preserves existing destinations. Requests to remove text from photo or file names use actual filenames, preserve extensions and report conflicts.

## [2.11.1] - 2026-12-22 · build 20261222223013

### Fixed

- In Edit mode, Copilot and Qira also receive text recognized locally by Windows from the first image when available. Copilot now checks for a file input before attaching a screenshot.
- Qira keeps citations in regular answers without appending them to Windows tool requests.

## [2.11.0] - 2026-12-22 · build 20261222222410

### Added

- The assistant receives terminal output, errors and exit status before answering. Commands start in the confirmed folder unless another working directory is specified.
- Assistants can list displays and read one monitor or the entire desktop on demand. Gemini web and Copilot no longer treat explicit quick actions as background requests.
- All in-panel assistants, including Qira, share verified window, folder and selection context. Direct requests for extension sorting, window controls and volume changes can run through Windows without waiting for a model.
- External chat shortcuts offer a local action switch before sending a request.

### Fixed

- Gemini web and Copilot use shorter tool instructions. The panel preserves complete batches and avoids treating JSON examples as commands.
- The local model selector falls back to an installed model when a saved choice is removed.

## [2.10.1] - 2026-12-22 · build 20261222214437

### Fixed

- Ollama now receives the typed request after the context and attachment data to help the model identify the intended action.
- When asked to minimize a window to the taskbar, the local assistant can correct a proposed side snap before moving the window.

## [2.10.0] - 2026-12-22 · build 20261222213740

### Added

- With editing and desktop control enabled, compatible Ollama models can now call Windows tools directly in chat. The local assistant receives the outcome of each step to decide what to do next.
- The bar tracks the original window when chat takes focus. In File Explorer, it supplies the actual names of up to 40 selected items, including hidden extensions.

### Fixed

- The executor checks whether a window was minimized, maximized, restored or closed. It refuses an action if another process has taken over the window handle.
- The local assistant can continue after inspecting Windows during a request to make changes. The bar avoids repeating completed operations and reports verified results when the model returns an empty reply.

## [2.9.4] - 2026-12-22 · build 20261222205535

### Fixed

- The local assistant understands more ways to ask for files to be grouped by extension in Portuguese. Selecting files and subfolders together in File Explorer now keeps the active folder in context. Only top-level files are moved.
- When a request requires a file change, the local assistant can continue after inspecting a window or listing a folder. If the change fails, the bar keeps the error and avoids reporting a successful inspection as task completion.

## [2.9.3] - 2026-12-22 · build 20261222184653

### Fixed

- With editing and desktop control enabled, the local assistant can sort files by extension in an attached folder or the active File Explorer tab. The bar verifies the tab and each move, leaves nested files alone and reports name conflicts.
- The desktop executor asks the local model to correct action plans returned as plain JSON and rejects filters that could cause a whole folder to move by mistake.
- When creating, listing, copying, moving or renaming files, the local assistant keeps the selected folder path even if Windows redirects Documents to OneDrive. The bar stops identical retries after a failed operation and shows the reason.
- The Ollama llama appears and animates again in the bar and agent menu while the model is working, including on multiple monitors.

## [2.9.2] - 2026-12-17 · build 20261217223348

### Fixed

- Task tracking keeps in memory the steps of the 20 most recently followed conversations. Previously, after the 20th conversation since the bar started, new conversations replaced each other and the bar reloaded the steps on every switch.
- Clipboard history keeps the icons of the 96 most recently used apps. Previously, after the 96th app, new ones replaced each other and their icons were read again.

## [2.9.1] - 2026-12-17 · build 20261217215750

### Fixed

- Task tracking keeps the read position of the 20 most recently read conversations. Previously, after the 20th conversation since the bar started, new conversations replaced each other and the bar reread the whole file on every switch.
- Find duplicates keeps going when a file is open in another program, cannot be read, or was deleted during the scan. The result says how many files were left out of the comparison.
- In audio and video conversions, if the temporary output cannot be deleted, the bar shows the conversion error or the cancellation instead of the cleanup error.

## [2.9.0] - 2026-12-17 · build 20261217141317

### Added

- The Gemini row now shows the tasks that GemLatch Switch hands to Gemini, such as requests from Antigravity: the project, the current step (task received, reading files, searching the code) and when Gemini is waiting for your permission. Antigravity keeps its own tasks. While a request is delegated, the bar follows Gemini, the agent doing the work.

### Changed

- Gemini quotas now refresh at the same interval as Codex and Antigravity: every minute in real-time mode instead of every 5 minutes. The bar also rereads the quota when a GemLatch task ends.

### Fixed

- The chosen quota interval now applies to Gemini as soon as the bar starts. Previously, an interval longer than 5 minutes only took effect after saving the settings again.

## [2.8.4] - 2026-12-16 · build 20261216134650

### Fixed

- The Antigravity quota icon is now monochrome and follows the bar theme. The activity pill keeps its animated color logo.
- The first quota now has more space when it sits directly after the activity pill. Spacing between quotas stays the same.

## [2.8.3] - 2026-12-16 · build 20261216133835

### Fixed
- The bar now shows the Antigravity name and icon for its five-hour and seven-day quotas. Details still show which models share each limit. Agent menu tooltips now reflect the displayed quotas.
- The pill and menu now match the animation to the active agent. The Antigravity peak rises from a fixed base, a bright ring circles Grok's dark center, and three particles orbit Qira's core. Copilot highlights converge at the center, the Gemini star turns in quarter steps, and the DeepSeek whale swims.
- The Ollama animation only appears when Ollama is the active local server.

## [2.8.2] - 2026-12-16 · build 20261216131320

### Fixed

- Antigravity now follows the selected quota refresh interval. In real-time mode, the bar checks usage every minute. Reset countdowns keep ticking between checks, and the bar checks again when a limit resets.
- When several agents are running, Automatic mode now recognizes Antigravity in the foreground. The agent pill animates its app icon during a task. Pinning Qira also shows hybrid chat activity.
- The agent menu animates working agents again. AI requests from the Actions menu now appear in the pill just like chat requests.

## [2.8.1] - 2026-12-16 · build 20261216122808

### Fixed

- The Actions menu now opens directly to categories such as PDF, Word, Excel and PowerPoint. Categories that match the current selection appear first. Search results are grouped by category, and Back returns to the previous category or search.

## [2.8.0] - 2026-12-16 · build 20261216120906

### Added

- The new Actions menu suggests tasks for selected files, text, slides, cells and drawing objects. Choose directly from a single searchable list or save your own instructions.
- Merge PDFs, convert images, run OCR, organize file copies and trim media locally. Other actions can use the current AI selection, including automatic routing and the desktop executor when enabled.
- Edit the open selection in supported Windows controls, Word, Excel, PowerPoint and AutoCAD. Native edits recheck the target. Excel changes go to a copy of the sheet. Tools and app support vary by task.

### Changed

- The chat panel opens in the center of the work area with the configured shortcut and near the top when opened from the bar. It has more space between controls, rounded acrylic corners, a deeper shadow, Windows accent colors and transitions that respect system motion preferences.
- Chat replies and user messages now appear in separate bubbles. The model, response time and copy button are grouped in the reply footer.

## [2.7.4] - 2026-12-15 · build 20261215201858

### Fixed

- Switching between monitors with different display scales no longer leaves the clipboard panel partly transparent or enlarges cards until the frame cuts them off.
- Clipboard thumbnails now show the full image at its original aspect ratio. For copied image files, the filename appears below the preview so it stays clear of the image.

## [2.7.3] - 2026-12-15 · build 20261215122209

### Fixed

- The Windows compositor now animates clipboard content while the acrylic frame and shadow stay in place. Opening or closing the panel no longer moves two windows on every frame. Reversing the animation keeps the current position.

## [2.7.2] - 2026-12-15 · build 20261215121140

### Fixed

- Switching categories or reopening the clipboard could jump to the middle or end of the history. The list now starts at the first card and respects scrolling that begins immediately after a switch.
- The clipboard reuses category buttons when switching tabs if all categories fit on screen.

## [2.7.1] - 2026-12-15 · build 20261215120238

### Fixed

- Opening the clipboard no longer rebuilds every card or forces a second layout during an animation. The list keeps its containers when reopened and prepares the shadow in advance.
- A local disk index keeps full clipboard text and rich formatting out of the resident list. Text previews, file thumbnails and searches load on demand in the background. Original items stay in their existing files.
- Pinned is always the second clipboard tab. The remaining categories follow in alphabetical order.

## [2.7.0] - 2026-12-15 · build 20261215114227

### Added

- Name any clipboard card with the pencil or F2. Search by name, edit it later or clear it. Copy and paste still use the original content.
- Enable automatic names for new copies on this PC in Clipboard settings. The same lightweight model selector used by Choose for me can send a filtered excerpt of up to 160 characters, a domain, a filename or image dimensions and the source app to a provider. Filtering can miss private data. This setting is off by default. Existing cards are processed only when you request a suggestion.

### Fixed

- Smoothed the floating bar's corners and softened the wider shadow. Opening and closing follow Windows composition frames, moving the bar and shadow together.

## [2.6.0] - 2026-12-15 · build 20261215110451

### Changed

- The clipboard bar floats above the taskbar with an acrylic background, larger rounded corners and a more prominent shadow.
- Pinned items appear only in **Pinned**. Unpinning an item returns it to clipboard history and its original category.
- The filter bar stays in place when you switch apps. Type an app name in search to find items copied from it.

### Fixed

- Rapid wheel scrolling and incoming copies preserve the current scroll position. An offscreen card can no longer pull the list back to the beginning when it regains focus.

## [2.5.0] - 2026-12-15 · build 20261215033725

### Added

- Win+V and the clipboard button now open a full-width bar at the bottom of the current monitor. Drag the handle to resize it and use the mouse wheel or arrow keys to browse cards. Existing history, pins and emoji shortcuts are preserved.
- The bar slides in and out, and cards move aside for new copies. Hover over a card to copy, pin or delete it. Press Space for an inline preview. Animations follow the Windows motion setting.
- Keep copying from other apps while the bar stays open. Use the pin button to dismiss it on focus loss, filter by type or source app, or type to search.

## [2.4.2] - 2026-12-14 · build 20261215024622

### Fixed

- For accounts with only a weekly limit, the 7-day label and percentage now align with the center of the Codex or Claude icon, even at smaller text sizes.

## [2.4.1] - 2026-12-14 · build 20261215012659

### Fixed

- Claude quotas keep updating when temporary access expires and the sign-in is still valid. If checking the account does not renew access, WinStatusBar starts Claude Code in safe mode without sending a prompt to the model.
- The bar, menus and alerts recognize the weekly Codex limit even when it comes first. Accounts that report only a weekly limit for Codex or Claude now show a single 7-day row.

## [2.4.0] - 2026-12-14 · build 20261214222542

### Added

- The Codex quota menu shows the OpenAI API balance as soon as the billing dashboard responds, even when charts are slow or unavailable. Sign in once with billing access. WinStatusBar reuses the session while it remains valid.

### Fixed

- The AI pill matches the height of the search box. Its glow fades smoothly over the title bar below without blocking clicks.
- Floating panels reserve space for the scrollbar. Network controls, charts and lists resize with the adapter details, and other panels fit the available screen space.

## [2.3.14] - 2026-12-14 · build 20261214161651

### Fixed

- WinStatusBar once again fills the full height reserved by Windows. Clipping introduced in 2.3.12 could expose a strip of wallpaper above maximized File Explorer windows and shrink the icons.

## [2.3.13] - 2026-12-14 · build 20261214160744

### Fixed

- Adaptive backgrounds now follow subtle title bar gradients even when apps such as Codex apply a lighter tint over Mica, preventing a visible seam.

## [2.3.12] - 2026-12-14 · build 20261214155901

### Fixed

- Maximized File Explorer windows can extend their title bar buttons into the reserved desktop area. WinStatusBar now leaves that strip visible and clickable.

## [2.3.11] - 2026-12-12 · build 20261212040509

### Fixed

- History cleanup now counts all recognized conversations before confirmation and preserves unrelated files, sync conflicts and conversations that changed after the count.
- A delayed AI summary can no longer replace newer messages. Clearing clipboard history also keeps items copied or pinned while the confirmation dialog was open.
- OneDrive settings recovery survives a restart and applies preferences as soon as they arrive.
- Clipboard history retries a failed load, limits pending captures and enforces the storage limit when file backups finish.
- The network graph now covers the last minute across sampling intervals. Slow local AI and sensor queries no longer hold up the entire sampling loop. Disabled panels skip background preloading.
- The CPU panel reuses the bar’s latest total usage reading, avoiding a separate query for every core.

## [2.3.10] - 2026-12-11 · build 20261211135308

### Fixed

- The rainbow agent pill animates the icon of every working provider, including Gemini, Antigravity, Copilot, and Lenovo Qira.

## [2.3.9] - 2026-12-11 · build 20261211134443

### Fixed

- Antigravity quota shows the five-hour window before the weekly window for each model group.

## [2.3.8] - 2026-12-11 · build 20261211131236

### Fixed

- Antigravity quota uses the CLI command that waits for authentication. The indicator stays visible when a refresh fails and shows when sign-in is required.
- Antigravity quota distinguishes the five-hour and weekly limits. Running tasks from the Antigravity desktop app also appear in the agent menu.

## [2.3.7] - 2026-12-05 · build 20261206001706

### Fixed

- Codex quota shows up right after Codex is installed: while Codex is missing, the bar looks again every 2 minutes instead of backing off longer each time.
- Codex "Sign out" and "Sign in" also find the CLI through PATH and the Codex Store app; if nothing is found, the window lists where it looked.

## [2.3.6] - 2026-12-05 · build 20261205234343

### Fixed

- The right end of the bar no longer turns white: the bar window no longer paints the default white background and is fully redrawn whenever it is positioned.
- The bar no longer flickers: the 2.3.5 attempt, which rebuilt the background on every size change, was removed.

## [2.3.5] - 2026-12-05 · build 20261205195400

### Fixed

- The right end of the bar no longer turns white after a resolution, scale or monitor change: the transparent background now follows the bar's new width.

## [2.3.4] - 2026-12-05 · build 20261205144555

### Fixed

- The clipboard panel opens instantly right after WinStatusBar starts: the window, the button and Win+V are ready before the history, which now loads in the background ("Loading history…"). Previously the button did nothing for up to a minute.
- Applying history limits no longer freezes the panel; files of removed items are deleted in the background.
- Claude Code folder moved with `CLAUDE_CONFIG_DIR` (e.g. to another drive): the bar now reads the account and resumes running sessions from that folder instead of `%USERPROFILE%\.claude`.

### Changed

- Clipboard history is limited to 500 items by default, including existing installs that had no limit (oldest items are deleted; pinned items never are). This can be changed in Settings › Clipboard.

## [2.3.3] - 2026-12-05 · build 20261205143654

### Fixed

- Clipboard history is always available: Win+V and the bar button open the panel instantly. Clipboard content is now read on a dedicated thread; previously an app slow to hand over copied data (a busy browser or Electron app) froze the bar and the panel opened about 20 seconds late.
- Much faster history loading: a single index replaces reading thousands of files (30 to 70 seconds on a cold disk). Clicking the button while history loads is no longer ignored; the panel opens as soon as it is ready.

## [2.3.2] - 2026-12-05 · build 20261205040454

### Removed

- Removed the detected AI panel and integration with the Codex model picker. On startup, WinStatusBar disconnects links created by earlier versions. Model checks remain available for the bar and the Office add-in.

## [2.3.1] - 2026-12-05 · build 20261205034501

### Fixed

- Fixed model catalog creation when connecting WinStatusBar to Codex ("The node already has a parent.").

## [2.3.0] - 2026-11-29 · build 20261129192702

### Added
- Bar "…" menu: a "Restart WinStatusBar" option that closes the bar the normal way and opens it again right away.

### Changed
- Bar shortcuts now share the same optical size: each glyph gets its own size so folder, document, downloads, Task Manager, Settings and clipboard look equally large and heavy.
- Redrawn Microsoft Store icon: sharp, with the same stroke as the other shortcuts, a body the size of the Task Manager icon and the bag handle above it, like the official icon.

### Fixed
- The bar froze for about 3 s right after appearing: startup services now start one at a time, with the bar drawing and responding in between, and the clipboard history and emoji catalog load in the background. Measured on this PC: from 3.2 s down to 0.45 s.

## [2.2.0] - 2026-11-23 · build 20261123115945

### Added
- Hardware › Hardware sensors: an option to read CPU, memory, GPU and temperatures with LibreHardwareMonitor and the PawnIO driver, the same pair Lenovo Legion Toolkit uses. When on, it replaces the Windows readings item by item: CPU load, average core clock and fastest core, memory in use, GPU load and memory, and temperatures. Anything it cannot read still comes from Windows. Off by default.
- Turning it on checks what is missing: it reuses PawnIO if another program already installed it (for example Legion Toolkit), offers to install only the driver from the official winget package, and authorizes or renews the protected reader with one Windows prompt. LibreHardwareMonitor runs in the protected reader only while the option is on.

## [2.1.10] - 2026-11-22 · build 20261122102346

### Fixed
- Claude Code sign-in that kept dropping (taking the Claude quotas with it): the Codex model check and the bar's renewal started a hidden Claude Code and force-killed it. When that happened mid sign-in renewal, the new token was lost and Claude Code wiped the sign-in on its next run. The bar never force-kills Claude Code anymore: it closes its input and lets it exit on its own.
- While the sign-in is about to expire (within 6 minutes, the window in which Claude Code renews), the bar no longer starts Claude Code to read the model list: it uses the saved list and lets Claude renew by itself.
- Sign-in already cleared by Claude Code: the quota shows "sign in again" without starting Claude Code every 5 minutes.
- Task tracking: at most one plan inference every 10 minutes across all conversations, and none while an analysis is running in the report editor.

## [2.1.9] - 2026-11-21 · build 20261121164149

### Fixed
- Automatic title updates now run hourly, process up to five conversations per round, and space out service requests. HTTP 429 ends the current round and postpones further attempts.

## [2.1.8] - 2026-11-21 · build 20261121143015

### Fixed
- Copilot credits on PCs where Copilot is signed in: the reading gave up after 5 s on the Microsoft sign-in page, before the automatic redirect finished. It now waits up to 25 s and only treats it as signed out when the page asks for a password, code or account.
- When the credits page asks to sign in again, the Copilot panel shows a notice and a Sign in button that opens the page to sign in once. Before, there was no way to do this from the bar.

## [2.1.7] - 2026-11-21 · build 20261121141458

### Fixed
- Claude quota stuck for almost an hour: after a rate limit (HTTP 429) the wait doubled up to 60 min and survived restarting the bar. It now stays between 5 and 15 min.
- Copilot quota: when Microsoft asked to sign in again (for example, with an authenticator code), the bar stopped checking for good. It now retries every 30 min and recovers on its own after signing in.
- Antigravity sign-in not recognized: after a "signed out" reading the bar only checked again 30 min later, even after a restart. It now checks every 3 min, always silently, without opening browser tabs.

## [2.1.6] - 2026-11-21 · build 20261121140123

### Fixed
- Task tracking uses much less Codex quota when the conversation has no recorded plan:
  - the plan is inferred by the light model (GPT-6-Luna) instead of the default model, whose description says "Fast";
  - the first inference runs right away; later ones wait for the conversation to settle (60 s without changes or the turn ended), at least 5 minutes apart and at most 12 per conversation;
  - the call uses short base instructions instead of Codex's coding instructions.
- The minimum interval between summaries now ranges from 5 to 30 minutes. Lower saved values become 5 minutes.

## [2.1.5] - 2026-11-21 · build 20261121033326

### Fixed
- Antigravity quota checks no longer open sign-in tabs in the background. Manual sign-in remains available.
- Keeping the mobile hotspot on disables the Windows idle timeout to prevent repeated shutdowns and restarts.

## [2.1.4] - 2026-11-18 · build 20261118225104

- The model picker identifies the last available catalog after a refresh fails.

## [2.1.3] - 2026-11-18 · build 20261118191725

### Fixed
- The model check removes stale account entries after receiving the active account's catalog.

## [2.1.2] - 2026-11-18 · build 20261118165058

### Fixed
- Repair preserves the Codex model catalog when Codex-LB is the active provider.

## [2.1.1] - 2026-11-17 · build 20261117235214

### Fixed
- Refresh the custom Codex model picker from the current account catalog while preserving existing entries and settings. Network failures keep models intact; new models are added on the first sync as well.

## [2.1.0] - 2026-11-17 · build 20261117145423

### Added
- Settings › Network › "Keep hotspot always on": turns on the Windows mobile hotspot at sign-in and turns it back on within 30 seconds whenever it goes off. Turning the hotspot off from the bar disables the option.

## [2.0.10] - 2026-11-17 · build 20261117134344

### Changed
- Network panel: buttons in two equal-width rows (Ethernet and Speed test; Wi-Fi, Bluetooth and Hotspot). The Ethernet button is always shown and disabled when no cable is connected.

## [2.0.9] - 2026-11-17 · build 20261117130015

### Fixed
- Network panel: the Wi-Fi, Bluetooth and Hotspot buttons now have the same width and Hotspot is no longer cut off at the edge.

## [2.0.8] - 2026-11-17 · build 20261117025853

### Fixed
- Claude quota stuck: when the Claude Code login expires, the bar asks Claude Code itself to renew it (`claude auth status`) and queries again.
- Transparent bar uses a single text color: it measures the wallpaper behind every part and picks white or black by the best contrast at the hardest spot.

## [2.0.7] - 2026-11-16 · build 20261116102139

### Fixed
- Claude Code sign-in that kept disappearing: with Claude Code's access token expired, the bar's task tracking called Claude Code every few minutes, and each call tried to refresh the sign-in at the same time as the open Claude. The refresh failed and Claude Code removed the sign-in from the PC. The bar no longer calls Claude Code while the access token is expired and waits for Claude itself to refresh it.

## [2.0.6] - 2026-11-15 · build 20261116023730

### Fixed
- GPU, memory, network and battery panels open fully filled on click. The slow parts (GPU driver and DirectX details, memory modules, network adapter, apps using the most network and memory, battery details and history) are now read in the background 15 s after the bar opens and every 10 minutes; on open, the panel shows the last result and refreshes behind it.

## [2.0.5] - 2026-11-15 · build 20261116021306

### Fixed
- Bar: the gray hover highlight has the same height on every block. Quota blocks were shorter than the network, CPU, RAM, GPU, battery and task blocks.

## [2.0.4] - 2026-11-15 · build 20261116020431

### Fixed
- Bar: the font size stays fixed. It is computed once for the screen (width and scale), the language and the visible blocks, with headroom for changing numbers, and only recomputed when one of those changes. Before, it was recomputed every 3 seconds and the text kept changing size on its own. If some text grows beyond the headroom, the font drops one step and stays there, without cutting any information.

## [2.0.3] - 2026-11-15 · build 20261116015747

### Added
- Task panel: the Claude row shows the Claude API next to the plan ("API used US$ …", like the OpenAI API on the Codex row), read in the background from Anthropic's reports. It only shows once an Anthropic key is saved on the Claude Code card.

## [2.0.2] - 2026-11-15 · build 20261116014801

### Fixed
- Bar: the "Ask your AI" box stays fixed in the exact center of the screen. Each side of the bar fits its own half (gaps shrink first, then the text, evenly across the whole bar); the box only moves off center if not even the smallest text size fits.

## [2.0.1] - 2026-11-15 · build 20261116014103

### Fixed
- Bar: the "Ask your AI" box is back in the exact center. The task block is still the widest, but only with the room left in the left half; the box only moves off center when a side really doesn't fit.

## [2.0.0] - 2026-11-15 · build 20261116013255

### Added
- API keys right on each account card (Settings › AIs and accounts): Claude Code and Codex get a chat key and an admin key, each with a box showing the saved key as dots plus Save/Update (the key is checked before saving) and Remove buttons.
- Claude API: with an Anthropic chat key saved, "Claude API" shows up in the bar's AI picker, like "OpenAI API".
- Claude quota menu: a new "Claude API" column with tokens and spend for the last 30 days from Anthropic's official reports (requires the admin key). It only shows once an Anthropic key is configured.

### Changed
- The OpenAI admin key moved from "OpenAI API usage and spend" to the Codex card.
- Bar: each quota block is only as wide as its own text, and the running-task block is always the widest.

## [1.23.3] - 2026-11-15 · build 20261116012340

### Fixed
- Wi-Fi, CPU, memory, GPU and battery panels: no line wraps into two anymore and no text is shortened. Each panel takes the width its text needs (at least the previous width), with no leftover empty space. Reading labels no longer appear twice.
- Bar: the running-task block is always the widest one, and quota blocks keep the name and percentage side by side (the slack goes to the end of the block).

## [1.23.2] - 2026-11-15 · build 20261116005844

### Fixed
- CPU, GPU, memory, network and battery panels: the specifications on the right show in full again. A long value on the left (such as the speed with the fastest core) squeezed that column, its text wrapped letter by letter and the panel became tall, empty and clipped. Both columns now have fixed widths in a 3:2 ratio and text only wraps between words. CPU speed fits on one line: "3.14 GHz (peak: 3.93 GHz)".

## [1.23.1] - 2026-11-15 · build 20261116004237

### Fixed
- Chat titles: older and pinned chats not in the "DD/MM/YYYY - Topic - Subject" format are now renamed too (before, only chats from the last 7 days near the top of the list were). Automatic rounds rename up to 30 at a time; "Rename now" renames all of them.
- Chats that start with just a greeting, and model replies without the separator, no longer stay untitled.

## [1.23.0] - 2026-11-15 · build 20261115234853

### Added
- ChatGPT and Codex chat titles: a "Rename now" button in Settings › Models runs a round right away.

### Changed
- Automatic renaming is now on in every installation, existing ones included (once; if you turn it off later it stays off). Chats already in the "DD/MM/YYYY - Topic - Subject" format are never changed.

## [1.22.0] - 2026-11-15 · build 20261115233202

### Added
- Chat titles: the option in Settings › Models now also renames local Codex conversations (app and CLI, including project ones) to "DD/MM/YYYY - Topic - Subject" through Codex itself, without editing its files. Subagents, automated runs and bar conversations are left as they are.

## [1.21.0] - 2026-11-15 · build 20261115230714

### Added
- ChatGPT chat titles: a new option in Settings › Models renames new ChatGPT chats (web, Windows app and mobile) to "DD/MM/YYYY - Topic - Subject" every 10 minutes. Titles are generated by the lightest model on your account, using the Codex sign-in the bar already uses for quotas. Off by default.

## [1.20.10] - 2026-11-15 · build 20261115170402

### Fixed
- Bar: every module and shortcut stays visible all the time; nothing is moved into the "…" menu anymore. When one side needs more room, the "Ask your AI" box shifts toward the side with spare space instead of hiding tools, and the current task uses any leftover width.
- AI quotas: the Codex, Claude, Gemini and other quota blocks now have the same width, so their hover highlight is identical.

## [1.20.9] - 2026-11-15 · build 20261115152956

### Fixed
- Bar: Codex, Claude, Gemini, Copilot and Qira logos are rendered at their exact display size with high-quality downscaling, so they are sharp, without blur or jagged edges.
- Claude: the bar no longer renews the Claude Code sign-in by itself. Renewing rotated the token, and a Claude Code process that was already open could end up wiping the sign-in. Only Claude Code renews it now.

## [1.20.8] - 2026-11-15 · build 20261115151606

### Fixed
- Bar: a single text size across all modules. When space runs short, text shrinks evenly on both sides (previously only the right side shrank).
- Bar: the same padding and icon-to-text spacing in every module, including the AI quotas.
- CPU and GPU: the first line no longer mixes two text sizes; the battery's second line follows the other modules.

## [1.20.7] - 2026-11-15 · build 20261115150548

### Fixed
- Antigravity: the card no longer shows "not signed in" right after the PC wakes up. agy reports that while the network comes back; the bar now keeps the sign-in and checks again in 2 minutes.

## [1.20.6] - 2026-11-15 · build 20261115145613

### Fixed
- Bar: text 1 px larger, smoother.
- Battery: smaller icon and percentage, with the icon centered above the percentage.

## [1.20.5] - 2026-11-15 · build 20261115144013

### Fixed
- Battery: slightly smaller icon, matching the other icons in the bar.

## [1.20.4] - 2026-11-15 · build 20261115142841

### Fixed
- Battery: the icon is now the same one as the Windows 11 tray (system font), sharp in every state; green when plugged in, red when critical.

## [1.20.3] - 2026-11-15 · build 20261115140303

### Fixed
- Bar: text uses Segoe UI at regular weight, matching File Explorer, without jagged edges.

## [1.20.2] - 2026-11-15 · build 20261115133403

### Fixed
- Battery: the percentage now sits below the icon, at the same size.
- Battery: the icon is drawn without rescaling, so every state is sharp.

## [1.20.1] - 2026-11-14 · build 20261115003743

### Fixed
- Bar: tighter spacing between blocks; right-side blocks now sit next to the "Ask your AI" box with the same gap as the left side, and shortcuts stay at the right edge.
- Network: the Wi-Fi icon gets 2 px of extra room from the AI box.
- Battery: the remaining time no longer says "remaining" (e.g. "≈ 26 min").

## [1.20.0] - 2026-11-14 · build 20261115000936

### Added
- CPU: the bar now also shows the fastest core's clock after the all-core average (the one Task Manager shows), e.g. "2.71 GHz / 4.63 GHz". It also appears in the tooltip and the CPU panel.

### Changed
- CPU: utilization (%) moved to the block title, before the temperature ("CPU · 57 % · 70 °C").

## [1.19.0] - 2026-11-14 · build 20261114211049

### Added
- Google Antigravity quota in the bar: the "Quota in the bar" switch for Antigravity in Settings › AI order can now be turned on. The block shows the weekly limit of each model group (Gemini; Claude and GPT), read every 30 min from the agy /usage screen; clicking it opens the details with each group's reset time and a "Refresh now" button.

## [1.18.0] - 2026-11-14 · build 20261114202511

### Added
- Network panel: the "Mobile hotspot" button opens a menu right in the bar, like Windows Settings: turn it on and off, which connection to share, network name, password and band (with "Edit"), connected devices and the QR code to connect from a phone. The link to Windows Settings stays at the bottom of the menu.

## [1.17.0] - 2026-11-14 · build 20261114201248

### Added
- Network panel: an "Apps using the most network" list with the 5 apps receiving and sending the most right now (average of the last 3 s), refreshed every 2 s. The numbers come from Windows network events, read by the bar's sensor helper with administrator permission (the same one used for CPU temperature); the first time, the panel asks you to authorize or renew that permission.
- CPU usage for each app in the apps list, summed over its processes (100% = all cores).

### Changed
- The open-apps list (with process search and "End task") moved from the CPU panel to the memory panel.

### Fixed
- Bar executor: when OneDrive has moved Desktop, Documents or Pictures, a file requested in the profile's Desktop folder went to a folder that doesn't show on screen. The path now goes to the real folder, and the AIs are given those folders' real paths.

## [1.16.1] - 2026-11-14 · build 20261114193154

### Fixed
- Google Antigravity: a chosen model that dropped out of agy's list (e.g. Claude and GPT-OSS, which leave the Starter plan on 2026-11-18) now falls back to the default model in the chat instead of failing on every send.
- Google Antigravity: the "model not in your plan" error is shown in plain Portuguese, with a hint to pick another model.

## [1.16.0] - 2026-11-14 · build 20261114191823

### Changed
- Google Antigravity is now an AI of its own in the bar: it has its own "Google Antigravity" entry in the chat's AI picker (its models used to live inside Gemini's model picker) and its own row in the agents menu, with a weekly-limit ring for each model group (Gemini; Claude and GPT), the time until reset and the plan. Gemini's row shows only Gemini's quotas again. It also joins the AI order in Settings › Quotas and tasks.

## [1.15.0] - 2026-11-14 · build 20261114190753

### Added
- Google Antigravity quota: the weekly limit left for each model group (Gemini; Claude and GPT) shows on Gemini's row in the agents menu and in Gemini's quota tooltip, with the time until it resets. It's read every 30 minutes from agy's own /usage screen, opened without a window; reading it doesn't use quota.
- "Google Antigravity" card in Settings › AIs and accounts: the agy sign-in's account and plan (separate from the bar's Gemini), weekly quota, "Update now", "Sign in" and "Switch account" (open agy in a terminal) and "Install…" (winget) when agy isn't on the PC.

## [1.14.0] - 2026-11-14 · build 20261114183948

### Added
- Google Antigravity as an AI, through the official CLI (agy) with your Google account. The models available to your account (today Gemini 3.8 Flash, Claude Sonnet 4.6, Claude Opus 4.6 and GPT-OSS 120B) are read from agy itself, so new ones show up and removed ones go away on the next model check.
  - In Codex: they appear in the model picker as "Antigravity — …". They answer in text and can read the conversation's folder; they don't edit files or run commands (Codex runs the actions, as with the other bar AIs).
  - In the bar's chat: they appear in Gemini's model picker as "Antigravity — …". Without the pencil they are read-only; with the pencil they can edit files but not run commands; with full PC access, everything is allowed. The conversation continues in the same Antigravity chat.
  - Permissions apply per request only and never change agy's own settings.

## [1.13.3] - 2026-11-14 · build 20261114182431

### Fixed
- Check and update models: Gemini and Copilot account modes are now tried one by one, and the ones that require a subscription on the site (e.g. Gemini's "Código e análise" / Gemini 4 Argon) are removed from the Codex picker and the bar's chat, with the reason in the refused list. Before, the paid mode stayed listed and only failed when sending. The subscription offer is always dismissed with "Not now", and the previously selected mode is restored at the end.
- When a site mode can't be found while sending, the log records what the menu showed, for diagnosis.

## [1.13.2] - 2026-11-14 · build 20261114175709

### Fixed
- Codex: very long conversations (over 64 MB, e.g. with many images) no longer fail with "413 Payload Too Large" at the bar's gateway, including /compact. With your account's models, large requests are streamed unchanged to OpenAI or Ollama; only the bar's AIs keep the 64 MB limit and ask you to start a new conversation.

## [1.13.1] - 2026-11-13 · build 20261113130704

### Fixed
- Automatic speed test: the unit now shows on both values, as in "D 96.7 Mb/s · U 99.3 Mb/s".

## [1.13.0] - 2026-11-13 · build 20261113130130

### Added
- Automatic speed test every 10 minutes: the network panel has an "Automatic test" row under the link rate, with D (download), U (upload), the ping of the last test and how long ago it ran. The test is light (about 16 MB at most). It pauses on metered networks (data plans, roaming or a USB-tethered phone), without internet, while the screen is off and during a manual test. It is turned on and off together with the speed test in Settings.
- Process search in the CPU panel: the box under "Apps" searches every process, including hidden and background ones, by executable name, description or window title. "End task" ends every process of that executable after a confirmation. Essential Windows processes show up in the search but can't be ended from it.

### Fixed
- App list: File Explorer and the shell windows are treated as protected again (no forced end), and the touch keyboard and emoji panel no longer show up as apps.

### Changed
- Win+V: the log records how long the bar takes to handle the shortcut and why the panel closed, to diagnose cases where it doesn't open.

## [1.12.3] - 2026-11-12 · build 20261112143828

### Fixed
- Pasting a clipboard item (Win+V) into the app you came from: the bar now hands focus back to that app before closing the panel and sends Ctrl+V only once the app is really in front. Before, the panel closed first, Windows sometimes activated another window, and Ctrl+V landed in the wrong place or nowhere. Apps running as administrator, which Windows protects, get the item ready for your own Ctrl+V.
- Win+V sometimes not opening the panel: when Windows refuses focus, the bar retries and, if that still fails, shows the panel on top of everything instead of behind the current window. The shortcut also recovers faster (within 5 s instead of 30 s) when Windows drops the keyboard hook on its own.
- Shadow around the chat's picker capsule and input box: it now follows the rounded corners, without the dark smudge and clipped corners.

## [1.12.2] - 2026-11-12 · build 20261112141822

### Fixed
- Chat model picker in "Gemini · API key" mode: models Google refuses for your key (retired ones such as Gemini 2.5, or ones your plan has no access to, such as Gemini 4 Argon and 4 Carbon) are now hidden, as they already were in Codex and the Office add-in. Before, this picker read Google's list directly and showed every model.
- A saved model choice that left the list falls back to the default model, and a Gemini CLI request refused by Google removes that model from the list right away.

## [1.12.1] - 2026-11-12 · build 20261112140401

### Changed
- Bar text is Semibold for both titles and values (network speed, GHz, GB, percentages). At Medium the small values still looked thin; the size is unchanged, so the bar doesn't get wider.

## [1.12.0] - 2026-11-12 · build 20261112133228

### Added
- Chat hover glow: buttons and pills light up softly in the Windows accent color while the mouse is over them; an active pill also shows a short accent line underneath. At rest they look exactly like native WinUI 3 controls. The glow is skipped when Windows animations are off or High Contrast is on.

### Changed
- Chat panel visual refinement in the WinUI 3 / Fluent style: every button is round, the AI, project and model selectors sit together in one capsule with thin dividers, the toolbar is regrouped (attach, Context, Web, Edit … options, dictation, voice, send), the send button uses the native accent style, and answers have a small avatar.
- The message box keeps its original shape and now has a light shadow outside it for depth over the acrylic.
- Chat menus (destination, attach, options, voice, continue, project, model) and the effort picker have concentric rounded corners.
- The chat follows a Windows theme change even while it stays open.

### Fixed
- Bar text is actually bolder now: the weight 450 from 1.11.0 was rejected by WinUI, so the bar stayed at Normal. It now uses the Medium weight.

## [1.11.0] - 2026-11-12 · build 20261112124208

### Added
- Only models that actually answer: the model check sends a short test request to every model of the key-based APIs (Gemini by API key, DeepSeek, Grok and custom APIs). Models the service refuses (retired or not included in your plan, such as Gemini 2.5 Pro, which Google no longer offers to new keys) are removed from the bar, Codex and the Office add-in lists, with the reason shown in Settings › Codex and models. Models that are only out of quota right now stay listed and are flagged.
- A regular request refused the same way also removes the model right away, and the error explains why.
- Automatic sync: the forwarder checks the models on its own every 6 hours (and 3 minutes after starting when the last check is older than 6 hours). The Office add-in reloads the list every 2 minutes.

### Fixed
- Claude in Codex with commands: programs installed while the bar was already running (for example Android's adb) were invisible to Claude, which spent minutes searching for or trying to install tools that were already there. Claude, Codex and Gemini CLI now get the current Windows PATH on every request.
- Google errors wrapped in a list (`[{"error": …}]`) showed only "HTTP 404"; the reason is shown now.

### Changed
- Slightly heavier bar text (Segoe UI Variable weight 450, between Normal and Medium).

## [1.10.4] - 2026-11-11 · build 20261112004236

### Fixed
- Windows sign-in: the bar draws itself before starting its readings (CPU, GPU, battery, temperatures, quotas, Codex, Claude Code and chats), which now start right after the first paint. At sign-in those readings competed with the bar for disk and CPU.
- Windows sign-in: the bar starts at above-normal priority and goes back to normal once its services are up, so it does not lose out to the other programs starting at the same time.

### Changed
- The startup log splits .NET and WinUI time and lists the libraries loaded before the bar appears.

## [1.10.3] - 2026-11-11 · build 20261112001012

### Fixed
- Windows sign-in: the bar shows up much sooner. It was already started together with Explorer, but it only drew itself after starting Codex, the model bridge, the Copilot, Gemini and Qira sessions, the clipboard history and the command bar shortcut; at sign-in that took about 30 s. The bar now appears first and those services start right after.
- The bar no longer loads, on every start, Task Manager, Settings and Microsoft Store icons that were never shown. At sign-in they waited for Windows to build its app list.

### Changed
- The bar log records how long each startup step took ("Abertura em … s").

## [1.10.2] - 2026-11-11 · build 20261111193117

### Fixed
- Codex: the context window declared for bar AIs goes from 10 million to 2 million tokens. It is still above every OpenAI model (switching models still does not compact), but a very long conversation is compacted by Codex again before the request goes over the gateway's 64 MB limit.
- Codex: a request too large for the gateway now shows "conversation too large… use /compact or start a new conversation" (in Portuguese) instead of "Invalid compressed request".

## [1.10.1] - 2026-11-11 · build 20261111191845

### Fixed
- Codex: switching to a bar AI (Gemini, Copilot, Gemini via API…) in the middle of a long conversation, for example after the previous model ran out of quota, produced a series of "usage limit reached" and "optimization interrupted" errors, whatever model was chosen. Bar AIs now declare a large context window to Codex (the gateway already decides what each AI receives), so Codex no longer compacts the conversation on the switch.
- Codex: if Codex still asks a bar AI to compact, the gateway answers in the new format Codex expects, with a summary of the conversation; the summary is read on the following requests and becomes a plain message if the conversation goes back to OpenAI.

### Changed
- Codex model picker: API-key models show the model name first and the source after it ("Gemini 3 Flash Preview · Google API"), so the name is no longer cut off.

## [1.10.0] - 2026-11-11 · build 20261111163307

### Added
- Choose for me: when no account or API is available, the question goes to the local AI (if turned on) and, last, to Lenovo Qira, instead of stopping at a notice.
- Choose for me: Lenovo Qira can be chosen when the request mentions Qira or depends on one of its features (with Qira installed and turned on).
- Choose for me: the choice now considers what each AI does, how it is billed (subscription, pay per use or no cost per request), the used quota of Claude and Codex, Qira credits, and whether there are attachments, Edit mode or web search.

### Changed
- Choose for me: only the start of a long request (2,000 characters) is sent to the model that makes the choice.
- Choose for me: the model lists of accounts and APIs are reused for 5 minutes, and one slow list no longer delays the others.
- A local AI conversation continues there with Choose for me selected.

### Fixed
- Choose for me: larger Gemini models were treated as lightweight because "mini" appears inside "gemini". The same error affected the model used for the task outline.
- Choose for me: an answer from the helper model wrapped in code fences or extra text was discarded and the default destination was used. It is now read and, if it is still unusable, the next helper model tries.

## [1.9.0] - 2026-11-11 · build 20261111162310

### Added
- Bar AIs in other programs on this PC: the local gateway (port 11435) now lists the AIs configured in the bar (`/codexias/modelos`) to programs on the same computer, such as the "IA Local" add-in for Word, Excel and PowerPoint, which now offers Gemini, DeepSeek, Grok, Lenovo Qira and custom APIs next to the local models. Keys stay in the Windows Credential Locker only.

### Changed
- The gateway also runs with the Codex link turned off when a program on the PC uses the bar's AIs (an `office.json` marker written by that program). Turning the Codex link off no longer stops it in that case.

## [1.8.0] - 2026-11-11 · build 20261111152910

### Added
- On-demand AI memory: picking an AI in the chat no longer opens anything. The hidden Gemini and Copilot page and Lenovo Qira open only when you send a question, close shortly after the answer and, when you switch AIs, the previous one's resources close right away (the local AI model is also unloaded on a switch).
- Settings › AIs and accounts › Memory: "Keep the AI open after the answer" (close right away, 1 minute, 5 or 15 minutes; default 1 minute).
- Network panel: the Mobile hotspot button is highlighted while it is on and shows how many devices are connected.
- Voice shortcuts (Bar chat): the field records the combination you press instead of requiring you to type it.
- Claude connectors: the list read by "Check" shows each connector with a colored state (connected, needs sign-in, failed), its name and origin; "Detect" adds every connected connector of the account to the always-allowed list in one go.

### Changed
- Lenovo Qira: the bar starts the Qira core on the first request (about 30 s to answer from fully closed, a few seconds for the next ones) and stops the whole of Qira after use, freeing 1.8 to 2.5 GB. Only a Qira opened by the bar is stopped; while the Lenovo app window is open it stays on.
- The AIs in Codex follow the same rule and the same wait for the hidden pages and for Qira.

### Fixed
- Opening the panel with Qira selected started (and sometimes restarted) the whole of Qira without any question.
- The hidden Gemini and Copilot pages stayed open for 15 minutes after each answer, and forever after closing the sign-in window or signing out.
- Codex quota: after the Codex app updated itself, the bar kept looking for the program in the old version folder and showed an English error until it was restarted. It now finds the new version by itself, and the error got a plain explanation.

## [1.7.0] - 2026-11-11 · build 20261111140800

### Changed
- Settings reorganized: 13 pages became 10. General, Bar and appearance, AIs and accounts, Quotas and tasks, Bar chat, Codex and models, Hardware, Network and battery, Clipboard and, in the footer, About and support.
- AIs and accounts (new page): sign-in, keys and connectors of each AI moved out of the middle of "AI and tasks" into one place, together with the own API ("Another AI by key").
- Bar and appearance: the shortcut buttons sit right below the bar items, and the color intensity sits next to the backdrop.
- Bar chat: every permission in one group (file edits, PC access and connectors); the voice shortcuts got titles.
- Quotas and tasks: what to track, quotas on the bar and the task on the bar in three groups; the Claude Code integration and the other local AI programs moved to "Advanced".
- Hardware: the detail panels open the page; reading frequency and sensor drivers are under "Advanced".
- About and support brings Updates, Diagnostics and About together. "What changed" is collapsed and only built when opened.
- Clearer names: "WinStatusBar notices", "Show quotas as", "Refresh quotas now", "API type", "Service address (URL)", "Remove key", "Install a driver from a file…", among others.
- Bar shortcuts open the right page: "Gemini · set up…" and "Set up" in the agent menu lead to AIs and accounts; "AI settings…" leads to Bar chat.
- Page, group and new option titles translated in the six languages.

### Removed
- Duplicate options: the battery switch (it lives in "Bar items"), the second data-folder button, the second Gemini sign-in button and the DeepSeek and Grok "Sign in/Sign out", which did the same as "Set up key…" and "Remove key". No saved preference changed.

### Fixed
- Updates: if replacing the files failed, the bar closed and reopened every minute. Now there are 3 attempts per build and then a 6-hour wait; the bar reopens even if a final step fails, and the update waits for an AI answer in progress.
- Preferences: an unreadable settings.json no longer silently resets everything (the backup and the OneDrive copy are tried before the defaults).
- Claude Code: on profiles with a space in the path, the bar duplicated its own hooks in Claude's settings.json every 10 minutes.
- Chat: pressing Enter twice no longer duplicates the question; a Claude error is no longer saved as the answer; API answers are no longer cut short on services such as Azure and OpenRouter; the view no longer jumps to the end after you scroll up.
- Bar: Alt+F4 no longer leaves the bar on screen with dead panels; old windows are released from memory on every monitor change.
- Executor: deleting or overwriting on a network folder or removable drive is refused (there is no Recycle Bin there); "end process" refuses the Qira parts and the bar itself.
- AIs in Codex: the gateway is checked every minute and restarted if it stops; Continue via the API retries after a transient network failure.
- "Refresh quotas now" shows that it is checking; the interval and the way quotas are shown stay available even with Codex and Claude turned off.
- API keys masked in the bar's log.

## [1.6.1] - 2026-11-11 · build 20261111033512

### Fixed
- Codex quota menu: the account block notice moved to the footer, next to the stopped conversations, in a card set apart from the quotas, and now takes two lines (reason; when it comes back and where that came from).
- Quota menu: a scroll bar showed up even with room left on screen (the menu's default height limit cut it at about 760 points); the menu now grows to the bottom of the screen and only scrolls when it does not fit.

## [1.6.0] - 2026-11-11 · build 20261111031856

### Added
- Bar AIs in Codex: Gemini and Copilot through the account, API-key models, local models and Claude without the commands option now work on files. They ask for each command or file to write, and Codex itself runs it, with the conversation's permissions and showing every step.
- Switching AIs mid-conversation in Codex: the model that takes over gets the original request, the earlier commands and results (from any model), a notice that the previous answer was interrupted and the project rules (AGENTS.md).
- Settings › Models: an option to turn Continue via the API on or off.

### Changed
- Codex quota menu: the conversations stopped by the quota and Continue via the API moved to the footer, across both columns (summary and button on the left, progress on the right).

### Fixed
- Compacting a Codex conversation with a bar AI no longer wipes the work done: a summary with the messages, commands and results is kept instead of only the last 6 messages.
- "OpenAI — my API" in a conversation that started on an account model: the reasoning encrypted by the account, which the API rejects, is left out.
- "Use this reset", "Configure" and "Sign out…" (quota menu) and "Rename" (recent folders) opened an invisible dialog that blocked clicks; the question now shows inside the menu itself.

## [1.5.1] - 2026-11-10 · build 20261111011834

### Fixed
- Codex › Continue via the API: the final spend no longer shows US$ 0.00 when the OpenAI dashboard has not reported the cost yet. The dashboard shows the requests before the cost and does not update the balance right away; the card now says the cost has not been reported yet, uses the day's cost when the balance has not moved and checks again 5, 15, 60 and 180 minutes after the end.

## [1.5.0] - 2026-11-10 · build 20261111005816

### Added
- Codex › Continue via the API (quota menu): conversations stopped for lack of quota continue through your OpenAI API key, in the same conversation and with the same model and level, with live spend and a Stop button.
- Settings › Models: Claude in the Codex model picker can run commands and edit files (off by default); during long steps, Codex gets the notice that Claude is still working.

### Fixed
- When the Codex account is blocked, the quota shows the reason and when it returns, and the stopped conversation no longer turns into "Unknown state".
- Closing the Codex AI component also ends Claude Code and its commands.
- The thin line at the bottom of the bar no longer flickers over maximized Claude, ChatGPT and Edge windows: it shows whenever a maximized window is below the bar.

## [1.4.8] - 2026-11-10 · build 20261110135241

### Fixed
- Memory: every time Settings was opened and closed, the whole window stayed in memory, about 36 MB each time, and kept refreshing on every Gemini quota read. WinUI does not release closed windows, so the same window is now reused: closing just hides it, and while hidden it does no reads. Measured: 4 openings kept 146 MB; now the first one costs about 18 MB once and the next ones add nothing.
- Memory: the AI logos (Gemini, Copilot, OpenAI and others) were drawn at 1898 × 1898 pixels, 14 MB each, to be shown at about 20 pixels. They are now drawn at the size they are shown: the quota icons alone took up to 58 MB. In Task Manager, the bar now starts at about 233 MB instead of 253 MB.
- Clipboard: the image from a screenshot copy is released right after it is converted, instead of waiting for the next memory collection.

## [1.4.7] - 2026-11-10 · build 20261110094036

### Fixed
- Memory: in 1.4.6, returning to Windows the memory .NET reserves at startup (1 minute after the bar opens) never happened, because its timer was discarded before it fired; only the release when the screen turns off worked. Both work now (measured right after startup: from 80 to 26 MB reserved).

## [1.4.6] - 2026-11-10 · build 20261110093029

### Fixed
- CPU use with the screen off or the session locked: the bar kept working for nobody. It read the sensors every second, checked the ChatGPT and Claude windows, opened hidden browsers to read quotas (every 5 to 6 minutes), captured the screen for the adaptive background and animated the agent module. All of this now stops when the session's screen turns off or the session is locked, and resumes as soon as the screen turns back on (measured with the screen off: from 3.9% to 0.5% of a CPU core).
- CPU use while an AI is working: the outline glow, the Claude star, the spinning logos and the task ring now run on a single clock of about 32 frames per second. Before, these animations made the bar redraw at the screen's refresh rate (165 times per second on this PC). It looks the same (measured while an AI was working: the bar went from 15.6% to 4.5% of a core, and screen drawing from 11.1% to 1.8%).
- Graphics card: usage and temperature now come straight from the Windows graphics kernel, the same source as Task Manager. Before, each usage read went through about 900 counters (3 ms of CPU every 2 seconds), and the NVIDIA temperature came from nvidia-smi.exe, started every 10 seconds (44 ms of CPU each time, and it could wake the dedicated card just for that). If the dedicated card is powered off to save energy, its temperature stays hidden until the card is used again.
- CPU panel: the process, thread and handle counts now come from a single Windows call. The counters used before went through every process and thread on the PC every second, using about 1% of a core just to show three numbers.
- Task steps: each line of the conversation is now parsed only once. Before, the bar kept up to 2 million characters of each conversation in memory and parsed all of it again on every change, several times a minute while the AI works.
- Conversations in the ChatGPT and Claude apps: the app window is checked every 2.5 seconds only while the app is in use or has a conversation in progress; otherwise, every 10 seconds. Each check also makes the checked app do work (measured: an idle ChatGPT went from 0.3% to 2.5% of a core just because of them).
- Local AI: with Ollama closed, the bar looks for the server every 10 seconds instead of listing every process on the PC every 2 seconds.
- Temperature from LibreHardwareMonitor or OpenHardwareMonitor: when they are not installed, the bar stops asking every 10 seconds (each attempt ended in an error in the WMI service).
- Memory: the bar returns to Windows the memory .NET reserves at startup and when the screen turns off (measured: from 100 to 21 MB reserved), and now uses the Segment Heap, the Windows memory manager used by Edge and Chrome. In Task Manager, the bar went from about 356 to about 260 MB.

## [1.4.5] - 2026-11-09 · build 20261110024050

### Fixed
- Memory and disk with long Claude Code or Codex sessions: on every change to the conversation, the bar re-read the whole conversation file (8.8 MB in a long session, several times a minute) to follow the task's steps. The large lines piled up in memory (about 280 MB extra) and the disk was read all the time. It now reads only what was added since the last time (measured: disk reads from 184 to 10 KB/s, and the bar at about 350 MB instead of 600 to 660 MB).
- CPU and graphics card use while an AI is working: the colored glow around the agent module was re-blurred on every screen frame (165 times per second on this PC, on both bars) and took 18 to 35% of a CPU core and 8% of the graphics card. The blurred outline is now drawn once and the colors move behind it 30 times per second. It looks the same and uses about half the CPU and graphics card (measured: from 17.9% to 8.3% of a core and from 8.4% to 3.6% of the graphics card).
- Local AI: when the graphics card makes a calculation error (a CUDA error such as "illegal memory access" or "misaligned address", common when the card is overclocked beyond what it can handle), the message now says so and suggests lowering the overclock. Before, it blamed missing memory. If Ollama is reloading the model after a crash, the bar asks you to try again in a few seconds instead of saying the service is unstable and "not your PC's fault".
- Local models that think (such as Qwen 3.5) in Codex: the picker only showed "High", with nothing to choose, because Codex does not show the "no reasoning" level. It now shows **Low** (no reasoning, faster) and **High** (thinks before answering), and Low really turns reasoning off. Models already in the picker get both levels at the next check of the bar's AIs in Codex.

## [1.4.4] - 2026-11-09 · build 20261110010828

### Fixed
- Memory use: with everything on, the bar used about 1.7 GB, of which 1.3 GB were hidden WebView2 browsers kept open all the time (Task Manager lists them as "Microsoft Edge"). These browsers now open only when they are used, and the bar stays around 350 MB between reads.
  - Gemini quotas, Microsoft credits and the OpenAI dashboard: the browser opens for each read (a few seconds, at the quota interval) and closes right after. Sign-ins are kept. While the quota menu is open, Gemini quotas still refresh every 2 seconds.
  - Closing the OpenAI dashboard window now really closes it instead of just hiding it.
  - Copilot and Gemini conversations through their websites: the page closes after 15 idle minutes. The next question opens a new one, with the same sign-in and the bar's conversation history.

## [1.4.3] - 2026-11-09 · build 20261109201912

### Fixed
- Closing the bar (tray menu, update, uninstall or `tools\stop-bar.ps1`) sometimes did not end the program: the bar disappeared from the screen, but WinStatusBar kept running hidden, without its services, until it was killed (during updates, the installer did that).
  - Cause: WinUI only ends when the program's last window closes. The Gemini quota and Microsoft credits readers use hidden WebView2 windows, and their timers kept running after the exit request and recreated those windows, so the last window never closed.
  - Those timers now stop as soon as exit starts, and the program ends on its own right after removing the bar, the tray icon and the Codex bridge, without waiting for WinUI to tear down. That teardown could crash the program while an AI was answering, and Windows Error Reporting then held the exit for 10 to 25 seconds.
  - Safety limit: if exit does not finish within 3 seconds (for example, while the bar is busy), the bar itself releases the space reserved at the top of the screen and ends. The log (`winstatusbar.log`) records which step it was in.

## [1.4.2] - 2026-11-09 · build 20261109163414

### Changed
- The bar's AIs in Codex: the automatic link now happens only where the bar was already installed (on update, when the PC has Codex and the link was never made). On a fresh install the link stays off until you click "Link to Codex" in Settings › Models.

## [1.4.1] - 2026-11-09 · build 20261109103623

### Fixed
- Auto-update: a connection drop during the download now explains that the connection to GitHub dropped, instead of showing a raw technical message.
- Auto-update: an installer that was already downloaded and verified is reused. After 3 failures in a row for the same version, automatic checks wait 6 hours (the "Check for updates" button still tries right away). Before, a repeating failure re-downloaded about 270 MB every 15 minutes.
- Networks behind a proxy that requires the Windows login: updates and the Microsoft Edge WebView2 download now send the account's credentials.
- Installer: when installation fails, step 3 explains why in plain language (access denied, file in use, disk full) and only says nothing was changed when the old files were still in place.

### Changed
- Publishing: the secret scan also checks commits that were not pushed yet and internal names, and an already published version is refused before anything changes.

## [1.4.0] - 2026-11-09 · build 20261109093522

### Added
- 3-step setup wizard (About → Installing → Done) when the installer is opened with a double-click. Automatic updates still run with no window at all.
- Settings › Updates (new tab): installed version, a "Check for updates" button with live progress (checking, downloading, installing, or the reason it failed) and what changed in every version.
- winget package with no SmartScreen prompt: `winget install winstatusbar` (once Microsoft approves it).

### Changed
- Automatic updates now come from GitHub Releases (smendesjunior/WinStatusBar), every 15 minutes, silently and without administrator rights. The downloaded installer is verified (size and SHA-256) before it runs.
- Last version distributed through the previous network share and OneDrive folder. PCs that receive it there switch to GitHub updates.
- About: the updates row moved to the new Updates tab.
- Apps & features: publisher "Sidney Junior" and a link to the project page.

## [1.0.0 – 1.3.2] - 2026-11-08 to 2026-11-09

The first releases were documented in Portuguese only. See [CHANGELOG.md](CHANGELOG.md).
