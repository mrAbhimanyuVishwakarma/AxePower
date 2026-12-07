using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using AxePower.App.Helpers;
using AxePower.App.ViewModels;
using AxePower.App.Views;
using AxePower.Core.Services;
using Xunit;

namespace AxePower.Tests.Shell;

[Collection(WpfCollection.Name)]
public class PowerTimerViewTests
{
    private static readonly string[] TestSkins = { "dark", "light", "glass", "high-contrast" };
    private readonly WpfApplicationFixture _wpf;

    public PowerTimerViewTests(WpfApplicationFixture wpf) => _wpf = wpf;

    [Fact]
    public Task PowerTimerFlyout_RendersWithZeroBindingErrors_AndAccessibleControls_AcrossSkins() => _wpf.RunAsync(async () =>
    {
        ShellTestHost.UseAppResources();
        DateTime now = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);
        using var service = new PowerTimerService(new NoPowerActions(), () => now, log: null, startClock: false);
        using var vm = new PowerTimerViewModel(service);
        var control = new PowerTimerControl { DataContext = vm };
        var window = new Window
        {
            Content = control,
            Width = 600,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        AccessibleNames.SetEnabled(window, true);

        using var bindingErrors = new ShellTestHost.BindingErrors();
        try
        {
            window.Show();
            vm.IsFlyoutOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            foreach (var skin in TestSkins)
            {
                using var applied = ShellTestHost.ApplySkin(skin);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }

            // Verify every visible reachable control has a readable automation name
            var unnamed = new List<string>();
            var reachable = ShellTestHost.Descendants(control)
                .OfType<Control>()
                .Where(c => c.IsVisible && c.Focusable && c is not UserControl)
                .ToList();
            Assert.True(reachable.Count >= 18, $"Expected at least 18 reachable controls in open flyout, found {reachable.Count}.");

            foreach (var item in reachable)
            {
                var name = UIElementAutomationPeer.CreatePeerForElement(item)?.GetName() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) || AccessibleNames.IsGlyphOnly(name))
                    unnamed.Add($"{item.GetType().Name} ({item.Name})");
            }
            Assert.True(unnamed.Count == 0, "Controls without readable names: " + string.Join(", ", unnamed));

            // Verify presets, steppers, and running/warning states render cleanly
            var preset10 = ShellTestHost.Descendants(control).OfType<Button>().Single(b => Equals(b.Content, "10m"));
            preset10.Command.Execute(preset10.CommandParameter);
            Assert.Equal(("00", "10", "00"), (vm.HoursText, vm.MinutesText, vm.SecondsText));

            var startBtn = ShellTestHost.Descendants(control).OfType<Button>().Single(b => Equals(b.Content, "Start timer"));
            Assert.True(startBtn.ActualWidth > 200);
            Assert.True(startBtn.ActualHeight >= 40);

            service.Start(PowerTimerAction.Restart, TimeSpan.FromSeconds(45));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            Assert.True(vm.IsRunning);
            Assert.True(vm.IsWarning);
            Assert.Contains(ShellTestHost.Descendants(control).OfType<Button>(), b => Equals(b.Content, "Replace timer"));
            Assert.Contains(ShellTestHost.Descendants(control).OfType<Button>(), b => Equals(b.Content, "+10 min"));
            Assert.Contains(ShellTestHost.Descendants(control).OfType<Button>(), b => Equals(b.Content, "Cancel"));
        }
        finally
        {
            window.Close();
        }

        Assert.True(bindingErrors.Errors.Count == 0, "WPF binding errors:\n" + string.Join("\n", bindingErrors.Errors));
    });

    private sealed class NoPowerActions : IPowerActions
    {
        public void Run(PowerTimerAction action) { }
    }
}
