using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace AxePower.App.Services;

/// <summary>Launches built-in Windows system utilities requested from UI controls.</summary>
internal static class SystemToolLauncher
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>Opens Windows Task Manager directly on the Performance section.</summary>
    public static void OpenTaskManagerPerformance()
    {
        if (!Launch("taskmgr.exe"))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await SelectTaskManagerPerformanceTabAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore UIA/UIPI failures; Task Manager is still open.
            }
        });
    }

    /// <summary>Opens Windows Device Manager.</summary>
    public static void OpenDeviceManager() => Launch("devmgmt.msc");

    private static bool Launch(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch
        {
            // Ignore launch failures if the utility is restricted by policy.
            return false;
        }
    }

    private static async Task SelectTaskManagerPerformanceTabAsync()
    {
        var navItemCondition = new AndCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Performance"),
            new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            var window = FindTaskManagerWindow();
            if (window != null)
            {
                var perfItem = window.FindFirst(TreeScope.Descendants, navItemCondition);
                if (perfItem != null)
                {
                    if (perfItem.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selObj) &&
                        selObj is SelectionItemPattern selection)
                    {
                        selection.Select();
                    }
                    else if (perfItem.TryGetCurrentPattern(InvokePattern.Pattern, out var invObj) &&
                             invObj is InvokePattern invoke)
                    {
                        invoke.Invoke();
                    }

                    var hwnd = (IntPtr)window.Current.NativeWindowHandle;
                    if (hwnd != IntPtr.Zero)
                        SetForegroundWindow(hwnd);

                    return;
                }
            }

            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    private static AutomationElement? FindTaskManagerWindow()
    {
        foreach (var proc in Process.GetProcessesByName("Taskmgr"))
        {
            try
            {
                if (proc.MainWindowHandle != IntPtr.Zero)
                    return AutomationElement.FromHandle(proc.MainWindowHandle);
            }
            catch
            {
                // Process exited or access denied.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return AutomationElement.RootElement.FindFirst(
            TreeScope.Children,
            new PropertyCondition(AutomationElement.ClassNameProperty, "TaskManagerWindow"));
    }
}
