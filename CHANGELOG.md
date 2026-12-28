# Changelog

All notable changes to AxePower are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.1.8] - 2026-12-17

### Added

- **Corner Performance HUD (`PerformanceHudService` & `PerformanceHudWindow`)**: Added WorkArea-safe placement across **Top Left**, **Top Right**, **Bottom Left**, and **Bottom Right** via a dedicated corner dropdown in Game Mode settings (`Ctrl+Shift+O` hotkey toggle), with Win32 `HWND_TOPMOST` enforcement that never steals focus or covers the Windows taskbar.
- **Music Hub Three-Tab Queue (`MusicView` & `MusicViewModel`)**: Redesigned the Local Music right-hand panel into **Up Next**, **Local Songs** (with Name, Artist, and File Type sorting), and **Last Played** tabs, plus adaptive uncropped artwork frames and full-resolution cover extraction (`GetOriginalCoverFileAsync`).
- **Sony DualSense & DualShock 4 Controller Support**: Added USB & Bluetooth HID controller mouse navigation (`TryParseSonyHidReport` with `Share+Options` pause toggle) and fixed Bluetooth `0x31` adaptive trigger and haptic output packets (`DualSenseService`).
- **Diagnostics Issue Reporting & Quick-Update Pill**: Added `IssueReportService` prefilled issue reporting in Diagnostics and a compact sidebar update status pill (`CompactVersionText` / `CompactUpdateActionText` in `AboutViewModel`).
- **New Brand Identity & Website Favicons**: Replaced AxePower application, tray, Setup, and website icons/favicons (`AxePower_white.ico`, `AxePower_black.ico`, `logo.png`, `banner.png`, `AppWebsite/assets/favicon/*`) and refreshed the `"AxePower by mrabhimanyu"` lockup across app and site.

### Changed

- **Music Auto-play & Cover Refresh**: Fixed Auto-play OFF behavior so local/recent playback stays strictly single-track without auto-queuing or advancing into old folder queues (`SingleTrackQueueMigrated`), and invalidated cached cover art across Echo↔Local switches.
- **Controller Safety & UI Visibility**: Fixed `short.MinValue` (`-32768`) axis overflow in controller thumbstick normalization, replaced fragile checkbox command bindings with `ControllerNavigationCoordinator`, and hid `DualSenseSectionCard` unless a Sony DualSense controller is connected.
- **Battery & Updater Reliability**: Improved Lenovo Conservation / Rapid Charge ACPI state querying (`TryGetLenovoBatteryMode`) and update mirror fallback handling in `UpdateService`.

## [2.1.7] - 2026-12-10

### Added

- **Friends (Connection)**: New theme- and skin-aware workspace placed above Phone Control with automatic left-sidebar collapse, Squads, shareable invite links (`axepower://friends/join/...`), collapsible text & voice channels, Direct Messages, message pinning/search/emoji, Mic/Deafen/Status dock synced to `AccountService`, and live multi-monitor screen sharing up to 4K 120fps (`ScreenCaptureHelper`).
- **OEM Thermal Mode Sync (`OemThermalModeService`)**: Synchronizes `Eco`, `Smart`, `Beast`, and `GameMode` with Windows Power Mode overlays (`PowerSetActiveOverlayScheme` + registry) and vendor thermal interfaces — Lenovo LOQ/Legion (`LENOVO_GAMEZONE_DATA` Quiet/Balance/Performance/Custom), ASUS (`AsusAtkWmi_WMNB`), and Dell/Alienware (`AWCCWmiMethodFunction`).
- **Optional Game Mode Custom Thermal Toggle & Gear Shortcut**: Added **Use Custom thermal mode in Game Mode (Optional)** under **Settings → Game Mode** with a gear button that opens Lenovo Vantage (`lenovo-vantage3://gaming`), installed OEM apps, or Windows power settings.

### Changed

- **Dashboard What's New & Patch Notes**: Added **Friends** (`NEW IN 2.1.7`) at the top of Dashboard → What's New and added `v2.1.7` release notes to the in-app Patch Notes modal.
- **Tray Menu**: Clicking **Game Mode** in the tray mode group now applies Game Mode and brings AxePower to the front on the Game Mode page.

## [2.1.6] - 2026-12-08

### Added

