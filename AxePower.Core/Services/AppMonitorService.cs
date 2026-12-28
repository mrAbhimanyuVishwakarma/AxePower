using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using AxePower.Core.Models;

namespace AxePower.Core.Services;

public class AppMonitorService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly AutoSwitchService _autoSwitchService;
    private readonly PowerPlanService _powerPlanService;
    private readonly AppKillerService _appKillerService;
    private readonly LogService _logService;
    private readonly NotificationService _notificationService;
    private readonly GameScannerService? _gameScannerService;

    private ManagementEventWatcher? _startWatcher;
    private ManagementEventWatcher? _stopWatcher;
    private System.Threading.Timer? _gameScanTimer;
    private bool _isRunning = false;
    private string? _activeTrackedApp = null;
    private PowerMode? _modeBeforeTrackedApp = null;
    private HashSet<string> _knownGameExecutables = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastLibraryRefreshUtc = DateTime.MinValue;

    /// <summary>
    /// Raised with the process name when an app rule matches and its mode is being applied.
    /// Fires on a WMI thread; handlers must marshal to the UI thread themselves.
    /// </summary>
    public event EventHandler<string>? TrackedAppStarted;

    /// <summary>
    /// Raised with the process name when the tracked app exits, or when app rules are turned
    /// off while one was running. Fires on a WMI or settings thread.
    /// </summary>
    public event EventHandler<string>? TrackedAppStopped;

    public AppMonitorService(
        SettingsService settingsService,
        AutoSwitchService autoSwitchService,
        PowerPlanService powerPlanService,
        AppKillerService appKillerService,
        LogService logService,
        NotificationService notificationService,
        GameScannerService? gameScannerService = null)
    {
        _settingsService = settingsService;
        _autoSwitchService = autoSwitchService;
        _powerPlanService = powerPlanService;
        _appKillerService = appKillerService;
        _logService = logService;
        _notificationService = notificationService;
        _gameScannerService = gameScannerService;
    }

    public void Start()
    {
        if (_isRunning) return;

        _settingsService.OnSettingsChanged += OnSettingsChanged;

        var settings = _settingsService.GetSettings();
        if (settings.AppRulesEnabled)
        {
            StartWatchers();
        }

        // Always scan for running games on startup and periodically so Game Mode engages even
        // if a game was already open before AxePower launched or WMI trace isn't elevated.
        _ = CheckRunningGamesAsync();
        _gameScanTimer = new System.Threading.Timer(_ => _ = CheckRunningGamesAsync(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));

        _isRunning = true;
        _logService.LogInfo("AppMonitorService started.");
    }

    public void Stop()
    {
        if (!_isRunning) return;

        _settingsService.OnSettingsChanged -= OnSettingsChanged;
        _gameScanTimer?.Dispose();
        _gameScanTimer = null;
        StopWatchers();

        _isRunning = false;
        _logService.LogInfo("AppMonitorService stopped.");
    }

    private void StartWatchers()
    {
        try
        {
            // Watch for Process Starts
            var startQuery = new WqlEventQuery("SELECT * FROM Win32_ProcessStartTrace");
            _startWatcher = new ManagementEventWatcher(startQuery);
            _startWatcher.EventArrived += OnProcessStarted;
            _startWatcher.Start();

            // Watch for Process Stops
            var stopQuery = new WqlEventQuery("SELECT * FROM Win32_ProcessStopTrace");
            _stopWatcher = new ManagementEventWatcher(stopQuery);
            _stopWatcher.EventArrived += OnProcessStopped;
            _stopWatcher.Start();

            _logService.LogInfo("WMI Process watchers started.");
        }
        catch (Exception ex)
        {
            _logService.LogError("Failed to start WMI Process watchers. (May require admin privileges).", ex);
        }
    }

    private void StopWatchers()
    {
        if (_startWatcher != null)
        {
            _startWatcher.EventArrived -= OnProcessStarted;
            _startWatcher.Stop();
            _startWatcher.Dispose();
            _startWatcher = null;
        }

        if (_stopWatcher != null)
        {
            _stopWatcher.EventArrived -= OnProcessStopped;
            _stopWatcher.Stop();
            _stopWatcher.Dispose();
            _stopWatcher = null;
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings e)
    {
        if (e.AppRulesEnabled && _startWatcher == null)
        {
            StartWatchers();
        }
        else if (!e.AppRulesEnabled && _startWatcher != null)
        {
            StopWatchers();
            
            // If we were tracking an app, revert immediately
            if (_activeTrackedApp != null)
            {
                string stoppedApp = _activeTrackedApp;
                _activeTrackedApp = null;
                _autoSwitchService.Resume();
                RaiseTrackedAppEvent(TrackedAppStopped, stoppedApp);
            }
        }
    }

    private void OnProcessStarted(object sender, EventArrivedEventArgs e)
    {
        if (_activeTrackedApp != null) return;

        string? processName = e.NewEvent.Properties["ProcessName"]?.Value?.ToString();
        if (string.IsNullOrEmpty(processName)) return;

        var settings = _settingsService.GetSettings();
        var rule = settings.AppRulesEnabled
            ? settings.AppRules.FirstOrDefault(r => r.ExecutableName.Equals(processName, StringComparison.OrdinalIgnoreCase))
            : null;

        if (rule != null)
        {
            _ = ActivateTrackedGameAsync(processName, rule.TargetMode, settings);
        }
        else if (_knownGameExecutables.Contains(processName))
        {
            _ = ActivateTrackedGameAsync(processName, PowerMode.GameMode, settings);
        }
    }

    private void OnProcessStopped(object sender, EventArrivedEventArgs e)
    {
        if (_activeTrackedApp == null) return;

        string? processName = e.NewEvent.Properties["ProcessName"]?.Value?.ToString();
        if (string.IsNullOrEmpty(processName)) return;

        if (processName.Equals(_activeTrackedApp, StringComparison.OrdinalIgnoreCase))
        {
            _ = DeactivateTrackedGameAsync(processName);
        }
    }

    private async Task CheckRunningGamesAsync()
    {
        try
        {
            if (_gameScannerService != null && DateTime.UtcNow - _lastLibraryRefreshUtc > TimeSpan.FromMinutes(5))
            {
                var games = await _gameScannerService.GetInstalledGamesAsync();
                _knownGameExecutables = games
                    .Select(g => Path.GetFileName(!string.IsNullOrEmpty(g.ExecutablePath) ? g.ExecutablePath : g.ExecutableName))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                _lastLibraryRefreshUtc = DateTime.UtcNow;
            }

            var settings = _settingsService.GetSettings();
            var running = System.Diagnostics.Process.GetProcesses();
            var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in running)
            {
                try { runningNames.Add(p.ProcessName + ".exe"); }
                catch (Exception) { /* Process may have exited before name read. */ }
                finally { p.Dispose(); }
            }

            if (_activeTrackedApp != null)
            {
                if (!runningNames.Contains(_activeTrackedApp))
                    await DeactivateTrackedGameAsync(_activeTrackedApp);
                return;
            }

            if (settings.AppRulesEnabled)
            {
                var matchedRule = settings.AppRules.FirstOrDefault(r => runningNames.Contains(r.ExecutableName));
                if (matchedRule != null)
                {
                    await ActivateTrackedGameAsync(matchedRule.ExecutableName, matchedRule.TargetMode, settings);
                    return;
                }
            }

            var detectedGame = _knownGameExecutables.FirstOrDefault(runningNames.Contains);
            if (detectedGame != null)
            {
                await ActivateTrackedGameAsync(detectedGame, PowerMode.GameMode, settings);
            }
        }
        catch (Exception ex)
        {
            _logService.LogInfo($"Game detection scan skipped: {ex.Message}");
        }
    }

    private async Task ActivateTrackedGameAsync(string processName, PowerMode targetMode, AppSettings settings)
    {
        _logService.LogInfo($"Game detected: {processName} running. Applying mode: {targetMode}.");
        _activeTrackedApp = processName;
        _modeBeforeTrackedApp = await _powerPlanService.GetActivePowerModeAsync();

        _autoSwitchService.Pause();

        if (settings.GameBoosterEnabled && settings.AppsToClose != null)
        {
            int killedCount = _appKillerService.KillBackgroundApps(settings.AppsToClose);
            if (killedCount > 0)
                _logService.LogInfo($"Game Booster: Killed {killedCount} background apps.");
        }

        bool success = await _powerPlanService.ApplyModeAsync(targetMode);
        if (success && AutoSwitchService.ShouldNotifyModeSwitch(_settingsService.GetSettings()))
            _notificationService.Show($"Game Mode: {processName} detected — switched to {targetMode}");

        RaiseTrackedAppEvent(TrackedAppStarted, processName);
    }

    private async Task DeactivateTrackedGameAsync(string processName)
    {
        _logService.LogInfo($"Tracked game ended: {processName} stopped. Restoring previous mode.");
        _activeTrackedApp = null;
        var previousMode = _modeBeforeTrackedApp;
        _modeBeforeTrackedApp = null;

        _autoSwitchService.Resume();

        var settings = _settingsService.GetSettings();
        if (!settings.AutoSwitchEnabled && previousMode.HasValue && previousMode.Value != PowerMode.GameMode)
        {
            await _powerPlanService.ApplyModeAsync(previousMode.Value);
        }

        if (settings.GameBoosterEnabled)
        {
            int restartedCount = _appKillerService.RestartBackgroundApps();
            if (restartedCount > 0)
                _logService.LogInfo($"Game Booster: Restarted {restartedCount} background apps.");
        }

        if (AutoSwitchService.ShouldNotifyModeSwitch(settings))
            _notificationService.Show("Game Mode: Game closed, restoring power mode.");

        RaiseTrackedAppEvent(TrackedAppStopped, processName);
    }

    /// <summary>Subscriber failures are logged, never allowed to break the rule engine.</summary>
    private void RaiseTrackedAppEvent(EventHandler<string>? handlers, string processName)
    {
        if (handlers == null) return;

        foreach (EventHandler<string> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, processName);
            }
            catch (Exception ex)
            {
                _logService.LogError($"A tracked-app event subscriber failed for {processName}.", ex);
            }
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
