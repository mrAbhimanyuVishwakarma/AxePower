using System;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AxePower.App.ViewModels.Music;

/// <summary>
/// A song item displayed in the Local Songs or Last Played list.
/// </summary>
public partial class SongItemViewModel : ObservableObject
{
    public int Number { get; set; }
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Album { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }
    public string DurationText => Duration.TotalHours >= 1 ? Duration.ToString(@"h\:mm\:ss") : Duration.ToString(@"m\:ss");
    public string Path { get; init; } = string.Empty;

    /// <summary>Uppercase file extension / codec badge (e.g. MP3, FLAC, WAV) for sorting &amp; display.</summary>
    public string FileType => !string.IsNullOrWhiteSpace(Path)
        ? System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant()
        : (Track?.Format.Codec ?? string.Empty).ToUpperInvariant();

    /// <summary>
    /// The track behind this row. Local rows build one from the path when they are played;
    /// rows that came from a source carry the real thing, including where it came from.
    /// </summary>
    public AxePower.Core.Models.Music.Track? Track { get; init; }

    /// <summary>True when this row plays from a source rather than from a file on this PC.</summary>
    public bool IsRemote => Track is { IsLocal: false };

    /// <summary>Artwork for a row that has no local cover, e.g. a search result.</summary>
    public string? ThumbnailUrl => Track?.ThumbnailUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    private ImageSource? _coverImage;

    public bool HasCover => CoverImage != null;

    [ObservableProperty]
    private bool _isPlaying;
}
