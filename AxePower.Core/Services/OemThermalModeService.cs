using System;
using System.Linq;
using System.Threading.Tasks;
using AxePower.Core.Models;
using AxePower.Core.Native;
using Microsoft.Management.Infrastructure;
using Microsoft.Win32;

namespace AxePower.Core.Services;

/// <summary>
/// Synchronizes AxePower's power modes with Windows' Power Mode overlay (all Windows 10/11
/// laptops including HP, Acer, MSI, Surface) and OEM firmware thermal modes:
/// - Lenovo LOQ / Legion (<c>LENOVO_GAMEZONE_DATA</c>: Quiet, Balance, Performance, Custom)
/// - ASUS ROG / TUF / Vivobook (<c>AsusAtkWmi_WMNB</c>: Silent, Balanced, Turbo)
/// - Dell / Alienware (<c>AWCCWmiMethodFunction</c>: Quiet, Balanced, Performance, G-Mode)
/// </summary>
public interface IOemThermalModeController
{
    Task ApplyThermalModeAsync(PowerMode mode, bool useCustomInGameMode = false);
}

public sealed class OemThermalModeService : IOemThermalModeController
{
    private const string WmiNamespace = @"root\WMI";
    private const string LenovoGameZoneQuery = "SELECT * FROM LENOVO_GAMEZONE_DATA";
    private const string AsusAtkQuery = "SELECT * FROM AsusAtkWmi_WMNB";
    private const string DellAwccQuery = "SELECT * FROM AWCCWmiMethodFunction";
    private const uint AsusThrottleThermalPolicyDeviceId = 0x00120075;

    private const string PowerSchemesSubKey = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
    private const string ActiveOverlayAcValueName = "ActiveOverlayAcPowerScheme";
    private const string ActiveOverlayDcValueName = "ActiveOverlayDcPowerScheme";

    public static readonly Guid BestPowerEfficiencyOverlay = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid BalancedOverlay = Guid.Empty;
    public static readonly Guid BestPerformanceOverlay = new("ded574b5-45a0-4f42-8737-46345c09c238");

    // LENOVO_GAMEZONE_DATA SmartFanMode values (matches Lenovo Vantage & Legion Toolkit)
    public const int LenovoQuietMode = 1;
    public const int LenovoBalanceMode = 2;
    public const int LenovoPerformanceMode = 3;
    public const int LenovoCustomMode = 255;

    // AsusAtkWmi_WMNB ThrottleThermalPolicy values
    public const int AsusBalancedMode = 0;
    public const int AsusTurboMode = 1;
    public const int AsusSilentMode = 2;

    // AWCCWmiMethodFunction Thermal_Control profile codes (arg2 = (profile << 8) | 0x01)
    public const uint DellQuietProfile = 0x96;
    public const uint DellBalancedProfile = 0x97;
    public const uint DellPerformanceProfile = 0x98;
    public const uint DellFullSpeedProfile = 0x99;
    public const uint DellGModeProfile = 0xAB;

    private readonly LogService _log;
    private readonly IOemThermalTransport _transport;
    private readonly object _lock = new();

    private bool? _lenovoSupported;
    private bool? _asusSupported;
    private bool? _dellSupported;

    public OemThermalModeService(LogService log)
        : this(log, new WindowsOemThermalTransport(log))
    {
    }

    internal OemThermalModeService(LogService log, IOemThermalTransport transport)
    {
        _log = log;
        _transport = transport;
    }

    public Task ApplyThermalModeAsync(PowerMode mode, bool useCustomInGameMode = false) => Task.Run(() =>
    {
        lock (_lock)
        {
            ApplyWindowsOverlay(mode);
            ApplyLenovoSmartFanMode(mode, useCustomInGameMode);
            ApplyAsusThermalMode(mode);
            ApplyDellThermalMode(mode, useCustomInGameMode);
        }
    });

    internal static Guid GetOverlayGuidForMode(PowerMode mode) => mode switch
    {
        PowerMode.Eco => BestPowerEfficiencyOverlay,
        PowerMode.Smart => BalancedOverlay,
        PowerMode.Beast or PowerMode.GameMode => BestPerformanceOverlay,
        _ => BalancedOverlay
    };

