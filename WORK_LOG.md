# AxePower Development & Work Log 📋

**Repository:** [AxePower](https://github.com/mrAbhimanyuVishwakarma/AxePower)  
**Downloads & Releases Repository:** [AxePower_Download](https://github.com/mrAbhimanyuVishwakarma/AxePower_Download)  
**Website:** [AxePower.com](https://axepower.com) (`AppWebsite/`)  
**Primary Architect & Developer:** [Abhimanyu Vishwakarma](https://github.com/mrAbhimanyuVishwakarma)  
**Last Updated:** December 17, 2026

## v2.1.8 development handoff

- Built and packaged `v2.1.8` from `main` after bumping [Directory.Build.props](Directory.Build.props) (`ProductVersion` `2.1.8`), [Installer/AppVersion.iss](Installer/AppVersion.iss) (`2.1.8`), and [UpdateService.cs](AxePower.Core/Services/UpdateService.cs) (`FallbackVersion` `"2.1.8"`), and updating [README.md](README.md), [CHANGELOG.md](CHANGELOG.md), [RELEASE_README.md](RELEASE_README.md), [the GitHub release notes](docs/release/v2.1.8-github-release.md), [the website](AppWebsite/index.html), [What's New](AppWebsite/whats-new.html), Dashboard What's New, and [PatchNotesDialog.xaml](AxePower.App/Views/Shell/PatchNotesDialog.xaml).
- Includes:
  - **Brand, Sidebar & Website Refresh**: New borderless glowing cyan battery-axe emblem (`AxePower_white.ico`, `AxePower_black.ico`, `icons/AxePower_white.png`, `icons/AxePower_black.png`, `logo.png`), crisp `"AxePower by mrabhimanyu"` banner (`banner.png`), tightened [ShellSidebar.xaml](AxePower.App/Views/Shell/ShellSidebar.xaml) header spacing with a working `WindowChrome`-hit-testable `mrabhimanyu` link button, and updated favicons, `site.webmanifest`, and header/footer branding across all 13 `AppWebsite/` pages.
  - **Corner Performance HUD (`PerformanceHudService` / `PerformanceHudWindow`)**: WorkArea-safe placement across **Top Left**, **Top Right**, **Bottom Left**, and **Bottom Right**, corner dropdown persisted in `AppSettings.PerformanceHudCorner`, and non-focus-stealing `HWND_TOPMOST` layering (`Ctrl+Shift+O`).
  - **Music Hub & Artwork**: Three-tab Local Music right panel (**Up Next**, **Local Songs** sortable by Name/Artist/File Type, **Last Played**), strict single-track playback when **Auto-play** is off (`SingleTrackQueueMigrated`), uncropped original-resolution Hero/Ambient cover extraction (`GetOriginalCoverFileAsync`), and Echo↔Local cover invalidation.
  - **Sony DualSense & Controller Navigation**: Native USB & Bluetooth Sony DualSense / DualShock 4 Gopher mouse emulation (`TryParseSonyHidReport`, `Share+Options` pause toggle), `ControllerNavigationCoordinator`, `short.MinValue` clamping fix, fixed Bluetooth `0x31` adaptive trigger & haptic packets (`DualSenseService`), and automatic hiding of `DualSenseSectionCard` unless a DualSense controller is connected.
  - **Diagnostics, Battery & Game Mode Reliability**: Prefilled Diagnostics GitHub issue reporting (`IssueReportService`), sidebar quick-update pill (`AboutViewModel`), Lenovo Conservation/Rapid Charge ACPI state reading (`TryGetLenovoBatteryMode`), `UpdateService` fallback polish, and synchronous Game Mode stats initialization fixing `GameModeViewModel_MainToggle_SwitchesHeaderAndStats`.
- The local installer copy is `Installer/Output/AxePower-v2.1.8-Setup.exe` (`20,376,191` bytes, SHA-256 `f7680ad1e223169584ec856a737c6e889e6be4f1ced09a63d903148661163dc9`). The matching bundle is `artifacts/release-v2.1.8/`.
- Locked restore, deterministic Release build (**0 warnings, 0 errors**), full test suite (**1,782 passed, 0 failed**, 1 opt-in live uninstall test skipped), x64 publish, Inno Setup `6.7.3` compilation, CycloneDX SBOM (54 components), SHA-256 checksums, provenance, and permissive release gate (`4/4` artifacts passed) all succeeded.
- This local candidate is unsigned and `update-manifest.json` was not written locally because the private signing key matching `UpdateSigningKey.PublicKeyPem` is stored outside this checkout (GitHub `UPDATE_SIGNING_KEY` / maintainer release machine). Sign via `scripts/sign-update-manifest.ps1` or trigger `.github/workflows/release-candidate.yml` (push tag `v2.1.8`) and upload **`AxePower-v2.1.8-Setup.exe`** + **`update-manifest.json`** together to the `v2.1.8` release in `AxePower_Download`.

## v2.1.7 development handoff

- Built the `v2.1.7` release candidate from `v2.1.7` after bumping [Directory.Build.props](Directory.Build.props) (`ProductVersion` `2.1.7`) and [UpdateService.cs](AxePower.Core/Services/UpdateService.cs) (`FallbackVersion` `"2.1.7"`), and updating [README.md](README.md), [CHANGELOG.md](CHANGELOG.md), [the GitHub release notes](docs/release/v2.1.7-github-release.md), [the website](AppWebsite/index.html), [What's New](AppWebsite/whats-new.html), Dashboard What's New, and [PatchNotesDialog.xaml](AxePower.App/Views/Shell/PatchNotesDialog.xaml).
- Includes **Friends** under Connection (theme- and skin-aware Discord/Fluxer-style workspace above Phone Control with automatic left-sidebar collapse, Squads, shareable `axepower://friends/join/...` invite links, text & voice channels, Direct Messages, message pinning/search/emoji, Mic/Deafen/Status dock, and live multi-monitor screen capture up to 4K 120fps), **OEM Thermal Mode Sync** (`OemThermalModeService` for Lenovo LOQ/Legion `LENOVO_GAMEZONE_DATA`, ASUS `AsusAtkWmi_WMNB`, Dell/Alienware `AWCCWmiMethodFunction`, and Windows Power Mode overlays + optional Game Mode Custom toggle & Settings gear shortcut), and **Tray Game Mode** navigation to the Game Mode page.
- The local installer copy is `Installer/Output/AxePower-v2.1.7-Setup.exe` (`19,677,103` bytes, SHA-256 `97138b53bbfe7b7b226d2258d01c2a5df7def51865589526eec8bc9d5f5de30f`). The matching bundle is `artifacts/release-v2.1.7/`.
- Locked restore, deterministic Release build (**0 warnings, 0 errors**), full test suite (**1,740 passed, 0 failed**, 1 opt-in manual live uninstall test skipped), x64 publish, Inno Setup 6 compilation, CycloneDX SBOM (54 components), SHA-256 checksums, provenance, and permissive release gate (`4/4` artifacts passed) all succeeded.
- This local candidate is unsigned and `update-manifest.json` was not written (permissive dev mode); sign and generate `update-manifest.json` on the release machine per [RELEASE_PIPELINE.md](docs/engineering/RELEASE_PIPELINE.md#6-publish-an-in-app-update) before publishing to `AxePower_Download`.

## v2.1.6 development handoff

- Built the `v2.1.6` release candidate from `uninstaller-improvements` after merging `main` (`edf511c`, containing all `v2.1.6` changes) into `uninstaller-improvements` (`09580fe`) and updating [CHANGELOG.md](CHANGELOG.md), [the GitHub release notes](docs/release/v2.1.6-github-release.md), and [uninstaller.md](skillsMD/uninstaller.md).
- Includes all `v2.1.6` features (Game Mode maximize overlays + Clean RAM + working automation toggles, Echo Music Desktop launcher & SMTC bridge, clickable `LIVE` Task Manager Performance shortcut + Device Manager spanner button, Dashboard Battery graph click navigation, Power Timer redesign, HDR status fix, System Care collapsed single-list rail, LAN Drop 15-minute safety auto-close, Phone Control Android/Apple icons) combined with the BCUninstaller-inspired Uninstaller UI overhaul (collapsible filter sidebar, alphabetical grouping, **Uninstall quietly**, `CertificateVerifier`, `StartupLinkDetector`, horizontal/vertical scrollbar fixes, and compact inline header).
- The local installer copy is `Installer/Output/AxePower-v2.1.6-Setup.exe` (`19,615,234` bytes, SHA-256 `6265a668d40f842344475954e28c312aae9f9a43013be907d9804eb6bfb507bc`). The matching bundle is `artifacts/release-v2.1.6/`.
- Locked restore, deterministic Release build, full test suite (**1,713 passed, 0 failed**, 1 opt-in manual live uninstall test skipped), x64 publish, Inno Setup 6 compilation, CycloneDX SBOM (54 components), SHA-256 checksums, provenance, and permissive release gate (`4/4` artifacts passed) all succeeded.
- This local candidate is unsigned and `update-manifest.json` was not written (permissive dev mode); sign and generate `update-manifest.json` on the release machine per [RELEASE_PIPELINE.md](docs/engineering/RELEASE_PIPELINE.md#6-publish-an-in-app-update) before publishing to `AxePower_Download`.

## v2.1.5 development handoff

- The November 27 release candidate was rebuilt from `windowsupdatepage-rework` at `1fb822de1fc1` with the current working-tree changes. It includes the final **PS5 FrameGen Upscaler** badge, compact Dashboard dropdown, updated in-app notes, and all changes in the [v2.1.5 changelog](CHANGELOG.md#215---2026-11-27). Continue the next update from this branch and working tree. Use `scripts\run-latest.ps1` so the app launches from the current checkout.
- The new local installer is `Installer/Output/AxePower-v2.1.5-Setup.exe`. The matching bundle is `artifacts/release-v2.1.5-20261127-115107/`. Setup reports v2.1.5 and is 19,570,312 bytes. SHA-256 `7e67465407a678ad88eb9227bb07b3519bcb2854e1038a85a8f31ff164648946`. The previous installer was preserved in the ignored `artifacts/previous-installers/20261127-115107/` directory.
- Locked restore, the deterministic Release build, and Inno Setup compilation passed. The packaging suite passed 1,675 tests with one opt-in live uninstall test skipped. The final badge, version policy, and updater security passed 26 focused tests. The published app passed its read-only self-test. The installer copies matched, and website download selection passed fixtures for v2.1.4, v2.1.5, and missing-asset cases.
- This local candidate has no Authenticode signature. The maintainer will create `update-manifest.json` on the release machine with the existing update-signing key. Upload the exact installer and its manifest together in a stable `v2.1.5` release in `AxePower_Download`. See [publication instructions](docs/engineering/RELEASE_PIPELINE.md#6-publish-an-in-app-update) and the [GitHub release description](docs/release/v2.1.5-github-release.md). The live in-app upgrade check is pending publication.
- Continue from `windowsupdatepage-rework`. Check the current commit and source version before making changes. Follow [AGENTS.md](AGENTS.md) to build and launch the checkout. SDK 10.0.404 is pinned in [global.json](global.json).
- v2.1.5 includes the Windows Update review page, the BCUninstaller shortcuts, saved sidebar groups, the Game Mode page shortcut, and the GPU clock fallback. Friends and Share Screen rooms were removed. Phone Control, Second Monitor, LAN Drop, and Phone Link remain in Connection. The database migration preserves earlier records and retires their API access.
- The tray menu and Settings → Taskbar preferences include every sidebar page in the same order. The existing four power actions remain at the top.
- Repository cleanup removed two old XAML rewrite scripts and untracked the old publish output, debug log, and generated Chromium profiles. Local copies of the generated files were preserved. Two images no longer ship as unused WPF resources. Discord automation still uses Requests directly, so its unused `discord.py` requirement was removed.
- Pre-cleanup baseline passed locked NuGet restore, Debug and CI Release builds, and 1,667 desktop tests with one optional live uninstall test skipped. The Supabase policy test passed. A first run with outputs outside the checkout could not locate the repository in source-aware tests, so verification uses a build directory inside the checkout. C# formatting already reported line endings, whitespace, encoding, and import ordering before cleanup.
- Post-cleanup checks matched the desktop and Supabase baselines. Locked restore, Debug and CI Release builds, the source launcher's build check, Python CLI and mocked Discord checks, PowerShell and website JavaScript syntax, and repository-relative Markdown links passed. The C# format check reported the same findings as before.
- Historical installers and curated QA screenshots remain tracked. Current release artifacts and generated previews stay local. The desktop NuGet dependencies were retained because the app, tools, or tests still use them.
- The local installer path is `Installer/Output/AxePower-v2.1.5-Setup.exe`. Build from a fresh publish directory with [the release pipeline](docs/engineering/RELEASE_PIPELINE.md). It checks the x64 .NET 10 Desktop Runtime and acquires the Microsoft installer when needed.

---

The sections below record earlier work.

## 🎯 Executive Summary

AxePower is an open-source, high-performance Windows PC Control Center & Power Optimizer built with **.NET 8 WPF**, **C# 12**, and **Domain-Driven Design (DDD)** with `CommunityToolkit.Mvvm`. It provides intelligent, automated power mode switching (**Eco**, **Smart**, **Beast**, **Game**), display refresh rate scaling (60Hz &harr; 144Hz/165Hz/240Hz), battery health telemetry, third-party integrations (MSI Afterburner, Win11Debloat, Winget, Gaming Launchers & Runtimes), an Uninstaller Pro engine, and a peer-to-peer local **Phone Control** suite (LAN Drop & scrcpy mirroring).

---

## 📂 Project Architecture

```
AxePower/
├── AxePower.App/                  # Presentation Layer (.NET 8 WPF, CommunityToolkit MVVM)
│   ├── Views/                     # Fluent Dark XAML Views (Dashboard, AutoSwitch, GameMode, Battery, About, Uninstaller)
│   ├── ViewModels/                # CommunityToolkit ViewModels (DashboardViewModel, AutoSwitchViewModel, etc.)
│   ├── Helpers/                   # Touchpad, System Tray, Process Helpers
│   └── Resources/                 # Icons, Mode graphics, and application assets
│
├── AxePower.Core/                 # Core Business & Infrastructure Layer (.NET 8 Class Library)
│   ├── Models/                    # PowerPlan, BatteryInfo, GameProfile, AppRule, UninstallerItem models
│   ├── Services/                  # PowerPlanService, BatteryService, GameScanner, LeftoverScanner, UpdateService
│   └── Utils/                     # Native Win32 interop (powercfg, PInvoke, ChangeDisplaySettingsEx)
│
├── AxePower.Tests/                # Automated Unit & Integration Tests (xUnit)
│
├── AppWebsite/                    # Official Product Website (AxePower.com)
│   ├── index.html                 # Semantic HTML5 single-page product presentation
│   ├── styles.css                 # Premium dark technical UI stylesheet
│   ├── script.js                  # Dynamic GitHub release resolver, FAQ accordion, modals & live telemetry sync
│   ├── assets/                    # Hi-res UI screenshots, hero photography, icons & favicons
│   ├── robots.txt                 # Search engine crawling rules
│   └── sitemap.xml                # Search engine index sitemap
│
├── present ui screenshot/         # Official screenshots (PC Dashboard, Mobile Dashboard UI, Home image)
├── Installer/                     # Inno Setup 6 compilation script (AxePowerSetup.iss)
├── README.md                      # Primary GitHub repository documentation
├── RELEASE_README.md              # User-facing release & download documentation
└── WORK_LOG.md                    # Continuing development and work log (this file)
```

---

## 🛠️ Work Completed & Verified

### 0. AxePower v2.1.0 Release (`September 30, 2026`)
- Unified Optimizer and Doctor as **System Care**, with a collapsible category rail and responsive action layout.
- Completed the **Windows Update** security-only policy, forced-reboot protection, cache/service repair, and restore-point flows.
- Rebuilt **Uninstaller** around sortable full-width Win32/Windows Apps tables, visible app types, batch selection, and Select All for leftovers.
- Added a collapsible category rail and responsive action placement to the **Software Hub** without clipping app rows.
- Wired Notifications & Alerts settings to their runtime behavior and corrected Game Mode selection/active-state visuals.
- Reorganized navigation into Maintenance (Windows Update, System Care, Uninstaller, Debloat) and Utilities (Terminal, Tools).
- Repaired the in-app updater with a single-flight download gate, `.part` files, slow-network and stall timeouts, size/PE validation, completed-download reuse, clear progress/errors, and cleaned release-note formatting.

### 1. Official Single-Page Product Website (`AppWebsite/`)
- **Brand Fidelity & Theme-Adaptive Icons**:
  - Strictly standardized on **AxePower**.
  - **Dark Mode**: Uses `assets/AxePower_white.ico` for header brand logo, footer logo, and browser favicon.
  - **Light Mode**: Automatically switches to `assets/AxePower_black.ico` for header brand logo, footer logo, and browser favicon (with real-time toggle update and pre-render theme matching).
- **Hero Section**: Showcases the high-resolution Lenovo LOQ laptop + Android smartphone visual (`assets/website_home_image.png`) with clean presentation.
- **Android Companion App CTAs**:
  - Added dedicated **"Download Android App"** button with a distinct **"COMING SOON"** pill badge in Section 6 (Mobile Companion).
  - Added **"Android APK (Coming Soon)"** CTA button alongside the Windows installer in Section 8 (Final Download card).
  - Ready for direct APK link insertion when release is ready.
- **Real Screenshots & Devices Integrated**:
  - **Section 3 Dashboard**: Showcases the ASUS ROG STRIX SCAR gaming laptop render displaying the full AxePower Dashboard (`assets/dashboard_laptop.png`).
  - **Mobile Companion**: Modern smartphone mockup featuring both dark and light UI screenshots (`assets/dashboard_mobile.png` & `assets/dashboard_mobile_light.png`).
- **Full Dark & Light Mode Engine**:
  - Seamless theme toggle button in header with smooth sun/moon icon transitions.
  - High-contrast, deep obsidian typography in Light Mode for maximum readability across all cards, tags, and buttons.
  - Persistent preference stored in `localStorage` with automatic system theme fallback.
  - Zero layout shift or theme flash on page load.
- **Desktop Application Integration (`AxePower.App`)**:
  - **Official Website Integration**:
    - Added dedicated **`axepower.vercel.app ↗`** interactive button directly in the **Hero Card** of the **About** section next to the developer credit.
    - Updated `VisitWebsiteCommand` and `ViewAllReleasesCommand` in [`AboutViewModel.cs`](AxePower.App/ViewModels/AboutViewModel.cs) to open the official AxePower website: **`https://axepower.vercel.app/`**.
    - Clicking the website button, **"View release notes"**, or **"Visit website"** from the in-app **About** page opens `https://axepower.vercel.app/` directly in the default browser.
  - **License Card Updated**:
    - **Licensed to**: Automatically reads and displays the active Windows device name via **`Environment.MachineName`** (e.g. your PC's desktop name).
    - **License type**: Set to **`AxePower Pro`** in clear emerald green text.
  - **Game Mode Icon Modernization**:
    - Replaced the GameMode header badge with the purple cybernetic lion crest (`Gamemode.png`) in `GameModeView.xaml` and `AppWebsite`.
    - Set the **left sidebar navigation** Game Mode icon to the clean white `controller.png` in [`MainWindow.xaml`](AxePower.App/MainWindow.xaml) to maintain perfect visual consistency with all other white sidebar icons.
    - Replaced the card icons in `GameModeView.xaml`:
      - **Game Mode & App Switch**: Updated to `Resources/icons/controller.png` with blue backdrop.
      - **Game Booster (Background Apps)**: Updated to `Resources/icons/boost.png` with warning accent backdrop.
      - **System Services Optimizer**: Updated icon foreground to pure crisp white (`#FFFFFF`) matching the modern Game Mode styling.
  - **Auto Switch Icon Modernization (`AutoSwitchView.xaml`)**:
    - **Rule Cards & Summary Left**:
      - `When plugged in`: `Resources/icons/power.png` (plug icon)
      - `When unplugged`: `Resources/icons/poweroff.png` (unplugged icon)
      - `When battery below 30%`: `Resources/icons/battery_below30.png` (low battery level icon)
      - `Custom schedule`: `Resources/icons/custom.png` (custom palette icon)
    - **Summary Right Trailing Badges**:
      - `Switch to Beast Mode`: `Resources/icons/performance_beast.png`
      - `Switch to Eco Mode (Unplugged)`: `Resources/icons/tick.png`
      - `Switch to Eco Mode (Low Battery)`: `Resources/icons/tick.png`
      - `Switch to Smart Mode`: `Resources/icons/bolt_beast.png`
  - **Battery View Icon Modernization (`BatteryView.xaml`)**:
    - **Battery Health**: `Resources/icons/batteryhealth.png`
    - **Estimated Time Remaining**: `Resources/icons/timeremaining.png`
    - **Charge Level**: `Resources/icons/battery.png`
    - **Charge Cycles**: `Resources/icons/chargecycle.png`
    - **Temperature**: `Resources/icons/thermometer_beast.png`
    - **Current Power Usage**: `Resources/icons/bolt_beast.png`
  - **Header Battery Status Pill Scaled (3x Prominent Size)**:
    - Expanded the header battery status pill in [`MainWindow.xaml`](AxePower.App/MainWindow.xaml):
      - **3x Vector Battery Shell**: Scaled to `68x32px` with a `3.5px` border stroke and `14px` positive terminal notch.
      - **Expanded Fill Range**: Scaled live charge bar from `0` to `55px` in [`BatteryViewModel.cs`](AxePower.App/ViewModels/BatteryViewModel.cs).
      - **Bold Prominent Typography**: Increased font size to `20px` bold for crystal-clear readability across all displays.
      - **Pill Cushioning**: Generous `24x14px` padding with `16px` rounded corners.
  - **Sidebar Tools Reordering & Android Control Integration**:
    - Arranged bottom tools in [`MainWindow.xaml`](AxePower.App/MainWindow.xaml) strictly in requested order:
      1. **Android Control** (`scrcpy` live mirroring & control)
      2. **MSI Afterburner** (hardware monitoring & tuning)
      3. **Uninstaller Pro** (deep uninstall & leftover cleaning)
      4. **Update PC** (system driver & package updates)
      5. **Debloat** (Win11Debloat by Raphire)
      6. **About** (device license & updates)
    - Created **[`AndroidControlService.cs`](AxePower.Core/Services/AndroidControlService.cs)**:
      - Automatically detects or downloads the latest official Windows 64-bit release of [scrcpy](https://github.com/Genymobile/scrcpy.git) from GitHub.
      - Launches scrcpy directly to mirror and control connected Android devices.
      - Restores/focuses active instance if already running.
  - **In-App Interactive Tool Help & Guide System (`MainWindow.xaml`, `MainViewModel.cs`, `ToolInstructionItem.cs`)**:
    - Replaced generic external browser navigation on `(i)` icons with a unified in-app Fluent modal guide overlay.
    - Added dedicated instruction sets for all 5 sidebar tools (**Android Control**, **MSI Afterburner**, **Uninstaller Pro**, **Update PC**, **Debloat**):
      - **Overview Card**: Concise description of tool capabilities and operating mechanism.
      - **How To Use (Step-by-Step)**: Clear, numbered walkthrough on prerequisite setup and operation.
      - **Pro Tips & Shortcuts**: Key keyboard shortcuts, performance guidelines, and safety practices.
      - **Direct Readme Link**: Dedicated `📖 Readme` button pointing to `https://github.com/mrAbhimanyuVishwakarma/AxePower_Download#readme`.
      - **Official Source / Repo**: Direct link to the open-source repository or vendor website.
      - **One-Click Tool Launcher**: Directly launch or navigate to the tool right from the guide modal.
  - **Standardized Architecture for Adding Future Tools**:
    - Whenever a new tool is introduced to AxePower in the future, follow this strict protocol:
      1. **Service Layer**: Implement service in `AxePower.Core/Services/<ToolName>Service.cs` with auto-download or elevation handling.
      2. **Dependency Injection**: Register singleton in `AxePower.App/App.xaml.cs` and in `AxePower.Tests/Uninstaller/DependencyInjectionTests.cs`.
      3. **ViewModel**: Inject service into `MainViewModel.cs` and add `Open<ToolName>Command`.
      4. **In-App Guide**: Append a new `ToolInstructionItem` entry in `MainViewModel.InitializeToolGuides()` containing complete step-by-step instructions, tips, credit, and links.
      5. **Sidebar XAML**: Place the tool button in `MainWindow.xaml` with an `(i)` button bound to `Command="{Binding OpenToolHelpCommand}" CommandParameter="<ToolId>"`.
      6. **Documentation**: Update `README.md`, `RELEASE_README.md`, and `WORK_LOG.md`.
  - **Performance Defaults & "Start with Last Selected Power Mode" Support**:
    - Set out-of-the-box performance defaults in `AppSettings.cs` to **Smart Mode** for both `UnpluggedMode` (battery) and `PluggedInMode` (AC plugged in).
    - Upgraded **Performance Defaults** in [`SettingsView.xaml`](AxePower.App/Views/SettingsView.xaml) to fully interactive ComboBoxes with custom styled icons and colors:
      - **Default mode on battery**: `Eco Mode`, `Smart Mode`, `Beast Mode`, `Game Mode` (defaults to Smart).
      - **Default mode when plugged in**: `Eco Mode`, `Smart Mode`, `Beast Mode`, `Game Mode` (defaults to Smart).
      - **Fan mode on battery**: `Smart`, `Eco (Quiet)`, `Beast (Turbo)`.
    - Bound and implemented **"Start with last selected power mode"** toggle in [`SettingsView.xaml`](AxePower.App/Views/SettingsView.xaml):
      - When toggled ON: Tracks and remembers the last manually chosen power mode from the Dashboard/Tray menu (persisted in `settings.json` under `LastSelectedPowerMode`).
      - On application startup: If enabled, immediately restores and applies `LastSelectedPowerMode` and synchronizes AutoSwitch hardware state without overriding user's selection until a subsequent power event.
    - Upgraded all footer/header **"? Help"** buttons across the application ([`DashboardView.xaml`](AxePower.App/Views/DashboardView.xaml), [`AutoSwitchView.xaml`](AxePower.App/Views/AutoSwitchView.xaml), [`SettingsView.xaml`](AxePower.App/Views/SettingsView.xaml), [`AboutView.xaml`](AxePower.App/Views/AboutView.xaml)) to trigger the interactive in-app **Tool Instructions & Guide Modal**.
  - **Release v1.3.0 & Inno Setup Compilation**:
    - Bumped project version to `1.3.0` across [`AxePower.Core.csproj`](AxePower.Core/AxePower.Core.csproj), [`AxePower.App.csproj`](AxePower.App/AxePower.App.csproj), [`UpdateService.cs`](AxePower.Core/Services/UpdateService.cs), and [`SettingsViewModel.cs`](AxePower.App/ViewModels/SettingsViewModel.cs).
    - Executed `dotnet publish -c Release -r win-x64` to compile standalone win-x64 binaries.
    - Compiled Inno Setup installer script [`Installer/AxePower.iss`](Installer/AxePower.iss) generating **`Installer/Output/AxePower-v1.3-Setup.exe`** (10.59 MB).
  - **Verification**:
    - `dotnet build -c Release` succeeded (0 errors, 0 warnings).
    - `dotnet test -c Release` passed all 76 unit tests.
    - `AxePower-v1.3-Setup.exe` generated successfully with LZMA solid compression.
- **Direct Installer Auto-Discovery**:
  - `initLatestRelease()` in `script.js` dynamically queries `https://api.github.com/repos/mrAbhimanyuVishwakarma/AxePower_Download/releases/latest`.
  - Automatically isolates the Windows `.exe` installer without hardcoding version numbers.
  - Direct one-click download execution.
- **Interactive Modals & Legal Sync**:
  - **Privacy Policy**: 100% aligned with desktop app's `AboutView.xaml` (100% local processing, zero telemetry, local Wi-Fi/USB companion sockets, third-party open source credits).
  - **Terms of Service**: Open-source MIT License terms and safe hardware operation guidelines.
  - **Contact & Community**: Direct links to GitHub Issues, Developer Profile, and official Discord server card.
  - **Dynamic Timestamps**: Automatically synchronizes copyright year (`2026`), version tags, and release dates.

### 2. Desktop Application Core Features
- **Auto Switch Service**: Real-time AC/DC detection and automated power plan application.
- **Dynamic Refresh Rate Scaling**: Switches display Hz via `ChangeDisplaySettingsEx` (e.g. 60Hz on DC battery vs 165Hz on AC power).
- **Phone Control SpaceDesk Integration**: Added a dedicated **SpaceDesk** action button (`#10B981` Emerald Green) in the Phone Control page header. Automatically launches SpaceDesk Driver Console if installed, installs `Datronicsoft.SpacedeskDriver.Server` via WinGet if not present, and provides instant fallback to the official `https://www.spacedesk.net/` portal.
- **Installer & WinGet Automation Robustness**: Added `--disable-interactivity` and process timeout protection to prevent WinGet from freezing on stdin prompts (e.g. Battle.net, GOG, EA App). Automatically triggers official download websites if silent installers fail.
- **Zero-Hardcoding & Universal Path Resolution**: Completely audited codebase to remove machine-specific hardcoded paths; dynamically resolves paths using `Environment.SpecialFolder`, `DriveInfo.GetDrives()`, and Windows Registry.
- **Phone Control (All-in-One Mobile Suite)**:
  - **LAN Drop**: Offline local Wi-Fi file & clipboard drop via QR code scanning powered by a lightweight zero-permission `TcpListener` HTTP server *(Credit to yadavnikhil03)*.
  - **Android Screen Control**: Ultra-low latency device mirroring via `scrcpy`, performance presets, stay-awake / screen-off power toggles, and direct APK sideloading *(Credit to Genymobile)*.
  - **Remote Companion**: Mobile browser portal with live PC battery percentage, volume/media keys, and 1-click PC lock.
- **Game Booster & Scanner**: Automatically suspends non-essential background processes during game sessions.
- **Uninstaller Pro Engine**: Full native app uninstallation with confidence-scored leftover filesystem and registry scanning.
- **System Tray Integration**: Hardcodet tray icon with quick mode switching and minimize-to-tray capability.
- **Win11Debloat & MSI Afterburner Companions**: One-click elevated launch helpers with creator attribution.
- **Built-in Auto-Updater**: Native GitHub releases update engine with download streaming and Inno Setup execution.

---

## 🚀 Development & Build Workflows

### Running the Website Locally
```powershell
# In PowerShell:
python -m http.server 8085 --directory "c:\Users\Abhimanyu Vishwakarm\GitHub\AxePower\AppWebsite"
# Access via browser at http://localhost:8085/
```

### Building & Running the Desktop Application
```powershell
# Restore and build the solution
dotnet build AxePower.sln -c Debug

# Run the WPF Desktop Application
dotnet run --project AxePower.App/AxePower.App.csproj

# Run all automated tests
dotnet test AxePower.Tests/AxePower.Tests.csproj
```

### Publishing a Release Build
```powershell
dotnet publish AxePower.App/AxePower.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o "AxePower.App/bin/Release/net8.0-windows/publish"
```

### Compiling the Inno Setup Installer
```powershell
# Compile the installer using Inno Setup 6
& "C:\Users\abhim\AppData\Local\Programs\Inno Setup 6\ISCC.exe" "d:\Projects\AxePower\Installer\AxePower.iss"
# Output installer: d:\Projects\AxePower\Installer\Output\AxePower-v1.6.0-Setup.exe
```

---

## 🚀 Version 1.6.0 Release Summary

1. **Task Manager-Style 2x2 Live Performance Grid**:
   - Replaced legacy right-rail widgets with a responsive 2x2 performance matrix:
     - **CPU**: Win32 `GetSystemTimes` high-precision CPU utilization % & live clock speed.
     - **GPU**: Direct Windows WDDM 3D engine utilization % & GPU temperature (RTX 4060 / Intel UHD).
     - **RAM**: Win32 `GlobalMemoryStatusEx` physical memory usage (GB & %).
     - **Internet**: IPv4/IPv6 delta bandwidth monitoring for live Send & Receive speeds.
   - Built custom `SparklinePathConverter` with `Viewbox` scaling to guarantee zero-baseline pinning (0% at bottom, 100% at top) with glowing gradient fills.
2. **24-Hour Battery History**:
   - Dedicated full-width battery trend card seeded with 24-hour continuous rolling historical curve.
   - Range header `· 24h to Now` with time-axis labels: `24h ago`, `12h ago`, `Now`.
3. **Steam-Style Taskbar Context Menu**:
   - Modernized tray right-click menu with `#171A21` Steam dark theme, 4 grouped sections, and edge-to-edge full-width dividers.
   - 1-Click dynamic mode toggling: Eco, Smart, Beast, Game Mode.
4. **Steam Update Banner & Scrollable Patch Notes Modal**:
   - Cyan/Blue update banner with `View patch notes` and `Restart & Install`.
   - Scrollable changelog feed with multi-post updates, scroll arrows (`▲`/`▼`), and interactive community reaction bar.
5. **Background Auto-Update Engine**:
   - Background GitHub release checks with silent installer download to `%TEMP%\AxePower_Update\`.
   - 1-Click installer execution with automatic restart.
   - Settings toggles for `AutoCheckUpdates` and `AutoDownloadUpdates`.
6. **Website Light Mode Visual Fixes**:
   - Fixed Game Mode Profile Workflow step titles to dynamic `var(--text-primary)` (readable dark text in light mode).
   - Added brightness/contrast filter to `MSI Afterburner.png` so the fighter jet logo renders in crisp dark slate in light mode.
7. **Window Layout Refinements**:
   - `? Help` button in title bar left of Minimize.
   - Window Close `✕` minimizes cleanly to System Tray.
   - Bottom status bar preserved with clean empty slot for future user widgets.
8. **Website & Help Center Documentation Sync**:
   - **`index.html`**: Updated features grid with Task Manager 2x2 telemetry, 24h battery history, SpaceDesk second display, and Audio Suite cards; updated privacy/terms modals to v1.6.0 with full credits.
   - **`features.html`**: Added showcase cards for Task Manager 2x2 Telemetry, SpaceDesk Wireless Display, Steam Context Menu & Background Updater, and Audio & Creative Tools Suite.
   - **`download.html`**: Bumped release version to `v1.6.0` and embedded a comprehensive "What's New in Version 1.6.0" changelog highlight matrix.
   - **`help.html`**: Added 4 extensive step-by-step documentation guides (`#telemetry`, `#spacedesk`, `#updater`, `#audio`), updated navigation pills, and added search filtering keywords.
   - **`sitemap.xml`**: Refreshed all URLs `<lastmod>` to `2026-09-01`.
   - **`README.md` & `RELEASE_README.md`**: Fully aligned with v1.6.0 features and tools.
9. **Installer Created**:
   - `d:\Projects\AxePower\Installer\Output\AxePower-v1.6.0-Setup.exe` built with Inno Setup 6.7.3.

---

## 🚀 Version 1.9.0 Release Summary

1. **Integrated Music Player & Media Hub**:
   - Full-featured audio playback engine with local music library scanner, playback queue, and background audio streaming.
   - **YouTube & Spotify Integration**: Seamless YouTube audio query/streaming and Spotify playback controller.
   - **Header Player**: Minimalist mini-player integrated right into the top header matching dashboard aesthetics.
   - **Dynamic Audio Output Switching**: Automatically detects and switches audio output device when the Windows default device changes without requiring an app restart.
3. **Next-Gen Uninstaller Pro Overhaul**:
   - Deep leftover scanner equipped with heuristic confidence scoring, safety registry backup manifests, and file system probes.
   - **Broken Entry Executor** for safely cleaning broken or orphaned Windows uninstaller registry records.
   - Support for Win32, MSI, Squirrel, and modern AppX packages.
4. **Battery Diagnostics & UI Polish**:
   - Streamlined battery history card layout with responsive sparklines and cleaner metrics presentation.
   - Sidebar group expansion states remembered across application restarts.
   - Fixed binding errors and settings churn during dashboard load for faster initial rendering.
5. **Installer & Packaging**:
   - Compiled `AxePower-v1.9.0-Setup.exe` with Inno Setup 6 LZMA solid compression.

---

## 🚀 Version 2.0.0 Release Summary

2. **Music — sources, discovery and library**:
   - Provider-based YouTube and Spotify sources with improved track matching and alternate-take selection.
   - Discovery extends the queue at the end only, never disturbing queued items.
   - Global media shortcuts usable from any application, fully rebindable, with conflicts reported.
   - SQLite library index with instant search across title, artist and album.
3. **Secured Phone Portal**:
   - LAN portal now requires an access token carried by its QR link; previously bookmarked links stop working by design.
4. **Version & Packaging**:
   - All four version properties bumped to `2.0.0` across `AxePower.App` and `AxePower.Core`; installer scripts, README, RELEASE_README and `AppWebsite/` changelog updated to match.
   - Compiled `AxePower-v2.0.0-Setup.exe` (19.4 MB) with Inno Setup 6 LZMA solid compression.
5. **Verification at release**:
   - `dotnet build AxePower.sln`: 0 warnings, 0 errors.
   - `dotnet test`: 716 passed, 1 skipped, 0 failed.
   - `AxePower.exe --self-test`: every subsystem initialised.
   - `settings.json` byte-identical before and after the run.

---

## 📌 Continuing Work & Next Action Items

1. **Android Companion APK Release**:
   - Link the companion APK download button to the Android release artifact repository when ready for public distribution.
2. **Continuous Deployment (CI/CD)**:
   - Configure GitHub Actions to automatically deploy `AppWebsite/` to GitHub Pages or custom domain `AxePower.com` upon commits to `main`.
3. **Installer Code Signing**:
   - Add digital certificate signing to `Installer/Output/AxePower-v1.6.0-Setup.exe` to avoid Windows SmartScreen warnings on new releases.
