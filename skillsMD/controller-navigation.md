---
name: controller-navigation
description: Controller Navigation — built-in Gopher360-style gamepad-to-mouse/keyboard emulation for Xbox (XInput) and PlayStation (DualShock 4 / DualSense) controllers, toggled from the Dashboard or Game Mode.
---

# Controller Navigation

This feature turns a gamepad into a mouse and keyboard for couch or handheld use. It is a C# port of the Gopher360 engine, with no external executable.

## Where it lives

| Piece | File |
|---|---|
| Engine | [ControllerNavigationService.cs](../AxePower.Core/Services/ControllerNavigationService.cs) |
| DualSense triggers & haptics | [DualSenseService.cs](../AxePower.Core/Services/DualSenseService.cs) |
| Coordinator | [ControllerNavigationCoordinator.cs](../AxePower.App/Services/ControllerNavigationCoordinator.cs) |
| Dashboard toggle | [DashboardViewModel.cs](../AxePower.App/ViewModels/DashboardViewModel.cs): `ToggleControllerNavigationAsync` |
| Game Mode controls | [GameModeViewModel.cs](../AxePower.App/ViewModels/GameModeViewModel.cs): `ToggleControllerNavigationAsync`, `SetXboxMode`, `SetPs5Mode`, `RefreshController`, `OpenControllerHelp`, `DualSenseSectionCard` (shown only when connected) |
| In-app guide | `MainViewModel.InitializeToolGuides()`, entry `Gopher360` |

## How it works
- **XInput & Sony HID input:** `LoadLibrary` tries `xinput1_4.dll`, then `xinput1_3.dll`, then `xinput9_1_0.dll`, and binds `XInputGetState` / `XInputSetState` through `GetProcAddress`. Sony DualShock 4 and DualSense controllers also work natively over USB and Bluetooth HID via `TryParseSonyHidReport` (no external mapper needed), with `Share + Options` toggling pause alongside XInput `Back + Start`.
- **The loop** polls at 150 Hz (`FPS = 150`) and sends mouse and keyboard input with `SendInput`. Cursor movement clamps `short.MinValue` safely and is sub-pixel smoothed. Clicking the right stick cycles cursor speed (low → medium → high) with haptic feedback/vibration, and Y / △ launches `osk.exe`.
- **Controller type & DualSense card:** `DetectConnectedGamepad` checks Sony HID DualShock/DualSense devices and XInput Xbox pads (`GamepadType`), and `DualSenseService` sends USB / Bluetooth `0x31` adaptive trigger and haptic output packets while `DualSenseSectionCard` auto-hides unless a Sony DualSense controller is connected.
- **State** is `ControllerNavigationState` (`Running` / stopped). `IsRunning()` is read on Dashboard load so the toggle matches.

## Default mapping (from the in-app guide)

| Input | Action |
|---|---|
| Left stick | Move cursor |
| A / ✕ | Left click |
| X / ▢ | Right click |
| Right stick | Scroll (vertical and horizontal) |
| Y / △ | Open the on-screen keyboard |
| D-pad | Arrow keys |
| Back + Start | Toggle navigation on/off |

## Notes
- Sony DualShock 4 and DualSense controllers work natively over USB and Bluetooth HID (`TryParseSonyHidReport`), as well as via XInput wrappers like Steam Input or DS4Windows.
- Injected input does not reach elevated windows (UIPI) unless AxePower itself is elevated.
- If you change the mapping, update the `Gopher360` guide text in `MainViewModel` so it stays accurate.

## Tests
[ControllerNavigationTests.cs](../AxePower.Tests/ControllerNavigationTests.cs)
