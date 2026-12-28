using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AxePower.App.Services;
using AxePower.App.ViewModels.Music;
using AxePower.App.Views.Music;
using AxePower.Core.Models.Music;
using AxePower.Core.Services;
using AxePower.Core.Services.Music;
using AxePower.Tests.Shell;
using Xunit;

namespace AxePower.Tests.Music;

[Collection(WpfCollection.Name)]
public class MusicViewRedesignTests
{
    private readonly WpfApplicationFixture _wpf;

    public MusicViewRedesignTests(WpfApplicationFixture wpf) => _wpf = wpf;

    [Fact]
    public Task RightPanelDivisions_AndLocalSongsSortFilters_WorkForNameArtistAndFileType() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-music-redesign-" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(dir, "Library");
        Directory.CreateDirectory(musicDir);
        try
        {
            var zulu = Path.Combine(musicDir, "Zulu.wav");
            var alpha = Path.Combine(musicDir, "Alpha.wav");
            var charlie = Path.Combine(musicDir, "Charlie.mp3");
            var bravo = Path.Combine(musicDir, "Bravo.flac");
            var wavBytes = TestAudio.SineWav(44100, 2, 16, 0.2, 0.5);
            File.WriteAllBytes(zulu, wavBytes);
            File.WriteAllBytes(alpha, wavBytes);
            File.WriteAllBytes(charlie, wavBytes);
            File.WriteAllBytes(bravo, wavBytes);

            SetTags(zulu, "Zulu Song", "Aaron");
            SetTags(alpha, "Alpha Song", "Zed");

            var settings = new SettingsService(new LogService(), dir);
            var s = settings.GetSettings();
            s.Music.LibraryFolders.Add(musicDir);
            settings.SaveSettings(s);

            var np = new NowPlayingViewModel(new StubPlayer(), new StubCoverArt(), settings, new MusicDispatcher());
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt());

            Assert.Equal(RightPanelTab.UpNext, vm.CurrentTab);
            Assert.True(vm.IsUpNextTabSelected);

