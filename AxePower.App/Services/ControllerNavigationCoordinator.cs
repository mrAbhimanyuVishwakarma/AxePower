using System;
using System.Threading;
using System.Threading.Tasks;
using AxePower.Core.Services;

namespace AxePower.App.Services;

/// <summary>
/// Shared synchronization and toggle coordinator for <see cref="ControllerNavigationService"/>
/// across ViewModels (Game Mode & Dashboard) so two-way CheckBox toggles, commands,
/// and controller-triggered pause shortcuts stay consistent without strong-event leaks.
/// </summary>
internal static class ControllerNavigationCoordinator
{
    private static long _lastPauseNotifyTickMs;

    public static void NotifyPauseChangedOnce(NotificationService notifications, bool paused, bool isPlayStation = false)
    {
        long now = Environment.TickCount64;
        long previous = Interlocked.Read(ref _lastPauseNotifyTickMs);
        if (now - previous < 250 || Interlocked.CompareExchange(ref _lastPauseNotifyTickMs, now, previous) != previous)
        {
            return;
        }

        string chord = isPlayStation ? "Share/Create + Options" : "Back + Start";
        notifications.Show(paused
            ? $"Controller Navigation Paused (press {chord} to resume)"
            : "Controller Navigation Resumed");
    }

    public static void Attach<TTarget>(
        ControllerNavigationService? service,
        TTarget target,
        Action<TTarget, bool> applyEnabledWithSyncGuard,
        Action<TTarget, bool>? onPausedChanged = null)
        where TTarget : class
    {
        if (service == null) return;

        applyEnabledWithSyncGuard(target, service.IsRunning());

        var uiContext = SynchronizationContext.Current;
        var weakTarget = new WeakReference<TTarget>(target);

        EventHandler<bool>? stateHandler = null;
        stateHandler = (_, running) =>
        {
            if (!weakTarget.TryGetTarget(out var live))
            {
                service.StateChanged -= stateHandler;
                return;
            }

            PostToContext(uiContext, () => applyEnabledWithSyncGuard(live, running));
        };
        service.StateChanged += stateHandler;

        if (onPausedChanged != null)
        {
            EventHandler<bool>? pausedHandler = null;
            pausedHandler = (_, paused) =>
            {
                if (!weakTarget.TryGetTarget(out var live))
                {
                    service.PausedChanged -= pausedHandler;
                    return;
                }

                PostToContext(uiContext, () => onPausedChanged(live, paused));
            };
            service.PausedChanged += pausedHandler;
        }
    }

    public static async Task SetEnabledAsync(
        ControllerNavigationService? service,
        NotificationService notifications,
        bool enable,
        Func<bool> isBusy,
        Action<bool> setBusy,
        Action<bool> applyEnabledWithSyncGuard)
    {
        if (service == null)
        {
            applyEnabledWithSyncGuard(false);
            return;
        }

        if (isBusy())
        {
            // Defer reverting any optimistic TwoWay binding change until after UpdateSource finishes.
            bool current = service.IsRunning();
            PostToContext(SynchronizationContext.Current, () => applyEnabledWithSyncGuard(current));
            return;
        }

        setBusy(true);
        try
        {
            var newState = enable
                ? await service.StartAsync()
                : await service.StopAsync();

            bool actual = newState == ControllerNavigationState.Running;
            applyEnabledWithSyncGuard(actual);

            if (actual)
            {
                var gamepad = service.DetectConnectedGamepad();
                string message = gamepad switch
                {
                    ConnectedGamepadType.PlayStation5 => "Controller Navigation Enabled (PlayStation DualSense / DualShock ready)",
                    ConnectedGamepadType.Xbox => "Controller Navigation Enabled (Xbox controller ready)",
                    _ => "Controller Navigation Enabled — connect an Xbox, PS5 DualSense, or PS4 controller."
                };
                notifications.Show(message);
            }
            else if (enable && newState == ControllerNavigationState.Failed)
            {
                notifications.ShowFailure("Start controller navigation", new InvalidOperationException("Controller engine failed to start."));
            }
            else
            {
                notifications.Show("Controller Navigation Disabled");
            }
        }
        catch (Exception ex)
        {
            applyEnabledWithSyncGuard(service.IsRunning());
            notifications.ShowFailure("Start controller navigation", ex);
        }
        finally
        {
            setBusy(false);
        }
    }

    private static void PostToContext(SynchronizationContext? context, Action action)
    {
        if (context != null && SynchronizationContext.Current != context)
        {
            context.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }
}