    internal static int GetLenovoModeForPowerMode(PowerMode mode, bool useCustomInGameMode) => mode switch
    {
        PowerMode.Eco => LenovoQuietMode,
        PowerMode.Smart => LenovoBalanceMode,
        PowerMode.Beast => LenovoPerformanceMode,
        PowerMode.GameMode => useCustomInGameMode ? LenovoCustomMode : LenovoPerformanceMode,
        _ => LenovoBalanceMode
    };

    internal static int GetAsusModeForPowerMode(PowerMode mode) => mode switch
    {
        PowerMode.Eco => AsusSilentMode,
        PowerMode.Smart => AsusBalancedMode,
        PowerMode.Beast or PowerMode.GameMode => AsusTurboMode,
        _ => AsusBalancedMode
    };

    internal static uint GetDellProfileForPowerMode(PowerMode mode, bool useCustomInGameMode) => mode switch
    {
        PowerMode.Eco => DellQuietProfile,
        PowerMode.Smart => DellBalancedProfile,
        PowerMode.Beast => DellPerformanceProfile,
        PowerMode.GameMode => useCustomInGameMode ? DellGModeProfile : DellPerformanceProfile,
        _ => DellBalancedProfile
    };

    private void ApplyWindowsOverlay(PowerMode mode)
    {
        try
        {
            var overlayGuid = GetOverlayGuidForMode(mode);
            bool apiOk = _transport.SetWindowsOverlayScheme(overlayGuid);
            bool regOk = _transport.WriteOverlayRegistry(overlayGuid);
            if (apiOk || regOk)
                _log.LogInfo($"Windows power overlay updated for {mode} ({overlayGuid}).");
        }
        catch (Exception ex)
        {
            _log.LogInfo($"Windows power overlay update skipped for {mode}: {ex.Message}");
        }
    }

    private void ApplyLenovoSmartFanMode(PowerMode mode, bool useCustomInGameMode)
    {
        try
        {
            _lenovoSupported ??= _transport.IsLenovoSmartFanSupported();
            if (_lenovoSupported != true)
                return;

            int target = GetLenovoModeForPowerMode(mode, useCustomInGameMode);
            int? current = _transport.GetLenovoSmartFanMode();
            if (current == target)
                return;

            if (!_transport.SetLenovoSmartFanMode(target))
            {
                _log.LogInfo($"Lenovo thermal mode {target} for {mode} was not accepted (e.g. Performance/Custom requires AC power or elevation).");
                return;
            }

            int? after = _transport.GetLenovoSmartFanMode();
            // Some Lenovo LOQ/Legion firmware cannot jump directly from Quiet (1) to Performance (3);
            // stepping through Balance (2) resolves the firmware transition quirk.
            if (after != target && current == LenovoQuietMode && target == LenovoPerformanceMode)
            {
                _transport.SetLenovoSmartFanMode(LenovoBalanceMode);
                _transport.SetLenovoSmartFanMode(LenovoPerformanceMode);
                after = _transport.GetLenovoSmartFanMode();
            }

            if (after == target)
                _log.LogInfo($"Lenovo thermal mode set to {DescribeLenovoMode(target)} ({target}) for {mode}.");
            else
                _log.LogWarning($"Lenovo thermal mode request {target} for {mode} read back as {after?.ToString() ?? "unknown"} (AC adapter may be required for Performance/Custom).");
        }
        catch (Exception ex)
        {
            _log.LogInfo($"Lenovo thermal mode sync skipped: {ex.Message}");
        }
    }

    private void ApplyAsusThermalMode(PowerMode mode)
    {
        try
        {
            _asusSupported ??= _transport.IsAsusThermalSupported();
            if (_asusSupported != true)
                return;

            int target = GetAsusModeForPowerMode(mode);
            if (_transport.GetAsusThermalMode() == target)
                return;

            if (_transport.SetAsusThermalMode(target))
                _log.LogInfo($"ASUS thermal mode set to {target} for {mode}.");
            else
                _log.LogWarning($"ASUS thermal mode request {target} for {mode} did not succeed.");
        }
        catch (Exception ex)
        {
            _log.LogInfo($"ASUS thermal mode sync skipped: {ex.Message}");
        }
    }