            // Wait for background scan to pick up our 4 library files
            for (int i = 0; i < 60 && vm.LocalSongs.Count(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)) < 4; i++)
            {
                await Task.Delay(50);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }

            var ours = vm.LocalSongs.Where(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Equal(4, ours.Count);

            // Sort by Name (default ascending)
            vm.IsLocalSongsTabSelected = true;
            Assert.Equal(RightPanelTab.LocalSongs, vm.CurrentTab);
            Assert.Equal(new[] { "Alpha Song", "Bravo", "Charlie", "Zulu Song" },
                vm.LocalSongs.Where(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)).Select(x => x.Title));

            // Sort by Artist ascending (Aaron -> Unknown Artist -> Zed)
            vm.IsSortByArtist = true;
            Assert.Equal(new[] { "Aaron", "Unknown Artist", "Unknown Artist", "Zed" },
                vm.LocalSongs.Where(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)).Select(x => x.Artist));

            // Sort by File Type ascending (FLAC, MP3, WAV, WAV)
            vm.IsSortByFileType = true;
            Assert.Equal(new[] { "FLAC", "MP3", "WAV", "WAV" },
                vm.LocalSongs.Where(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)).Select(x => x.FileType));

            // Sort by File Type descending (WAV, WAV, MP3, FLAC)
            vm.ToggleSortDirectionCommand.Execute(null);
            Assert.Equal(new[] { "WAV", "WAV", "MP3", "FLAC" },
                vm.LocalSongs.Where(x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase)).Select(x => x.FileType));

            // Search filter narrows Local Songs live
            vm.SearchLocalText = "FLAC";
            var filtered = Assert.Single(vm.LocalSongs, x => x.Path.StartsWith(musicDir, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Bravo", filtered.Title);
            vm.ClearLocalSearchCommand.Execute(null);

            // Switch to Last Played division
            vm.IsLastPlayedTabSelected = true;
            Assert.Equal(RightPanelTab.LastPlayed, vm.CurrentTab);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task UpNext_AutoPlayAppendsSimilarLocalSongs_WhenQueueReachesEnd() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-autoplay-" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(dir, "Library");
        Directory.CreateDirectory(musicDir);
        try
        {
            var first = Path.Combine(musicDir, "First.wav");
            var match = Path.Combine(musicDir, "Second.wav");
            var other = Path.Combine(musicDir, "Third.wav");
            var wavBytes = TestAudio.SineWav(44100, 2, 16, 0.2, 0.5);
            File.WriteAllBytes(first, wavBytes);
            File.WriteAllBytes(match, wavBytes);
            File.WriteAllBytes(other, wavBytes);

            SetTags(first, "Song One", "Arijit");
            SetTags(match, "Song Two", "Arijit");
            SetTags(other, "Song Three", "Other Artist");

            var settings = new SettingsService(new LogService(), dir);
            var s = settings.GetSettings();
            s.Music.LibraryFolders.Add(musicDir);
            settings.SaveSettings(s);

            var player = new StubPlayer();
            var np = new NowPlayingViewModel(player, new StubCoverArt(), settings, new MusicDispatcher());
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt());

            for (int i = 0; i < 60 && !vm.LocalSongs.Any(x => x.Title == "Song Two"); i++)
            {
                await Task.Delay(50);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }

            // Start playing just "Song One"
            var one = vm.LocalSongs.First(x => x.Title == "Song One");
            await np.OpenTracksAsync(new[] { one.Track! }, 0);

            Assert.Equal("0 up next", np.UpNextCountText);

            vm.IsAutoPlayOn = true;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);

            Assert.Contains(player.QueuedTracks, t => t.Title == "Song Two");
            Assert.Equal("Song Two", player.QueuedTracks[0].Title);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task PlaySong_WithAutoPlayOff_QueuesOnlySelectedSong_AndTogglingOffRemovesAutoQueuedTracks() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-autoplay-off-" + Guid.NewGuid().ToString("N"));
        var musicDir = Path.Combine(dir, "Library");
        Directory.CreateDirectory(musicDir);
        try
        {
            var wavBytes = TestAudio.SineWav(44100, 2, 16, 0.2, 0.5);
            var s1 = Path.Combine(musicDir, "One.wav");
            var s2 = Path.Combine(musicDir, "Two.wav");
            var s3 = Path.Combine(musicDir, "Three.wav");
            File.WriteAllBytes(s1, wavBytes);
            File.WriteAllBytes(s2, wavBytes);
            File.WriteAllBytes(s3, wavBytes);
            SetTags(s1, "Track One", "Artist A");
            SetTags(s2, "Track Two", "Artist A");
            SetTags(s3, "Track Three", "Artist B");

            var settings = new SettingsService(new LogService(), dir);
            var s = settings.GetSettings();
            s.Music.LibraryFolders.Add(musicDir);
            s.Music.Providers.DiscoveryEnabled = false;
            settings.SaveSettings(s);

            var player = new StubPlayer();
            var np = new NowPlayingViewModel(player, new StubCoverArt(), settings, new MusicDispatcher());
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt());

            for (int i = 0; i < 60 && vm.LocalSongs.Count < 3; i++)
            {
                await Task.Delay(50);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }

            Assert.False(vm.IsAutoPlayOn);
            var first = vm.LocalSongs.First(x => x.Title == "Track One");
            var third = vm.LocalSongs.First(x => x.Title == "Track Three");

            // Clicking a song in Local Songs with Auto-play OFF must queue only that 1 song
            await vm.PlaySongCommand.ExecuteAsync(first);
            Assert.Single(np.Queue);
            Assert.Equal("Track One", np.Queue[0].Title);
            Assert.Equal(0, np.RemainingQueueCount);

            // Turning Auto-play ON populates similar upcoming songs; a manually queued song stays protected
            vm.IsAutoPlayOn = true;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Assert.True(np.Queue.Count >= 2);

            await vm.QueueSongCommand.ExecuteAsync(third);
            int countBeforeOff = np.Queue.Count;
            Assert.True(countBeforeOff >= 2);

            // Turning Auto-play OFF trims auto-added tracks while preserving the current & manually queued tracks
            vm.IsAutoPlayOn = false;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Assert.Equal("Track One", np.Queue[0].Title);
            Assert.DoesNotContain(np.Queue, q => q.Title == "Track Two");
            Assert.Contains(np.Queue, q => q.Title == "Track Three");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task LegacyRestoredLocalQueue_IsTrimmedToCurrentTrackOnce_WhenAutoPlayIsOff() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-legacy-queue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var t1 = new Track(0, Path.Combine(dir, "a.mp3"), "First", new[] { "A" }, null, null, 1, null, null, Array.Empty<string>(), TimeSpan.FromMinutes(2), new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);
            var t2 = new Track(0, Path.Combine(dir, "b.mp3"), "Second", new[] { "A" }, null, null, 2, null, null, Array.Empty<string>(), TimeSpan.FromMinutes(2), new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);
            var t3 = new Track(0, Path.Combine(dir, "c.mp3"), "Third", new[] { "A" }, null, null, 3, null, null, Array.Empty<string>(), TimeSpan.FromMinutes(2), new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);

            var settings = new SettingsService(new LogService(), dir);
            var player = new StubPlayer();
            await player.OpenAsync(new[] { t1, t2, t3 }, startIndex: 1, play: false); // Simulates PlaybackStateStore restoring legacy 3-track queue before UI subscribes

            var np = new NowPlayingViewModel(player, new StubCoverArt(), settings, new MusicDispatcher());
            Assert.Equal(3, np.Queue.Count);
            Assert.False(settings.GetSettings().Music.SingleTrackQueueMigrated);

            // Constructing MusicViewModel when Auto-play is OFF trims legacy upcoming tracks (keeps Second cleanly at 0 up next)
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt());
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);

            Assert.Single(np.Queue);
            Assert.Equal("Second", np.Queue[0].Title);
            Assert.Equal(0, np.RemainingQueueCount);
            Assert.True(settings.GetSettings().Music.SingleTrackQueueMigrated);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task LastPlayed_ClearsImmediatelyViaCommand() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-recent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var wav = Path.Combine(dir, "track.wav");
            File.WriteAllBytes(wav, TestAudio.SineWav(44100, 2, 16, 0.2, 0.5));

            var settings = new SettingsService(new LogService(), dir);
            var paths = new MusicStoragePaths(dir);
            var recent = new RecentlyPlayedService(paths, new SystemClock());
            recent.Record(new Track(
                0, wav, "Recent Song", new[] { "Artist" }, "Album", null, null, null, null,
                Array.Empty<string>(), TimeSpan.FromMinutes(2),
                new AudioFormatInfo("WAV", 44100, 16, 2, 1411, true), null, null, false));

            var np = new NowPlayingViewModel(new StubPlayer(), new StubCoverArt(), settings, new MusicDispatcher());
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt(), recent: recent);

            Assert.True(vm.HasRecentPlays);
            Assert.Single(vm.RecentPlays);

            vm.ClearRecentPlaysCommand.Execute(null);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);

            Assert.False(vm.HasRecentPlays);
            Assert.Empty(vm.RecentPlays);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData("glass")]
    public Task MusicView_RendersAcrossSkins_WithEchoDivisionsAndZeroBindingErrors(string skinId) => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-music-render-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            ShellTestHost.UseAppResources();
            using var skin = ShellTestHost.ApplySkin(skinId);
            using var bindings = new ShellTestHost.BindingErrors();

            var settings = new SettingsService(new LogService(), dir);
            var np = new NowPlayingViewModel(new StubPlayer(), new StubCoverArt(), settings, new MusicDispatcher());
            var vm = new MusicViewModel(np, settingsService: settings, covers: new StubCoverArt());
            var view = new MusicView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1040,
                Height = 720,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000,
                Top = -30000,
                ShowInTaskbar = false,
                ShowActivated = false
            };

            try
            {
                window.Show();
                await Task.Delay(60);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();

                var visibleTexts = ShellTestHost.Descendants(view).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).ToList();
                var tabLabels = ShellTestHost.Descendants(view).OfType<RadioButton>().Where(r => r.IsVisible).Select(r => r.Content as string).Where(s => s != null).ToList();

                Assert.Contains("Up Next", tabLabels);
                Assert.Contains("Local Songs", tabLabels);
                Assert.Contains("Last Played", visibleTexts);
                Assert.Contains("Auto-play", visibleTexts);
                Assert.Contains("Add similar music when this queue ends.", visibleTexts);
                Assert.DoesNotContain("Local Library & Playlists", visibleTexts);
                Assert.DoesNotContain("Create Playlist", visibleTexts);
                Assert.DoesNotContain("Sort by", visibleTexts);

                // Switch to Local Songs: Sort by + Name / Artist / File Type are visible here only
                vm.IsLocalSongsTabSelected = true;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();

                var localVisibleTexts = ShellTestHost.Descendants(view).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).ToList();
                var sortLabels = ShellTestHost.Descendants(view).OfType<RadioButton>().Where(r => r.IsVisible).Select(r => r.Content as string).Where(s => s != null).ToList();
                Assert.Contains("Sort by", localVisibleTexts);
                Assert.Contains("Name", sortLabels);
                Assert.Contains("Artist", sortLabels);
                Assert.Contains("File Type", sortLabels);
                Assert.DoesNotContain("Auto-play", localVisibleTexts);

                // Switch to Last Played: Sort by is NOT visible here
                vm.IsLastPlayedTabSelected = true;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                var lastPlayedVisibleTexts = ShellTestHost.Descendants(view).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).ToList();
                Assert.DoesNotContain("Sort by", lastPlayedVisibleTexts);
                Assert.DoesNotContain("Auto-play", lastPlayedVisibleTexts);

                // Populate sample items across Queue, LocalSongs, and LastPlayed to exercise row templates too
                var sampleWav = Path.Combine(dir, "Sample.wav");
                File.WriteAllBytes(sampleWav, TestAudio.SineWav(44100, 2, 16, 0.2, 0.5));
                var sampleTrack = new Track(
                    0, sampleWav, "Sample Track", new[] { "Sample Artist" }, "Sample Album", null, 1, null, null,
                    Array.Empty<string>(), TimeSpan.FromMinutes(3),
                    new AudioFormatInfo("WAV", 44100, 16, 2, 1411, true), null, null, false);
                await np.OpenTracksAsync(new[] { sampleTrack }, 0);
                vm.LocalSongs.Add(new SongItemViewModel { Number = 1, Title = "Sample Track", Artist = "Sample Artist", Duration = TimeSpan.FromMinutes(3), Path = sampleWav, Track = sampleTrack });
                vm.RecentPlays.Add(new SongItemViewModel { Number = 1, Title = "Sample Track", Artist = "Sample Artist", Duration = TimeSpan.FromMinutes(3), Path = sampleWav, Track = sampleTrack });
                vm.IsUpNextTabSelected = true;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();

                Assert.True(bindings.Errors.Count == 0, string.Join(Environment.NewLine, bindings.Errors));
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private static void SetTags(string path, string title, string artist)
    {
        // TagLib# supports writing ID3v2/WAV/FLAC tags? For WAV RIFF INFO / TagLib or filename fallback:
        // Note: TagLib reads WAV safely; MP3 needs ID3 header, otherwise falls back to filename!
        // Here WriteSineWav writes valid WAV bytes; if filename isn't valid MP3 frame, TagLib falls back gracefully!
        try
        {
            using var f = TagLib.File.Create(path);
            f.Tag.Title = title;
            f.Tag.Performers = new[] { artist };
            f.Save();
        }
        catch { }
    }

    private sealed class StubCoverArt : ICoverArtService
    {
        public Task<string?> GetCoverFileAsync(Track track, int size, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<(byte R, byte G, byte B)?> GetDominantColorAsync(Track track, CancellationToken ct) => Task.FromResult<(byte R, byte G, byte B)?>(null);
    }

    private sealed class StubPlayer : IMusicPlayerService
    {
        public PlayerState State { get; private set; } = PlayerState.Empty;
        public List<Track> QueuedTracks { get; } = new();
        public event EventHandler<PlayerState>? StateChanged;
        public event EventHandler<TimeSpan>? PositionChanged { add { } remove { } }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task OpenAsync(IReadOnlyList<Track> tracks, int startIndex = 0, bool play = true, bool shuffle = false, CancellationToken ct = default)
        {
            var items = tracks.Select(QueueItem.For).ToArray();
            State = PlayerState.Empty with { Queue = items, Index = startIndex, Playing = play };
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }

        public Task OpenPathsAsync(IEnumerable<string> filesOrFolders, bool play = true, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPathsAsync(IEnumerable<string> filesOrFolders, CancellationToken ct = default) => Task.CompletedTask;
        public Task PlayAsync() => Task.CompletedTask;
        public Task PauseAsync() => Task.CompletedTask;
        public Task JumpAsync(int index) => Task.CompletedTask;
        public Task TogglePlayPauseAsync() => Task.CompletedTask;
        public Task NextAsync() => Task.CompletedTask;
        public Task PreviousAsync() => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;
        public void SetVolume(double volume) { }
        public void ToggleMute() { }
        public void SetShuffle(bool enabled) { }
        public void SetRepeat(RepeatMode mode) { }
        public void SetSpeed(double speed) { }
        public void SetPitch(double semitones) { }
        public void PlayNext(IEnumerable<Track> tracks) { }

        public void AddToQueue(IEnumerable<Track> tracks)
        {
            var added = tracks.ToList();
            QueuedTracks.AddRange(added);
            var combined = State.Queue.Concat(added.Select(QueueItem.For)).ToArray();
            State = State with { Queue = combined };
            StateChanged?.Invoke(this, State);
        }

        public void Insert(int index, Track track) { }
        public void Move(int from, int to) { }
        public void Remove(int index)
        {
            if (index < 0 || index >= State.Queue.Count) return;
            var list = State.Queue.ToList();
            list.RemoveAt(index);
            int nextIndex = list.Count == 0
                ? -1
                : index < State.Index
                    ? State.Index - 1
                    : Math.Min(State.Index, list.Count - 1);
            State = State with { Queue = list.ToArray(), Index = nextIndex };
            StateChanged?.Invoke(this, State);
        }
        public void ClearQueue()
        {
            State = PlayerState.Empty;
            StateChanged?.Invoke(this, State);
        }
        public void SetMix(bool on) { }
        public Task SelectCandidateAsync(int index, string candidateId) => Task.CompletedTask;
        public Task FadeOutAndPauseAsync(TimeSpan duration) => Task.CompletedTask;
        public Task DuckAsync(double level, TimeSpan fade) => Task.CompletedTask;
        public Task UnduckAsync(TimeSpan fade) => Task.CompletedTask;
        public Task ShutdownAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
