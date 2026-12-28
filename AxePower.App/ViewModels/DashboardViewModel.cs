using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AxePower.App.Services;
using AxePower.Core.Models;
using AxePower.Core.Services;

namespace AxePower.App.ViewModels;

public partial class DashboardViewModel : ObservableObject
{
    private readonly PowerPlanService _powerPlanService;
    private readonly BatteryService _batteryService;
    private readonly NotificationService _notificationService;
    private readonly SettingsService _settingsService;
    private readonly AppKillerService _appKillerService;
    private readonly UpdateService? _updateService;
    private readonly ControllerNavigationService? _controllerService;
    private readonly DispatcherTimer _timer;

    [ObservableProperty]
    private string _batteryPercentage = "0%";

    [ObservableProperty]
    private string _pluggedInStatus = "Unknown";

    [ObservableProperty]
    private string _currentMode = "Unknown";

    [ObservableProperty]
    private bool _isLoading = false;

    [ObservableProperty]
    private string _applyStatusText = "Apply Mode";

    [ObservableProperty]
    private PowerMode _selectedMode = PowerMode.Beast;

    // Settings Bindings
    [ObservableProperty]
    private bool _autoSwitchEnabled;

    [ObservableProperty]
    private PowerMode _pluggedInMode = PowerMode.Smart;

    [ObservableProperty]
    private PowerMode _pluggedOutMode = PowerMode.Eco;

    [ObservableProperty]
    private PowerMode _lowBatteryMode = PowerMode.Eco;

    [ObservableProperty]
    private bool _showNotifications;

    [ObservableProperty]
    private bool _startWithWindows;

    private bool _syncingControllerNavigation;

    [ObservableProperty]
    private bool _isControllerNavigationEnabled;

    [ObservableProperty]
    private bool _isControllerBusy;

    [ObservableProperty]
    private bool _isFnLockEnabled;

    [ObservableProperty]
    private int _rawBatteryPercentage = 100;

    private readonly SystemTelemetryService? _telemetryService;
    private readonly DisplayService? _displayService;
    private readonly GraphicsDriverService? _graphicsDriverService;
    private System.Collections.Generic.List<GraphicsAdapterInfo> _graphicsAdapters = new();

    // 4 Performance Metrics (2x2 Grid: CPU, GPU, RAM, WiFi)
    public ObservableCollection<double> CpuHistory { get; } = new();
    public ObservableCollection<double> GpuHistory { get; } = new();
    public ObservableCollection<double> MemoryHistory { get; } = new();
    public ObservableCollection<double> NetworkHistory { get; } = new();

    [ObservableProperty]
    private string _cpuDisplay = "—";

    [ObservableProperty]
    private string _gpuName = "GPU";

    [ObservableProperty]
    private string _gpuDisplay = "0 GHz";

    [ObservableProperty]
    private string _memoryDisplay = "—";

    [ObservableProperty]
    private string _networkName = "NET";

    [ObservableProperty]
    private string _networkDisplay = "—";

    public ObservableCollection<DiskDriveSnapshot> Disks { get; } = new();

    // Status bar: real display + GPU hardware summary
    [ObservableProperty]
    private string _displaySummary = "—";

    [ObservableProperty]
    private string _hdrStatus = "—";

    [ObservableProperty]
    private string _cpuSummary = "—";

    [ObservableProperty]
    private string _gpuSummary = "—";

    public ObservableCollection<PowerMode> AvailableModes { get; } = new(new[] { PowerMode.Eco, PowerMode.Smart, PowerMode.Beast, PowerMode.GameMode });

    public ObservableCollection<double> BatteryTrendPoints { get; } = new();

    public ObservableCollection<AppFeatureItem> NewFeatures { get; } = new();

    [ObservableProperty]
    private AppFeatureItem? _selectedFeature;

