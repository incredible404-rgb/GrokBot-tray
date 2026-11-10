# GrokTray

[简体中文](README.md) | English

> **When & Why to Use**: For Windows users of xAI's Grok Bot desktop app who want it to stay in the system tray instead of quitting on close—an external companion that adds close/minimize to tray, silent login autostart, and automatic background memory trimming without modifying app files.

**Windows 10 / 11 only** (.NET Framework 4.8 required, included with Windows 10 1903+ and Windows 11). Tested on Windows 11 with Grok Bot 0.79.2. UI language automatically matches the system language (English / Chinese).

![Tray menu](docs/menu-en.png)

## Features

- **Single-click tray icon**: Hides Grok Bot if it is the frontmost window; otherwise shows it and brings it to the front. Launches Grok Bot if it is not running.
- **Close to tray**: Intercepts the window close button (✕), Alt+F4, and Ctrl+W to hide the window to tray instead of quitting. Ctrl+Q still quits.
- **Instant minimize to tray**: Intercepts the minimize button to hide immediately without minimize animation (faster to reopen); Win+Down and other minimize triggers are also intercepted.
- **Tray context menu**: Quick-access menu providing status header (version, running state, memory usage), Show/Hide, immediate Grok Bot memory trimming, feature switches, start at login, Quit Grok Bot, and Exit tray app.
- **Windows 11 design**: Follows system light and dark themes; tray icon turns grey when Grok Bot is not running.
- **Background memory trimming**: Automatically frees Grok Bot's working set after being hidden for 10 minutes (configurable, 0 to disable; reduced from ~1.2 GB to ~70 MB in testing; minor paging on restore).
- **Lightweight**: no polling while Grok Bot is running, near-zero idle CPU, and low-level mouse/keyboard hooks are attached only when the Grok Bot window is visible or focused.
- **Safe state recovery**: Always restores any hidden windows before exiting GrokTray, during `--exit`, or on Windows sign-out / shutdown.

## Installation

### Download prebuilt binary

1. Download the latest `GrokTray-v*-win-x64.zip` from [GitHub Releases](https://github.com/incredible404-rgb/grok-tray/releases).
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
- **✕ / Alt+F4 / Ctrl+W**: Hide the window to the tray. ✕ and Alt+F4 share the menu switch **Hide to tray on close (don't quit)**; Ctrl+W has its own.
- **Ctrl+Q**: Quit Grok Bot directly.
- **Re-running GrokTray.exe**: Activates and focuses the existing Grok Bot window rather than opening a second tray instance.

### Command-line Arguments

- `--autostart` (alias `--hide-on-start`): Silent start. When GrokTray is not running yet, it launches Grok Bot if needed and hides it to the tray once the window appears; if Grok Bot is already running, its window is left as is. If GrokTray is already running, this acts like re-running GrokTray.exe and shows Grok Bot.
- `--exit`: Safely requests the resident GrokTray instance to exit (restores any hidden windows first, then unhooks). Exit codes: `0` (exited), `1` (no running instance found), `2` (timed out after 5 seconds).
- `--probe`: Read-only diagnostic mode. Inspects Grok Bot window detection, DPI scaling, and hit-test coordinates without starting a tray or modifying window state. Output is saved to `%APPDATA%\GrokTray\probe.txt`. Exit codes: `0` (window found), `1` (error), `2` (window not found).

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
```

- `minimizeToTray` (boolean): Intercept minimize button and shortcuts to hide to tray. Default: `true`.
- `closeToTray` (boolean): Intercept close button (✕) and Alt+F4 to hide to tray. Default: `true`.
- `ctrlWToTray` (boolean): Intercept Ctrl+W to hide to tray. Default: `true`.
- `closeDetect` (`auto` | `hittest` | `geometry`): Close button detection strategy. Default: `auto`.
- `trimAfterMinutes` (integer): Idle minutes hidden before trimming Grok Bot working set. Set to `0` to disable. Default: `10`.
- `language` (`auto` | `zh` | `en`): Interface language. Default: `auto`.
- `botPath` (string): Custom absolute path to `Grok Bot.exe`. If left empty, GrokTray automatically detects the installation from registry keys (`HKCU` / `HKLM` `grokbot` shell open command) and standard installation folders (`%ProgramFiles%`, `%LOCALAPPDATA%\Programs`).

Log entries are written to `%APPDATA%\GrokTray\grok-tray.log` (automatically truncated if next write exceeds 1 MiB).

**Start at login (hidden in tray)** can be toggled directly in the tray menu. It adds or removes the `GrokTray` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, which runs `GrokTray.exe --autostart`.

## How It Works

GrokTray operates as an external companion process. It does not modify Grok Bot files, does not touch `app.asar`, and does not inject DLLs into the process. Grok Bot updates automatically as usual.

- **Window tracking**: Discovers top-level windows matching Grok Bot via `EnumWindows` and validates executable paths. Once cached, process exit notifications are monitored via Windows events, eliminating polling loops.
- **On-demand hooks**: Low-level mouse hooks are only installed when the Grok Bot window is visible and not minimized. Low-level keyboard hooks are only installed when Grok Bot is in the foreground. They do not affect system input at any other time.
- **Instant minimize**: Overrides the minimize button with `SW_HIDE`, bypassing the standard Windows minimize and restore animations for immediate hiding and faster reopening.
- **Working set trimming**: Calls `EmptyWorkingSet` on each Grok Bot process once the window has stayed hidden for the configured time. Windows pages the memory back in on demand when the window is used again.

## Limitations

- Window closing initiated through the taskbar thumbnail preview ("Close window"), taskbar context menu, or external system commands (`SC_CLOSE` / `WM_CLOSE`) cannot be caught by external input hooks and will close Grok Bot directly.
- As an external companion, GrokTray cannot guarantee zero window flicker during silent start (`--autostart`).
- Force-killing the tray process via `taskkill /F` bypasses exit handlers and will leave hidden windows hidden. Use `GrokTray.exe --exit` or re-run Grok Bot to bring the window back.

## Uninstall

1. Open the tray menu and uncheck **Start at login (hidden in tray)**.
2. Click **Exit tray app** (this restores any hidden Grok Bot window).
3. Delete the GrokTray program directory.
4. (Optional) Delete `%APPDATA%\GrokTray\`.

## Disclaimer

GrokTray is an independent, unofficial open-source project and is not affiliated with, endorsed by, or sponsored by xAI. Grok is a trademark of xAI.

## License

This project is licensed under the [MIT License](LICENSE).
