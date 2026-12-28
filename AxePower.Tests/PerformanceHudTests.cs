using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using AxePower.App.Services;
using AxePower.App.ViewModels;
using AxePower.App.Views;
using AxePower.App.Views.Overlays;
using AxePower.Core.Models;
using AxePower.Core.Services;
using AxePower.Tests.Shell;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AxePower.Tests;

public class PerformanceHudPositionTests
{
    public static TheoryData<string, Rect, PerformanceHudCorner, double, double, double, double> WorkAreaCases()
    {
        var data = new TheoryData<string, Rect, PerformanceHudCorner, double, double, double, double>();
        // Top taskbar (48 DIPs): WorkArea starts at Top = 48
        var topBar = new Rect(0, 48, 1920, 1032);
        data.Add("TopTaskbar-TopLeft", topBar, PerformanceHudCorner.TopLeft, 240, 140, 16, 64);
        data.Add("TopTaskbar-TopRight", topBar, PerformanceHudCorner.TopRight, 240, 140, 1664, 64);
        data.Add("TopTaskbar-BottomLeft", topBar, PerformanceHudCorner.BottomLeft, 240, 140, 16, 924);
        data.Add("TopTaskbar-BottomRight", topBar, PerformanceHudCorner.BottomRight, 240, 140, 1664, 924);

        // Bottom taskbar (48 DIPs): WorkArea ends at Bottom = 1032
        var bottomBar = new Rect(0, 0, 1920, 1032);
        data.Add("BottomTaskbar-BottomLeft", bottomBar, PerformanceHudCorner.BottomLeft, 240, 140, 16, 876);
        data.Add("BottomTaskbar-BottomRight", bottomBar, PerformanceHudCorner.BottomRight, 240, 140, 1664, 876);

        // Left taskbar (72 DIPs): WorkArea starts at Left = 72
        var leftBar = new Rect(72, 0, 1848, 1080);
        data.Add("LeftTaskbar-TopLeft", leftBar, PerformanceHudCorner.TopLeft, 240, 140, 88, 16);
        data.Add("LeftTaskbar-BottomLeft", leftBar, PerformanceHudCorner.BottomLeft, 240, 140, 88, 924);

        // Right taskbar (72 DIPs): WorkArea ends at Right = 1848
        var rightBar = new Rect(0, 0, 1848, 1080);
        data.Add("RightTaskbar-TopRight", rightBar, PerformanceHudCorner.TopRight, 240, 140, 1592, 16);
        data.Add("RightTaskbar-BottomRight", rightBar, PerformanceHudCorner.BottomRight, 240, 140, 1592, 924);

        return data;
    }

    [Theory]
    [MemberData(nameof(WorkAreaCases))]
    public void ComputeCornerPosition_StaysStrictlyInsideWorkAreaAndClearOfTaskbar(
        string _,
        Rect workArea,
        PerformanceHudCorner corner,
        double width,
        double height,
        double expectedLeft,
        double expectedTop)
    {
        var (left, top) = PerformanceHudWindow.ComputeCornerPosition(workArea, width, height, corner);

        Assert.Equal(expectedLeft, left, precision: 2);
        Assert.Equal(expectedTop, top, precision: 2);
        Assert.True(left >= workArea.Left);
        Assert.True(top >= workArea.Top);
        Assert.True(left + width <= workArea.Right);
        Assert.True(top + height <= workArea.Bottom);
    }

    [Fact]
    public void AppSettings_Clone_PreservesPerformanceHudCorner()
    {
        var original = new AppSettings { PerformanceHudCorner = PerformanceHudCorner.BottomRight };
        var clone = original.Clone();
        Assert.Equal(PerformanceHudCorner.BottomRight, clone.PerformanceHudCorner);
    }
}

[Collection(WpfCollection.Name)]
public class PerformanceHudUiTests
{
    private const int GwlExStyle = -20;
    private const int WsExTopMost = 0x00000008;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    private readonly WpfApplicationFixture _wpf;

    public PerformanceHudUiTests(WpfApplicationFixture wpf) => _wpf = wpf;

