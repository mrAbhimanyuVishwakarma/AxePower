using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AxePower.App.Services;
using AxePower.Core.Models.Music;
using AxePower.Core.Services;
using AxePower.Core.Services.Music;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace AxePower.App.ViewModels.Music;

/// <summary>
/// The one Now Playing model, shared by the header player, the Music page and (later) the tray,
/// dashboard and mini player. Singleton on purpose: every surface shows the same state.
/// </summary>
public partial class NowPlayingViewModel : ObservableObject
{
    private const string GlyphPlay = "";
    private const string GlyphPause = "";
    private const string GlyphRepeatAll = "";
    private const string GlyphRepeatOne = "";
    private const string GlyphVolume = "";
    private const string GlyphMute = "";

    private readonly IMusicPlayerService _player;
    private readonly ICoverArtService _covers;
    private readonly SettingsService _settings;
    private readonly MusicDispatcher _dispatcher;
    private readonly IEchoMusicService? _echoMusic;

    private PlayerState _state = PlayerState.Empty;
    private IReadOnlyList<QueueItem>? _shownQueue;
    private Guid? _coverKey;
    private CancellationTokenSource? _coverCts;
    private CancellationTokenSource? _queueThumbsCts;
    private readonly ConcurrentDictionary<string, ImageSource> _thumbnailCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _isDraggingSeek;
    private double _dragSeekSeconds;
    private bool _applying;
    private DispatcherTimer? _echoPositionTimer;
    private string? _lastEchoTrackKey;

    /// <summary>
    /// <paramref name="discovery"/> is optional so the view model can be built in tests and at
    /// design time without the service that watches the player.
    /// </summary>
    public NowPlayingViewModel(
        IMusicPlayerService player,
        ICoverArtService covers,
        SettingsService settings,
        MusicDispatcher dispatcher,
        DiscoveryService? discovery = null,
        IEchoMusicService? echoMusic = null)
    {
        _player = player;
        _covers = covers;
        _settings = settings;
        _dispatcher = dispatcher;
        _discovery = discovery;
        _echoMusic = echoMusic;

        _isHeaderPlayerOpen = settings.GetSettings().Music.DashboardPlayerExpanded;
        _allowBoost = settings.GetSettings().Music.AllowVolumeBoost;

        _player.StateChanged += (_, state) => _dispatcher.Post(() => Apply(state));
        _player.PositionChanged += (_, position) => _dispatcher.PostPosition(position, ApplyPosition);
        _settings.OnSettingsChanged += (_, s) => _dispatcher.Post(() =>
        {
            AllowBoost = s.Music.AllowVolumeBoost;
            SyncDiscovery();
        });

        if (_discovery is not null)
            _discovery.BusyChanged += (_, busy) => _dispatcher.Post(() => IsDiscoveryBusy = busy);

        if (_echoMusic is not null)
            _echoMusic.SessionChanged += (_, session) => _dispatcher.Post(() => ApplyEchoSession(session));

        SyncDiscovery();
        Apply(_player.State);
        if (_echoMusic is not null && _echoMusic.CurrentSession.IsActive)
            ApplyEchoSession(_echoMusic.CurrentSession);
    }

    private readonly DiscoveryService? _discovery;

    /// <summary>Reads the toggle back from settings without treating it as a user change.</summary>
    private void SyncDiscovery()
    {
        if (_discovery is null) return;

        bool on = _discovery.IsEnabled;
        if (IsDiscoveryOn == on) return;

        bool wasApplying = _applying;
        _applying = true;
        try { IsDiscoveryOn = on; }
        finally { _applying = wasApplying; }
    }

    /// <summary>Set by the shell so "Open Music" works from any surface.</summary>
    public Action? NavigateToMusic { get; set; }

