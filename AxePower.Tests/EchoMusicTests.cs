using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AxePower.App.Services;
using AxePower.App.ViewModels.Music;
using AxePower.Core.Models.Music;
using AxePower.Core.Services;
using AxePower.Core.Services.Music;
using Xunit;

namespace AxePower.Tests;

[Collection(WpfCollection.Name)]
public class EchoMusicTests
{
    private readonly WpfApplicationFixture _wpf;

    public EchoMusicTests(WpfApplicationFixture wpf) => _wpf = wpf;

    [Theory]
    [InlineData("EchoMusic.Desktop", true)]
    [InlineData("Echo.exe", true)]
    [InlineData("AxePower.exe", false)]
    [InlineData("Spotify.exe", false)]
    [InlineData("", false)]
    public void IsEchoSessionId_MatchesEchoAndExcludesAxePower(string appId, bool expected) =>
        Assert.Equal(expected, EchoMusicService.IsEchoSessionId(appId));

    [Fact]
    public Task NowPlaying_MirrorsExternalEchoSession_AndForwardsTransportCommands() => _wpf.RunAsync(async () =>
    {
        var player = new FakePlayer();
        var echo = new FakeEchoMusicService();
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "axepower-echo-test-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsService(new LogService(), dir);
        try
        {
            var np = new NowPlayingViewModel(player, new FakeCoverArt(), settings, new MusicDispatcher(), echoMusic: echo);

            echo.RaiseSession(new ExternalMediaSessionSnapshot(
                IsActive: true,
                IsPlaying: true,
                Title: "Midnight City",
                Artist: "M83",
                Album: "Hurry Up",
                Position: TimeSpan.FromSeconds(42),
                Duration: TimeSpan.FromSeconds(240),
                CanNext: true,
                CanPrevious: true,
                ThumbnailBytes: null));

            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.True(np.IsExternalEchoActive);
            Assert.True(np.HasCurrent);
            Assert.True(np.IsPlaying);
            Assert.Equal("Midnight City", np.Title);
            Assert.Equal("M83", np.Artist);

            np.PlayPauseCommand.Execute(null);
            np.NextCommand.Execute(null);
            np.PreviousCommand.Execute(null);
            np.PositionSeconds = 90;

            Assert.Equal(1, echo.PlayPauseCalls);
            Assert.Equal(1, echo.NextCalls);
            Assert.Equal(1, echo.PreviousCalls);
            Assert.Equal(TimeSpan.FromSeconds(90), echo.LastSeek);
        }
        finally
        {
            try { System.IO.Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task SwitchToLocalMode_RefreshesCoverArtwork_EvenForSameTrackKeyAfterEchoSession() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-echo-cover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string localCoverPath = Path.Combine(dir, "local.png");
            File.WriteAllBytes(localCoverPath, MakePngBytes(4, 2, Colors.Crimson));
            byte[] echoCoverBytes = MakePngBytes(8, 8, Colors.RoyalBlue);

            var trackWithCover = new Track(
                0, Path.Combine(dir, "nashe.mp3"), "Nashe Si Chadh Gayi", new[] { "Arijit Singh" }, "Befikre",
                null, 1, null, null, Array.Empty<string>(), TimeSpan.FromMinutes(3),
                new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);
            var trackWithoutCover = new Track(
                0, Path.Combine(dir, "nocover.mp3"), "No Cover Track", new[] { "Unknown" }, null,
                null, 2, null, null, Array.Empty<string>(), TimeSpan.FromMinutes(2),
                new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);

            var covers = new FakeCoverArt();
            covers.CoverByPath[trackWithCover.Path] = localCoverPath;

            var player = new FakePlayer();
            var echo = new FakeEchoMusicService();
            var settings = new SettingsService(new LogService(), dir);
            var np = new NowPlayingViewModel(player, covers, settings, new MusicDispatcher(), echoMusic: echo);

            // 1. Load local track with its own cover and pause it
            await player.OpenAsync(new[] { trackWithCover, trackWithoutCover }, 0, play: false);
            for (int i = 0; i < 40 && np.CoverPath != localCoverPath; i++)
            {
                await Task.Delay(25);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            var initialBmp = Assert.IsAssignableFrom<BitmapSource>(np.Cover);
            Assert.Equal(4, initialBmp.PixelWidth);
            Assert.Equal(2, initialBmp.PixelHeight);

            // 2. Echo Music Desktop session overwrites Cover with its square 8x8 thumbnail
            echo.RaiseSession(new ExternalMediaSessionSnapshot(
                IsActive: true,
                IsPlaying: true,
                Title: "Tu Jo Mileya",
                Artist: "Juss",
                Album: "Single",
                Position: TimeSpan.FromSeconds(10),
                Duration: TimeSpan.FromSeconds(159),
                CanNext: true,
                CanPrevious: true,
                ThumbnailBytes: echoCoverBytes));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Assert.True(np.IsExternalEchoActive);
            var echoBmp = Assert.IsAssignableFrom<BitmapSource>(np.Cover);
            Assert.Equal(8, echoBmp.PixelWidth);
            Assert.Equal(8, echoBmp.PixelHeight);
            Assert.Null(np.CoverPath);

            // 3. Switch back to Local Music on the SAME QueueItem key -> must reload exact original 4x2 local cover
            np.SwitchToLocalMode();
            for (int i = 0; i < 40 && np.CoverPath != localCoverPath; i++)
            {
                await Task.Delay(25);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }
            Assert.False(np.IsExternalEchoActive);
            Assert.Equal("Nashe Si Chadh Gayi", np.Title);
            Assert.Equal(localCoverPath, np.CoverPath);
            var restoredBmp = Assert.IsAssignableFrom<BitmapSource>(np.Cover);
            Assert.Equal(4, restoredBmp.PixelWidth);
            Assert.Equal(2, restoredBmp.PixelHeight);

            // 4. Advance to track without cover -> Cover clears cleanly to null
            await player.JumpAsync(1);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            Assert.Equal("No Cover Track", np.Title);
            Assert.Null(np.Cover);
            Assert.Null(np.CoverPath);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Theory]
    [InlineData(0, 0, 500, 310, 260, 260, 260)]
    [InlineData(512, 512, 500, 310, 260, 310, 310)]
    [InlineData(1280, 720, 500, 310, 260, 500, 281)]
    [InlineData(600, 900, 500, 310, 260, 207, 310)]
    [InlineData(320, 180, 440, 360, 340, 440, 248)]
    public void ComputeAdaptedFrameSize_PreservesExactAspectRatioWithoutCropping(
        double srcW, double srcH, double maxW, double maxH, double fallback, double expectedW, double expectedH)
    {
        var (w, h) = NowPlayingViewModel.ComputeAdaptedFrameSize(srcW, srcH, maxW, maxH, fallback);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
    }

    [Fact]
    public Task CoverArtService_AndNowPlaying_PreserveTrueOriginalMaxResolution() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-orig-cover-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string songPath = Path.Combine(dir, "track.mp3");
            File.WriteAllBytes(songPath, Array.Empty<byte>());
            string folderCover = Path.Combine(dir, "cover.png");
            File.WriteAllBytes(folderCover, MakePngBytes(1280, 720, Colors.Teal));

            var coverService = new CoverArtService(new TagLibTagReader(), new MusicStoragePaths(dir));
            var track = new Track(
                0, songPath, "HD Track", new[] { "Artist" }, "Album", null, 1, null, null,
                Array.Empty<string>(), TimeSpan.FromMinutes(3),
                new AudioFormatInfo("MP3", 44100, 16, 2, 320, false), null, null, false);

            string? resized512 = await coverService.GetCoverFileAsync(track, 512, CancellationToken.None);
            string? originalPath = await coverService.GetOriginalCoverFileAsync(track, CancellationToken.None);

            Assert.NotNull(resized512);
            Assert.Equal(folderCover, originalPath);

            var player = new FakePlayer();
            var np = new NowPlayingViewModel(player, coverService, new SettingsService(new LogService(), dir), new MusicDispatcher());
            await np.OpenTracksAsync(new[] { track }, 0);
            for (int i = 0; i < 40 && np.CoverPath != folderCover; i++)
            {
                await Task.Delay(25);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }

            var bmp = Assert.IsAssignableFrom<BitmapSource>(np.Cover);
            Assert.Equal(1280, bmp.PixelWidth);
            Assert.Equal(720, bmp.PixelHeight);
            Assert.Equal(500, np.HeroCoverWidth);
            Assert.Equal(281, np.HeroCoverHeight);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public Task MusicView_HeroArtworkAdaptsAspectRatio_BetweenSquareAndWidescreenCoversWithoutCropping() => _wpf.RunAsync(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "axepower-cover-ratio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] squarePng = MakePngBytes(120, 120, Colors.MediumPurple);
            byte[] widePng = MakePngBytes(320, 180, Colors.DeepSkyBlue);

            var player = new FakePlayer();
            var echo = new FakeEchoMusicService();
            var settings = new SettingsService(new LogService(), dir);
            var np = new NowPlayingViewModel(player, new FakeCoverArt(), settings, new MusicDispatcher(), echoMusic: echo);
            var vm = new MusicViewModel(np, settingsService: settings, covers: new FakeCoverArt(), echoMusic: echo);

            AxePower.Tests.Shell.ShellTestHost.UseAppResources();
            var view = new AxePower.App.Views.Music.MusicView { DataContext = vm };
            var host = new System.Windows.Window
            {
                Content = view,
                Width = 1280,
                Height = 840,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -30000,
                Top = -30000,
                ShowInTaskbar = false,
                ShowActivated = false
            };

            try
            {
                using var bindings = new AxePower.Tests.Shell.ShellTestHost.BindingErrors();
                host.Show();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                var border = view.FindName("HeroCoverBorder") as System.Windows.Controls.Border;
                var img = view.FindName("HeroCoverImage") as System.Windows.Controls.Image;
                Assert.NotNull(border);
                Assert.NotNull(img);
                Assert.Equal(System.Windows.Media.Stretch.Uniform, img!.Stretch);

                // Default no cover -> 260x260
                Assert.Equal(260, border!.Width);
                Assert.Equal(260, border.Height);

                // 1:1 square artwork -> 310x310
                echo.RaiseSession(new ExternalMediaSessionSnapshot(true, true, "Square", "Artist", "", TimeSpan.Zero, TimeSpan.FromMinutes(3), true, true, squarePng));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(310, border.Width);
                Assert.Equal(310, border.Height);
                Assert.Equal(new System.Windows.Rect(0, 0, 310, 310), np.HeroCoverClipRect);

                // 16:9 widescreen thumbnail -> 500x281 (uncropped)
                echo.RaiseSession(new ExternalMediaSessionSnapshot(true, true, "Wide", "Artist", "", TimeSpan.Zero, TimeSpan.FromMinutes(3), true, true, widePng));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal(500, border.Width);
                Assert.Equal(281, border.Height);
                Assert.Equal(new System.Windows.Rect(0, 0, 500, 281), np.HeroCoverClipRect);
                Assert.Equal(440, np.AmbientCoverWidth);
                Assert.Equal(248, np.AmbientCoverHeight);

                Assert.Empty(bindings.Errors);
            }
            finally
            {
                host.Close();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    private static byte[] MakePngBytes(int width, int height, Color color)
    {
        int stride = width * 4;
        var pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private sealed class FakeEchoMusicService : IEchoMusicService
    {
        public ExternalMediaSessionSnapshot CurrentSession { get; private set; } = ExternalMediaSessionSnapshot.Empty;
        public event EventHandler<ExternalMediaSessionSnapshot>? SessionChanged;

        public int PlayPauseCalls { get; private set; }
        public int NextCalls { get; private set; }
        public int PreviousCalls { get; private set; }
        public TimeSpan? LastSeek { get; private set; }

        public void RaiseSession(ExternalMediaSessionSnapshot snapshot)
        {
            CurrentSession = snapshot;
            SessionChanged?.Invoke(this, snapshot);
        }

        public string? FindExe() => null;
        public bool IsRunning() => false;
        public EchoMusicLaunchOutcome OpenOrDownload() => EchoMusicLaunchOutcome.OpenedDownloadPage;
        public Task InitializeAsync() => Task.CompletedTask;
        public Task TogglePlayPauseAsync() { PlayPauseCalls++; return Task.CompletedTask; }
        public Task NextAsync() { NextCalls++; return Task.CompletedTask; }
        public Task PreviousAsync() { PreviousCalls++; return Task.CompletedTask; }
        public Task SeekAsync(TimeSpan position) { LastSeek = position; return Task.CompletedTask; }
        public void Dispose() { }
    }

    private sealed class FakeCoverArt : ICoverArtService
    {
        public Dictionary<string, string> CoverByPath { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<string?> GetCoverFileAsync(Track track, int size, CancellationToken ct) =>
            Task.FromResult(CoverByPath.TryGetValue(track.Path, out var path) ? path : null);

        public Task<(byte R, byte G, byte B)?> GetDominantColorAsync(Track track, CancellationToken ct) => Task.FromResult<(byte R, byte G, byte B)?>(null);
    }

    private sealed class FakePlayer : IMusicPlayerService
    {
        private QueueItem[] _items = Array.Empty<QueueItem>();
        public PlayerState State { get; private set; } = PlayerState.Empty;
        public event EventHandler<PlayerState>? StateChanged;
        public event EventHandler<TimeSpan>? PositionChanged { add { } remove { } }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IReadOnlyList<Track> tracks, int startIndex = 0, bool play = true, bool shuffle = false, CancellationToken ct = default)
        {
            _items = new QueueItem[tracks.Count];
            for (int i = 0; i < tracks.Count; i++) _items[i] = QueueItem.For(tracks[i]);
            State = PlayerState.Empty with { Queue = _items, Index = startIndex, Playing = play };
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }
        public Task OpenPathsAsync(IEnumerable<string> filesOrFolders, bool play = true, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPathsAsync(IEnumerable<string> filesOrFolders, CancellationToken ct = default) => Task.CompletedTask;
        public Task PlayAsync()
        {
            State = State with { Playing = true };
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }
        public Task PauseAsync()
        {
            State = State with { Playing = false };
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }
        public Task JumpAsync(int index)
        {
            State = State with { Index = index, Playing = true };
            StateChanged?.Invoke(this, State);
            return Task.CompletedTask;
        }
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
        public void AddToQueue(IEnumerable<Track> tracks) { }
        public void Insert(int index, Track track) { }
        public void Move(int from, int to) { }
        public void Remove(int index) { }
        public void ClearQueue() { }
        public void SetMix(bool on) { }
        public Task SelectCandidateAsync(int index, string candidateId) => Task.CompletedTask;
        public Task FadeOutAndPauseAsync(TimeSpan duration) => Task.CompletedTask;
        public Task DuckAsync(double level, TimeSpan fade) => Task.CompletedTask;
        public Task UnduckAsync(TimeSpan fade) => Task.CompletedTask;
        public Task ShutdownAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
