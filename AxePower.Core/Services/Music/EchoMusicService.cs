using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using AxePower.Core.Models.Music;
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AxePower.Core.Services.Music;

public sealed record ExternalMediaSessionSnapshot(
    bool IsActive,
    bool IsPlaying,
    string Title,
    string Artist,
    string Album,
    TimeSpan Position,
    TimeSpan Duration,
    bool CanNext,
    bool CanPrevious,
    byte[]? ThumbnailBytes,
    bool CanShuffle = false,
    bool CanRepeat = false,
    bool IsShuffle = false,
    RepeatMode Repeat = RepeatMode.Off)
{
    public static readonly ExternalMediaSessionSnapshot Empty = new(
        false, false, string.Empty, string.Empty, string.Empty,
        TimeSpan.Zero, TimeSpan.Zero, false, false, null);
}

public enum EchoMusicLaunchOutcome
{
    FocusedRunning,
    LaunchedInstalled,
    OpenedDownloadPage
}

public interface IEchoMusicService : IDisposable
{
    ExternalMediaSessionSnapshot CurrentSession { get; }
    event EventHandler<ExternalMediaSessionSnapshot>? SessionChanged;

    string? FindExe();
    bool IsRunning();
    EchoMusicLaunchOutcome OpenOrDownload();
    Task InitializeAsync();
    Task TogglePlayPauseAsync();
    Task PauseAsync() => Task.CompletedTask;
    Task NextAsync();
    Task PreviousAsync();
    Task SeekAsync(TimeSpan position);
    Task SetShuffleAsync(bool shuffle) => Task.CompletedTask;
    Task SetRepeatAsync(RepeatMode repeat) => Task.CompletedTask;
    bool TryGetVolume(out float volume, out bool isMuted) { volume = 1f; isMuted = false; return false; }
    bool SetVolume(float volume) => false;
    bool SetMute(bool muted) => false;
}

/// <summary>
/// Detects, launches, and controls Echo Music Desktop (https://github.com/EchoMusicApp/Desktop)
/// via Windows System Media Transport Controls (SMTC).
/// </summary>
public sealed class EchoMusicService : IEchoMusicService
{
    public const string ReleasesUrl = "https://github.com/EchoMusicApp/Desktop/releases/latest";

    private static readonly string[] ExeNames =
    {
        "EchoMusic.exe",
        "Echo Music.exe",
        "EchoMusicDesktop.exe",
        "Echo.exe"
    };

    private static readonly string[] ProcessCandidates =
    {
        "EchoMusic",
        "Echo Music",
        "EchoMusicDesktop",
        "Echo"
    };

    private readonly LogService? _log;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;

    public EchoMusicService(LogService? log = null) => _log = log;

    public ExternalMediaSessionSnapshot CurrentSession { get; private set; } = ExternalMediaSessionSnapshot.Empty;

    public event EventHandler<ExternalMediaSessionSnapshot>? SessionChanged;

    public bool IsRunning() => FindRunningProcess() != null;