- **Uninstaller Pro (BCUninstaller-inspired UI & checks)**:
  - Collapsible dark-themed left filter sidebar (default open) with search, comparison method (`Contains any`, `Starts with`, `Exact`), target property, invert results, visibility toggles (`Hide published by Microsoft`, `Show Windows Store apps`, `Show system components`, `Show updates`, `Show protected items`, `Show broken entries`), and list view toggles.
  - Alphabetical `A`–`Z` / `#` grouping, **Uninstall quietly** toolbar action, and dense BCU-style columns (`Name`, `Publisher`, `Certificate`, `Version`, `Size`, `Startup`, `Install Location`, `Uninstaller Kind`, `System Component`, `Protected`, `Registry key`, `Uninstall command`).
  - Authenticode digital signature verification (`CertificateVerifier` via `WinVerifyTrust`, cached and run asynchronously) and Startup entry linking (`StartupLinkDetector`).
- **Game Mode**: Maximize overlays for Background Apps and System Services (with search, Refresh, Select All, Unselect All, Running Only, open-window close confirmation, and Clean RAM), plus working Auto-Pause Heavy Services, Auto-Flush Standby RAM, and Auto-Restore on Exit toggles.
- **Music**: Echo Music Desktop launcher and SMTC playback bridge (`EchoMusicService`) replacing the YT Music header button.
- **Telemetry & Quick Tools**: Clickable **LIVE** telemetry badge (opens Task Manager directly to the Performance section) paired with a Device Manager spanner button on Dashboard and Game Mode, plus clickable Dashboard Battery graph navigation to the Battery page.
- **LAN Drop**: 15-minute safety auto-close that automatically defers until any in-progress upload or download finishes.

### Changed

- **Power Timer**: Redesigned compact timer UI and layout.
- **Display & System Care**: Fixed HDR status detection (`DisplayService`), collapsed System Care into a clean single-list rail, refined Dashboard bottom-bar CPU/GPU formatting, and renamed the Help modal section to **Debloat & Tools**.
- **Phone Control & Scrollbars**: Added Android/Apple platform icons, updated Phone Control shortcut/subtitle sizing, and fixed horizontal scrollbar orientation and minimum thumb sizing in `Styles.xaml`.

## [2.1.5] - 2026-11-27

### Changed

- **Windows Update** now opens a review page with Windows, WinGet, optional driver, and BIOS sections collapsed by default. In a narrow window, the graphics-driver cards move below the scan controls. Section state and app selections survive resizing.
- **WinGet** previews eligible app upgrades. Users can confirm an exact selection or start a separate bulk upgrade. Including apps whose installed versions are unknown is opt-in. Progress, per-app outcomes, bulk results, and restart guidance are shown in the current session.
- **Windows, optional driver, Store, and BIOS updates** use Windows Settings, Microsoft Store, or official vendor handoffs. A partial or unavailable scan is labeled separately from an empty result.
- **Graphics cards** appear for detected NVIDIA, Intel, and AMD hardware. Open the matching vendor app, and use the NVIDIA Control Panel and NVIDIA driver list from the NVIDIA card.
- **Update Shield** describes the Windows policy limits on feature-update deferral and signed-in restart protection. Cache repair and restore-point actions remain available.
- **Runtime and installer** now target .NET 10 LTS for Windows x64. Setup checks for Desktop Runtime 10.0.15 or a newer 10.0.x x64 patch and verifies Microsoft's installer checksum and signature before running it.
- **Sidebar** keeps Control visible and remembers the expanded state of Connection, Maintenance, and Utilities. New profiles start with all groups expanded.
- Dashboard, Game Mode, and Battery use bright white sidebar icons on dark skins. LAN Drop uses an open-folder icon.
- **Tray menu** offers the same pages in sidebar order. Settings → Taskbar preferences lets users choose which shortcuts appear.
- **Dashboard** opens the Game Mode page from its Game Mode shortcut. GPU readouts display `0 GHz` when the clock cannot be read.
- **Settings** category labels and the **LAN Drop** Start Server and Stop Server buttons follow the active skin's text colors. The Dashboard What's New dropdown uses a more compact layout.
- **Second Monitor** provides Android and iOS viewer downloads. The iOS QR opens Apple's region-neutral listing, and the connection steps explain Local Network access.

### Added

- **BCUninstaller** can be installed or opened from Tools. Uninstaller has a direct shortcut next to Windows Apps.
- **Gaming Runtimes & Tools** adds Veyra for NVIDIA and AMD, with SHA-256 verification before launch. DLSS 5 Manager and PushFPS link to their official downloads. Veyra and DLSS 5 Manager appear first in Dashboard → What's New.

### Removed

- Removed Friends and Share Screen rooms from the desktop app. Phone Control, Second Monitor, LAN Drop, and Phone Link are still available under Connection.
- Removed the discontinued spacedesk HTML5 viewer shortcut.

