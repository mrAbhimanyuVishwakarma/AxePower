using System;
using System.Collections.Generic;
using System.Linq;
using AxePower.App.ViewModels;

namespace AxePower.Tests;

/// <summary>
/// The "What's New" list on the Dashboard. Each entry navigates on click, so an entry that
/// names a view the app does not have would look fine and then do nothing.
/// </summary>
public class DashboardFeaturesTests
{
    /// <summary>
    /// The keys <c>MainViewModel.Navigate</c> understands. Kept here on purpose: this test is
    /// the thing that notices when an entry names a view that was renamed or removed.
    /// </summary>
    private static readonly HashSet<string> KnownViews = new(StringComparer.Ordinal)
    {
        "Dashboard", "AutoSwitch", "GameMode", "Battery", "Music", "Settings", "Logs", "About", "Profile",
        "Uninstaller", "Optimizer", "Utilities", "Doctor", "Maintenance", "Debloat", "Terminal",
        "SoftwareHub", "UpdatePc", "Friends", "PhoneControl", "PhoneHub", "SecondMonitor",
        "PhoneLink", "Tools", "Routines"
    };

    private static List<AppFeatureItem> Features() => DashboardViewModel.BuildNewFeatures().ToList();

    [Fact]
    public void EveryEntryNavigatesSomewhereThatExists()
    {
        foreach (var feature in Features())
        {
            // Targets can carry arguments, e.g. "UpdatePc:Apps:Gaming"; only the view matters.
            string view = feature.TargetNavigation.Split(':')[0];
            Assert.True(KnownViews.Contains(view),
                $"'{feature.Title}' points at '{view}', which is not a view the app can show.");
        }
    }

    [Fact]
    public void EveryEntryIsFilledIn()
    {
        var features = Features();
        Assert.NotEmpty(features);

        foreach (var feature in features)
        {
            Assert.False(string.IsNullOrWhiteSpace(feature.Title));
            Assert.False(string.IsNullOrWhiteSpace(feature.Description));
            Assert.False(string.IsNullOrWhiteSpace(feature.Badge));
            Assert.Matches("^#[0-9A-Fa-f]{6}$", feature.BadgeColorHex);
            Assert.False(string.IsNullOrWhiteSpace(feature.Glyph));
        }
    }

    [Fact]
    public void TheListIsTheOnesThe_OwnerChose_InTheirOrder()
    {
        // The Dashboard selects the first entry on load, so ordering decides what is shown.
        // The owner picks this list each release; change it only when they do.
        Assert.Equal(
            new[] { "Corner Performance HUD", "Friends", "Veyra", "DLSS 5 Manager", "DLSS 5 Swapper", "Timer & Routines", "Skins", "Game Mode", "Phone Control & LanDrop", "Uninstaller", "Terminal" },
            Features().Select(f => f.Title));
        Assert.Equal("NEW IN 2.1.8", Features()[0].Badge);
    }

    [Fact]
    public void NoTwoEntriesShareATitle()
    {
        var titles = Features().Select(f => f.Title).ToList();

        Assert.Equal(titles.Count, titles.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("13th Gen Intel(R) Core(TM) i5-13450HX", "Intel i5-13450HX")]
    [InlineData("Intel(R) Core(TM) i9-14900K CPU @ 3.20GHz", "Intel i9-14900K")]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H", "Intel Ultra 7 155H")]
    [InlineData("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", "AMD Ryzen 7 7840HS")]
    [InlineData("AMD Ryzen 5 5600X 6-Core Processor", "AMD Ryzen 5 5600X")]
    public void FormatCpuSummary_StripsBoilerplateAcrossVendors(string raw, string expected)
    {
        Assert.Equal(expected, DashboardViewModel.FormatCpuSummary(raw));
    }

    [Theory]
    [InlineData("Intel(R) UHD Graphics", AxePower.Core.Services.GpuVendor.Intel, 0UL, false, "Intel UHD Graphics")]
    [InlineData("Intel(R) UHD Graphics 770", AxePower.Core.Services.GpuVendor.Intel, 0UL, false, "Intel UHD Graphics 770")]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU", AxePower.Core.Services.GpuVendor.Nvidia, 8589934592UL, true, "NVIDIA RTX 4060 8GB")]
    [InlineData("AMD Radeon(TM) RX 570", AxePower.Core.Services.GpuVendor.Amd, 4294967296UL, true, "AMD RX 570 4GB")]
    public void FormatGpuSummary_ShowsCleanVendorModelAndVram(
        string rawName, AxePower.Core.Services.GpuVendor vendor, ulong vram, bool dedicated, string expected)
    {
        var adapter = new AxePower.Core.Services.GraphicsAdapterInfo
        {
            Name = rawName,
            Vendor = vendor,
            VideoMemoryBytes = vram,
            IsDedicated = dedicated
        };

        Assert.Equal(expected, DashboardViewModel.FormatGpuSummary(adapter));
    }
}