    private void ApplyDellThermalMode(PowerMode mode, bool useCustomInGameMode)
    {
        try
        {
            _dellSupported ??= _transport.IsDellThermalSupported();
            if (_dellSupported != true)
                return;

            uint profile = GetDellProfileForPowerMode(mode, useCustomInGameMode);
            bool ok = _transport.SetDellThermalProfile(profile);

            // Some Dell/Alienware models use 0x99 (Full Speed) instead of 0x98 for Performance.
            if (!ok && profile == DellPerformanceProfile)
                ok = _transport.SetDellThermalProfile(DellFullSpeedProfile);

            if (ok)
                _log.LogInfo($"Dell/Alienware thermal profile 0x{profile:X2} applied for {mode}.");
            else
                _log.LogWarning($"Dell/Alienware thermal profile 0x{profile:X2} for {mode} did not succeed.");
        }
        catch (Exception ex)
        {
            _log.LogInfo($"Dell/Alienware thermal mode sync skipped: {ex.Message}");
        }
    }

    private static string DescribeLenovoMode(int mode) => mode switch
    {
        LenovoQuietMode => "Quiet",
        LenovoBalanceMode => "Balance",
        LenovoPerformanceMode => "Performance",
        LenovoCustomMode => "Custom",
        _ => mode.ToString()
    };

    internal interface IOemThermalTransport
    {
        bool SetWindowsOverlayScheme(Guid overlayGuid);
        bool WriteOverlayRegistry(Guid overlayGuid);
        bool IsLenovoSmartFanSupported();
        int? GetLenovoSmartFanMode();
        bool SetLenovoSmartFanMode(int mode);
        bool IsAsusThermalSupported();
        int? GetAsusThermalMode();
        bool SetAsusThermalMode(int mode);
        bool IsDellThermalSupported();
        bool SetDellThermalProfile(uint profileCode);
    }

    private sealed class WindowsOemThermalTransport : IOemThermalTransport
    {
        private readonly LogService _log;

        public WindowsOemThermalTransport(LogService log)
        {
            _log = log;
        }

        public bool SetWindowsOverlayScheme(Guid overlayGuid) =>
            PowerInterop.SetActiveOverlayScheme(overlayGuid);

