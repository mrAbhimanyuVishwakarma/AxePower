using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using AxePower.App.Services;
using AxePower.Core.Models.Music;
using AxePower.Core.Services;
using AxePower.Core.Services.Music;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace AxePower.App.ViewModels.Music;

/// <summary>
/// Controls which division is active in the right-side Music panel.
/// </summary>
public enum RightPanelTab
{
    UpNext,
    LocalSongs,
    LastPlayed
}

/// <summary>
/// Sort options shown exclusively in the Local Songs division.
/// </summary>
public enum LocalSongSortField
{
    Name,
    Artist,
    FileType
}

public sealed record LibraryFolderItem(string Name, string FullPath);

/// <summary>
/// The Music page view model. Pairs a focused Echo-style Now Playing hero on the left
/// with a three-division right panel: Up Next, Local Songs (with sort filter), and Last Played.
/// </summary>
public partial class MusicViewModel : ObservableObject
{
    private const int MaxLocalSongsTotal = 5000;
    private const int LocalAutoPlayBatchSize = 5;

    private readonly SettingsService? _settingsService;
    private readonly ProviderRegistry? _providers;
    private readonly IStreamResolver? _resolver;
    private readonly ICoverArtService? _covers;
    private readonly RecentlyPlayedService? _recent;
    private readonly RecentSearchesService? _searches;
    private readonly IEchoMusicService? _echoMusic;
    private readonly NotificationService? _notifications;
    private readonly List<SongItemViewModel> _allLocalSongs = new();
    private readonly Random _random = new();

    private bool _applyingAmbientSettings;
    private bool _syncingAutoPlay;
    private bool _settingSearchQuietly;
    private bool _singleTrackQueueMigrated;
    private Guid? _lastAutoPlaySeedKey;
    private readonly HashSet<string> _autoQueuedPaths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _libraryScanCts;
    private CancellationTokenSource? _localThumbsCts;
    private CancellationTokenSource? _recentThumbsCts;

    public MusicViewModel(
        NowPlayingViewModel nowPlaying,
        SettingsService? settingsService = null,
        ProviderRegistry? providers = null,
        IStreamResolver? resolver = null,
        LyricsViewModel? lyrics = null,
        AmbientModeViewModel? ambient = null,
        ICoverArtService? covers = null,
        RecentlyPlayedService? recent = null,
        RecentSearchesService? searches = null,
        IEchoMusicService? echoMusic = null,
        NotificationService? notifications = null)
    {
        NowPlaying = nowPlaying;

        var services = (Application.Current as App)?.Services;
        _settingsService = settingsService ?? services?.GetService<SettingsService>();
        _providers = providers ?? services?.GetService<ProviderRegistry>();
        _resolver = resolver ?? services?.GetService<IStreamResolver>();
        _covers = covers ?? services?.GetService<ICoverArtService>();
        _recent = recent ?? services?.GetService<RecentlyPlayedService>();
        _searches = searches ?? services?.GetService<RecentSearchesService>();
        _echoMusic = echoMusic ?? services?.GetService<IEchoMusicService>();
        _notifications = notifications ?? services?.GetService<NotificationService>();
        Sources = services?.GetService<SourcesViewModel>();
        Shortcuts = services?.GetService<ShortcutsViewModel>();
        Lyrics = lyrics ?? services?.GetService<LyricsViewModel>();
        Ambient = ambient ?? services?.GetService<AmbientModeViewModel>();

        var savedPath = _settingsService?.GetSettings().Music.PlaylistFolder;
        _selectedPlaylistPath = !string.IsNullOrWhiteSpace(savedPath) && Directory.Exists(savedPath)
            ? savedPath
            : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

        var music = _settingsService?.GetSettings().Music;
        _applyingAmbientSettings = true;
        AmbientAutoEnter = music?.AmbientAutoEnter ?? false;
        AmbientIdleMinutes = music?.AmbientIdleMinutes ?? 2;
        _applyingAmbientSettings = false;

        _isAutoPlayOn = music?.Providers?.DiscoveryEnabled ?? false;
        _singleTrackQueueMigrated = music?.SingleTrackQueueMigrated ?? false;

        NowPlaying.PropertyChanged += OnNowPlayingPropertyChanged;

        LoadManagedFolders();
        RefreshLocalSongsLibrary();
        LoadRecentPlays();
        MaybeMigrateLegacyLocalQueue();
    }

    public NowPlayingViewModel NowPlaying { get; }
    public SourcesViewModel? Sources { get; }
    public ShortcutsViewModel? Shortcuts { get; }
    public LyricsViewModel? Lyrics { get; }
    public AmbientModeViewModel? Ambient { get; }

