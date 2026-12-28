# GrokTray

[简体中文](README.md) | English

A system tray companion for xAI's Grok Bot on Windows: launches and exits alongside Grok Bot, sends it to the tray on close or minimize instead of quitting, and frees memory while hidden. It runs alongside Grok Bot and never modifies its files.

**Windows 10 / 11 only** (.NET Framework 4.8 required, included with Windows 10 1903+ and Windows 11). Tested on Windows 11 with Grok Bot 1.15.1. UI language automatically matches the system language (English / Chinese).

![Tray menu](docs/menu-en.png)

## Features

- **Coupled lifecycle (except Quit Grok Bot)**: Launching GrokTray automatically launches Grok Bot; with **Settings → When I sign in to Windows → Wait until Grok Bot opens** selected, launching Grok Bot from any entry point automatically attaches the tray; clicking **Quit both** quits both together; clicking **Quit Grok Bot** or pressing Ctrl+Q quits only Grok Bot and keeps the tray icon.
- **Single-click tray icon**: Hides Grok Bot if it is the frontmost window; otherwise shows it and brings it to the front. Launches Grok Bot if it is not running.
- **Close to tray**: Intercepts the window close button (✕), Alt+F4, and Ctrl+W to hide the window to tray instead of quitting. Ctrl+Q still quits.
- **Instant minimize to tray**: Intercepts the minimize button to hide immediately without minimize animation (faster to reopen); Win+Down and other minimize triggers are also intercepted.
- **Tray menu**: Shows version and running state, Show / Hide / Start, Free memory with the current usage, Settings, Quit Grok Bot, and Quit both. Freeing memory and changing settings keep the menu open.
- **Windows 11 design**: Follows light, dark and high-contrast themes and the display scale of each monitor; the tray icon turns grey when Grok Bot is not running.
- **Background memory trimming**: Automatically frees Grok Bot's working set after being hidden for 10 minutes (configurable, 0 to disable; reduced from ~1.2 GB to ~70 MB in testing; minor paging on restore).
- **Lightweight**: Tracks launch and exit purely via OS events (`WinEventHook` + process wait handles) with zero idle polling, and attaches low-level input hooks only when the window is visible or focused.
- **Keeps up with Grok Bot updates**: Follows Grok Bot to a new install folder, waits up to 60 seconds when an update has temporarily removed the exe, and still recognizes the main window and close button if the title or layout changes.
- **Safe state recovery**: Restores any hidden windows on `--exit-tray-only`, unexpected faults, or Windows sign-out / shutdown.

## Installation

### Download prebuilt binary

