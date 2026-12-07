using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
        public Task<string?> GetCoverFileAsync(Track track, int size, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<(byte R, byte G, byte B)?> GetDominantColorAsync(Track track, CancellationToken ct) => Task.FromResult<(byte R, byte G, byte B)?>(null);
    }

    private sealed class FakePlayer : IMusicPlayerService
    {
        public PlayerState State { get; } = PlayerState.Empty;
        public event EventHandler<PlayerState>? StateChanged { add { } remove { } }
        public event EventHandler<TimeSpan>? PositionChanged { add { } remove { } }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IReadOnlyList<Track> tracks, int startIndex = 0, bool play = true, bool shuffle = false, CancellationToken ct = default) => Task.CompletedTask;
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