    public void Activate()
    {
        if (_recent == null) return;
        _recent.Changed -= OnRecentChanged;
        _recent.Changed += OnRecentChanged;
        LoadRecentPlays();
    }

    public void Deactivate()
    {
        if (_recent != null) _recent.Changed -= OnRecentChanged;
    }

    // ── Header source switcher & drawer toggle ─────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueToggleLabel), nameof(ShowQueuePanel))]
    private bool _isQueueOpen = true;

    public string QueueToggleLabel => IsQueueOpen ? "Hide panel" : "Show panel";
    public bool ShowQueuePanel => IsQueueOpen && !NowPlaying.IsExternalEchoActive;
    public bool IsEchoModeActive => NowPlaying.IsExternalEchoActive;
    public bool IsLocalSourceSelected => !NowPlaying.IsExternalEchoActive;

    [RelayCommand]
    private void ToggleQueue() => IsQueueOpen = !IsQueueOpen;

    [RelayCommand]
    private void SelectLocalMusic() => NowPlaying.SwitchToLocalMode();

    [RelayCommand]
    private void OpenEchoMusic()
    {
        if (_echoMusic == null) return;
        var outcome = _echoMusic.OpenOrDownload();
        switch (outcome)
        {
            case EchoMusicLaunchOutcome.FocusedRunning:
                _notifications?.Show("Focused Echo Music Desktop.");
                break;
            case EchoMusicLaunchOutcome.LaunchedInstalled:
                _notifications?.Show("Launched Echo Music Desktop.");
                break;
            case EchoMusicLaunchOutcome.OpenedDownloadPage:
                _notifications?.Show("Echo Music Desktop was not found — opened GitHub releases to download it.");
                break;
        }
    }

