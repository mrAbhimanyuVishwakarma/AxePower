using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AxePower.App.Services;
using AxePower.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AxePower.App.ViewModels;

public sealed record DisplayModeOption(GpuDisplayMode Mode, string DisplayName);

/// <summary>One entry in Settings → Theme: "System" (no skin id) or a skin.</summary>
public sealed record ThemeChoice(string? SkinId, AxePower.Core.Models.AppTheme Theme, string Name);

/// <summary>The Game Mode card: dedicated GPU in Game Mode, and the Optimus / dGPU-only display mode.</summary>
public partial class SettingsViewModel
{
    private GameModeGpuService? _gameModeGpu;
    private IGpuDisplayModeController? _displayModeController;
    private IGameModePrompts? _gameModePrompts;
    private GpuControlAppService? _gpuControl;

    /// <summary>Set while a change is being rolled back, so the rollback does not ask again.</summary>
    private bool _suppressGameModePrompts;

    public IReadOnlyList<DisplayModeOption> DisplayModeOptions { get; } = new[]
    {
        new DisplayModeOption(GpuDisplayMode.Optimus, "Optimus (Hybrid)"),
        new DisplayModeOption(GpuDisplayMode.DedicatedOnly, "Dedicated GPU only"),
    };

    [ObservableProperty]
    private bool _gameModeUseDedicatedGpu;

    [ObservableProperty]
    private bool _gameModeUseCustomThermalMode;

    [ObservableProperty]
    private string _performanceHudHotkey = "Ctrl+Shift+O";