    [Fact]
    public Task PerformanceHudWindow_RespectsWorkAreaAndTopmost_AcrossModesAndCorners() => _wpf.RunAsync(async () =>
    {
        var hud = new PerformanceHudWindow();
        try
        {
            hud.SetMode(PerformanceHudMode.Full);
            hud.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Rect workArea = hud.GetMonitorWorkAreaInDips();
            foreach (PerformanceHudCorner corner in Enum.GetValues<PerformanceHudCorner>())
            {
                hud.SetCorner(corner);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

                Assert.True(hud.Topmost);
                IntPtr hwnd = new WindowInteropHelper(hud).Handle;
                Assert.NotEqual(IntPtr.Zero, hwnd);
                Assert.True((GetWindowLong(hwnd, GwlExStyle) & WsExTopMost) != 0);

                Assert.True(hud.Left >= workArea.Left - 0.5, $"Corner {corner}: Left {hud.Left} < WorkArea.Left {workArea.Left}");
                Assert.True(hud.Top >= workArea.Top - 0.5, $"Corner {corner}: Top {hud.Top} < WorkArea.Top {workArea.Top}");
                Assert.True(hud.Left + hud.ActualWidth <= workArea.Right + 0.5, $"Corner {corner}: Right exceeded WorkArea.Right");
                Assert.True(hud.Top + hud.ActualHeight <= workArea.Bottom + 0.5, $"Corner {corner}: Bottom exceeded WorkArea.Bottom");
            }
        }
        finally
        {
            hud.Close();
        }
    });

    [Fact]
    public Task GameModeView_ReplacesCycleWithCornerDropdown_AndUpdatesServiceAndSettings() => _wpf.RunAsync(async () =>
    {
        ShellTestHost.UseAppResources();
        string settingsDir = TestServiceContainer.NewSettingsDirectory();
        var provider = TestServiceContainer.Create(settingsDir).BuildServiceProvider();
        var settings = provider.GetRequiredService<SettingsService>();
        var log = provider.GetRequiredService<LogService>();
        var telemetry = provider.GetRequiredService<SystemTelemetryService>();
        var notifications = provider.GetRequiredService<NotificationService>();
        using var hotkeys = new HotkeyService(settings, log);
        using var hudService = new PerformanceHudService(settings, telemetry, hotkeys, notifications);

        var vm = new GameModeViewModel(
            settings,
            notifications,
            provider.GetRequiredService<GameScannerService>(),
            provider.GetRequiredService<AppKillerService>(),
            provider.GetRequiredService<SystemServiceOptimizer>(),
            provider.GetRequiredService<PowerPlanService>(),
            provider.GetRequiredService<ControllerNavigationService>(),
            performanceHudService: hudService);

        var view = new GameModeView { DataContext = vm };
        var host = new Window
        {
            Content = view,
            Width = 1280,
            Height = 840,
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

            // Verify Cycle button was removed and replaced by the corner dropdown
            Assert.DoesNotContain(ShellTestHost.Descendants(view).OfType<Button>(), b => string.Equals(b.Content as string, "Cycle", StringComparison.Ordinal));

            var cornerBox = ShellTestHost.Descendants(view)
                .OfType<ComboBox>()
                .FirstOrDefault(c => string.Equals(AutomationProperties.GetName(c), "Performance HUD Corner", StringComparison.Ordinal));
            Assert.NotNull(cornerBox);

            var labels = vm.AvailablePerformanceHudCorners.Select(o => o.Label).ToArray();
            Assert.Equal(new[] { "Top Left", "Top Right", "Bottom Left", "Bottom Right" }, labels);

            cornerBox!.SelectedValue = PerformanceHudCorner.BottomRight;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            Assert.Equal(PerformanceHudCorner.BottomRight, vm.SelectedPerformanceHudCorner);
            Assert.Equal(PerformanceHudCorner.BottomRight, hudService.CurrentCorner);
            Assert.Equal(PerformanceHudCorner.BottomRight, settings.GetSettings().PerformanceHudCorner);

            Assert.Empty(errors.Errors);
        }
        finally
        {
            host.Close();
            telemetry.Dispose();
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
    });
}
