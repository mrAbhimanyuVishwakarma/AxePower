using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using AxePower.Core.Services;
using AxePower.App.ViewModels;
using AxePower.App.Views;
using AxePower.Tests.Shell;

namespace AxePower.Tests;

public class ControllerNavigationTests : IAsyncLifetime
{
    private readonly LogService _logService;
    private readonly ControllerNavigationService _controllerService;
    private readonly PowerPlanService _powerPlanService;
    private readonly BatteryService _batteryService;
    private readonly NotificationService _notificationService;
    private readonly SettingsService _settingsService;
    private readonly AppKillerService _appKillerService;

    public ControllerNavigationTests()
    {
        _logService = new LogService();
        _controllerService = new ControllerNavigationService(_logService);
        _settingsService = new SettingsService(_logService, Path.Combine(Path.GetTempPath(), $"axepower_tests_{Guid.NewGuid():N}"));
        _powerPlanService = TestPowerPlan.Create(_logService, _settingsService);
        _batteryService = new BatteryService(_logService);
        _notificationService = new NotificationService();
        _appKillerService = new AppKillerService();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _controllerService.StopAsync();

    [Fact]
    public void ControllerNavigationService_IsRunning_InitialStateIsFalse()
    {
        bool isRunning = _controllerService.IsRunning();
        Assert.False(isRunning);
    }

    [Fact]
    public async Task ControllerNavigationService_StartAndStop_LifecycleWorksSmoothly()
    {
        // Start engine
        var startResult = await _controllerService.StartAsync();
        Assert.Equal(ControllerNavigationState.Running, startResult);
        Assert.True(_controllerService.IsRunning());

        // Stop engine
        var stopResult = await _controllerService.StopAsync();
        Assert.Equal(ControllerNavigationState.Stopped, stopResult);
        Assert.False(_controllerService.IsRunning());
    }

    [Fact]
    public async Task ControllerNavigationService_ToggleAsync_TransitionsBetweenStates()
    {
        // Initial state is stopped
        Assert.False(_controllerService.IsRunning());

        // Toggle 1: Start
        var state1 = await _controllerService.ToggleAsync();
        Assert.Equal(ControllerNavigationState.Running, state1);
        Assert.True(_controllerService.IsRunning());

        // Toggle 2: Stop
        var state2 = await _controllerService.ToggleAsync();
        Assert.Equal(ControllerNavigationState.Stopped, state2);
        Assert.False(_controllerService.IsRunning());
    }

    [Fact]
    public async Task DashboardViewModel_ToggleControllerNavigationCommand_ExecutesSuccessfully()
    {
        var vm = new DashboardViewModel(
            _powerPlanService,
            _batteryService,
            _notificationService,
            _settingsService,
            _appKillerService,
            _controllerService);

        Assert.False(vm.IsControllerBusy);
        Assert.False(vm.IsControllerNavigationEnabled);

        // Execute toggle command
        await vm.ToggleControllerNavigationAsync();
        Assert.True(vm.IsControllerNavigationEnabled);

        // Execute toggle command again to stop
        await vm.ToggleControllerNavigationAsync();
        Assert.False(vm.IsControllerNavigationEnabled);
    }

    [Fact]
    public void TryParseSonyHidReport_DualSenseUsb_ParsesSticksTriggersAndButtons()
    {
        byte[] usbReport = new byte[64];
        usbReport[0] = 0x01;
        usbReport[1] = 255;  // LX -> +32767 (Right)
        usbReport[2] = 0;    // LY -> +32767 (Up, inverted)
        usbReport[3] = 128;  // RX -> 0
        usbReport[4] = 255;  // RY -> -32768 (Down, inverted)
        usbReport[5] = 200;  // L2 analog
        usbReport[6] = 120;  // R2 analog
        usbReport[8] = 0x20 | 0x02; // Cross (A) + D-Pad Right (2)
        usbReport[9] = 0x10 | 0x20 | 0x01; // Create (Back) + Options (Start) + L1

        bool ok = ControllerNavigationService.TryParseSonyHidReport(
            usbReport,
            ControllerNavigationService.PID_DUALSENSE,
            isBluetooth: false,
            out var state);

        Assert.True(ok);
        Assert.Equal(32767, state.Gamepad.sThumbLX);
        Assert.Equal(32767, state.Gamepad.sThumbLY);
        Assert.Equal(0, state.Gamepad.sThumbRX);
        Assert.Equal(-32768, state.Gamepad.sThumbRY);
        Assert.Equal(200, state.Gamepad.bLeftTrigger);
        Assert.Equal(120, state.Gamepad.bRightTrigger);

        ushort expectedButtons =
            ControllerNavigationService.XINPUT_GAMEPAD_A |
            ControllerNavigationService.XINPUT_GAMEPAD_DPAD_RIGHT |
            ControllerNavigationService.XINPUT_GAMEPAD_BACK |
            ControllerNavigationService.XINPUT_GAMEPAD_START |
            ControllerNavigationService.XINPUT_GAMEPAD_LEFT_SHOULDER;
        Assert.Equal(expectedButtons, state.Gamepad.wButtons);
    }

    [Fact]
    public void TryParseSonyHidReport_DualSenseBluetoothExtended_ParsesOffsetsCorrectly()
    {
        byte[] btReport = new byte[78];
        btReport[0] = 0x31;
        btReport[1] = 0x02; // BT sequence/tag header
        btReport[2] = 0;    // LX -> -32768 (Left)
        btReport[3] = 128;  // LY -> 0
        btReport[4] = 128;  // RX -> 0
        btReport[5] = 0;    // RY -> +32767 (Up)
        btReport[6] = 90;   // L2
        btReport[7] = 240;  // R2
        btReport[9] = 0x10 | 0x08; // Square (X) + D-Pad Neutral (8)
        btReport[10] = 0x02 | 0x80; // R1 + R3

        bool ok = ControllerNavigationService.TryParseSonyHidReport(
            btReport,
            ControllerNavigationService.PID_DUALSENSE_EDGE,
            isBluetooth: true,
            out var state);

        Assert.True(ok);
        Assert.Equal(-32768, state.Gamepad.sThumbLX);
        Assert.Equal(0, state.Gamepad.sThumbLY);
        Assert.Equal(32767, state.Gamepad.sThumbRY);
        Assert.Equal(90, state.Gamepad.bLeftTrigger);
        Assert.Equal(240, state.Gamepad.bRightTrigger);

        ushort expectedButtons =
            ControllerNavigationService.XINPUT_GAMEPAD_X |
            ControllerNavigationService.XINPUT_GAMEPAD_RIGHT_SHOULDER |
            ControllerNavigationService.XINPUT_GAMEPAD_RIGHT_THUMB;
        Assert.Equal(expectedButtons, state.Gamepad.wButtons);
    }

    [Fact]
    public void TryParseSonyHidReport_DualSenseBluetoothSimplePaddedTo78_DoesNotCollideWithUsbLayout()
    {
        // Over Bluetooth on Windows before Feature 0x05 negotiation, DualSense sends Report 0x01
        // zero-padded to caps.InputReportByteLength (78 bytes) using the simple DS4-like offsets.
        byte[] btSimple = new byte[78];
        btSimple[0] = 0x01;
        btSimple[1] = 128;  // LX
        btSimple[2] = 128;  // LY
        btSimple[3] = 128;  // RX
        btSimple[4] = 128;  // RY
        btSimple[5] = 0x40 | 0x00; // Circle (B) + D-Pad Up (0)
        btSimple[6] = 0x40;        // L3
        btSimple[8] = 155;         // L2 analog (simple layout puts buttons at [5..7], triggers at [8..9])
        btSimple[9] = 210;         // R2 analog

        bool ok = ControllerNavigationService.TryParseSonyHidReport(
            btSimple,
            ControllerNavigationService.PID_DUALSENSE,
            isBluetooth: true,
            out var state);

        Assert.True(ok);
        Assert.Equal(155, state.Gamepad.bLeftTrigger);
        Assert.Equal(210, state.Gamepad.bRightTrigger);
        Assert.Equal(
            ControllerNavigationService.XINPUT_GAMEPAD_B |
            ControllerNavigationService.XINPUT_GAMEPAD_DPAD_UP |
            ControllerNavigationService.XINPUT_GAMEPAD_LEFT_THUMB,
            state.Gamepad.wButtons);
    }

    [Theory]
    [InlineData(0x05C4, false)]
    [InlineData(0x09CC, true)]
    public void TryParseSonyHidReport_DualShock4UsbAndBluetooth_ParsesCorrectly(ushort pid, bool bluetoothExtended)
    {
        byte[] report = bluetoothExtended ? new byte[78] : new byte[64];
        int offset = bluetoothExtended ? 2 : 0;
        report[0] = bluetoothExtended ? (byte)0x11 : (byte)0x01;
        report[1 + offset] = 255;  // LX
        report[2 + offset] = 128;  // LY
        report[3 + offset] = 128;  // RX
        report[4 + offset] = 128;  // RY
        report[5 + offset] = 0x80 | 0x04; // Triangle (Y) + D-Pad Down (4)
        report[6 + offset] = 0x10;        // Share (Back)
        report[8 + offset] = 75;          // L2
        report[9 + offset] = 180;         // R2

        bool ok = ControllerNavigationService.TryParseSonyHidReport(
            report,
            pid,
            isBluetooth: bluetoothExtended,
            out var state);

        Assert.True(ok);
        Assert.Equal(32767, state.Gamepad.sThumbLX);
        Assert.Equal(75, state.Gamepad.bLeftTrigger);
        Assert.Equal(180, state.Gamepad.bRightTrigger);
        Assert.Equal(
            ControllerNavigationService.XINPUT_GAMEPAD_Y |
            ControllerNavigationService.XINPUT_GAMEPAD_DPAD_DOWN |
            ControllerNavigationService.XINPUT_GAMEPAD_BACK,
            state.Gamepad.wButtons);
    }

    [Fact]
    public void GetDeltaAndScrollRate_HandleMinShortAndStaySmooth()
    {
        Assert.Equal(0.0f, ControllerNavigationService.GetDelta(0, ControllerNavigationService.SPEED_MED));
        Assert.Equal(0.0f, ControllerNavigationService.GetDelta(ControllerNavigationService.DEAD_ZONE, ControllerNavigationService.SPEED_MED));

        // short.MinValue (-32768) previously threw OverflowException inside Math.Abs(short)
        float minDelta = ControllerNavigationService.GetDelta(short.MinValue, ControllerNavigationService.SPEED_MED);
        Assert.Equal(-ControllerNavigationService.SPEED_MED, minDelta, precision: 3);

        float maxDelta = ControllerNavigationService.GetDelta(short.MaxValue, ControllerNavigationService.SPEED_HIGH);
        Assert.InRange(maxDelta, 15.9f, 16.1f);

        Assert.Equal(0.0f, ControllerNavigationService.GetScrollRate(ControllerNavigationService.SCROLL_DEAD_ZONE));
        Assert.True(ControllerNavigationService.GetScrollRate(short.MinValue) < 0);
        Assert.True(ControllerNavigationService.GetScrollRate(short.MaxValue) > 0);
    }

    [Fact]
    public void ShouldTogglePauseCombo_TriggersOnlyOnRisingEdgeOfBackPlusStart()
    {
        bool wasDown = false;
        Assert.False(ControllerNavigationService.ShouldTogglePauseCombo(ControllerNavigationService.XINPUT_GAMEPAD_BACK, ref wasDown));
        Assert.False(ControllerNavigationService.ShouldTogglePauseCombo(ControllerNavigationService.XINPUT_GAMEPAD_START, ref wasDown));

        ushort combo = ControllerNavigationService.XINPUT_GAMEPAD_BACK | ControllerNavigationService.XINPUT_GAMEPAD_START;
        Assert.True(ControllerNavigationService.ShouldTogglePauseCombo(combo, ref wasDown));
        Assert.False(ControllerNavigationService.ShouldTogglePauseCombo(combo, ref wasDown));

        Assert.False(ControllerNavigationService.ShouldTogglePauseCombo(ControllerNavigationService.XINPUT_GAMEPAD_BACK, ref wasDown));
        Assert.True(ControllerNavigationService.ShouldTogglePauseCombo(combo, ref wasDown));
    }

    [Fact]
    public void DualSenseService_BuildUsbReport_WritesExactOffsetsAndTriggerEffects()
    {
        byte[] usb = DualSenseService.BuildUsbReport(
            DualSenseTriggerProfile.Rigid,
            DualSenseTriggerProfile.WeaponClick,
            leftRumble: 90,
            rightRumble: 130,
            lightbar: (10, 20, 30),
            reportLength: 64);

        Assert.Equal(64, usb.Length);
        Assert.Equal(0x02, usb[0]);
        Assert.Equal(0x0F, usb[1]); // valid_flag0
        Assert.Equal(0x04, usb[2]); // valid_flag1 (lightbar enabled)
        Assert.Equal(130, usb[3]);  // motor_right
        Assert.Equal(90, usb[4]);   // motor_left

        // R2 trigger effect at common + 10 -> usb[11]
        Assert.Equal(0x02, usb[11]);
        Assert.Equal(0x28, usb[12]);
        Assert.Equal(0x60, usb[13]);
        Assert.Equal(0xE0, usb[14]);

        // L2 trigger effect at common + 21 -> usb[22]
        Assert.Equal(0x01, usb[22]);
        Assert.Equal(0x00, usb[23]);
        Assert.Equal(0xFF, usb[24]);

        // Lightbar RGB at common + 44..46 -> usb[45..47]
        Assert.Equal(10, usb[45]);
        Assert.Equal(20, usb[46]);
        Assert.Equal(30, usb[47]);
    }

    [Fact]
    public void DualSenseService_BuildBluetoothReport_IncludesTag0x10AndCommonAtOffset3()
    {
        byte[] bt = DualSenseService.BuildBluetoothReport(
            DualSenseTriggerProfile.SoftResistance,
            DualSenseTriggerProfile.BowTension,
            leftRumble: 75,
            rightRumble: 110,
            lightbar: (0, 229, 160),
            sequence: 5);

        Assert.Equal(78, bt.Length);
        Assert.Equal(0x31, bt[0]); // BT output report ID
        Assert.Equal(0x50, bt[1]); // seq_tag: seq 5 in upper nibble
        Assert.Equal(0x10, bt[2]); // DS_OUTPUT_TAG
        Assert.Equal(0x0F, bt[3]); // valid_flag0 at offset 3
        Assert.Equal(0x04, bt[4]); // valid_flag1 at offset 3 + 1
        Assert.Equal(110, bt[5]);  // motor_right at offset 3 + 2
        Assert.Equal(75, bt[6]);   // motor_left at offset 3 + 3

        // R2 trigger (BowTension) at offset 3 + 10 = 13
        Assert.Equal(0x22, bt[13]);
        // L2 trigger (SoftResistance) at offset 3 + 21 = 24
        Assert.Equal(0x01, bt[24]);
        Assert.Equal(0x20, bt[25]);
        Assert.Equal(0x70, bt[26]);

        // Lightbar RGB at offset 3 + 44..46 = 47..49
        Assert.Equal(0, bt[47]);
        Assert.Equal(229, bt[48]);
        Assert.Equal(160, bt[49]);

        // CRC-32 populated in trailing 4 bytes
        Assert.True((bt[74] | bt[75] | bt[76] | bt[77]) != 0);
    }
}

[Collection(WpfCollection.Name)]
public class GameModeGopherUiTests
{
    private readonly WpfApplicationFixture _wpf;