    // ── Track ───────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShuffle), nameof(CanRepeat), nameof(VolumeMaximum))]
    private bool _isExternalEchoActive;
    [ObservableProperty] private bool _hasCurrent;
    [ObservableProperty] private string _title = "Nothing playing";
    [ObservableProperty] private string _artist = "Pick a song, or drop files on the Music page";
    [ObservableProperty] private string _album = string.Empty;
    [ObservableProperty] private ImageSource? _cover;
    [ObservableProperty] private string? _coverPath;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string _upNext = string.Empty;
    [ObservableProperty] private string _formatBadgeText = "LOCAL AUDIO";
    [ObservableProperty] private string _outputDeviceLabel = "Default Output";

    private const double HeroCoverMaxWidth = 500;
    private const double HeroCoverMaxHeight = 310;
    private const double HeroCoverFallbackSize = 260;
    private const double AmbientCoverMaxWidth = 440;
    private const double AmbientCoverMaxHeight = 360;
    private const double AmbientCoverFallbackSize = 340;

    public bool HasCover => Cover != null;
    public double HeroCoverWidth { get; private set; } = HeroCoverFallbackSize;
    public double HeroCoverHeight { get; private set; } = HeroCoverFallbackSize;
    public System.Windows.Rect HeroCoverClipRect { get; private set; } = new(0, 0, HeroCoverFallbackSize, HeroCoverFallbackSize);
    public double AmbientCoverWidth { get; private set; } = AmbientCoverFallbackSize;
    public double AmbientCoverHeight { get; private set; } = AmbientCoverFallbackSize;
    public System.Windows.Rect AmbientCoverClipRect { get; private set; } = new(0, 0, AmbientCoverFallbackSize, AmbientCoverFallbackSize);

    partial void OnCoverChanged(ImageSource? value)
    {
        double pxW = value is BitmapSource bmp ? bmp.PixelWidth : 0;
        double pxH = value is BitmapSource bmp2 ? bmp2.PixelHeight : 0;

        var (heroW, heroH) = ComputeAdaptedFrameSize(pxW, pxH, HeroCoverMaxWidth, HeroCoverMaxHeight, HeroCoverFallbackSize);
        HeroCoverWidth = heroW;
        HeroCoverHeight = heroH;
        HeroCoverClipRect = new System.Windows.Rect(0, 0, heroW, heroH);

        var (ambW, ambH) = ComputeAdaptedFrameSize(pxW, pxH, AmbientCoverMaxWidth, AmbientCoverMaxHeight, AmbientCoverFallbackSize);
        AmbientCoverWidth = ambW;
        AmbientCoverHeight = ambH;
        AmbientCoverClipRect = new System.Windows.Rect(0, 0, ambW, ambH);

        OnPropertyChanged(nameof(HasCover));
        OnPropertyChanged(nameof(HeroCoverWidth));
        OnPropertyChanged(nameof(HeroCoverHeight));
        OnPropertyChanged(nameof(HeroCoverClipRect));
        OnPropertyChanged(nameof(AmbientCoverWidth));
        OnPropertyChanged(nameof(AmbientCoverHeight));
        OnPropertyChanged(nameof(AmbientCoverClipRect));
    }

    internal static (double Width, double Height) ComputeAdaptedFrameSize(
        double sourceWidth,
        double sourceHeight,
        double maxWidth,
        double maxHeight,
        double fallbackSize)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
            return (fallbackSize, fallbackSize);

