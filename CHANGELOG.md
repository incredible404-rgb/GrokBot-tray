# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.1] - 2026-11-05

### Changed
- Clearer menu label for the close switch: "Hide to tray on close (don't quit)", with a tooltip noting it covers ✕ and Alt+F4.

## [1.0.0] - 2026-11-05

### Added
- External system tray companion for xAI's Grok Bot on Windows 10 and 11.
- Single-click the tray icon to hide Grok Bot when it is the frontmost window, bring it to the front otherwise, or launch it if it is not running.
- Close button (✕), Alt+F4, and Ctrl+W interception to hide the window to tray instead of quitting.
- Instant minimize button interception using `SW_HIDE` to skip minimize animations.
- Windows 11 style context menu with light/dark theme support and tray icon greying out when Grok Bot is not running.
- Context menu status header displaying version, status, and memory usage.
- Background working set trimming (`EmptyWorkingSet`) after window is hidden for 10 minutes (configurable), plus manual trim option in menu.
- Safe exit recovery to restore hidden windows on tray exit, `--exit`, or sign-out and shutdown.
- Command-line arguments: `--autostart` (silent launch to tray), `--exit` (clean instance exit), and `--probe` (read-only diagnostic).
- Automatic Grok Bot installation detection via registry and standard install locations, with manual override in `settings.ini`.
- Native bilingual UI support (English and Chinese) following system language, with manual configuration.
- Single-instance enforcement: launching a second instance activates the existing Grok Bot window.