    public DashboardViewModel(
        PowerPlanService powerPlanService, 
        BatteryService batteryService,
        NotificationService notificationService,
        SettingsService settingsService,
        AppKillerService appKillerService,
        ControllerNavigationService? controllerService = null,
        UpdateService? updateService = null,
        SystemTelemetryService? telemetryService = null,
        DisplayService? displayService = null,
        GraphicsDriverService? graphicsDriverService = null,
        GameModeGuard? gameModeGuard = null,
        AxePower.App.Services.IGameModePrompts? gameModePrompts = null)
    {
        _gameModeGuard = gameModeGuard;
        _gameModePrompts = gameModePrompts;
        _powerPlanService = powerPlanService;
        _batteryService = batteryService;
        _notificationService = notificationService;
        _settingsService = settingsService;
        _appKillerService = appKillerService;
        _controllerService = controllerService;
        _updateService = updateService;
        _telemetryService = telemetryService;
        _displayService = displayService;
        _graphicsDriverService = graphicsDriverService;

        // Initialize 30 points for sparklines
        for (int i = 0; i < 30; i++)
        {
            CpuHistory.Add(0);
            GpuHistory.Add(0);
            MemoryHistory.Add(0);
            NetworkHistory.Add(0);
        }

        if (_telemetryService != null)
        {
            _telemetryService.TelemetryUpdated += OnTelemetryUpdated;
        }

        ControllerNavigationCoordinator.Attach(
            _controllerService,
            this,
            static (vm, enabled) => vm.ApplyControllerNavigationState(enabled));

        LoadSettings();
        RefreshHardwareSummary();
        InitializeNewFeatures();

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _timer.Tick += async (s, e) => await RefreshStatusAsync();
        // Started by SetLive while the Dashboard is on screen

        _ = RefreshStatusAsync();
    }

    /// <summary>
    /// Runs the 2-second status refresh only while the Dashboard is on screen (Prompt 29), and
    /// refreshes at once when it comes back.
    /// </summary>
    /// <summary>True while the periodic refresh runs (Dashboard on screen).</summary>
    public bool IsLive => _timer.IsEnabled;