    // ── Right Panel 3-Division Tabs (Up Next | Local Songs | Last Played) ───

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpNextTabSelected), nameof(IsLocalSongsTabSelected), nameof(IsLastPlayedTabSelected))]
    private RightPanelTab _currentTab = RightPanelTab.UpNext;

    public bool IsUpNextTabSelected
    {
        get => CurrentTab == RightPanelTab.UpNext;
        set { if (value) CurrentTab = RightPanelTab.UpNext; }
    }

    public bool IsLocalSongsTabSelected
    {
        get => CurrentTab == RightPanelTab.LocalSongs;
        set { if (value) CurrentTab = RightPanelTab.LocalSongs; }
    }

    public bool IsLastPlayedTabSelected
    {
        get => CurrentTab == RightPanelTab.LastPlayed;
        set { if (value) CurrentTab = RightPanelTab.LastPlayed; }
    }

    [RelayCommand]
    private void BrowseLocalSongs()
    {
        CurrentTab = RightPanelTab.LocalSongs;
        if (!IsQueueOpen) IsQueueOpen = true;
    }

    // ── Top-Right Search Bar (filters Local Songs) ─────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalSearchText))]
    private string _searchLocalText = string.Empty;

    public bool HasLocalSearchText => !string.IsNullOrWhiteSpace(SearchLocalText);

    partial void OnSearchLocalTextChanged(string value)
    {
        ApplyLocalSongsFilterAndSort();
        if (!_settingSearchQuietly && !string.IsNullOrWhiteSpace(value))
        {
            CurrentTab = RightPanelTab.LocalSongs;
            if (!IsQueueOpen) IsQueueOpen = true;
        }
    }

    [RelayCommand]
    private void ClearLocalSearch()
    {
        _settingSearchQuietly = true;
        try { SearchLocalText = string.Empty; }
        finally { _settingSearchQuietly = false; }
        ApplyLocalSongsFilterAndSort();
    }

    // ── Division 1: Up Next (Playing from + Auto-play + Clear queue) ────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueueSource))]
    private string _queueSourceName = "Local Music";

    public bool HasQueueSource => NowPlaying.HasQueue && !string.IsNullOrWhiteSpace(QueueSourceName);

    [ObservableProperty]
    private bool _isAutoPlayOn;

    partial void OnIsAutoPlayOnChanged(bool value)
    {
        if (_syncingAutoPlay) return;

        if (_settingsService != null)
        {
            var settings = _settingsService.GetSettings();
            if (settings.Music.Providers.DiscoveryEnabled != value)
            {
                settings.Music.Providers.DiscoveryEnabled = value;
                _settingsService.SaveSettings(settings);
            }
        }

        _syncingAutoPlay = true;
        try
        {
            if (NowPlaying.IsDiscoveryOn != value)
                NowPlaying.IsDiscoveryOn = value;
        }
        finally
        {
            _syncingAutoPlay = false;
        }

        if (value)
        {
            MarkSingleTrackQueueMigrated();
            ConsiderLocalAutoPlay();
        }
        else
        {
            _lastAutoPlaySeedKey = null;
            RemoveAutoQueuedUpcomingTracks();
        }
    }

    private void OnNowPlayingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NowPlayingViewModel.IsExternalEchoActive))
        {
            OnPropertyChanged(nameof(ShowQueuePanel));
            OnPropertyChanged(nameof(IsEchoModeActive));
            OnPropertyChanged(nameof(IsLocalSourceSelected));
            return;
        }

        if (e.PropertyName == nameof(NowPlayingViewModel.HasQueue))
        {
            if (!NowPlaying.HasQueue)
            {
                _autoQueuedPaths.Clear();
                _lastAutoPlaySeedKey = null;
            }
            OnPropertyChanged(nameof(HasQueueSource));
        }

        if (e.PropertyName == nameof(NowPlayingViewModel.IsDiscoveryOn) && !_syncingAutoPlay)
        {
            _syncingAutoPlay = true;
            try { IsAutoPlayOn = NowPlaying.IsDiscoveryOn; }
            finally { _syncingAutoPlay = false; }
        }

        if (e.PropertyName is nameof(NowPlayingViewModel.Queue) or nameof(NowPlayingViewModel.HasQueue))
        {
            MaybeMigrateLegacyLocalQueue();
        }

        if (e.PropertyName is nameof(NowPlayingViewModel.IsPlaying)
            or nameof(NowPlayingViewModel.RemainingQueueCount)
            or nameof(NowPlayingViewModel.Repeat)
            or nameof(NowPlayingViewModel.Queue)
            or nameof(NowPlayingViewModel.HasCurrent))
        {
            ConsiderLocalAutoPlay();
        }
    }

    private void MarkSingleTrackQueueMigrated()
    {
        if (_singleTrackQueueMigrated) return;
        _singleTrackQueueMigrated = true;
        if (_settingsService == null) return;

        var settings = _settingsService.GetSettings();
        if (!settings.Music.SingleTrackQueueMigrated)
        {
            settings.Music.SingleTrackQueueMigrated = true;
            _settingsService.SaveSettings(settings, notifyListeners: false);
        }
    }

    private void MaybeMigrateLegacyLocalQueue()
    {
        if (_singleTrackQueueMigrated || NowPlaying.HasUserModifiedQueue || NowPlaying.IsExternalEchoActive)
            return;

        if (NowPlaying.Queue.Count == 0)
            return;

        if (NowPlaying.Queue.Count == 1)
        {
            MarkSingleTrackQueueMigrated();
            return;
        }

        if (IsAutoPlayOn
            || NowPlaying.Repeat != RepeatMode.Off
            || !string.Equals(QueueSourceName, "Local Music", StringComparison.Ordinal)
            || !NowPlaying.Queue.All(q => q.Item.Track.IsLocal))
        {
            return;
        }

        MarkSingleTrackQueueMigrated();

        int currentIndex = -1;
        for (int i = 0; i < NowPlaying.Queue.Count; i++)
        {
            if (NowPlaying.Queue[i].IsCurrent)
            {
                currentIndex = i;
                break;
            }
        }
        if (currentIndex < 0) currentIndex = 0;

        var staleOthers = Enumerable.Range(0, NowPlaying.Queue.Count).Where(i => i != currentIndex).ToList();
        if (staleOthers.Count > 0)
            NowPlaying.RemoveQueuedIndicesDescending(staleOthers);
    }

    private void ConsiderLocalAutoPlay()
    {
        if (!IsAutoPlayOn || NowPlaying.IsExternalEchoActive || NowPlaying.Repeat != RepeatMode.Off)
            return;

        if (!NowPlaying.IsPlaying || NowPlaying.Queue.Count == 0 || NowPlaying.RemainingQueueCount != 0)
            return;

        var current = NowPlaying.Queue.FirstOrDefault(q => q.IsCurrent);
        if (current == null || !current.Item.Track.IsLocal || _lastAutoPlaySeedKey == current.Key)
            return;

        if (_allLocalSongs.Count <= 1) return;

        var queuedPaths = NowPlaying.Queue
            .Select(q => q.Item.Track.Path)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = _allLocalSongs
            .Where(s => !string.IsNullOrWhiteSpace(s.Path) && !queuedPaths.Contains(s.Path) && File.Exists(s.Path))
            .ToList();

        if (candidates.Count == 0) return;

        _lastAutoPlaySeedKey = current.Key;

        string currentArtist = current.Artist;
        string currentAlbum = current.Item.Track.Album ?? string.Empty;
        string currentExt = Path.GetExtension(current.Item.Track.Path).TrimStart('.');

        bool hasRealArtist = !string.IsNullOrWhiteSpace(currentArtist)
            && !string.Equals(currentArtist, "Unknown Artist", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(currentArtist, "Local Music", StringComparison.OrdinalIgnoreCase);

        // Prioritize same artist, then same album, then same file type, with mild variety.
        var picked = candidates
            .OrderByDescending(s => hasRealArtist && string.Equals(s.Artist, currentArtist, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => !string.IsNullOrWhiteSpace(currentAlbum) && string.Equals(s.Album, currentAlbum, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => !string.IsNullOrWhiteSpace(currentExt) && string.Equals(s.FileType, currentExt, StringComparison.OrdinalIgnoreCase))
            .ThenBy(_ => _random.Next())
            .Take(LocalAutoPlayBatchSize)
            .ToList();

        var tracks = ToTracks(picked);
        if (tracks.Count > 0)
        {
            foreach (var track in tracks)
            {
                if (!string.IsNullOrWhiteSpace(track.Path))
                    _autoQueuedPaths.Add(track.Path);
            }
            NowPlaying.QueueTracks(tracks);
        }
    }

    private void RemoveAutoQueuedUpcomingTracks()
    {
        if (_autoQueuedPaths.Count == 0 || NowPlaying.Queue.Count == 0)
        {
            _autoQueuedPaths.Clear();
            return;
        }

        int currentIndex = -1;
        for (int i = 0; i < NowPlaying.Queue.Count; i++)
        {
            if (NowPlaying.Queue[i].IsCurrent)
            {
                currentIndex = i;
                break;
            }
        }

        var toRemove = new List<int>();
        for (int i = currentIndex + 1; i < NowPlaying.Queue.Count; i++)
        {
            string? path = NowPlaying.Queue[i].Item.Track.Path;
            if (!string.IsNullOrWhiteSpace(path) && _autoQueuedPaths.Contains(path))
                toRemove.Add(i);
        }

        _autoQueuedPaths.Clear();
        if (toRemove.Count > 0)
            NowPlaying.RemoveQueuedIndicesDescending(toRemove);
    }

    // ── Division 2: Local Songs + Sort Filter (Name | Artist | File Type) ──

    public ObservableCollection<SongItemViewModel> LocalSongs { get; } = new();
    public ObservableCollection<LibraryFolderItem> ManagedFolders { get; } = new();

    public bool HasLocalSongs => LocalSongs.Count > 0;
    public bool HasExtraFolders => ManagedFolders.Count > 0;

    [ObservableProperty]
    private bool _isScanningLibrary;

    [ObservableProperty]
    private string _localSongsSummary = "Scanning library…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSortByName), nameof(IsSortByArtist), nameof(IsSortByFileType))]
    private LocalSongSortField _localSortField = LocalSongSortField.Name;

    public bool IsSortByName
    {
        get => LocalSortField == LocalSongSortField.Name;
        set { if (value) SetSortField(LocalSongSortField.Name); }
    }

    public bool IsSortByArtist
    {
        get => LocalSortField == LocalSongSortField.Artist;
        set { if (value) SetSortField(LocalSongSortField.Artist); }
    }

    public bool IsSortByFileType
    {
        get => LocalSortField == LocalSongSortField.FileType;
        set { if (value) SetSortField(LocalSongSortField.FileType); }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocalSortDirectionGlyph), nameof(LocalSortDirectionLabel))]
    private bool _localSortAscending = true;

    public string LocalSortDirectionGlyph => LocalSortAscending ? "\uE74A" : "\uE74B";
    public string LocalSortDirectionLabel => LocalSortAscending ? "Ascending (A to Z)" : "Descending (Z to A)";

    private void SetSortField(LocalSongSortField field)
    {
        if (LocalSortField == field) return;
        LocalSortField = field;
        ApplyLocalSongsFilterAndSort();
    }

    [RelayCommand]
    private void ToggleSortDirection()
    {
        LocalSortAscending = !LocalSortAscending;
        ApplyLocalSongsFilterAndSort();
    }

    [RelayCommand]
    public Task PlayAllLocalSongs() =>
        LocalSongs.Count == 0 ? Task.CompletedTask : PlayTracksAsync(LocalSongs.ToList(), LocalSongs[0], "Local Songs");

    [RelayCommand]
    public Task QueueAllLocalSongs() => QueueSongsAsync(LocalSongs);

    [RelayCommand]
    public Task PlaySong(SongItemViewModel? song) =>
        song == null ? Task.CompletedTask : PlayTracksAsync(new[] { song }, song, "Local Songs");

    [RelayCommand]
    public Task QueueSong(SongItemViewModel? song) =>
        song == null ? Task.CompletedTask : QueueSongsAsync(new[] { song });

    private Task QueueSongsAsync(IEnumerable<SongItemViewModel> songs)
    {
        MarkSingleTrackQueueMigrated();
        var tracks = ToTracks(songs);
        if (tracks.Count > 0)
        {
            foreach (var track in tracks)
            {
                if (!string.IsNullOrWhiteSpace(track.Path))
                    _autoQueuedPaths.Remove(track.Path);
            }
            NowPlaying.QueueTracks(tracks);
        }
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void AddFolderToLibrary()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Add music folders to Local Songs",
            Multiselect = true,
            InitialDirectory = Directory.Exists(MyMusicFolder)
                ? MyMusicFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog() != true) return;

        bool addedAny = false;
        SaveLibraryFolders(folders =>
        {
            foreach (string folder in dialog.FolderNames)
            {
                if (!Directory.Exists(folder)) continue;
                if (SamePath(folder, MyMusicFolder)) continue;
                if (folders.Any(f => SamePath(f, folder))) continue;
                folders.Add(folder);
                addedAny = true;
            }
        });

        if (!addedAny)
        {
            CurrentTab = RightPanelTab.LocalSongs;
            return;
        }

        LoadManagedFolders();
        RefreshLocalSongsLibrary();
        CurrentTab = RightPanelTab.LocalSongs;
        if (!IsQueueOpen) IsQueueOpen = true;
    }

    [RelayCommand]
    public void RemoveLibraryFolder(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        SaveLibraryFolders(folders => folders.RemoveAll(f => SamePath(f, folderPath)));
        LoadManagedFolders();
        RefreshLocalSongsLibrary();
    }

    [RelayCommand]
    public void RefreshLibrary()
    {
        LoadManagedFolders();
        RefreshLocalSongsLibrary();
    }

    private void LoadManagedFolders()
    {
        ManagedFolders.Clear();
        string myMusic = MyMusicFolder;
        foreach (string folder in (_settingsService?.GetSettings().Music.LibraryFolders ?? new List<string>())
                     .Where(f => !string.IsNullOrWhiteSpace(f) && !SamePath(f, myMusic))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            ManagedFolders.Add(new LibraryFolderItem(string.IsNullOrEmpty(name) ? folder : name, folder));
        }
        OnPropertyChanged(nameof(HasExtraFolders));
    }

    private void RefreshLocalSongsLibrary()
    {
        _libraryScanCts?.Cancel();
        _libraryScanCts?.Dispose();
        var cts = _libraryScanCts = new CancellationTokenSource();

        var folders = GetLibraryDirectories();
        IsScanningLibrary = true;
        LocalSongsSummary = "Scanning local music…";

        _ = Task.Run(() => ScanDirectories(folders, cts.Token), cts.Token).ContinueWith(t =>
        {
            if (cts.IsCancellationRequested || t.IsFaulted) return;
            var (songs, truncated) = t.Result;
            var dispatcher = Application.Current?.Dispatcher;
            void Update()
            {
                if (cts.IsCancellationRequested) return;
                _allLocalSongs.Clear();
                _allLocalSongs.AddRange(songs);
                IsScanningLibrary = false;
                ApplyLocalSongsFilterAndSort(truncated);
                ConsiderLocalAutoPlay();
            }
            if (dispatcher != null) dispatcher.BeginInvoke((Action)Update);
            else Update();
        }, TaskScheduler.Default);
    }

    private List<string> GetLibraryDirectories()
    {
        var dirs = new List<string>();
        if (Directory.Exists(MyMusicFolder)) dirs.Add(MyMusicFolder);

        foreach (string folder in _settingsService?.GetSettings().Music.LibraryFolders ?? new List<string>())
        {
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) && !dirs.Any(d => SamePath(d, folder)))
                dirs.Add(folder);
        }
        return dirs;
    }

    private void ApplyLocalSongsFilterAndSort(bool truncated = false)
    {
        string filter = SearchLocalText?.Trim() ?? string.Empty;

        IEnumerable<SongItemViewModel> query = _allLocalSongs;
        if (filter.Length > 0)
        {
            query = query.Where(s =>
                s.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || s.Artist.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || s.Album.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || s.FileType.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        IOrderedEnumerable<SongItemViewModel> sorted = (LocalSortField, LocalSortAscending) switch
        {
            (LocalSongSortField.Name, true) => query
                .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.FileType, StringComparer.OrdinalIgnoreCase),
            (LocalSongSortField.Name, false) => query
                .OrderByDescending(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(s => s.Artist, StringComparer.OrdinalIgnoreCase),
            (LocalSongSortField.Artist, true) => query
                .OrderBy(s => s.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.FileType, StringComparer.OrdinalIgnoreCase),
            (LocalSongSortField.Artist, false) => query
                .OrderByDescending(s => s.Artist, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(s => s.Title, StringComparer.OrdinalIgnoreCase),
            (LocalSongSortField.FileType, true) => query
                .OrderBy(s => s.FileType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Artist, StringComparer.OrdinalIgnoreCase),
            (LocalSongSortField.FileType, false) => query
                .OrderByDescending(s => s.FileType, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(s => s.Title, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
        };

        var result = sorted.ToList();
        LocalSongs.Clear();
        for (int i = 0; i < result.Count; i++)
        {
            result[i].Number = i + 1;
            LocalSongs.Add(result[i]);
        }

        OnPropertyChanged(nameof(HasLocalSongs));

        if (!IsScanningLibrary)
        {
            int total = _allLocalSongs.Count;
            LocalSongsSummary = filter.Length > 0
                ? $"{result.Count} of {total}{(truncated ? "+" : "")} songs"
                : $"{total}{(truncated ? "+" : "")} song{(total == 1 ? "" : "s")}";
        }

        LoadSongThumbnails(result, isLocalLibrary: true);
    }

    // ── Division 3: Last Played ─────────────────────────────────────────────

    public ObservableCollection<SongItemViewModel> RecentPlays { get; } = new();
    public bool HasRecentPlays => RecentPlays.Count > 0;
    public string RecentPlaysSummary => RecentPlays.Count == 0
        ? "No recent plays"
        : $"{RecentPlays.Count} recent";

    public string RecentPlaysEmptyMessage => "Songs you play locally will show up here.";

    private void OnRecentChanged(object? sender, EventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(LoadRecentPlays);

    private void LoadRecentPlays()
    {
        RecentPlays.Clear();
        if (_recent != null)
        {
            int number = 1;
            foreach (var play in _recent.Get(streamed: false))
            {
                var track = play.ToTrack();
                RecentPlays.Add(new SongItemViewModel
                {
                    Number = number++,
                    Title = play.Title,
                    Artist = play.Artists.Count > 0 ? string.Join(", ", play.Artists) : "Unknown Artist",
                    Album = play.Album ?? string.Empty,
                    Duration = track.Duration,
                    Path = play.Path,
                    Track = track
                });
            }
        }
        OnPropertyChanged(nameof(HasRecentPlays));
        OnPropertyChanged(nameof(RecentPlaysSummary));
        LoadSongThumbnails(RecentPlays.ToList(), isLocalLibrary: false);
    }

    [RelayCommand]
    public Task PlayRecent(SongItemViewModel? song) =>
        song == null ? Task.CompletedTask : PlayTracksAsync(new[] { song }, song, "Last Played");

    [RelayCommand]
    public Task QueueRecent(SongItemViewModel? song) => QueueSong(song);

    [RelayCommand]
    public void ClearRecentPlays()
    {
        _recent?.Clear();
        LoadRecentPlays();
    }

    // ── Playback helpers & drag-drop ────────────────────────────────────────

    public Task HandleDropAsync(IReadOnlyList<string> paths, bool onQueue)
    {
        MarkSingleTrackQueueMigrated();
        if (!onQueue)
        {
            _autoQueuedPaths.Clear();
            _lastAutoPlaySeedKey = null;
            QueueSourceName = "Dropped Files";
        }
        return onQueue ? NowPlaying.AddPathsAsync(paths) : NowPlaying.OpenPathsAsync(paths);
    }

    private async Task PlayTracksAsync(IReadOnlyList<SongItemViewModel> list, SongItemViewModel start, string sourceName)
    {
        MarkSingleTrackQueueMigrated();
        NowPlaying.ErrorMessage = null;

        var rows = list.Contains(start) ? list.ToList() : new List<SongItemViewModel> { start };
        var playableRows = rows.Where(Playable).ToList();
        var tracks = ToTracks(playableRows);
        if (tracks.Count == 0)
        {
            NowPlaying.ErrorMessage = rows.Count == 1
                ? "This track is no longer available on disk."
                : "These tracks are no longer available on disk.";
            return;
        }

        _autoQueuedPaths.Clear();
        _lastAutoPlaySeedKey = null;
        QueueSourceName = sourceName;
        int index = Math.Max(0, playableRows.IndexOf(start));
        await NowPlaying.OpenTracksAsync(tracks, index);
    }

    private static bool Playable(SongItemViewModel song) =>
        song.Track is { IsLocal: false } || File.Exists(song.Path);

    private List<Track> ToTracks(IEnumerable<SongItemViewModel> songs)
    {
        var tracks = new List<Track>();
        foreach (var song in songs)
        {
            if (song.Track is { IsLocal: false } remote) { tracks.Add(remote); continue; }
            if (!File.Exists(song.Path)) continue;
            tracks.Add(song.Track ?? ReadFallbackTrack(song));
        }
        return tracks;
    }

    private static Track ReadFallbackTrack(SongItemViewModel song) => new(
        Id: 0,
        Path: song.Path,
        Title: song.Title,
        Artists: new[] { song.Artist },
        Album: song.Album,
        AlbumArtist: null,
        TrackNumber: song.Number,
        DiscNumber: null,
        Year: null,
        Genres: Array.Empty<string>(),
        Duration: song.Duration,
        Format: new AudioFormatInfo(Path.GetExtension(song.Path).TrimStart('.').ToUpperInvariant(), 0, 0, 2, 0, false),
        ReplayGain: null,
        CoverKey: null,
        Liked: false);

    private void LoadSongThumbnails(IReadOnlyList<SongItemViewModel> rows, bool isLocalLibrary)
    {
        ref var slot = ref (isLocalLibrary ? ref _localThumbsCts : ref _recentThumbsCts);
        slot?.Cancel();
        slot?.Dispose();
        slot = null;

        var pending = rows.Where(r => r.CoverImage == null && r.Track != null).ToList();
        if (pending.Count == 0) return;

        var cts = slot = new CancellationTokenSource();
        var dispatcher = Application.Current?.Dispatcher;
        _ = Task.Run(async () =>
        {
            using var throttle = new SemaphoreSlim(2, 2);
            var tasks = pending.Select(async row =>
            {
                if (cts.IsCancellationRequested || row.Track == null) return;
                await throttle.WaitAsync(cts.Token);
                try
                {
                    if (cts.IsCancellationRequested) return;
                    var img = await NowPlaying.ResolveRowThumbnailAsync(row.Track, cts.Token);
                    if (img == null || cts.IsCancellationRequested) return;
                    if (dispatcher != null)
                        _ = dispatcher.BeginInvoke(() => { if (!cts.IsCancellationRequested) row.CoverImage = img; });
                    else
                        row.CoverImage = img;
                }
                catch (OperationCanceledException) { /* Thumbnail load canceled by newer library filter or view change. */ }
                finally { throttle.Release(); }
            });
            await Task.WhenAll(tasks);
        }, cts.Token);
    }

    // ── Ambient Mode screensaver settings ───────────────────────────────────

    public IReadOnlyList<int> AmbientIdleChoices { get; } = new[] { 1, 2, 5, 10 };

    [ObservableProperty] private bool _ambientAutoEnter;
    [ObservableProperty] private int _ambientIdleMinutes = 2;

    partial void OnAmbientAutoEnterChanged(bool value) => SaveAmbientSettings();
    partial void OnAmbientIdleMinutesChanged(int value) => SaveAmbientSettings();

    private void SaveAmbientSettings()
    {
        if (_applyingAmbientSettings || _settingsService == null) return;
        var settings = _settingsService.GetSettings();
        settings.Music.AmbientAutoEnter = AmbientAutoEnter;
        settings.Music.AmbientIdleMinutes = AmbientIdleMinutes;
        _settingsService.SaveSettings(settings);
    }

    // ── Music Settings & Mobile Connect Modals ──────────────────────────────

    [ObservableProperty] private string _selectedPlaylistPath = string.Empty;
    [ObservableProperty] private bool _isMusicSettingsOpen;
    [ObservableProperty] private bool _isMobileConnectOpen;

    [RelayCommand] public void ToggleMusicSettings() => IsMusicSettingsOpen = !IsMusicSettingsOpen;
    [RelayCommand] public void CloseMusicSettings() => IsMusicSettingsOpen = false;
    [RelayCommand] public void ToggleMobileConnect() => IsMobileConnectOpen = !IsMobileConnectOpen;
    [RelayCommand] public void CloseMobileConnect() => IsMobileConnectOpen = false;

    [RelayCommand]
    public void ChangePlaylistPath()
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Select Music & Playlist Folder",
            InitialDirectory = Directory.Exists(SelectedPlaylistPath) ? SelectedPlaylistPath : MyMusicFolder
        };

        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            SelectedPlaylistPath = dlg.FolderName;
            if (_settingsService != null)
            {
                var s = _settingsService.GetSettings();
                s.Music.PlaylistFolder = dlg.FolderName;
                if (!SamePath(dlg.FolderName, MyMusicFolder)
                    && !s.Music.LibraryFolders.Any(f => SamePath(f, dlg.FolderName)))
                {
                    s.Music.LibraryFolders.Add(dlg.FolderName);
                }
                _settingsService.SaveSettings(s);
            }
            LoadManagedFolders();
            RefreshLocalSongsLibrary();
        }
    }

    // ── Directory Scanning ──────────────────────────────────────────────────

    private void SaveLibraryFolders(Action<List<string>> change)
    {
        if (_settingsService == null) return;
        var settings = _settingsService.GetSettings();
        change(settings.Music.LibraryFolders);
        _settingsService.SaveSettings(settings);
    }

    private static string MyMusicFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    private static (List<SongItemViewModel> Songs, bool Truncated) ScanDirectories(
        IReadOnlyList<string> directories,
        CancellationToken ct)
    {
        var songs = new List<SongItemViewModel>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tagReader = new TagLibTagReader();
        bool truncated = false;

        foreach (string dir in directories)
        {
            if (ct.IsCancellationRequested || !Directory.Exists(dir)) continue;

            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (string file in Directory.EnumerateFiles(dir, "*", options)
                             .Where(f => DecoderFactory.SupportedExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
                {
                    if (ct.IsCancellationRequested) break;

                    string full;
                    try { full = Path.GetFullPath(file); }
                    catch { full = file; }

                    if (!seenPaths.Add(full)) continue;
                    if (songs.Count >= MaxLocalSongsTotal)
                    {
                        truncated = true;
                        return (songs, truncated);
                    }

                    songs.Add(BuildSongItem(tagReader, full, songs.Count + 1));
                }
            }
            catch (Exception caught) when (AxePower.Core.Services.ExpectedFailures.FileSystem(caught))
            {
                // Skip unreadable folders without losing the rest of the library.
            }
        }

        return (songs, truncated);
    }

    private static SongItemViewModel BuildSongItem(TagLibTagReader tagReader, string file, int number)
    {
        try
        {
            var tags = tagReader.Read(file);
            string title = string.IsNullOrWhiteSpace(tags.Title) ? Path.GetFileNameWithoutExtension(file) : tags.Title;
            string artist = string.IsNullOrWhiteSpace(tags.Artists) ? "Unknown Artist" : tags.Artists;
            string album = tags.Album ?? string.Empty;
            var genres = string.IsNullOrWhiteSpace(tags.Genres)
                ? Array.Empty<string>()
                : tags.Genres.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var track = new Track(
                Id: 0,
                Path: file,
                Title: title,
                Artists: new[] { artist },
                Album: album,
                AlbumArtist: tags.AlbumArtist,
                TrackNumber: tags.TrackNumber,
                DiscNumber: tags.DiscNumber,
                Year: tags.Year,
                Genres: genres,
                Duration: tags.Duration,
                Format: tags.Format,
                ReplayGain: tags.ReplayGain,
                CoverKey: null,
                Liked: false);

            return new SongItemViewModel
            {
                Number = number,
                Title = title,
                Artist = artist,
                Album = album,
                Duration = tags.Duration,
                Path = file,
                Track = track
            };
        }
        catch
        {
            string ext = Path.GetExtension(file).TrimStart('.').ToUpperInvariant();
            string title = Path.GetFileNameWithoutExtension(file);
            var fallback = new Track(
                Id: 0,
                Path: file,
                Title: title,
                Artists: new[] { "Unknown Artist" },
                Album: string.Empty,
                AlbumArtist: null,
                TrackNumber: number,
                DiscNumber: null,
                Year: null,
                Genres: Array.Empty<string>(),
                Duration: TimeSpan.FromMinutes(3),
                Format: new AudioFormatInfo(ext, 0, 0, 2, 0, false),
                ReplayGain: null,
                CoverKey: null,
                Liked: false);

            return new SongItemViewModel
            {
                Number = number,
                Title = title,
                Artist = "Unknown Artist",
                Duration = TimeSpan.FromMinutes(3),
                Path = file,
                Track = fallback
            };
        }
    }
}