        double scale = Math.Min(maxWidth / sourceWidth, maxHeight / sourceHeight);
        return (Math.Round(sourceWidth * scale), Math.Round(sourceHeight * scale));
    }

    public string ArtistAndAlbum => string.IsNullOrEmpty(Album) ? Artist : $"{Artist} — {Album}";
    partial void OnArtistChanged(string value) => OnPropertyChanged(nameof(ArtistAndAlbum));
    partial void OnAlbumChanged(string value) => OnPropertyChanged(nameof(ArtistAndAlbum));

    // ── Transport ───────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph), nameof(PlayPauseLabel))]
    private bool _isPlaying;

    public string PlayPauseGlyph => IsPlaying ? GlyphPause : GlyphPlay;
    public string PlayPauseLabel => IsPlaying ? "Pause" : "Play";

    [ObservableProperty] private bool _canPrevious;
    [ObservableProperty] private bool _canNext;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShuffleLabel))]
    private bool _isShuffle;

    public string ShuffleLabel => IsShuffle ? "Shuffle: On" : "Shuffle: Off";

    public bool CanShuffle => !IsExternalEchoActive || (_echoMusic?.CurrentSession.CanShuffle ?? false);
    public bool CanRepeat => !IsExternalEchoActive || (_echoMusic?.CurrentSession.CanRepeat ?? false);

    // A user click on the shuffle toggle; state coming from the player is not echoed back
    partial void OnIsShuffleChanged(bool value)
    {
        if (_applying) return;
        if (IsExternalEchoActive && _echoMusic != null) _ = _echoMusic.SetShuffleAsync(value);
        else _player.SetShuffle(value);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepeatOn), nameof(RepeatGlyph), nameof(RepeatLabel))]
    private RepeatMode _repeat;

    /// <summary>Bound two-way to the repeat toggle: every click steps Off → All → One → Off.</summary>
    public bool IsRepeatOn
    {
        get => Repeat != RepeatMode.Off;
        set
        {
            if (!_applying) CycleRepeat();
        }
    }

    public string RepeatGlyph => Repeat == RepeatMode.One ? GlyphRepeatOne : GlyphRepeatAll;
    public string RepeatLabel => Repeat switch
    {
        RepeatMode.All => "Repeat: All",
        RepeatMode.One => "Repeat: One",
        _ => "Repeat: Off"
    };

    // ── Position ────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText), nameof(SeekMaximum))]
    private double _durationSeconds;

    /// <summary>Never 0, so an empty player shows the seek thumb at the start rather than the end.</summary>
    public double SeekMaximum => Math.Max(1, DurationSeconds);

    public string DurationText => FormatTime(TimeSpan.FromSeconds(DurationSeconds));

    private double _positionSeconds;

    /// <summary>
    /// Bound two-way to the seek slider. Player updates never call this setter (WPF does not
    /// push a source update back), so a set here is always the user: a click or arrow key seeks
    /// at once, a drag seeks only when released.
    /// </summary>
    public double PositionSeconds
    {
        get => _positionSeconds;
        set
        {
            if (Math.Abs(_positionSeconds - value) < 0.001) return;
            _positionSeconds = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PositionText));

            if (_isDraggingSeek) _dragSeekSeconds = value;
            else if (IsExternalEchoActive && _echoMusic != null) _ = _echoMusic.SeekAsync(TimeSpan.FromSeconds(value));
            else _ = _player.SeekAsync(TimeSpan.FromSeconds(value));
        }
    }

    public string PositionText => FormatTime(TimeSpan.FromSeconds(PositionSeconds));

    public void BeginSeekDrag() => _isDraggingSeek = true;

    public void EndSeekDrag()
    {
        if (!_isDraggingSeek) return;
        _isDraggingSeek = false;
        if (IsExternalEchoActive && _echoMusic != null) _ = _echoMusic.SeekAsync(TimeSpan.FromSeconds(_dragSeekSeconds));
        else _ = _player.SeekAsync(TimeSpan.FromSeconds(_dragSeekSeconds));
    }

    // ── Volume ──────────────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeMaximum))]
    private bool _allowBoost;

    public double VolumeMaximum => !IsExternalEchoActive && AllowBoost ? 200 : 100;

    private double _volumePercent = 100;

    /// <summary>0–100, or 0–200 with boost allowed. Bound two-way to the volume slider.</summary>
    public double VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (Math.Abs(_volumePercent - value) < 0.01) return;
            _volumePercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeLabel));
            if (IsExternalEchoActive && _echoMusic != null)
            {
                _echoMusic.SetVolume((float)Math.Clamp(value / 100.0, 0.0, 1.0));
                if (value > 0 && IsMuted) IsMuted = false;
            }
            else
            {
                _player.SetVolume(value / 100.0);
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeGlyph), nameof(VolumeLabel))]
    private bool _isMuted;

    public string VolumeGlyph => IsMuted || VolumePercent <= 0 ? GlyphMute : GlyphVolume;
    public string VolumeLabel => IsMuted ? "Muted" : $"Volume {VolumePercent:0}%";

    // ── Queue ───────────────────────────────────────────────────────────────

    [ObservableProperty] private IReadOnlyList<QueueEntryViewModel> _queue = Array.Empty<QueueEntryViewModel>();
    [ObservableProperty] private bool _hasQueue;
    [ObservableProperty] private string _queueSummary = "Queue is empty";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpNextCountText))]
    private int _remainingQueueCount;

    public string UpNextCountText => $"{RemainingQueueCount} up next";

    // ── Header player ───────────────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderToggleGlyph))]
    private bool _isHeaderPlayerOpen;

    public string HeaderToggleGlyph => IsHeaderPlayerOpen ? "" : "";

    private bool _headerOnDashboard;
    private bool _applyingHeaderPage;

    /// <summary>
    /// Called on every navigation. The card opens on the Dashboard as the user last left it
    /// there (open by default) and starts closed on every other page; opening or closing it
    /// away from the Dashboard lasts until the next navigation and is not saved.
    /// </summary>
    public void SetHeaderPlayerPage(bool isDashboard)
    {
        _headerOnDashboard = isDashboard;
        _applyingHeaderPage = true;
        try { IsHeaderPlayerOpen = isDashboard && _settings.GetSettings().Music.DashboardPlayerExpanded; }
        finally { _applyingHeaderPage = false; }
    }

    partial void OnIsHeaderPlayerOpenChanged(bool value)
    {
        if (_applyingHeaderPage || !_headerOnDashboard) return;
        var settings = _settings.GetSettings();
        if (settings.Music.DashboardPlayerExpanded == value) return;
        settings.Music.DashboardPlayerExpanded = value;
        // UI-only state: no service needs to react, so listeners are not notified
        _settings.SaveSettings(settings, notifyListeners: false);
    }

    // ── Commands ────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task PlayPause()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            await _echoMusic.TogglePlayPauseAsync();
            return;
        }
        await _player.TogglePlayPauseAsync();
    }

    [RelayCommand]
    private async Task Next()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            await _echoMusic.NextAsync();
            return;
        }
        await _player.NextAsync();
    }

    [RelayCommand]
    private async Task Previous()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            await _echoMusic.PreviousAsync();
            return;
        }
        await _player.PreviousAsync();
    }

    [RelayCommand]
    private void ToggleShuffle()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            if (CanShuffle) IsShuffle = !IsShuffle;
            return;
        }
        _player.SetShuffle(!_state.Shuffle);
    }

    [RelayCommand]
    private void CycleRepeat()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            if (!CanRepeat) return;
            var next = Repeat switch
            {
                RepeatMode.Off => RepeatMode.All,
                RepeatMode.All => RepeatMode.One,
                _ => RepeatMode.Off
            };
            Repeat = next;
            _ = _echoMusic.SetRepeatAsync(next);
            return;
        }

        _player.SetRepeat(_state.Repeat switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        });
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            bool next = !IsMuted;
            if (_echoMusic.SetMute(next))
                IsMuted = next;
            return;
        }
        _player.ToggleMute();
    }

    [RelayCommand]
    private void ChangeVolume(string? step)
    {
        if (double.TryParse(step, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var delta))
            VolumePercent = Math.Clamp(VolumePercent + delta, 0, VolumeMaximum);
    }

    [RelayCommand]
    private void ToggleHeaderPlayer() => IsHeaderPlayerOpen = !IsHeaderPlayerOpen;

    [RelayCommand]
    private void OpenMusicPage()
    {
        if (IsExternalEchoActive && _echoMusic != null)
        {
            _echoMusic.OpenOrDownload();
            return;
        }
        NavigateToMusic?.Invoke();
    }

    internal bool HasUserModifiedQueue { get; private set; }

    [RelayCommand]
    private Task OpenFiles()
    {
        HasUserModifiedQueue = true;
        return PickFilesAsync(append: false);
    }

    [RelayCommand]
    private Task AddFiles()
    {
        HasUserModifiedQueue = true;
        return PickFilesAsync(append: true);
    }

    [RelayCommand]
    private Task OpenFolder()
    {
        HasUserModifiedQueue = true;
        var dialog = new OpenFolderDialog { Title = "Choose a music folder", Multiselect = true };
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(music)) dialog.InitialDirectory = music;

        return dialog.ShowDialog() == true
            ? _player.OpenPathsAsync(dialog.FolderNames)
            : Task.CompletedTask;
    }

    private Task PickFilesAsync(bool append)
    {
        var patterns = string.Join(";", DecoderFactory.SupportedExtensions.Select(e => "*" + e));
        var dialog = new OpenFileDialog
        {
            Title = append ? "Add to queue" : "Open music files",
            Filter = $"Audio files ({patterns})|{patterns}|All files (*.*)|*.*",
            Multiselect = true
        };
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(music)) dialog.InitialDirectory = music;

        if (dialog.ShowDialog() != true) return Task.CompletedTask;
        return append ? _player.AddPathsAsync(dialog.FileNames) : _player.OpenPathsAsync(dialog.FileNames);
    }

    [RelayCommand]
    private Task Jump(QueueEntryViewModel? entry) =>
        entry == null ? Task.CompletedTask : _player.JumpAsync(entry.Index);

    [RelayCommand]
    private void Remove(QueueEntryViewModel? entry)
    {
        if (entry != null) _player.Remove(entry.Index);
    }

    [RelayCommand]
    private void MoveUp(QueueEntryViewModel? entry)
    {
        if (entry != null && entry.Index > 0) _player.Move(entry.Index, entry.Index - 1);
    }

    [RelayCommand]
    private void MoveDown(QueueEntryViewModel? entry)
    {
        if (entry != null && entry.Index < _state.Queue.Count - 1) _player.Move(entry.Index, entry.Index + 1);
    }

    [RelayCommand]
    private void ClearQueue() => _player.ClearQueue();

    // ── Discovery ────────────────────────────────────────────────

    /// <summary>
    /// Keeps the queue going by appending recommendations when it runs out. Hidden entirely
    /// when no source can make them, rather than shown as a button that does nothing.
    /// </summary>
    public bool IsDiscoveryAvailable => _discovery?.IsAvailable ?? false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiscoveryLabel))]
    private bool _isDiscoveryOn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DiscoveryLabel))]
    private bool _isDiscoveryBusy;

    public string DiscoveryLabel => IsDiscoveryBusy
        ? "Discovery: finding more music…"
        : IsDiscoveryOn ? "Discovery: on" : "Discovery: off";

    partial void OnIsDiscoveryOnChanged(bool value)
    {
        if (_applying) return;
        _discovery?.SetEnabled(value);
    }

    /// <summary>Plays a queued track from a different source than the one matched for it.</summary>
    [RelayCommand]
    private Task SelectCandidate(StreamCandidateViewModel? candidate) =>
        candidate == null
            ? Task.CompletedTask
            : _player.SelectCandidateAsync(candidate.QueueIndex, candidate.Id);

    public void MoveEntry(int from, int to) => _player.Move(from, to);

    public Task OpenPathsAsync(IEnumerable<string> paths)
    {
        HasUserModifiedQueue = true;
        return _player.OpenPathsAsync(paths);
    }

    public Task AddPathsAsync(IEnumerable<string> paths)
    {
        HasUserModifiedQueue = true;
        return _player.AddPathsAsync(paths);
    }

    /// <summary>
    /// Plays tracks that did not come from a file picker — search results and imported
    /// playlists. Their audio is resolved by the player when each one starts.
    /// </summary>
    public Task OpenTracksAsync(IReadOnlyList<Track> tracks, int startIndex = 0)
    {
        HasUserModifiedQueue = true;
        return tracks.Count == 0 ? Task.CompletedTask : _player.OpenAsync(tracks, startIndex);
    }

    public void QueueTracks(IEnumerable<Track> tracks)
    {
        HasUserModifiedQueue = true;
        _player.AddToQueue(tracks);
    }

    public void RemoveQueuedIndicesDescending(IEnumerable<int> indices)
    {
        foreach (int index in indices.Distinct().OrderByDescending(i => i))
        {
            if (index >= 0 && index < _state.Queue.Count)
                _player.Remove(index);
        }
    }

    // ── State → view ────────────────────────────────────────────────────────

    public void SwitchToLocalMode()
    {
        if (_echoMusic?.CurrentSession.IsPlaying == true)
            _ = _echoMusic.PauseAsync();

        IsExternalEchoActive = false;
        _coverKey = null;
        _applying = true;
        try
        {
            ApplyCore(_player.State, ignoreExternalEcho: true);
        }
        finally
        {
            _applying = false;
        }

        if (!_player.State.Playing && _player.State.Current != null)
            _ = _player.PlayAsync();
    }

    private void Apply(PlayerState state)
    {
        _applying = true;
        try
        {
            ApplyCore(state);
        }
        finally
        {
            _applying = false;
        }
    }

    private void ApplyCore(PlayerState state, bool ignoreExternalEcho = false)
    {
        _state = state;
        var current = state.Current;

        if (state.Playing)
        {
            IsExternalEchoActive = false;
            if (_echoMusic?.CurrentSession.IsPlaying == true)
                _ = _echoMusic.PauseAsync();
        }
        else if (ignoreExternalEcho)
        {
            IsExternalEchoActive = false;
        }
        else if (_echoMusic?.CurrentSession.IsActive != true && current != null)
        {
            IsExternalEchoActive = false;
        }
        else if (_echoMusic?.CurrentSession.IsActive == true && (IsExternalEchoActive || _echoMusic.CurrentSession.IsPlaying || current == null))
        {
            ApplyEchoSession(_echoMusic.CurrentSession);
            UpdateQueue(state);
            return;
        }

        HasCurrent = current != null;
        IsPlaying = state.Playing;
        IsShuffle = state.Shuffle;
        Repeat = state.Repeat;
        IsMuted = state.Muted;
        ErrorMessage = state.Error;

        if (Math.Abs(_volumePercent - state.Volume * 100) > 0.01)
        {
            _volumePercent = state.Volume * 100;
            OnPropertyChanged(nameof(VolumePercent));
            OnPropertyChanged(nameof(VolumeLabel));
            OnPropertyChanged(nameof(VolumeGlyph));
        }

        bool canWrap = state.Repeat == RepeatMode.All && state.Queue.Count > 1;
        CanPrevious = current != null;
        CanNext = current != null && (state.Index < state.Queue.Count - 1 || canWrap);

        if (current != null)
        {
            Title = current.Track.Title;
            Artist = string.Join(", ", current.Track.Artists);
            Album = current.Track.Album ?? string.Empty;
            var fmt = current.Track.Format;
            FormatBadgeText = !string.IsNullOrWhiteSpace(fmt.Codec)
                ? (fmt.SampleRate > 0 ? $"{fmt.Codec} · {fmt.SampleRate / 1000.0:0.#} kHz" : fmt.Codec)
                : "LOCAL AUDIO";
        }
        else
        {
            Title = "Nothing playing";
            Artist = "Pick a song, or drop files on the Music page";
            Album = string.Empty;
            FormatBadgeText = "LOCAL AUDIO";
        }

        OutputDeviceLabel = string.IsNullOrWhiteSpace(state.Output?.DeviceName) ? "Default Output" : state.Output.DeviceName;

        DurationSeconds = Math.Max(0, state.Duration.TotalSeconds);
        ApplyPosition(state.Position);
        UpdateQueue(state);
        UpdateCover(current);
    }

    private void ApplyEchoSession(ExternalMediaSessionSnapshot session)
    {
        if (session.IsActive && session.IsPlaying && _state.Playing)
        {
            _ = _player.PauseAsync();
        }
        else if (_state.Playing)
        {
            return;
        }
        if (!session.IsActive)
        {
            _lastEchoTrackKey = null;
            StopEchoPositionTimer();
            if (IsExternalEchoActive)
            {
                IsExternalEchoActive = false;
                Apply(_state);
            }
            return;
        }

        _applying = true;
        try
        {
            IsExternalEchoActive = true;
            HasCurrent = true;
            IsPlaying = session.IsPlaying;
            CanNext = session.CanNext;
            CanPrevious = session.CanPrevious;
            IsShuffle = session.IsShuffle;
            Repeat = session.Repeat;
            OnPropertyChanged(nameof(CanShuffle));
            OnPropertyChanged(nameof(CanRepeat));
            string trackKey = $"{session.Title}|{session.Artist}|{session.Duration.TotalSeconds:0.#}";
            bool isSameTrack = string.Equals(_lastEchoTrackKey, trackKey, StringComparison.Ordinal);
            _lastEchoTrackKey = trackKey;

            Title = session.Title;
            Artist = string.IsNullOrWhiteSpace(session.Artist) ? "Echo Music" : session.Artist;
            Album = session.Album;
            FormatBadgeText = "ECHO MUSIC DESKTOP";
            OutputDeviceLabel = "Default Output";
            ErrorMessage = null;
            DurationSeconds = Math.Max(0, session.Duration.TotalSeconds);
            if (!isSameTrack || session.Position > TimeSpan.Zero)
                ApplyPosition(session.Position);
            _coverCts?.Cancel();
            _coverKey = null;
            CoverPath = null;
            Cover = DecodeThumbnail(session.ThumbnailBytes);

            if (_echoMusic != null && _echoMusic.TryGetVolume(out float echoVol, out bool echoMuted))
            {
                IsMuted = echoMuted;
                double pct = Math.Round(Math.Clamp(echoVol, 0f, 1f) * 100.0);
                if (Math.Abs(_volumePercent - pct) > 0.01)
                {
                    _volumePercent = pct;
                    OnPropertyChanged(nameof(VolumePercent));
                    OnPropertyChanged(nameof(VolumeLabel));
                    OnPropertyChanged(nameof(VolumeGlyph));
                }
            }

            UpdateEchoPositionTimer(session.IsPlaying && DurationSeconds > 0);
        }
        finally
        {
            _applying = false;
        }
    }

    private void UpdateEchoPositionTimer(bool shouldRun)
    {
        if (!shouldRun)
        {
            StopEchoPositionTimer();
            return;
        }
        if (_echoPositionTimer == null)
        {
            _echoPositionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _echoPositionTimer.Tick += (_, _) =>
            {
                if (!IsExternalEchoActive || !IsPlaying || _isDraggingSeek || DurationSeconds <= 0) return;
                if (_positionSeconds < DurationSeconds)
                    ApplyPosition(TimeSpan.FromSeconds(Math.Min(DurationSeconds, _positionSeconds + 1)));
            };
        }
        if (!_echoPositionTimer.IsEnabled)
            _echoPositionTimer.Start();
    }

    private void StopEchoPositionTimer()
    {
        if (_echoPositionTimer != null && _echoPositionTimer.IsEnabled)
            _echoPositionTimer.Stop();
    }

    private static ImageSource? DecodeThumbnail(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private void ApplyPosition(TimeSpan position)
    {
        if (_isDraggingSeek) return;

        double seconds = Math.Clamp(position.TotalSeconds, 0, Math.Max(DurationSeconds, position.TotalSeconds));
        if (Math.Abs(_positionSeconds - seconds) < 0.05) return;

        _positionSeconds = seconds;
        OnPropertyChanged(nameof(PositionSeconds));
        OnPropertyChanged(nameof(PositionText));
    }

    private void UpdateQueue(PlayerState state)
    {
        if (!ReferenceEquals(_shownQueue, state.Queue))
        {
            var previousThumbs = Queue
                .Where(q => q.CoverImage != null)
                .ToDictionary(q => q.Key, q => q.CoverImage!);

            _shownQueue = state.Queue;
            // Replaced wholesale: one notification for the list, not one per row
            var rebuilt = state.Queue.Select((item, i) =>
            {
                var vm = new QueueEntryViewModel(item, i);
                if (previousThumbs.TryGetValue(item.Key, out var cachedThumb))
                    vm.CoverImage = cachedThumb;
                else if (!string.IsNullOrWhiteSpace(item.Track.Path) && _thumbnailCache.TryGetValue(item.Track.Path, out var pathThumb))
                    vm.CoverImage = pathThumb;
                return vm;
            }).ToArray();

            Queue = rebuilt;
            LoadQueueThumbnails(rebuilt);
        }

        foreach (var entry in Queue) entry.IsCurrent = entry.Index == state.Index;

        HasQueue = state.Queue.Count > 0;
        RemainingQueueCount = state.Queue.Count == 0
            ? 0
            : (state.Index >= 0 ? Math.Max(0, state.Queue.Count - state.Index - 1) : state.Queue.Count);

        QueueSummary = state.Queue.Count switch
        {
            0 => "Queue is empty",
            1 => "1 track",
            var n => $"{n:N0} tracks"
        };

        var next = state.Index >= 0 && state.Index < state.Queue.Count - 1 ? state.Queue[state.Index + 1] : null;
        UpNext = next == null ? string.Empty : $"Up next: {next.Track.Title} – {string.Join(", ", next.Track.Artists)}";
    }

    private void LoadQueueThumbnails(IReadOnlyList<QueueEntryViewModel> entries)
    {
        _queueThumbsCts?.Cancel();
        _queueThumbsCts?.Dispose();
        _queueThumbsCts = null;

        var pending = entries.Where(e => e.CoverImage == null).ToList();
        if (pending.Count == 0) return;

        var cts = _queueThumbsCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            using var throttle = new SemaphoreSlim(2, 2);
            var tasks = pending.Select(async entry =>
            {
                if (cts.IsCancellationRequested) return;
                await throttle.WaitAsync(cts.Token);
                try
                {
                    if (cts.IsCancellationRequested) return;
                    var img = await ResolveRowThumbnailAsync(entry.Item.Track, cts.Token);
                    if (img != null && !cts.IsCancellationRequested)
                        _dispatcher.Post(() => { if (!cts.IsCancellationRequested) entry.CoverImage = img; });
                }
                catch (OperationCanceledException) { /* Thumbnail load canceled by newer queue update. */ }
                finally { throttle.Release(); }
            });
            await Task.WhenAll(tasks);
        }, cts.Token);
    }

    public async Task<ImageSource?> ResolveRowThumbnailAsync(Track track, CancellationToken ct)
    {
        string cacheKey = !string.IsNullOrWhiteSpace(track.Path) ? track.Path : (track.Source?.Id ?? string.Empty);
        if (cacheKey.Length > 0 && _thumbnailCache.TryGetValue(cacheKey, out var cached))
            return cached;

        string? file = await _covers.GetCoverFileAsync(track, 128, ct);
        if (file == null || ct.IsCancellationRequested) return null;

        var img = LoadFrozen(file, 128);
        if (img != null && cacheKey.Length > 0)
        {
            if (_thumbnailCache.Count >= 500) _thumbnailCache.Clear();
            _thumbnailCache[cacheKey] = img;
        }
        return img;
    }

    private void UpdateCover(QueueItem? current)
    {
        if (current?.Key == _coverKey) return;
        _coverKey = current?.Key;

        _coverCts?.Cancel();
        Cover = null;
        CoverPath = null;
        if (current == null)
        {
            return;
        }

        var cts = _coverCts = new CancellationTokenSource();
        var track = current.Track;
        _ = Task.Run(async () =>
        {
            string? path = await _covers.GetOriginalCoverFileAsync(track, cts.Token);
            ImageSource? image = path == null ? null : LoadFrozen(path, 0);
            _dispatcher.Post(() =>
            {
                if (!cts.IsCancellationRequested)
                {
                    CoverPath = path;
                    Cover = image;
                }
            });
        }, cts.Token);
    }

    private static ImageSource? LoadFrozen(string path, int decodePixelWidth)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodePixelWidth > 0)
                image.DecodePixelWidth = decodePixelWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public static string FormatTime(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }
}