    public void SetLive(bool live)
    {
        if (live == _timer.IsEnabled) return;
        if (live)
        {
            _timer.Start();
            _ = RefreshStatusAsync();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void OnTelemetryUpdated(SystemTelemetrySnapshot snapshot)
    {
        System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() =>
        {
            CpuDisplay = snapshot.CpuDisplay;
            GpuName = snapshot.GpuName;
            GpuDisplay = snapshot.GpuDisplay;
            MemoryDisplay = snapshot.MemoryDisplay;
            NetworkName = snapshot.NetworkName;
            NetworkDisplay = snapshot.NetworkDisplay;

            UpdateGpuSummary(snapshot.IsDedicatedGpuActive);

            PushHistoryPoint(CpuHistory, snapshot.CpuPercent);
            PushHistoryPoint(GpuHistory, snapshot.GpuPercent);
            PushHistoryPoint(MemoryHistory, snapshot.MemoryPercent);
            PushHistoryPoint(NetworkHistory, snapshot.NetworkPercent);

            // Sparkline Paths bind through a converter, which only re-runs on PropertyChanged
            OnPropertyChanged(nameof(CpuHistory));
            OnPropertyChanged(nameof(GpuHistory));
            OnPropertyChanged(nameof(MemoryHistory));
            OnPropertyChanged(nameof(NetworkHistory));

            UpdateDisks(snapshot.Disks);
        });
    }

    /// <summary>Re-reads the live display mode (resolution, refresh rate, HDR).</summary>
    private void RefreshDisplaySummary()
    {
        if (_displayService == null) return;

        try
        {
            var display = _displayService.GetDisplayInfo();
            var parts = new System.Collections.Generic.List<string> { display.ResolutionDisplay };
            if (!string.IsNullOrEmpty(display.RefreshDisplay))
                parts.Add(display.RefreshDisplay);

            DisplaySummary = string.Join("  ", parts);
            HdrStatus = display.HdrStatus;
        }
        catch
        {
            // Status bar is informational only — never let it break the dashboard
        }
    }

    /// <summary>Reads the real display mode and installed GPUs for the status bar.</summary>
    private void RefreshHardwareSummary()
    {
        try
        {
            RefreshDisplaySummary();

            if (_telemetryService != null)
                CpuSummary = FormatCpuSummary(_telemetryService.CpuName);

            if (_graphicsDriverService != null)
            {
                _graphicsAdapters = _graphicsDriverService.DetectAdapters();
                // Until the first telemetry tick says which GPU is busy, show the primary one
                UpdateGpuSummary(_graphicsAdapters.Any(a => a.IsDedicated));
            }
        }
        catch
        {
            // Status bar is informational only — never let it break the dashboard
        }
    }

    /// <summary>Shows the GPU currently in use, matching the GPU card above.</summary>
    private void UpdateGpuSummary(bool dedicatedActive)
    {
        if (_graphicsAdapters.Count == 0) return;

        var adapter = _graphicsAdapters.FirstOrDefault(a => a.IsDedicated == dedicatedActive)
                      ?? _graphicsAdapters[0];

        GpuSummary = FormatGpuSummary(adapter);
    }

    internal static string FormatCpuSummary(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return "Unknown";

        var name = Regex.Replace(rawName, @"\((R|TM|C)\)", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+@\s+.*$", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+\d+-Core\s+Processor\b.*$", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+(?:with|w/)\s+Radeon\b.*$", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:CPU|Processor)\b", string.Empty, RegexOptions.IgnoreCase);

        if (name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            name = Regex.Replace(name, @"^\d+(?:st|nd|rd|th)\s+Gen\s+", string.Empty, RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\bCore\b", string.Empty, RegexOptions.IgnoreCase);
        }

        return Regex.Replace(name, @"\s+", " ").Trim();
    }

    internal static string FormatGpuSummary(GraphicsAdapterInfo adapter)
    {
        if (string.IsNullOrWhiteSpace(adapter.Name)) return "Unknown";

        var name = Regex.Replace(adapter.Name, @"\((R|TM|C)\)", string.Empty, RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\b(?:Laptop GPU|Notebook|Mobile|Max-Q)\b", string.Empty, RegexOptions.IgnoreCase);

        if (adapter.Vendor == GpuVendor.Nvidia)
        {
            name = Regex.Replace(name, @"\bGeForce\b", string.Empty, RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\s+", " ").Trim();
            if (!name.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase))
                name = $"NVIDIA {name}";
        }
        else if (adapter.Vendor == GpuVendor.Amd)
        {
            name = Regex.Replace(name, @"\bRadeon\s+(?=(?:RX|R[579]|Vega|PRO)\b)", string.Empty, RegexOptions.IgnoreCase);
            name = Regex.Replace(name, @"\s+", " ").Trim();
            if (!name.StartsWith("AMD", StringComparison.OrdinalIgnoreCase))
                name = $"AMD {name}";
        }
        else
        {
            name = Regex.Replace(name, @"\s+", " ").Trim();
        }

        if (!adapter.IsDedicated || adapter.VideoMemoryBytes == 0)
            return name;

        double gb = adapter.VideoMemoryBytes / 1024.0 / 1024.0 / 1024.0;
        return gb >= 1
            ? $"{name} {gb:0.#}GB"
            : $"{name} {adapter.VideoMemoryBytes / 1024.0 / 1024.0:0}MB";
    }

    private void UpdateDisks(System.Collections.Generic.List<DiskDriveSnapshot> latest)
    {
        // Update in place keyed by drive letter so unchanged cards cause no UI invalidation
        for (int i = Disks.Count - 1; i >= 0; i--)
        {
            if (!latest.Exists(d => d.DriveLetter == Disks[i].DriveLetter))
                Disks.RemoveAt(i);
        }

        for (int i = 0; i < latest.Count; i++)
        {
            var disk = latest[i];
            int existing = -1;
            for (int j = 0; j < Disks.Count; j++)
            {
                if (Disks[j].DriveLetter == disk.DriveLetter) { existing = j; break; }
            }

            if (existing < 0)
            {
                Disks.Insert(Math.Min(i, Disks.Count), disk);
            }
            else if (Disks[existing].UsedGb != disk.UsedGb ||
                     Disks[existing].FreeGb != disk.FreeGb ||
                     Disks[existing].DisplayName != disk.DisplayName ||
                     Disks[existing].StatusColorHex != disk.StatusColorHex)
            {
                Disks[existing] = disk;
            }
        }
    }

    partial void OnIsControllerNavigationEnabledChanged(bool value)
    {
        if (_syncingControllerNavigation) return;
        _ = SetControllerNavigationEnabledAsync(value);
    }

    private void ApplyControllerNavigationState(bool enabled)
    {
        _syncingControllerNavigation = true;
        try
        {
            if (IsControllerNavigationEnabled != enabled)
            {
                IsControllerNavigationEnabled = enabled;
            }
        }
        finally
        {
            _syncingControllerNavigation = false;
        }
    }

    private Task SetControllerNavigationEnabledAsync(bool enable) =>
        ControllerNavigationCoordinator.SetEnabledAsync(
            _controllerService,
            _notificationService,
            enable,
            () => IsControllerBusy,
            busy => IsControllerBusy = busy,
            ApplyControllerNavigationState);

    [RelayCommand]
    public async Task ToggleControllerNavigationAsync()
    {
        if (_controllerService == null || IsControllerBusy) return;
        await SetControllerNavigationEnabledAsync(!_controllerService.IsRunning());
    }

    private static void PushHistoryPoint(ObservableCollection<double> collection, double value)
    {
        if (collection.Count >= 30)
        {
            collection.RemoveAt(0);
        }
        collection.Add(value);
    }

    // Set while LoadSettings copies values in. Each property's change handler saves every field,
    // so without this the first assignments saved the not-yet-loaded ones as defaults — e.g.
    // StartWithWindows = false, which deleted the startup task on every launch.
    private bool _loadingSettings;

    private void LoadSettings()
    {
        var settings = _settingsService.GetSettings();
        _loadingSettings = true;
        try
        {
            AutoSwitchEnabled = settings.AutoSwitchEnabled;
            PluggedInMode = settings.PluggedInMode;
            PluggedOutMode = settings.UnpluggedMode;
            LowBatteryMode = settings.LowBatteryMode;
            ShowNotifications = settings.ShowNotifications;
            StartWithWindows = settings.StartWithWindows;
            IsFnLockEnabled = settings.FnLockEnabled;
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    partial void OnAutoSwitchEnabledChanged(bool value) => SaveSettings();
    partial void OnPluggedInModeChanged(PowerMode value) => SaveSettings();
    partial void OnPluggedOutModeChanged(PowerMode value) => SaveSettings();
    partial void OnLowBatteryModeChanged(PowerMode value) => SaveSettings();
    partial void OnShowNotificationsChanged(bool value) => SaveSettings();
    partial void OnStartWithWindowsChanged(bool value) => SaveSettings();
    partial void OnIsFnLockEnabledChanged(bool value)
    {
        // Loading the saved value is not a user toggle: no hardware write, save or toast
        if (_loadingSettings) return;
        _batteryService.SetFnLock(value);
        SaveSettings();
        _notificationService.Show(
            value ? "Function lock enabled (F1–F12 special keys locked)." : "Function lock disabled.");
    }

    private void SaveSettings()
    {
        if (_loadingSettings) return;

        var settings = _settingsService.GetSettings();
        settings.AutoSwitchEnabled = AutoSwitchEnabled;
        settings.PluggedInMode = PluggedInMode;
        settings.UnpluggedMode = PluggedOutMode;
        settings.LowBatteryMode = LowBatteryMode;
        settings.ShowNotifications = ShowNotifications;
        settings.StartWithWindows = StartWithWindows;
        settings.FnLockEnabled = IsFnLockEnabled;
        _settingsService.SaveSettings(settings);
    }

    private bool _hasInitializedMode = false;

    private async Task RefreshStatusAsync(bool syncSelectedMode = false)
    {
        var status = _batteryService.GetCurrentStatus();
        RawBatteryPercentage = status.HasBattery ? status.BatteryPercentage : 100;
        BatteryPercentage = $"{RawBatteryPercentage}%";
        PluggedInStatus = status.IsPluggedIn ? "Plugged In" : "On Battery";

        // The refresh rate changes with power state, so keep the status bar current
        RefreshDisplaySummary();

        var mode = await _powerPlanService.GetActivePowerModeAsync();
        CurrentMode = mode switch
        {
            PowerMode.Eco => "Eco",
            PowerMode.Smart => "Smart",
            PowerMode.Beast => "Beast",
            _ => mode.ToString()
        };

        if (!_hasInitializedMode || syncSelectedMode)
        {
            SelectedMode = mode;
            _hasInitializedMode = true;
        }
        
        // Update trend, only when the history changed: rebuilding it every 2 s redrew the graph
        // (and the page around it) for nothing (Prompt 29)
        var history = await _batteryService.GetHistoryAsync();
        if (history.Count == BatteryTrendPoints.Count && history.Select(p => (double)p.Percentage).SequenceEqual(BatteryTrendPoints)) return;
        BatteryTrendPoints.Clear();
        foreach (var point in history)
        {
            BatteryTrendPoints.Add(point.Percentage);
        }
        // The graph Path binds through a converter, which only re-runs on PropertyChanged
        OnPropertyChanged(nameof(BatteryTrendPoints));
    }

    [RelayCommand]
    private void SelectMode(string modeStr)
    {
        if (Enum.TryParse<PowerMode>(modeStr, out var mode))
        {
            SelectedMode = mode;
        }
    }

    [RelayCommand]
    public async Task ApplyModeDirectAsync(string modeStr)
    {
        if (Enum.TryParse<PowerMode>(modeStr, out var mode))
        {
            SelectedMode = mode;
            await ApplyModeAsync();
        }
    }

    private readonly GameModeGuard? _gameModeGuard;
    private readonly AxePower.App.Services.IGameModePrompts? _gameModePrompts;

    [RelayCommand]
    private async Task ApplyModeAsync()
    {
        // Picking another mode ends Game Mode, but not behind a running game's back
        if (_gameModeGuard != null && await _gameModeGuard.GetBlockingGameAsync(SelectedMode) is string game &&
            _gameModePrompts?.ConfirmLeaveGameMode(game) != true)
        {
            await RefreshStatusAsync(syncSelectedMode: true);
            _notificationService.Show($"Game Mode stays on while {game} is running.");
            return;
        }

        IsLoading = true;
        ApplyStatusText = "Applying...";
        try
        {
            var success = await _powerPlanService.ApplyModeAsync(SelectedMode);
            if (success)
            {
                await RefreshStatusAsync(syncSelectedMode: true);
                var settings = _settingsService.GetSettings();
                settings.LastSelectedPowerMode = SelectedMode;
                _settingsService.SaveSettings(settings);
                _notificationService.Show($"{SelectedMode} applied successfully.");
            }
            else
            {
                _notificationService.Show($"Failed to apply {SelectedMode}.");
            }
        }
        finally
        {
            IsLoading = false;
            ApplyStatusText = "Apply Mode";
        }
    }

    [ObservableProperty]
    private bool _appsSuspended = false;

    [RelayCommand]
    private void ToggleBackgroundApps()
    {
        if (AppsSuspended)
        {
            int resumed = _appKillerService.ResumeBackgroundApps();
            _notificationService.Show($"Resumed {resumed} app(s).");
            AppsSuspended = false;
        }
        else
        {
            int suspended = _appKillerService.SuspendBackgroundApps();
            _notificationService.Show($"Suspended {suspended} app(s).");
            AppsSuspended = true;
        }
    }

    [RelayCommand]
    private void OpenHelp()
    {
        if (System.Windows.Application.Current?.MainWindow?.DataContext is MainViewModel mainVm)
        {
            mainVm.OpenToolHelp(null);
        }
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (_updateService == null)
        {
            _notificationService.Show("Already Updated");
            return;
        }

        try
        {
            var result = await _updateService.CheckForUpdatesAsync();
            if (result.HasUpdate)
            {
                _notificationService.Show($"🚀 New update available: v{result.LatestVersion}! Check About page.");
            }
            else
            {
                _notificationService.Show("Already Updated");
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFailure("Check for updates", ex);
        }
    }

    [RelayCommand]
    private void OpenControllerHelp()
    {
        if (System.Windows.Application.Current?.MainWindow?.DataContext is MainViewModel mainVm)
        {
            mainVm.OpenToolHelp("Gopher360");
        }
    }

    // ------------------------------------------------------------------
    // Compact widget mode: shrinks the whole app down to the monitor card
    // ------------------------------------------------------------------

    /// <summary>Render scale of the monitor card once shrunk: half size, plus 25% so the
    /// readouts stay readable.</summary>
    public const double CompactScale = 0.625;

    [ObservableProperty]
    private bool _isShrunk;

    [ObservableProperty]
    private bool _isPinnedOnTop;

    /// <summary>1.0 in the full app, <see cref="CompactScale"/> in widget mode.</summary>
    public double MonitorCardScale => IsShrunk ? CompactScale : 1.0;

    /// <summary>Pinning is a widget-only affordance, so the full window is never forced on top.</summary>
    public bool IsWindowTopmost => IsShrunk && IsPinnedOnTop;

    public string ShrinkGlyph => IsShrunk ? "\uE740" : "\uE73F";
    public string ShrinkTooltip => IsShrunk ? "Expand back to the full app" : "Shrink to the monitor widget";
    public string PinGlyph => IsPinnedOnTop ? "\uE77A" : "\uE718";
    public string PinTooltip => IsPinnedOnTop ? "Unpin from top" : "Pin to top";

    partial void OnIsShrunkChanged(bool value)
    {
        OnPropertyChanged(nameof(MonitorCardScale));
        OnPropertyChanged(nameof(IsWindowTopmost));
        OnPropertyChanged(nameof(ShrinkGlyph));
        OnPropertyChanged(nameof(ShrinkTooltip));
    }

    partial void OnIsPinnedOnTopChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWindowTopmost));
        OnPropertyChanged(nameof(PinGlyph));
        OnPropertyChanged(nameof(PinTooltip));
    }

    [RelayCommand]
    private void ToggleShrink() => IsShrunk = !IsShrunk;

    [RelayCommand]
    private void TogglePinOnTop() => IsPinnedOnTop = !IsPinnedOnTop;

    private void InitializeNewFeatures()
    {
        NewFeatures.Clear();
        foreach (var feature in BuildNewFeatures()) NewFeatures.Add(feature);

        SelectedFeature = NewFeatures.FirstOrDefault();
    }

    /// <summary>
    /// The "What's New" entries, newest first — the Dashboard shows the first one on load.
    /// Static and public so the list can be checked without building a whole view model.
    /// </summary>
    public static IReadOnlyList<AppFeatureItem> BuildNewFeatures() => new List<AppFeatureItem>
    {
        // Entries are shown in this order.
        new()
        {
            Title = "Corner Performance HUD",
            Badge = "NEW IN 2.1.8",
            BadgeColorHex = "#0095DA",
            Glyph = "\uE9D9",
            Description = "Live compact FPS, frametime graph, GPU/CPU/RAM telemetry overlay with WorkArea-safe placement across all 4 screen corners.",
            TargetNavigation = "GameMode"
        },
        new()
        {
            Title = "Friends",
            Badge = "NEW IN 2.1.7",
            BadgeColorHex = "#3B82F6",
            Glyph = "\uE716",
            Description = "Private Squads, text & voice channels, direct messages, and unrestricted screen sharing up to 4K 120fps under Connection.",
            TargetNavigation = "Friends"
        },
        new()
        {
            Title = "Veyra",
            Badge = "PS5 FrameGen Upscaler",
            BadgeColorHex = "#10B981",
            Glyph = "\uE714",
            Description = "Upscale video and capture-card feeds with real-time frame generation. Choose the NVIDIA or AMD build in Gaming Runtimes & Tools.",
            TargetNavigation = "UpdatePc:Apps:Gaming"
        },
        new()
        {
            Title = "DLSS 5 Manager",
            Badge = "NEW GAMING TOOL",
            BadgeColorHex = "#10B981",
            Glyph = "\uE7FC",
            Description = "Manage DLSS and graphics components for supported games. Open the publisher's download page from Gaming Runtimes & Tools.",
            TargetNavigation = "UpdatePc:Apps:Gaming"
        },
        new()
        {
            Title = "DLSS 5 Swapper",
            Badge = "NEW GAMING TOOL",
            BadgeColorHex = "#10B981",
            Glyph = "\uE7FC",
            Description = "1-Click portable downloader & runner. Swap DLSS, Streamline DLLs, RenoDX, and ReShade silently in games.",
            TargetNavigation = "UpdatePc:Apps:Gaming"
        },
        new()
        {
            Title = "Timer & Routines",
            Badge = "NEW IN 2.0.9",
            BadgeColorHex = "#0EA5E9",
            Glyph = "\uE916",
            Description = "Shut down, restart or sleep on a timer, and if-then routines that run on their own: Beast when a game starts, Eco on battery, sleep at bedtime. Both are in Tools.",
            TargetNavigation = "Tools"
        },
        new()
        {
            Title = "Skins",
            Badge = "NEW IN 2.0.2",
            BadgeColorHex = "#A855F7",
            Glyph = "\uE790",
            Description = "Every theme is now a skin you can pick in Settings \u2192 Theme: Dark, Light, black Glass and Deep Obsidian (Glass). Drop a new skin folder in and it appears, no restart.",
            TargetNavigation = "Settings"
        },
        new()
        {
            Title = "Game Mode",
            Badge = "NEW IN 2.0.2",
            BadgeColorHex = "#8B5CF6",
            Glyph = "\uE7FC",
            Description = "Its own GameMode power plan, the dedicated GPU for your games while it is on, and a toggle right on the Dashboard. Picking another mode ends it, but never while a game is still running.",
            TargetNavigation = "GameMode"
        },
        new()
        {
            Title = "Phone Control & LanDrop",
            Badge = "CROSS-DEVICE",
            BadgeColorHex = "#F59E0B",
            Glyph = "\uE8EA",
            Description = "Instant Wi-Fi file transfers between PC and smartphone without cables, plus remote quick actions.",
            TargetNavigation = "PhoneHub"
        },
        new()
        {
            Title = "Uninstaller",
            Badge = "DEEP CLEAN",
            BadgeColorHex = "#EF4444",
            Glyph = "\uE74D",
            Description = "Remove applications and clean only verified leftovers, with confidence scoring, a safety backup before cleaning, and a fixer for broken uninstall entries.",
            TargetNavigation = "Uninstaller"
        },
        new()
        {
            Title = "Terminal",
            Badge = "BUILT-IN",
            BadgeColorHex = "#F59E0B",
            Glyph = "\uE756",
            Description = "A real CMD and PowerShell inside AxePower, where Software Hub installs and System Doctor repairs stream their output, with a Stop button.",
            TargetNavigation = "Terminal"
        }
    };
}

public class AppFeatureItem
{
    public string Title { get; set; } = string.Empty;
    public string Badge { get; set; } = "NEW";
    public string BadgeColorHex { get; set; } = "#3B82F6";
    public string Glyph { get; set; } = "\uE735";
    public string Description { get; set; } = string.Empty;
    public string TargetNavigation { get; set; } = "UpdatePc";
}
