using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AxePower.Core.Models;
using AxePower.Core.Services;

namespace AxePower.Tests;

public class OemThermalModeServiceTests : IDisposable
{
    private readonly string _settingsDirectory = Path.Combine(Path.GetTempPath(), $"axepower_oem_{Guid.NewGuid():N}");
    private readonly LogService _log = new();

    public void Dispose()
    {
        try { if (Directory.Exists(_settingsDirectory)) Directory.Delete(_settingsDirectory, true); } catch { }
    }

    [Theory]
    [InlineData(PowerMode.Eco, false, OemThermalModeService.LenovoQuietMode)]
    [InlineData(PowerMode.Smart, false, OemThermalModeService.LenovoBalanceMode)]
    [InlineData(PowerMode.Beast, false, OemThermalModeService.LenovoPerformanceMode)]
    [InlineData(PowerMode.GameMode, false, OemThermalModeService.LenovoPerformanceMode)]
    [InlineData(PowerMode.GameMode, true, OemThermalModeService.LenovoCustomMode)]
    public async Task ApplyThermalMode_Lenovo_MapsExpectedSmartFanMode(PowerMode mode, bool useCustomInGameMode, int expectedLenovoMode)
    {
        var transport = new FakeOemThermalTransport { LenovoSupported = true, CurrentLenovoMode = 0 };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(mode, useCustomInGameMode);

        Assert.Equal(expectedLenovoMode, transport.CurrentLenovoMode);
        Assert.Equal(OemThermalModeService.GetOverlayGuidForMode(mode), transport.LastOverlayGuid);
    }

    [Fact]
    public async Task ApplyThermalMode_Lenovo_StepsThroughBalanceWhenDirectQuietToPerformanceFails()
    {
        var transport = new FakeOemThermalTransport
        {
            LenovoSupported = true,
            CurrentLenovoMode = OemThermalModeService.LenovoQuietMode,
            BlockDirectQuietToPerformance = true
        };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(PowerMode.Beast);

        Assert.Equal(
            new[]
            {
                OemThermalModeService.LenovoPerformanceMode,
                OemThermalModeService.LenovoBalanceMode,
                OemThermalModeService.LenovoPerformanceMode
            },
            transport.LenovoWrites);
        Assert.Equal(OemThermalModeService.LenovoPerformanceMode, transport.CurrentLenovoMode);
    }

    [Theory]
    [InlineData(PowerMode.Eco, OemThermalModeService.AsusSilentMode)]
    [InlineData(PowerMode.Smart, OemThermalModeService.AsusBalancedMode)]
    [InlineData(PowerMode.Beast, OemThermalModeService.AsusTurboMode)]
    [InlineData(PowerMode.GameMode, OemThermalModeService.AsusTurboMode)]
    public async Task ApplyThermalMode_Asus_MapsExpectedThermalPolicy(PowerMode mode, int expectedAsusMode)
    {
        var transport = new FakeOemThermalTransport { AsusSupported = true, CurrentAsusMode = -1 };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(mode);

        Assert.Equal(expectedAsusMode, transport.LastAsusMode);
        Assert.Equal(OemThermalModeService.GetOverlayGuidForMode(mode), transport.LastOverlayGuid);
    }

    [Fact]
    public async Task ApplyThermalMode_Asus_SkipsWriteWhenAlreadyAtTargetMode()
    {
        var transport = new FakeOemThermalTransport
        {
            AsusSupported = true,
            CurrentAsusMode = OemThermalModeService.AsusBalancedMode
        };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(PowerMode.Smart);

        Assert.Null(transport.LastAsusMode);
    }

    [Theory]
    [InlineData(PowerMode.Eco, false, OemThermalModeService.DellQuietProfile)]
    [InlineData(PowerMode.Smart, false, OemThermalModeService.DellBalancedProfile)]
    [InlineData(PowerMode.Beast, false, OemThermalModeService.DellPerformanceProfile)]
    [InlineData(PowerMode.GameMode, false, OemThermalModeService.DellPerformanceProfile)]
    [InlineData(PowerMode.GameMode, true, OemThermalModeService.DellGModeProfile)]
    public async Task ApplyThermalMode_Dell_MapsExpectedAwccProfile(PowerMode mode, bool useCustomInGameMode, uint expectedProfile)
    {
        var transport = new FakeOemThermalTransport { DellSupported = true };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(mode, useCustomInGameMode);

        Assert.Equal(new[] { expectedProfile }, transport.DellWrites);
        Assert.Equal(OemThermalModeService.GetOverlayGuidForMode(mode), transport.LastOverlayGuid);
    }