        public bool WriteOverlayRegistry(Guid overlayGuid)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(PowerSchemesSubKey, writable: true);
                if (key == null) return false;
                string value = overlayGuid.ToString("D");
                key.SetValue(ActiveOverlayAcValueName, value, RegistryValueKind.String);
                key.SetValue(ActiveOverlayDcValueName, value, RegistryValueKind.String);
                return true;
            }
            catch (Exception ex)
            {
                // HKLM write requires elevation; PowerSetActiveOverlayScheme handles non-elevated sessions.
                _log.LogInfo($"Overlay registry update skipped: {ex.Message}");
                return false;
            }
        }

        public bool IsLenovoSmartFanSupported() =>
            InvokeLenovoGameZone("IsSupportSmartFan") is > 0;

        public int? GetLenovoSmartFanMode() =>
            InvokeLenovoGameZone("GetSmartFanMode");

        public bool SetLenovoSmartFanMode(int mode) =>
            InvokeLenovoGameZone("SetSmartFanMode", mode) != null;

        public bool IsAsusThermalSupported() =>
            QueryAsusThermalStatus() is uint status && ((status & 0x10000) != 0 || status > 0);

        public int? GetAsusThermalMode() =>
            QueryAsusThermalStatus() is uint status ? (int)(status & 0xFF) : null;

        public bool SetAsusThermalMode(int mode)
        {
            try
            {
                using var session = CimSession.Create(null);
                using var instance = session.QueryInstances(WmiNamespace, "WQL", AsusAtkQuery).FirstOrDefault();
                if (instance == null) return false;

                using var parameters = new CimMethodParametersCollection();
                parameters.Add(CimMethodParameter.Create("Device_ID", AsusThrottleThermalPolicyDeviceId, CimType.UInt32, CimFlags.In));
                parameters.Add(CimMethodParameter.Create("Control_status", (uint)mode, CimType.UInt32, CimFlags.In));
                using var result = session.InvokeMethod(WmiNamespace, instance, "DEVS", parameters);
                var res = result.OutParameters["result"]?.Value;
                return res == null || Convert.ToUInt32(res) != 0;
            }
            catch (Exception ex)
            {
                // ASUS WMI class or method is absent on non-ASUS laptops or when not elevated.
                _log.LogInfo($"ASUS thermal DEVS skipped: {ex.Message}");
                return false;
            }
        }

        public bool IsDellThermalSupported()
        {
            try
            {
                using var session = CimSession.Create(null);
                using var instance = session.QueryInstances(WmiNamespace, "WQL", DellAwccQuery).FirstOrDefault();
                return instance != null;
            }
            catch (Exception ex)
            {
                // Dell AWCC WMI class is absent on non-Dell laptops or when not elevated.
                _log.LogInfo($"Dell AWCC probe skipped: {ex.Message}");
                return false;
            }
        }

        public bool SetDellThermalProfile(uint profileCode)
        {
            try
            {
                using var session = CimSession.Create(null);
                using var instance = session.QueryInstances(WmiNamespace, "WQL", DellAwccQuery).FirstOrDefault();
                if (instance == null) return false;

                uint arg2 = (profileCode << 8) | 0x01;
                using var parameters = new CimMethodParametersCollection();
                parameters.Add(CimMethodParameter.Create("arg2", arg2, CimType.UInt32, CimFlags.In));
                using var result = session.InvokeMethod(WmiNamespace, instance, "Thermal_Control", parameters);
                var argr = result.OutParameters["argr"]?.Value;
                return argr == null || Convert.ToUInt32(argr) == 0;
            }
            catch (Exception ex)
            {
                // Dell AWCC WMI call fails if unsupported by BIOS or when not elevated.
                _log.LogInfo($"Dell AWCC Thermal_Control skipped: {ex.Message}");
                return false;
            }
        }

        private uint? QueryAsusThermalStatus()
        {
            try
            {
                using var session = CimSession.Create(null);
                using var instance = session.QueryInstances(WmiNamespace, "WQL", AsusAtkQuery).FirstOrDefault();
                if (instance == null) return null;

                using var parameters = new CimMethodParametersCollection();
                parameters.Add(CimMethodParameter.Create("Device_ID", AsusThrottleThermalPolicyDeviceId, CimType.UInt32, CimFlags.In));
                using var result = session.InvokeMethod(WmiNamespace, instance, "DSTS", parameters);
                var status = result.OutParameters["device_status"]?.Value;
                return status == null ? null : Convert.ToUInt32(status);
            }
            catch (Exception ex)
            {
                // ASUS WMI class is absent on non-ASUS laptops or when not elevated.
                _log.LogInfo($"ASUS thermal DSTS skipped: {ex.Message}");
                return null;
            }
        }

        private int? InvokeLenovoGameZone(string method, int? data = null)
        {
            try
            {
                using var session = CimSession.Create(null);
                using var instance = session.QueryInstances(WmiNamespace, "WQL", LenovoGameZoneQuery).FirstOrDefault();
                if (instance == null) return null;

                using var parameters = new CimMethodParametersCollection();
                if (data != null)
                    parameters.Add(CimMethodParameter.Create("Data", (uint)data.Value, CimType.UInt32, CimFlags.In));

                using var result = session.InvokeMethod(WmiNamespace, instance, method, parameters);
                if (result.OutParameters["ReturnValue"]?.Value is bool ok && !ok) return null;

                var value = result.OutParameters["Data"]?.Value;
                return value == null ? 0 : Convert.ToInt32(value);
            }
            catch (Exception ex)
            {
                // Lenovo GameZone WMI is absent on non-Lenovo laptops or requires elevation.
                _log.LogInfo($"Lenovo GameZone {method} skipped: {ex.Message}");
                return null;
            }
        }
    }
}