## [2.1.3] - 2026-10-08

AxePower 2.1.3 is about trust and polish: it asks before it changes anything, explains every
change and every error in plain words, uses less of your PC when you are not looking at it, and
works better with a keyboard and a screen reader. It includes everything from the unreleased 2.1.1
and 2.1.2 builds.

### New
- **Welcome screen on a fresh install.** AxePower now asks before it starts with Windows, runs as
  administrator, sets up its power plans or checks for updates. Nothing happens until you click
  Continue. Existing users keep their settings and won't see it.
- **Trust & Permissions page.** See what AxePower can access, what is listening on your network,
  what it stores, and turn any of it off or delete it in one place.
- **Change preview and history.** Optimizations and Game Mode service changes show exactly what
  will change before you approve, and can be rolled back later from Settings › Change history.
- **Clear confirmations.** Risky actions (uninstalling, debloat scripts, DNS changes, update cache
  reset) now say what will happen, whether it can be undone and whether a restart is needed.
  High-risk ones need a tick before the button works.
- **Diagnostics & Privacy** in Settings: see, export or delete AxePower's logs. Logs never contain
  passwords, tokens, links, emails or your user and computer name.
- **Windows High Contrast and "Animation effects" are followed.** High Contrast switches AxePower to
  its High Contrast skin; with animations off, nothing slides or spins.

### Improved
- **Plain error messages.** Errors say what went wrong and what to do (offline, permission needed,
  file in use…) instead of technical text. A Details button shows and copies the technical part.
  Errors always show, even with notifications turned off, and cancelling is never shown as an
  error.
- **Software Hub** says exactly which apps were installed and which weren't, and why.
- **Lighter in the background.** CPU and network sampling, the Dashboard and Battery refresh only
  run while their page is on screen; nothing runs while AxePower sits in the tray. The Terminal's
  PowerShell starts only when you open the Terminal.
- **Faster Game Mode page**: switching back to it is now instant.
- **Screen readers**: every button, switch and box has a proper name, and keyboard focus is always
  visible. Enter plays a song in Music.
- **Readable colours** in every skin: muted and status text meet contrast guidelines.
- **Clean exit**: AxePower now closes everything it started and removes its tray icon right away.
- **Installer** asks to create a desktop shortcut (ticked by default), and installs the license,
  security policy and privacy policy alongside the app.
- The **update bar** closes itself after 10 seconds.

### Security
- Updates are verified against a signed manifest (pinned key), their size and SHA-256, and the
  downloaded installer is checked again right before it runs.
- Phone Hub / LAN Drop hardened: authenticated sessions, size limits, lockout after wrong tries,
  and a warning on Public networks.
- Remote access for AxePower Mobile is turned off until its connection is private to your account.
- The privacy policy now lists every connection AxePower makes, including the Dashboard's latency
  ping.

### Fixed
- A freeze that could happen when AxePower logged while closing.
- "Install update" no longer closes AxePower if the installer could not be started.
- A fresh install no longer switches your power plan or removes other plans before you agree.

### Known
- Releases are not code-signed yet, so Windows may show "Unknown publisher" or SmartScreen when
  you install.

## [2.1.0] - 2026-10-04

### Added
- Centralized `Directory.Build.props` establishing authoritative versioning, deterministic build flags, and .NET analyzers.
- Deterministic package lock files (`packages.lock.json`) across all production and test projects.
- Automated dependency auditing script (`scripts/audit-dependencies.ps1`) and Dependabot version monitoring.
- Windows CI pipeline (`.github/workflows/ci.yml`) enforcing pinned actions, secret scanning, and warning prevention.
- Code-signing pipeline (`scripts/sign-file.ps1`, `scripts/verify-signature.ps1`, `scripts/release-gate.ps1`) with RFC 3161 SHA-256 timestamping and fail-closed release gating.

### Changed
- Standardized product versioning across `AxePower.App`, `AxePower.Core`, `AxePower.Tests`, and Inno Setup installer.
- Corrected stale `2.0.3` updater fallback versions.

### Security
- Added `SECURITY.md` establishing vulnerability disclosure policy and supported versions.
- Added `LICENSE` (MIT) and `CONTRIBUTING.md`.
- Documented legacy compiler and analyzer warnings in `docs/engineering/WARNINGS_DEBT.md`.

## [2.0.0] - 2026-09-15

### Added
- Unified System Care dashboard and auto-switching power profiles.
- Integrated music player, lyrics service, and system optimization tools.
