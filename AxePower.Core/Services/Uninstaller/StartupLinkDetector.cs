using System.IO;
using AxePower.Core.Models.Uninstaller;
using Microsoft.Win32;

namespace AxePower.Core.Services.Uninstaller;

/// <summary>
/// Links Windows Run / RunOnce registry entries and Startup folder shortcuts to installed
/// applications (mirroring BCUninstaller's Startup column).
/// </summary>
public static class StartupLinkDetector
{
    private static readonly (RegistryHive Hive, string SubKey)[] RunKeys =
    [
        (RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        (RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
        (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
    ];

    public static void PopulateStartupFlags(IReadOnlyList<InstalledApplication> apps)
    {
        var commands = CollectStartupTargets();
        if (commands.Count == 0) return;

        foreach (var app in apps)
        {
            if (string.IsNullOrEmpty(app.InstallLocation)) continue;
            var loc = NormalizeFolder(app.InstallLocation);
            if (loc.Length < 4) continue;

            app.HasStartup = commands.Any(cmd => cmd.Contains(loc, StringComparison.OrdinalIgnoreCase));
        }
    }

    private static List<string> CollectStartupTargets()
    {
        var targets = new List<string>();

        foreach (var (hive, subKey) in RunKeys)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(subKey);
                if (key is null) continue;

                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is string raw && !string.IsNullOrWhiteSpace(raw))
                        targets.Add(Environment.ExpandEnvironmentVariables(raw));
                }
            }
            catch
            {
                // Ignore inaccessible keys.
            }
        }

        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        })
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    var target = Leftovers.ShellLink.GetTarget(file);
                    targets.Add(string.IsNullOrEmpty(target) ? file : target);
                }
            }
            catch
            {
                // Ignore inaccessible startup folders.
            }
        }

        return targets;
    }

    private static string NormalizeFolder(string path) =>
        path.Trim().TrimEnd('\\', '/') + "\\";
}