1. Download the latest `GrokTray-v*-win-x64.zip` from [GitHub Releases](https://github.com/incredible404-rgb/GrokBot-tray/releases).
2. Extract the archive to a permanent directory (e.g. `%LOCALAPPDATA%\Programs\GrokTray`).
3. Run `GrokTray.exe`.

> Note: The executable is unsigned. Windows SmartScreen may show an alert on first launch. Click "More info" and then "Run anyway" to proceed.

### Build from source

Requires PowerShell 7 (`pwsh`). GrokTray compiles using the 64-bit .NET Framework C# compiler (`csc.exe`) built into Windows; no .NET SDK installation is needed.

```powershell
pwsh -NoProfile -File .\build.ps1
```

This produces `GrokTray.exe` and `GrokTray.exe.config` next to the script. If GrokTray is already running from the same folder, the script asks it to exit first. When Grok Bot is installed, the script embeds its icon into the exe for your own build; pass `-NoIcon` to skip that. Release binaries are built with `-NoIcon`. The tray icon itself is always loaded from your local Grok Bot install.

## Usage and Settings

### Tray Actions and Shortcuts

- **Single click tray icon**: Toggle window visibility or launch Grok Bot if not running.
- **✕ / Alt+F4 / Ctrl+W**: Hide the window to the tray. ✕ and Alt+F4 share the switch **Settings → Closing the window**; Ctrl+W has its own.
- **Ctrl+Q**: Quit Grok Bot directly.
- **Re-running GrokTray.exe**: Activates and focuses the existing Grok Bot window rather than opening a second tray instance.

### Command-line Arguments

- No arguments: Starts the tray and launches Grok Bot visibly if it is not already running. If GrokTray is already running, shows and focuses Grok Bot (or launches it if not running).
- `--watch`: Silent companion watch mode. Does not launch Grok Bot or show a tray icon while Grok Bot is closed; waits with zero polling via OS window events and automatically shows the tray and attaches as soon as Grok Bot opens from any entry point. Exits silently if an instance is already running.
- `--autostart`: Silent login start. When GrokTray is not running yet, it launches Grok Bot if needed and hides it to the tray once the window appears; if Grok Bot is already running, its window is left as is. If GrokTray is already running, this acts like re-running GrokTray.exe and shows Grok Bot.
- `--exit`: Requests the running instance to cleanly quit Grok Bot and exit GrokTray (waits up to 15 seconds). Exit codes: `0` (exited), `1` (no running instance found), `2` (timed out).
- `--exit-tray-only`: Exits only the tray instance without closing Grok Bot (restores hidden windows first; used by rebuild/update scripts). Exit codes match `--exit`.
- `--probe`: Read-only diagnostic mode. Lists every Grok Bot window with its class, title and style, and inspects main window detection, DPI scaling, and hit-test coordinates without starting a tray or modifying window state. Output is saved to `%APPDATA%\GrokTray\probe.txt`. Exit codes: `0` (window found), `1` (error), `2` (window not found).
- Unknown or multiple arguments are rejected with exit code `64`.

### Configuration

Settings are stored in `%APPDATA%\GrokTray\settings.ini` (automatically generated on first launch; restart GrokTray after manual edits):

```ini
minimizeToTray=true
closeToTray=true
ctrlWToTray=true
closeDetect=auto
trimAfterMinutes=10
language=auto
botPath=
botArgs=
```

- `minimizeToTray` (boolean): Intercept minimize button and shortcuts to hide to tray. Default: `true`.
- `closeToTray` (boolean): Intercept close button (✕) and Alt+F4 to hide to tray. Default: `true`.
- `ctrlWToTray` (boolean): Intercept Ctrl+W to hide to tray. Default: `true`.
- `closeDetect` (`auto` | `hittest` | `geometry`): Close button detection strategy. `auto` asks the window which button is under the pointer and falls back to the top-right corner only while the window reports no close button of its own. Default: `auto`.
- `trimAfterMinutes` (integer): Idle minutes hidden before trimming Grok Bot working set. Set to `0` to disable. Default: `10`.
- `language` (`auto` | `zh` | `en`): Interface language. Default: `auto`.
- `botPath` (string): Custom absolute path to `Grok Bot.exe`. If left empty, GrokTray automatically detects the installation from registry keys (`HKCU` / `HKLM` `grokbot` shell open command) and standard installation folders (`%LOCALAPPDATA%\Programs`, `%ProgramFiles%`), and looks again whenever Grok Bot moves.
- `botArgs` (string): Extra command-line arguments passed when GrokTray launches `Grok Bot.exe` (for example `--force-renderer-accessibility` for Windows UI Automation / accessibility tools). Empty by default.

Comments and keys GrokTray does not recognize are kept when it saves the file.

Log entries are written to `%APPDATA%\GrokTray\grok-tray.log`. Past 1 MiB the file is renamed to `grok-tray.log.old` and a new one starts.

**Settings → When I sign in to Windows** offers three choices, stored under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (`GrokTray`):
- **Do nothing**: Removes the entry.
- **Wait until Grok Bot opens**: Runs `GrokTray.exe --watch` at sign-in (does not launch Grok Bot and hides the tray icon until Grok Bot opens).
- **Start Grok Bot hidden in the tray**: Runs `GrokTray.exe --autostart` to launch Grok Bot hidden at sign-in.

## How It Works

GrokTray operates as an external companion process. It does not modify Grok Bot files, does not touch `app.asar`, and does not inject DLLs into the process. Grok Bot updates automatically as usual.

- **Window tracking**: Discovers Grok Bot's top-level windows via `WinEventHook` and `EnumWindows`, verifying executable paths. A window titled `Grok Bot…` is preferred; without one, a resizable, minimizable main window is accepted. Both launch discovery and exit notifications are event-driven with zero idle timer polling.
- **On-demand hooks**: Low-level mouse hooks are only installed when the Grok Bot window is visible and not minimized. Low-level keyboard hooks are only installed when Grok Bot is in the foreground. They do not affect system input at any other time.
- **Instant minimize**: Overrides the minimize button with `SW_HIDE`, bypassing the standard Windows minimize and restore animations for immediate hiding and faster reopening.
- **Working set trimming**: Calls `EmptyWorkingSet` on each Grok Bot process once the window has stayed hidden for the configured time. Windows pages the memory back in on demand when the window is used again.

## Limitations

- Window closing initiated through the taskbar thumbnail preview ("Close window"), taskbar context menu, or external system commands (`SC_CLOSE` / `WM_CLOSE`) cannot be caught by external input hooks and will close Grok Bot directly.
- As an external companion, GrokTray cannot guarantee zero window flicker during silent start (`--autostart`).
- Force-killing the tray process via `taskkill /F` bypasses exit handlers and will leave hidden windows hidden. Use `GrokTray.exe --exit` or re-run Grok Bot to bring the window back.

## Uninstall

1. Open the tray menu and select **Settings → When I sign in to Windows → Do nothing**.
2. Click **Quit both** (or run `GrokTray.exe --exit`).
3. Delete the GrokTray program directory.
4. (Optional) Delete `%APPDATA%\GrokTray\`.

## Disclaimer

GrokTray is an independent, unofficial open-source project and is not affiliated with, endorsed by, or sponsored by xAI. Grok is a trademark of xAI.

## License

This project is licensed under the [MIT License](LICENSE).