    public GameModeGopherUiTests(WpfApplicationFixture wpf) => _wpf = wpf;

    [Fact]
    public Task GameModeView_GopherCheckBox_TwoWayTogglesServiceAndSyncsDashboardWithoutBindingErrors() => _wpf.RunAsync(async () =>
    {
        ShellTestHost.UseAppResources();
        string settingsDir = TestServiceContainer.NewSettingsDirectory();
        var provider = TestServiceContainer.Create(settingsDir).BuildServiceProvider();
        var controller = provider.GetRequiredService<ControllerNavigationService>();
        var gameModeVm = provider.GetRequiredService<GameModeViewModel>();
        var dashboardVm = provider.GetRequiredService<DashboardViewModel>();

        var view = new GameModeView { DataContext = gameModeVm };
        var host = new Window
        {
            Content = view,
            Width = 1200,
            Height = 820,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowInTaskbar = false,
            ShowActivated = false
        };

        try
        {
            using var errors = new ShellTestHost.BindingErrors();
            host.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            view.UpdateLayout();

            var gopherToggle = ShellTestHost.Descendants(view)
                .OfType<CheckBox>()
                .FirstOrDefault(cb => string.Equals(AutomationProperties.GetName(cb), "Gopher Controller", StringComparison.Ordinal));
            Assert.NotNull(gopherToggle);
            Assert.False(gopherToggle!.IsChecked == true);

            // Simulate user clicking the TwoWay CheckBox ON
            gopherToggle.IsChecked = true;
            await Task.Delay(60);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Assert.True(controller.IsRunning());
            Assert.True(gameModeVm.IsControllerNavigationEnabled);
            Assert.True(dashboardVm.IsControllerNavigationEnabled);
            Assert.True(gopherToggle.IsChecked == true);

            // Simulate stopping via DashboardViewModel -> GameMode CheckBox updates automatically
            await dashboardVm.ToggleControllerNavigationAsync();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Assert.False(controller.IsRunning());
            Assert.False(dashboardVm.IsControllerNavigationEnabled);
            Assert.False(gameModeVm.IsControllerNavigationEnabled);
            Assert.False(gopherToggle.IsChecked == true);

            // DualSense card stays collapsed unless a PS5 DualSense controller is connected
            var dualSenseCard = view.FindName("DualSenseSectionCard") as Border;
            Assert.NotNull(dualSenseCard);
            gameModeVm.IsDualSenseConnected = false;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(Visibility.Collapsed, dualSenseCard!.Visibility);

            gameModeVm.IsDualSenseConnected = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(Visibility.Visible, dualSenseCard.Visibility);

            Assert.Empty(errors.Errors);
        }
        finally
        {
            await controller.StopAsync();
            host.Close();
            provider.GetService<SystemTelemetryService>()?.Dispose();
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
    });
}