    public string? FindExe()
    {
        var running = FindRunningProcess();
        if (running != null)
        {
            try
            {
                var path = running.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return path;
            }
            catch { /* Access denied for elevated process; fall through to path search. */ }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        var candidateDirs = new[]
        {
            Path.Combine(localAppData, "Programs", "EchoMusic"),
            Path.Combine(localAppData, "Programs", "Echo Music"),
            Path.Combine(localAppData, "Programs", "Echo"),
            Path.Combine(localAppData, "EchoMusic"),
            Path.Combine(programFiles, "EchoMusic"),
            Path.Combine(programFiles, "Echo Music"),
            Path.Combine(programFilesX86, "EchoMusic"),
            Path.Combine(programFilesX86, "Echo Music")
        };

        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var exe in ExeNames)
            {
                var candidate = Path.Combine(dir, exe);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return FindInRegistry();
    }

    public EchoMusicLaunchOutcome OpenOrDownload()
    {
        var running = FindRunningProcess();
        if (running != null)
        {
            using (running)
            {
                if (running.MainWindowHandle != IntPtr.Zero)
                {
                    BringToFront(running);
                }
                else
                {
                    // Minimized to system tray: re-launching the single-instance executable
                    // signals Echo Music Desktop to show and focus its main window.
                    var runningExe = TryGetProcessPath(running) ?? FindExe();
                    if (!string.IsNullOrWhiteSpace(runningExe) && File.Exists(runningExe))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(runningExe)
                            {
                                UseShellExecute = true,
                                WorkingDirectory = Path.GetDirectoryName(runningExe) ?? string.Empty
                            });
                        }
                        catch (Exception ex)
                        {
                            _log?.LogWarning($"[EchoMusic] Failed to restore tray window via '{runningExe}': {ex.Message}");
                        }
                    }
                }
            }
            _ = RefreshSessionsAsync();
            return EchoMusicLaunchOutcome.FocusedRunning;
        }

        var exe = FindExe();
        if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty
                });
                _ = RefreshSessionsAsync();
                return EchoMusicLaunchOutcome.LaunchedInstalled;
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[EchoMusic] Failed to launch '{exe}': {ex.Message}");
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(ReleasesUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[EchoMusic] Failed to open releases page: {ex.Message}");
        }
        return EchoMusicLaunchOutcome.OpenedDownloadPage;
    }

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.SessionsChanged += OnSessionsChanged;
            await RefreshSessionsAsync();
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[EchoMusic] Windows media session manager unavailable: {ex.Message}");
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            var playback = _activeSession.GetPlaybackInfo();
            var controls = playback.Controls;
            bool isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool ok = false;

            if (isPlaying)
            {
                if (controls.IsPauseEnabled)
                    ok = await _activeSession.TryPauseAsync();
                if (!ok && controls.IsPlayPauseToggleEnabled)
                    ok = await _activeSession.TryTogglePlayPauseAsync();
            }
            else
            {
                if (controls.IsPlayEnabled)
                    ok = await _activeSession.TryPlayAsync();
                if (!ok && controls.IsPlayPauseToggleEnabled)
                    ok = await _activeSession.TryTogglePlayPauseAsync();
            }

            if (!ok)
                _log?.LogWarning("[EchoMusic] Play/Pause command was not accepted by Echo Music.");
            await PublishSnapshotAsync();
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Play/Pause failed: {ex.Message}"); }
    }

    public async Task PauseAsync()
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            var playback = _activeSession.GetPlaybackInfo();
            if (playback.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return;

            var controls = playback.Controls;
            bool ok = false;
            if (controls.IsPauseEnabled)
                ok = await _activeSession.TryPauseAsync();
            if (!ok && controls.IsPlayPauseToggleEnabled)
                ok = await _activeSession.TryTogglePlayPauseAsync();

            if (!ok)
                _log?.LogWarning("[EchoMusic] Pause command was not accepted by Echo Music.");
            await PublishSnapshotAsync();
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Pause failed: {ex.Message}"); }
    }

    public async Task NextAsync()
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            if (!await _activeSession.TrySkipNextAsync())
                _log?.LogWarning("[EchoMusic] Next track command was not accepted by Echo Music.");
            await PublishSnapshotAsync();
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Next track failed: {ex.Message}"); }
    }

    public async Task PreviousAsync()
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            if (!await _activeSession.TrySkipPreviousAsync())
                _log?.LogWarning("[EchoMusic] Previous track command was not accepted by Echo Music.");
            await PublishSnapshotAsync();
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Previous track failed: {ex.Message}"); }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            if (!await _activeSession.TryChangePlaybackPositionAsync(position.Ticks))
                _log?.LogWarning("[EchoMusic] Seek command was not accepted by Echo Music.");
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Seek failed: {ex.Message}"); }
    }

    public async Task SetShuffleAsync(bool shuffle)
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            if (_activeSession.GetPlaybackInfo().Controls.IsShuffleEnabled)
            {
                await _activeSession.TryChangeShuffleActiveAsync(shuffle);
                await PublishSnapshotAsync();
            }
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Shuffle failed: {ex.Message}"); }
    }

    public async Task SetRepeatAsync(RepeatMode repeat)
    {
        if (_activeSession == null) await RefreshSessionsAsync();
        if (_activeSession == null) return;
        try
        {
            if (_activeSession.GetPlaybackInfo().Controls.IsRepeatEnabled)
            {
                var mode = repeat switch
                {
                    RepeatMode.All => MediaPlaybackAutoRepeatMode.List,
                    RepeatMode.One => MediaPlaybackAutoRepeatMode.Track,
                    _ => MediaPlaybackAutoRepeatMode.None
                };
                await _activeSession.TryChangeAutoRepeatModeAsync(mode);
                await PublishSnapshotAsync();
            }
        }
        catch (Exception ex) { _log?.LogWarning($"[EchoMusic] Repeat failed: {ex.Message}"); }
    }

    public bool TryGetVolume(out float volume, out bool isMuted)
    {
        float vol = 1f;
        bool muted = false;
        bool ok = WithEchoAudioSession(simple =>
        {
            vol = simple.Volume;
            muted = simple.Mute;
        });
        volume = vol;
        isMuted = muted;
        return ok;
    }

    public bool SetVolume(float volume)
    {
        float clamped = Math.Clamp(volume, 0f, 1f);
        return WithEchoAudioSession(simple =>
        {
            simple.Volume = clamped;
            if (clamped > 0f && simple.Mute)
                simple.Mute = false;
        });
    }

    public bool SetMute(bool muted) =>
        WithEchoAudioSession(simple => simple.Mute = muted);

    private bool WithEchoAudioSession(Action<SimpleAudioVolume> action)
    {
        using var proc = FindRunningProcess();
        if (proc == null) return false;
        int pid = proc.Id;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                if (session.GetProcessID == pid)
                {
                    action(session.SimpleAudioVolume);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[EchoMusic] Audio session volume access failed: {ex.Message}");
        }
        return false;
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) =>
        _ = RefreshSessionsAsync();

    private async Task RefreshSessionsAsync()
    {
        if (_manager == null) return;
        try
        {
            var sessions = _manager.GetSessions();
            var matched = sessions.FirstOrDefault(s => IsEchoSessionId(s.SourceAppUserModelId));

            if (!ReferenceEquals(_activeSession, matched))
            {
                if (_activeSession != null)
                {
                    _activeSession.MediaPropertiesChanged -= OnSessionChanged;
                    _activeSession.PlaybackInfoChanged -= OnSessionChanged;
                    _activeSession.TimelinePropertiesChanged -= OnSessionChanged;
                }
                _activeSession = matched;
                if (_activeSession != null)
                {
                    _activeSession.MediaPropertiesChanged += OnSessionChanged;
                    _activeSession.PlaybackInfoChanged += OnSessionChanged;
                    _activeSession.TimelinePropertiesChanged += OnSessionChanged;
                }
            }

            await PublishSnapshotAsync();
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[EchoMusic] Session refresh failed: {ex.Message}");
        }
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) =>
        _ = PublishSnapshotAsync();

    private async Task PublishSnapshotAsync()
    {
        if (_activeSession == null)
        {
            SetSnapshot(ExternalMediaSessionSnapshot.Empty);
            return;
        }

        try
        {
            var playback = _activeSession.GetPlaybackInfo();
            var timeline = _activeSession.GetTimelineProperties();
            var media = await _activeSession.TryGetMediaPropertiesAsync();

            byte[]? thumbBytes = null;
            if (media?.Thumbnail != null)
            {
                try
                {
                    using var stream = await media.Thumbnail.OpenReadAsync();
                    using var reader = new DataReader(stream.GetInputStreamAt(0));
                    uint size = (uint)stream.Size;
                    await reader.LoadAsync(size);
                    thumbBytes = new byte[size];
                    reader.ReadBytes(thumbBytes);
                }
                catch { /* Thumbnail is optional. */ }
            }

            bool isPlaying = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var controls = playback.Controls;

            var repeat = playback.AutoRepeatMode switch
            {
                MediaPlaybackAutoRepeatMode.List => RepeatMode.All,
                MediaPlaybackAutoRepeatMode.Track => RepeatMode.One,
                _ => RepeatMode.Off
            };

            var snapshot = new ExternalMediaSessionSnapshot(
                IsActive: true,
                IsPlaying: isPlaying,
                Title: string.IsNullOrWhiteSpace(media?.Title) ? "Echo Music" : media.Title,
                Artist: media?.Artist ?? string.Empty,
                Album: media?.AlbumTitle ?? string.Empty,
                Position: timeline.Position,
                Duration: timeline.EndTime > timeline.StartTime ? timeline.EndTime - timeline.StartTime : TimeSpan.Zero,
                CanNext: controls.IsNextEnabled,
                CanPrevious: controls.IsPreviousEnabled,
                ThumbnailBytes: thumbBytes,
                CanShuffle: controls.IsShuffleEnabled,
                CanRepeat: controls.IsRepeatEnabled,
                IsShuffle: playback.IsShuffleActive ?? false,
                Repeat: repeat);

            SetSnapshot(snapshot);
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[EchoMusic] Could not read media properties: {ex.Message}");
        }
    }

    private void SetSnapshot(ExternalMediaSessionSnapshot snapshot)
    {
        CurrentSession = snapshot;
        SessionChanged?.Invoke(this, snapshot);
    }

    internal static bool IsEchoSessionId(string? appUserModelId) =>
        !string.IsNullOrWhiteSpace(appUserModelId) &&
        !appUserModelId.Contains("AxePower", StringComparison.OrdinalIgnoreCase) &&
        (appUserModelId.Contains("EchoMusic", StringComparison.OrdinalIgnoreCase) ||
         appUserModelId.Contains("Echo.Desktop", StringComparison.OrdinalIgnoreCase) ||
         appUserModelId.Equals("Echo.exe", StringComparison.OrdinalIgnoreCase) ||
         appUserModelId.Contains("Echo", StringComparison.OrdinalIgnoreCase));

    private static Process? FindRunningProcess()
    {
        foreach (var name in ProcessCandidates)
        {
            try
            {
                var found = Process.GetProcessesByName(name).FirstOrDefault();
                if (found != null) return found;
            }
            catch { /* Ignore transient process enumeration errors. */ }
        }
        return null;
    }

    private static string? FindInRegistry()
    {
        var roots = new[] { Registry.CurrentUser, Registry.LocalMachine };
        const string uninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

        foreach (var root in roots)
        {
            try
            {
                using var uninstall = root.OpenSubKey(uninstallPath);
                if (uninstall == null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    using var sub = uninstall.OpenSubKey(subName);
                    var displayName = sub?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(displayName) ||
                        !displayName.Contains("Echo", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var installLoc = sub?.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
                    {
                        foreach (var exe in ExeNames)
                        {
                            var candidate = Path.Combine(installLoc, exe);
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                }
            }
            catch { /* Ignore unreadable registry keys. */ }
        }
        return null;
    }

    private static string? TryGetProcessPath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    private static void BringToFront(Process process)
    {
        try
        {
            var hwnd = process.MainWindowHandle;
            if (hwnd == IntPtr.Zero) return;
            ShowWindow(hwnd, 5); // SW_SHOW
            ShowWindow(hwnd, 9); // SW_RESTORE
            SetForegroundWindow(hwnd);
        }
        catch (Exception) { /* Best-effort focus. */ }
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public void Dispose()
    {
        if (_activeSession != null)
        {
            _activeSession.MediaPropertiesChanged -= OnSessionChanged;
            _activeSession.PlaybackInfoChanged -= OnSessionChanged;
            _activeSession.TimelinePropertiesChanged -= OnSessionChanged;
            _activeSession = null;
        }
        if (_manager != null)
        {
            _manager.SessionsChanged -= OnSessionsChanged;
            _manager = null;
        }
    }
}
