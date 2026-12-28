using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Windows;
using AxePower.App.Views.Overlays;
using AxePower.Core.Models;
using AxePower.Core.Services;

namespace AxePower.App.Services;

/// <summary>
/// Manages the Vodka-style Minimal Corner Performance HUD (Off / Simple / Full)
/// and cycles modes via the configurable global hotkey.
/// </summary>
public sealed class PerformanceHudService : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly SystemTelemetryService _telemetryService;
    private readonly HotkeyService _hotkeyService;
    private readonly NotificationService _notificationService;
    private readonly List<double> _graphSamples = new(32);

    private PerformanceHudWindow? _window;
    private PerformanceHudMode _currentMode;
    private PerformanceHudCorner _currentCorner;
    private SystemTelemetrySnapshot? _lastTelemetry;
    private bool _disposed;

    public PerformanceHudService(
        SettingsService settingsService,
        SystemTelemetryService telemetryService,
        HotkeyService hotkeyService,
        NotificationService notificationService)
    {
        _settingsService = settingsService;
        _telemetryService = telemetryService;
        _hotkeyService = hotkeyService;
        _notificationService = notificationService;

        var settings = settingsService.GetSettings();
        _currentMode = settings.PerformanceHudMode;
        _currentCorner = settings.PerformanceHudCorner;
        _telemetryService.TelemetryUpdated += OnTelemetryUpdated;
        _hotkeyService.PerformanceHudCyclePressed += OnHotkeyPressed;
    }

    public PerformanceHudMode CurrentMode => _currentMode;
    public PerformanceHudCorner CurrentCorner => _currentCorner;

    public event EventHandler<PerformanceHudMode>? ModeChanged;
    public event EventHandler<PerformanceHudCorner>? CornerChanged;

    public void Initialize()
    {
        if (_currentMode != PerformanceHudMode.Off)
            ApplyModeOnUi(_currentMode);
    }

    public void CycleMode()
    {
        var next = _currentMode switch
        {
            PerformanceHudMode.Off => PerformanceHudMode.Simple,
            PerformanceHudMode.Simple => PerformanceHudMode.Full,
            _ => PerformanceHudMode.Off
        };
        SetMode(next, notify: true);
    }

    public void SetMode(PerformanceHudMode mode, bool notify = false)
    {
        if (_currentMode == mode && (_window != null || mode == PerformanceHudMode.Off))
            return;

        _currentMode = mode;
        var settings = _settingsService.GetSettings();
        if (settings.PerformanceHudMode != mode)
        {
            settings.PerformanceHudMode = mode;
            _settingsService.SaveSettings(settings, notifyListeners: false);
        }

        ApplyModeOnUi(mode);
        ModeChanged?.Invoke(this, mode);

        if (notify)
        {
            string label = mode switch
            {
                PerformanceHudMode.Simple => "Simple (2-row)",
                PerformanceHudMode.Full => "Full (Telemetry + Graph)",
                _ => "Off"
            };
            _notificationService.Show($"Performance HUD: {label}");
        }
    }

    public void SetCorner(PerformanceHudCorner corner)
    {
        if (_currentCorner == corner) return;

        _currentCorner = corner;
        var settings = _settingsService.GetSettings();
        if (settings.PerformanceHudCorner != corner)
        {
            settings.PerformanceHudCorner = corner;
            _settingsService.SaveSettings(settings, notifyListeners: false);
        }

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _window?.SetCorner(corner);
        });
        CornerChanged?.Invoke(this, corner);
    }

    private void OnHotkeyPressed(object? sender, EventArgs e) => CycleMode();

    private void OnTelemetryUpdated(SystemTelemetrySnapshot snapshot)
    {
        _lastTelemetry = snapshot;
        if (_currentMode == PerformanceHudMode.Off) return;

        var (fps, frametimeMs) = TryReadRtssFps();
        double sampleValue = frametimeMs.HasValue && frametimeMs.Value > 0
            ? Math.Clamp(frametimeMs.Value * 2.0, 0, 100)
            : snapshot.GpuPercent > 0 ? snapshot.GpuPercent : snapshot.CpuPercent;

        _graphSamples.Add(sampleValue);
        if (_graphSamples.Count > 30)
            _graphSamples.RemoveAt(0);

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_currentMode == PerformanceHudMode.Off || _window == null) return;
            _window.UpdateMetrics(
                fps,
                frametimeMs,
                snapshot.GpuPercent,
                snapshot.GpuTempC,
                snapshot.CpuPercent,
                snapshot.CpuTempC,
                snapshot.MemoryPercent,
                _graphSamples);
        });
    }

    private void ApplyModeOnUi(PerformanceHudMode mode)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        dispatcher.BeginInvoke(() =>
        {
            if (mode == PerformanceHudMode.Off)
            {
                if (_window != null)
                {
                    _window.Hide();
                }
                return;
            }

            if (_window == null)
            {
                _window = new PerformanceHudWindow();
            }

            _window.SetCorner(_currentCorner);
            _window.SetMode(mode);
            if (!_window.IsVisible)
                _window.Show();
            _window.RefreshPositionAndTopmost();

            if (_lastTelemetry != null)
            {
                var (fps, frametimeMs) = TryReadRtssFps();
                _window.UpdateMetrics(
                    fps,
                    frametimeMs,
                    _lastTelemetry.GpuPercent,
                    _lastTelemetry.GpuTempC,
                    _lastTelemetry.CpuPercent,
                    _lastTelemetry.CpuTempC,
                    _lastTelemetry.MemoryPercent,
                    _graphSamples);
            }
        });
    }

    /// <summary>
    /// Reads live FPS / frametime from RivaTuner Statistics Server shared memory (RTSSSharedMemoryV2)
    /// when RTSS/Afterburner is running; returns null when unavailable.
    /// </summary>
    private static (double? Fps, double? FrametimeMs) TryReadRtssFps()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint signature = accessor.ReadUInt32(0);
            if (signature != 0x52545353) return (null, null); // "RTSS"

            uint version = accessor.ReadUInt32(4);
            if (version < 0x00020000) return (null, null);

            uint appEntrySize = accessor.ReadUInt32(8);
            uint appArrOffset = accessor.ReadUInt32(12);
            uint appArrSize = accessor.ReadUInt32(16);

            double bestFps = 0;
            double bestFtUs = 0;

            for (uint i = 0; i < appArrSize && i < 64; i++)
            {
                long entryOffset = appArrOffset + (i * appEntrySize);
                if (entryOffset + 280 > accessor.Capacity) break;

                uint pid = accessor.ReadUInt32(entryOffset);
                if (pid == 0) continue;

                uint statFlags = accessor.ReadUInt32(entryOffset + 264);
                uint frames = accessor.ReadUInt32(entryOffset + 272);
                uint frameTimeUs = accessor.ReadUInt32(entryOffset + 276);
                if (frames > 0 && frameTimeUs > 0 && statFlags != 0)
                {
                    double fps = 1_000_000.0 / frameTimeUs;
                    if (fps > bestFps && fps < 1000)
                    {
                        bestFps = fps;
                        bestFtUs = frameTimeUs;
                    }
                }
            }

            if (bestFps > 0)
                return (bestFps, bestFtUs / 1000.0);
        }
        catch (Exception) { /* RTSS is optional; ignore when RivaTuner is not running. */ }

        return (null, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _telemetryService.TelemetryUpdated -= OnTelemetryUpdated;
        _hotkeyService.PerformanceHudCyclePressed -= OnHotkeyPressed;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _window?.Close();
            _window = null;
        });
    }
}
