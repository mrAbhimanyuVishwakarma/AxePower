using System;
using System.Collections.Generic;
using AxePower.Core.Services;

namespace AxePower.Tests;

public class PowerTimerServiceTests
{
    private DateTime _now = new(2026, 9, 25, 20, 0, 0, DateTimeKind.Utc);
    private readonly FakeActions _actions = new();

    private PowerTimerService Service() => new(_actions, () => _now, log: null, startClock: false);

    [Fact]
    public void RunsTheActionOnceTimeIsUp_AndNotBefore()
    {
        using var timer = Service();
        timer.Start(PowerTimerAction.Restart, TimeSpan.FromMinutes(30));

        _now += TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(59);
        timer.Tick();
        Assert.Empty(_actions.Ran);
        Assert.True(timer.IsRunning);

        _now += TimeSpan.FromSeconds(1);
        timer.Tick();
        timer.Tick();
        Assert.Equal(new[] { PowerTimerAction.Restart }, _actions.Ran);
        Assert.False(timer.IsRunning);
    }

    [Fact]
    public void WarnsOnceAtTwoMinutes_AndTurnsToWarningState()
    {
        using var timer = Service();
        int warnings = 0;
        timer.WarningReached += (_, _) => warnings++;
        timer.Start(PowerTimerAction.Shutdown, TimeSpan.FromMinutes(10));

        _now += TimeSpan.FromMinutes(7);
        timer.Tick();
        Assert.Equal(0, warnings);
        Assert.False(timer.IsInWarning);

        _now += TimeSpan.FromMinutes(1);
        timer.Tick();
        timer.Tick();
        Assert.Equal(1, warnings);
        Assert.True(timer.IsInWarning);
    }

    [Fact]
    public void Cancel_StopsIt()
    {
        using var timer = Service();
        timer.Start(PowerTimerAction.Sleep, TimeSpan.FromMinutes(5));
        timer.Cancel();

        _now += TimeSpan.FromHours(1);
        timer.Tick();

        Assert.Empty(_actions.Ran);
        Assert.Equal(TimeSpan.Zero, timer.Remaining);
    }

    [Fact]
    public void ExtendingOutOfTheWarning_RearmsIt()
    {
        using var timer = Service();
        int warnings = 0;
        timer.WarningReached += (_, _) => warnings++;
        timer.Start(PowerTimerAction.Shutdown, TimeSpan.FromMinutes(5));

        _now += TimeSpan.FromMinutes(4);
        timer.Tick();
        timer.Extend(TimeSpan.FromMinutes(10));
        Assert.False(timer.IsInWarning);

        _now += TimeSpan.FromMinutes(9);
        timer.Tick();
        Assert.Equal(2, warnings);
    }

    [Fact]
    public void AShortTimer_HasNoSeparateWarning_ButIsRedFromTheStart()
    {
        using var timer = Service();
        int warnings = 0;
        timer.WarningReached += (_, _) => warnings++;

        timer.Start(PowerTimerAction.Shutdown, TimeSpan.FromMinutes(1));
        timer.Tick();

        Assert.Equal(0, warnings);
        Assert.True(timer.IsInWarning);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(30, 30)]
    [InlineData(30 * 60, 30 * 60)]
    [InlineData(60 * 60 * 48, 60 * 60 * 24)]
    public void DelayIsClampedToOneSecondToADay(int askedSeconds, int expectedSeconds)
    {
        using var timer = Service();
        timer.Start(PowerTimerAction.Sleep, TimeSpan.FromSeconds(askedSeconds));
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), timer.Remaining);
    }

    [Fact]
    public void SubMinuteTimer_RunsAndEntersWarningImmediately()
    {
        using var timer = Service();
        int warnings = 0;
        timer.WarningReached += (_, _) => warnings++;

        timer.Start(PowerTimerAction.Sleep, TimeSpan.FromSeconds(15));
        Assert.True(timer.IsInWarning);
        Assert.Equal(TimeSpan.FromSeconds(15), timer.Remaining);

        _now += TimeSpan.FromSeconds(14);
        timer.Tick();
        Assert.Empty(_actions.Ran);
        Assert.Equal(0, warnings);

        _now += TimeSpan.FromSeconds(1);
        timer.Tick();
        Assert.Equal(new[] { PowerTimerAction.Sleep }, _actions.Ran);
        Assert.False(timer.IsRunning);
    }

    [Fact]
    public void ViewModel_DefaultsToThirtyMinutes_AndFormatsTwoDigits()
    {
        using var timer = Service();
        using var vm = new AxePower.App.ViewModels.PowerTimerViewModel(timer);

        Assert.Equal("00", vm.HoursText);
        Assert.Equal("30", vm.MinutesText);
        Assert.Equal("00", vm.SecondsText);
        Assert.Equal("30", vm.ActivePreset);
        Assert.Null(vm.InputError);
        Assert.True(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public void ViewModel_PresetsAndSteppers_UpdateTwoDigitFields()
    {
        using var timer = Service();
        using var vm = new AxePower.App.ViewModels.PowerTimerViewModel(timer);

        vm.PresetCommand.Execute("10");
        Assert.Equal(("00", "10", "00"), (vm.HoursText, vm.MinutesText, vm.SecondsText));
        Assert.Equal("10", vm.ActivePreset);

        vm.DecrementSecondsCommand.Execute(null);
        Assert.Equal("59", vm.SecondsText);
        Assert.Null(vm.ActivePreset);

        vm.IncrementSecondsCommand.Execute(null);
        Assert.Equal("00", vm.SecondsText);

        vm.DecrementMinutesCommand.Execute(null);
        Assert.Equal("09", vm.MinutesText);

        vm.IncrementHoursCommand.Execute(null);
        Assert.Equal("01", vm.HoursText);

        vm.HoursText = "23";
        vm.MinutesText = "30";
        vm.IncrementHoursCommand.Execute(null);
        Assert.Equal(("24", "00", "00"), (vm.HoursText, vm.MinutesText, vm.SecondsText));
    }

    [Fact]
    public void ViewModel_RequiresAtLeastOneSecond_AndCapsAtTwentyFourHours()
    {
        using var timer = Service();
        using var vm = new AxePower.App.ViewModels.PowerTimerViewModel(timer);

        vm.HoursText = "00";
        vm.MinutesText = "00";
        vm.SecondsText = "00";
        Assert.Equal("Set at least 1 second.", vm.InputError);
        Assert.False(vm.StartCommand.CanExecute(null));

        vm.SecondsText = "05";
        Assert.Null(vm.InputError);
        Assert.True(vm.StartCommand.CanExecute(null));

        vm.StartCommand.Execute(null);
        Assert.True(timer.IsRunning);
        Assert.Equal(TimeSpan.FromSeconds(5), timer.Remaining);

        vm.HoursText = "24";
        vm.MinutesText = "00";
        vm.SecondsText = "01";
        Assert.Equal("The longest timer is 24 hours.", vm.InputError);
        Assert.False(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public void ViewModel_NormalizeInputs_PadsSingleDigitsAndEmptyFields()
    {
        using var timer = Service();
        using var vm = new AxePower.App.ViewModels.PowerTimerViewModel(timer);

        vm.HoursText = "";
        vm.MinutesText = "5";
        vm.SecondsText = "9";
        vm.NormalizeInputs();

        Assert.Equal(("00", "05", "09"), (vm.HoursText, vm.MinutesText, vm.SecondsText));
    }

    private sealed class FakeActions : IPowerActions
    {
        public List<PowerTimerAction> Ran { get; } = new();
        public void Run(PowerTimerAction action) => Ran.Add(action);
    }
}