    /// <summary>True once the firmware answered; false shows the NVIDIA panel button instead.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisplayModeUnsupported))]
    private bool _isDisplayModeSupported;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDisplayModeUnsupported))]
    private bool _isDisplayModeChecked;

    public bool IsDisplayModeUnsupported => IsDisplayModeChecked && !IsDisplayModeSupported;

    [ObservableProperty]
    private DisplayModeOption? _selectedDisplayMode;

    [ObservableProperty]
    private bool _displayModeRestartRequired;

    private void InitializeGameMode(GameModeGpuService? gameModeGpu, IGpuDisplayModeController? displayMode,
        IGameModePrompts? prompts, GpuControlAppService? gpuControl)
    {
        _gameModeGpu = gameModeGpu;
        _displayModeController = displayMode;
        _gameModePrompts = prompts;
        _gpuControl = gpuControl;
        // Loading the saved value must not ask for confirmation or save again
        Rollback(() =>
        {
            GameModeUseDedicatedGpu = CurrentSettings.GameModeUseDedicatedGpu;
            GameModeUseCustomThermalMode = CurrentSettings.GameModeUseCustomThermalMode;
            PerformanceHudHotkey = CurrentSettings.PerformanceHudHotkey;
        });

        if (_displayModeController != null)
            _ = LoadDisplayModeAsync();
        else
            IsDisplayModeChecked = true;
    }

    private async Task LoadDisplayModeAsync()
    {
        try
        {
            var controller = _displayModeController!;
            bool supported = await controller.IsSupportedAsync();
            var mode = supported ? await controller.GetModeAsync() : null;

            _suppressGameModePrompts = true;
            try
            {
                IsDisplayModeSupported = supported && mode != null;
                SelectedDisplayMode = mode == null ? null : Option(mode.Value);
                DisplayModeRestartRequired = controller.RestartRequired;
            }
            finally
            {
                _suppressGameModePrompts = false;
            }
        }
        catch
        {
            IsDisplayModeSupported = false;
        }
        finally
        {
            IsDisplayModeChecked = true;
        }
    }

    partial void OnGameModeUseDedicatedGpuChanged(bool value)
    {
        if (CurrentSettings == null || _suppressGameModePrompts) return;

        // Turning it on is the risky direction; turning it off only puts things back
        if (value && _gameModePrompts != null && !_gameModePrompts.ConfirmDedicatedGpu())
        {
            Rollback(() => GameModeUseDedicatedGpu = false);
            return;
        }

        CurrentSettings.GameModeUseDedicatedGpu = value;
        SaveCurrentSettings();
        if (_gameModeGpu != null) _ = _gameModeGpu.OnSettingChangedAsync();
        _notificationService.Show(value
            ? "Game Mode will use the dedicated GPU for your games."
            : "Game Mode no longer changes the GPU your games use.");
    }

    partial void OnGameModeUseCustomThermalModeChanged(bool value)
    {
        if (CurrentSettings == null || _suppressGameModePrompts) return;

        CurrentSettings.GameModeUseCustomThermalMode = value;
        SaveCurrentSettings();
        _notificationService.Show(value
            ? "Game Mode will request Custom thermal mode on supported laptops."
            : "Game Mode will use Performance thermal mode on supported laptops.");
    }

    [RelayCommand]
    private void ApplyPerformanceHudHotkey()
    {
        if (CurrentSettings == null) return;
        var text = (PerformanceHudHotkey ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
        {
            CurrentSettings.PerformanceHudHotkey = string.Empty;
            _settingsService.SaveSettings(CurrentSettings);
            _notificationService?.Show("Performance HUD hotkey cleared.");
            return;
        }

        if (!AxePower.Core.Models.Music.Shortcut.TryParse(text, out var parsed) ||
            !AxePower.App.Services.HotkeyService.TryKeyCode(parsed.Key, out _))
        {
            _notificationService?.Show("Invalid hotkey. Example: Ctrl+Shift+O, Alt+F10, Ctrl+Alt+H");
            return;
        }

        PerformanceHudHotkey = parsed.ToString();
        CurrentSettings.PerformanceHudHotkey = PerformanceHudHotkey;
        _settingsService.SaveSettings(CurrentSettings);
        _notificationService?.Show($"Performance HUD hotkey set to {PerformanceHudHotkey}.");
    }

    [RelayCommand]
    private void ResetPerformanceHudHotkey()
    {
        PerformanceHudHotkey = "Ctrl+Shift+O";
        ApplyPerformanceHudHotkey();
    }

    [RelayCommand]
    private void OpenThermalModeSettings()
    {
        if (TryLaunchProtocol("lenovo-vantage3://gaming")
            || TryLaunchProtocol("lenovo-vantage3:")
            || TryLaunchAppsFolder("E046963F.LenovoCompanion_k1h2ywk1493x8!App")
            || TryLaunchProtocol("legionspace:")
            || TryLaunchProtocol("armoury-crate:")
            || TryLaunchProtocol("myasus:")
            || TryLaunchProtocol("omencommandcenter:")
            || TryLaunchProtocol("awcc:")
            || TryLaunchProtocol("predatorsense:")
            || TryLaunchProtocol("nitrosense:")
            || TryLaunchProtocol("ms-settings:powersleep"))
        {
            return;
        }

        _notificationService.Show("Could not open OEM thermal settings or Windows power settings.");
    }

    private static bool TryLaunchProtocol(string uri)
    {
        try
        {
            string scheme = uri.Split(':')[0];
            if (!scheme.Equals("ms-settings", StringComparison.OrdinalIgnoreCase))
            {
                using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(scheme);
                if (key == null) return false;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException or UnauthorizedAccessException)
        {
            // Protocol not registered or blocked; caller tries the next OEM fallback.
            return false;
        }
    }

    private static bool TryLaunchAppsFolder(string appUserModelId)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{appUserModelId}") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Store app not installed or explorer launch failed; caller tries the next fallback.
            return false;
        }
    }

    partial void OnSelectedDisplayModeChanged(DisplayModeOption? oldValue, DisplayModeOption? newValue)
    {
        if (_suppressGameModePrompts || newValue == null || oldValue == null || oldValue.Mode == newValue.Mode) return;
        _ = ChangeDisplayModeAsync(oldValue, newValue);
    }

    private async Task ChangeDisplayModeAsync(DisplayModeOption previous, DisplayModeOption requested)
    {
        if (_displayModeController == null) return;

        if (_gameModePrompts != null && !_gameModePrompts.ConfirmDisplayMode(requested.Mode))
        {
            Rollback(() => SelectedDisplayMode = previous);
            return;
        }

        if (!await _displayModeController.SetModeAsync(requested.Mode))
        {
            _notificationService.Show("Could not change the display mode. Is AxePower running as administrator?");
            Rollback(() => SelectedDisplayMode = previous);
            return;
        }

        DisplayModeRestartRequired = _displayModeController.RestartRequired;
        if (DisplayModeRestartRequired && _gameModePrompts != null && _gameModePrompts.AskRestartNow(requested.Mode))
            _gameModePrompts.RestartWindows();
    }

    [RelayCommand]
    private void RestartForDisplayMode()
    {
        if (_gameModePrompts != null && SelectedDisplayMode != null && _gameModePrompts.AskRestartNow(SelectedDisplayMode.Mode))
            _gameModePrompts.RestartWindows();
    }

    [RelayCommand]
    private void OpenGpuControlPanel()
    {
        if (_gpuControl?.OpenGraphicsSettings() != true)
            _notificationService.Show("Could not open the graphics control panel.");
    }

    private DisplayModeOption Option(GpuDisplayMode mode) =>
        mode == GpuDisplayMode.DedicatedOnly ? DisplayModeOptions[1] : DisplayModeOptions[0];

    private void Rollback(Action undo)
    {
        _suppressGameModePrompts = true;
        try { undo(); }
        finally { _suppressGameModePrompts = false; }
    }
}
