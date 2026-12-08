using System.IO;
using AxePower.App.Services;
using AxePower.App.ViewModels;
using AxePower.Core.Models.Uninstaller;
using AxePower.Core.Services;
using AxePower.Core.Services.Processes;
using AxePower.Core.Services.Uninstaller;
using AxePower.Core.Services.Uninstaller.Leftovers;

namespace AxePower.Tests.Uninstaller;

[Collection(WpfCollection.Name)]
public class UninstallerFilteringAndGroupingTests
{
    private readonly WpfApplicationFixture _wpf;

    public UninstallerFilteringAndGroupingTests(WpfApplicationFixture wpf) => _wpf = wpf;

    private sealed class NoopBatchUninstallService : IBatchUninstallService
    {
        public Task<UninstallSession> ExecuteBatchAsync(IReadOnlyList<InstalledApplication> apps, UninstallerSettings settings,
            IProgress<UninstallProgress>? progress = null, IUninstallInteraction? interaction = null, UninstallBatchControl? control = null, CancellationToken ct = default) =>
            Task.FromResult(new UninstallSession());
    }

    private sealed class NoopPrompts : IUninstallerPrompts
    {
        public bool ConfirmBatch(IReadOnlyList<(InstalledApplication App, UninstallPlan Plan)> plans, IReadOnlyList<(InstalledApplication App, string Reason)> skipped, bool restorePoint, bool dryRun) => false;
        public RunningAppDecision AskRunningApp(InstalledApplication app, IReadOnlyList<RunningProcessInfo> processes, bool closeAttemptFailed) => RunningAppDecision.Skip;
        public StopWaitingChoice AskStopWaiting(string applicationName, bool isQuiet) => StopWaitingChoice.KeepWaiting;
        public bool AskStopStalledUninstaller(InstalledApplication app, TimeSpan elapsed) => false;
        public bool ConfirmCleanLeftovers(IReadOnlyList<string> items, bool dryRun, bool recycle) => false;
        public bool ConfirmRestore(string sessionDescription) => false;
        public bool ConfirmRelaunchAsAdmin(int itemsNeedingAdmin) => false;
    }

    private static UninstallerViewModel CreateVm(TempFolder temp, params InstalledApplication[] apps)
    {
        var log = new LogService();
        var discovery = new FakeDiscovery();
        discovery.Apps.AddRange(apps);
        var manifests = new BackupManifestStore(temp.Path);
        var backup = new RegistryBackupService(manifests);
        var protection = new ProtectionService();
        return new UninstallerViewModel(
            discovery, new NoopBatchUninstallService(), new FakeScanner(),
            new LeftoverCleanupService(protection, backup, new FileCleanupService(), manifests),
            new InMemoryHistory(), backup, protection, new FakeVerifier(), new FakeFileSystemProbe(),
            manifests, new SettingsService(log, Path.Combine(temp.Path, "settings")),
            new ElevationService(), new NoopPrompts(), new NotificationService(), log);
    }

    [Fact]
    public async Task SidebarFilters_Grouping_AndSizeSummary_WorkTogether()
    {
        await _wpf.RunAsync(async () =>
        {
            using var temp = new TempFolder();
            var vm = CreateVm(
                temp,
                new InstalledApplication { Id = "1", DisplayName = "Audacity", Publisher = "Audacity Team", UninstallerKind = UninstallerKind.InnoSetup, EstimatedSizeKb = 102400, RegistryKeyPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Audacity_is1", InstallLocation = @"C:\Program Files\Audacity" },
                new InstalledApplication { Id = "2", DisplayName = "Visual Studio Code", Publisher = "Microsoft Corporation", UninstallerKind = UninstallerKind.InnoSetup, EstimatedSizeKb = 512000, RegistryKeyPath = @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{VSCode}" },
                new InstalledApplication { Id = "3", DisplayName = "7-Zip", Publisher = "Igor Pavlov", UninstallerKind = UninstallerKind.Nsis, EstimatedSizeKb = 5120, RegistryKeyPath = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\7-Zip" },
                new InstalledApplication { Id = "4", DisplayName = "Store Notes", Publisher = "Contoso", ApplicationType = ApplicationType.AppX, UninstallerKind = UninstallerKind.StoreApp, EstimatedSizeKb = 20480 });

            await vm.RefreshCommand.ExecuteAsync(null);

            // Alphabetical grouping is enabled by default ('#', 'A', 'V')
            Assert.True(vm.GroupByLetter);
            Assert.NotEmpty(vm.ApplicationsView.GroupDescriptions);
            Assert.Equal(3, vm.AppCount); // Store Notes is hidden until ShowStoreAppsInList or Windows Apps tab

            // Including Store apps brings count to 4
            vm.ShowStoreAppsInList = true;
            Assert.Equal(4, vm.AppCount);

            // Hide Microsoft removes Visual Studio Code
            vm.HideMicrosoft = true;
            Assert.Equal(3, vm.AppCount);
            Assert.DoesNotContain(vm.ApplicationsView.Cast<InstalledApplicationViewModel>(), a => a.DisplayName == "Visual Studio Code");

            // Target property + Invert results
            vm.SearchTargetProperty = "Publisher";
            vm.SearchMatchMode = "Starts with";
            vm.SearchText = "Igor";
            Assert.Single(vm.ApplicationsView.Cast<InstalledApplicationViewModel>());

            vm.InvertResults = true;
            Assert.Equal(2, vm.AppCount);
            Assert.DoesNotContain(vm.ApplicationsView.Cast<InstalledApplicationViewModel>(), a => a.DisplayName == "7-Zip");

            // Disabling GroupByLetter clears group descriptions
            vm.GroupByLetter = false;
            Assert.Empty(vm.ApplicationsView.GroupDescriptions);

            // Treemap tiles are generated proportionally within 220x32 bounds
            Assert.NotEmpty(vm.TreemapTiles);
            Assert.All(vm.TreemapTiles, t =>
            {
                Assert.True(t.Width > 0 && t.Height > 0);
                Assert.True(t.X >= 0 && t.Y >= 0);
                Assert.True(t.X + t.Width <= 220.5);
                Assert.True(t.Y + t.Height <= 32.5);
            });
        });
    }
}