    [Fact]
    public async Task ApplyThermalMode_Dell_FallsBackToFullSpeedWhenPerformanceProfileRejected()
    {
        var transport = new FakeOemThermalTransport
        {
            DellSupported = true,
            RejectDellPerformanceProfile = true
        };
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(PowerMode.Beast);

        Assert.Equal(
            new[] { OemThermalModeService.DellPerformanceProfile, OemThermalModeService.DellFullSpeedProfile },
            transport.DellWrites);
    }

    [Fact]
    public async Task ApplyThermalMode_UnsupportedOem_StillUpdatesWindowsOverlay()
    {
        var transport = new FakeOemThermalTransport();
        var service = new OemThermalModeService(_log, transport);

        await service.ApplyThermalModeAsync(PowerMode.Eco);

        Assert.Equal(OemThermalModeService.BestPowerEfficiencyOverlay, transport.LastOverlayGuid);
        Assert.Empty(transport.LenovoWrites);
        Assert.Null(transport.LastAsusMode);
        Assert.Empty(transport.DellWrites);
    }

    [Fact]
    public async Task PowerPlanService_ApplyMode_ForwardsCustomGameModeSettingToThermalController()
    {
        var settings = new SettingsService(_log, _settingsDirectory);
        var current = settings.GetSettings();
        current.GameModeUseCustomThermalMode = true;
        settings.SaveSettings(current);

        var controller = new RecordingThermalModeController();
        var planService = new PowerPlanService(_log, new FakeRefreshRate(), settings, new FakePowerSchemes(), () => false, controller);

        Assert.True(await planService.ApplyModeAsync(PowerMode.GameMode));
        Assert.Single(controller.Calls);
        Assert.Equal((PowerMode.GameMode, true), controller.Calls[0]);
    }

    [Fact]
    public async Task PowerPlanService_ApplyMode_SucceedsEvenIfThermalControllerThrows()
    {
        var settings = new SettingsService(_log, _settingsDirectory);
        var controller = new ThrowingThermalModeController();
        var planService = new PowerPlanService(_log, new FakeRefreshRate(), settings, new FakePowerSchemes(), () => false, controller);

        Assert.True(await planService.ApplyModeAsync(PowerMode.Smart));
    }

    private sealed class RecordingThermalModeController : IOemThermalModeController
    {
        public List<(PowerMode Mode, bool UseCustom)> Calls { get; } = new();

        public Task ApplyThermalModeAsync(PowerMode mode, bool useCustomInGameMode = false)
        {
            Calls.Add((mode, useCustomInGameMode));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingThermalModeController : IOemThermalModeController
    {
        public Task ApplyThermalModeAsync(PowerMode mode, bool useCustomInGameMode = false) =>
            Task.FromException(new InvalidOperationException("WMI unavailable"));
    }

    private sealed class FakeOemThermalTransport : OemThermalModeService.IOemThermalTransport
    {
        public Guid? LastOverlayGuid { get; private set; }
        public bool LenovoSupported { get; set; }
        public int? CurrentLenovoMode { get; set; }
        public bool BlockDirectQuietToPerformance { get; set; }
        public List<int> LenovoWrites { get; } = new();

        public bool AsusSupported { get; set; }
        public int? CurrentAsusMode { get; set; }
        public int? LastAsusMode { get; private set; }

        public bool DellSupported { get; set; }
        public bool RejectDellPerformanceProfile { get; set; }
        public List<uint> DellWrites { get; } = new();

        public bool SetWindowsOverlayScheme(Guid overlayGuid)
        {
            LastOverlayGuid = overlayGuid;
            return true;
        }

        public bool WriteOverlayRegistry(Guid overlayGuid) => true;

        public bool IsLenovoSmartFanSupported() => LenovoSupported;

        public int? GetLenovoSmartFanMode() => CurrentLenovoMode;

        public bool SetLenovoSmartFanMode(int mode)
        {
            LenovoWrites.Add(mode);
            if (BlockDirectQuietToPerformance
                && CurrentLenovoMode == OemThermalModeService.LenovoQuietMode
                && mode == OemThermalModeService.LenovoPerformanceMode)
            {
                return true;
            }

            CurrentLenovoMode = mode;
            return true;
        }

        public bool IsAsusThermalSupported() => AsusSupported;

        public int? GetAsusThermalMode() => CurrentAsusMode;

        public bool SetAsusThermalMode(int mode)
        {
            LastAsusMode = mode;
            CurrentAsusMode = mode;
            return true;
        }

        public bool IsDellThermalSupported() => DellSupported;

        public bool SetDellThermalProfile(uint profileCode)
        {
            DellWrites.Add(profileCode);
            if (RejectDellPerformanceProfile && profileCode == OemThermalModeService.DellPerformanceProfile)
                return false;

            return true;
        }
    }
}
