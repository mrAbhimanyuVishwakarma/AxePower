using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AxePower.Core.Models.Music;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AxePower.Core.Services.Music;

/// <summary>
/// Finds a track's cover — embedded image first, then cover/folder/front/album.jpg|png in its
/// folder — and caches it as JPEG at 128, 256 and 512 px under Music\covers. Resizing uses
/// Windows imaging (no WPF in Core). Covers are never uploaded anywhere.
/// </summary>
public sealed class CoverArtService : ICoverArtService
{
    private const int MaxRemoteArtworkBytes = 10 * 1024 * 1024;
    private static readonly int[] Sizes = { 128, 256, 512 };
    private static readonly string[] FolderImageNames = { "cover", "folder", "front", "album" };
    private static readonly string[] FolderImageExtensions = { ".jpg", ".jpeg", ".png" };
    private static readonly HttpClient ArtworkClient = CreateArtworkClient();

    private readonly ITagReader _tags;
    private readonly MusicStoragePaths _paths;
    private readonly LogService? _log;

    // Track path → cover key ("" = no cover), so embedded art is hashed once per session
    private readonly ConcurrentDictionary<string, string> _keyByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _generate = new(2, 2);

    public CoverArtService(ITagReader tags, MusicStoragePaths paths, LogService? log = null)
    {
        _tags = tags;
        _paths = paths;
        _log = log;
    }

    public async Task<string?> GetOriginalCoverFileAsync(Track track, CancellationToken ct)
    {
        try
        {
            if (!track.IsLocal && Uri.TryCreate(track.ThumbnailUrl, UriKind.Absolute, out var thumbnailUri)
                && (thumbnailUri.Scheme == Uri.UriSchemeHttps || thumbnailUri.Scheme == Uri.UriSchemeHttp))
            {
                return await GetRemoteOriginalCoverAsync(thumbnailUri, ct);
            }

            if (string.IsNullOrWhiteSpace(track.Path)) return null;

            var folderImage = FindFolderImage(track.Path);
            var embedded = _tags.ReadEmbeddedCover(track.Path);

            // Embedded art first (or original folder file when no embedded image exists), keeping original resolution untouched.
            if (embedded != null)
            {
                string key = string.IsNullOrEmpty(track.CoverKey) ? Sha1(embedded) : track.CoverKey;
                string ext = SniffImageExtension(embedded);
                string target = Path.Combine(_paths.CoversDirectory, $"{key}_original{ext}");
                if (File.Exists(target)) return target;

                await _generate.WaitAsync(ct);
                try
                {
                    if (File.Exists(target)) return target;
                    Directory.CreateDirectory(_paths.CoversDirectory);
                    await WriteAtomicBytesAsync(embedded, target, ct);
                    return target;
                }
                finally
                {
                    _generate.Release();
                }
            }

            if (folderImage != null && File.Exists(folderImage))
                return folderImage;

            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Music] Original cover art unavailable for '{track.DisplayName}': {ex.Message}");
            return null;
        }
    }

    public async Task<string?> GetCoverFileAsync(Track track, int size, CancellationToken ct)
    {
        size = Sizes.FirstOrDefault(s => s >= size, 512);

        try
        {
            if (!track.IsLocal && Uri.TryCreate(track.ThumbnailUrl, UriKind.Absolute, out var thumbnailUri)
                && (thumbnailUri.Scheme == Uri.UriSchemeHttps || thumbnailUri.Scheme == Uri.UriSchemeHttp))
            {
                return await GetRemoteCoverAsync(thumbnailUri, size, ct);
            }

            var (key, loadBytes) = ResolveSource(track);
            if (key == null) return null;

            string target = Path.Combine(_paths.CoversDirectory, $"{key}_{size}.jpg");
            if (File.Exists(target)) return target;

            await _generate.WaitAsync(ct);
            try
            {
                if (File.Exists(target)) return target;

                var bytes = loadBytes();
                if (bytes == null || bytes.Length == 0) return null;

                Directory.CreateDirectory(_paths.CoversDirectory);
                await WriteResizedJpegAsync(bytes, size, target, ct);
                return target;
            }
            finally
            {
                _generate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[Music] Cover art unavailable for '{track.DisplayName}': {ex.Message}");
            return null;
        }
    }

    private async Task<string?> GetRemoteOriginalCoverAsync(Uri uri, CancellationToken ct)
    {
        string key = Sha1(Encoding.UTF8.GetBytes(uri.AbsoluteUri));
        string? cached = FindCachedOriginalRemoteCover(key);
        if (cached != null) return cached;

        await _generate.WaitAsync(ct);
        try
        {
            cached = FindCachedOriginalRemoteCover(key);
            if (cached != null) return cached;

            byte[]? bytes = await DownloadArtworkBytesAsync(uri, ct);
            if (bytes == null || bytes.Length == 0) return null;

            string ext = SniffImageExtension(bytes);
            string target = Path.Combine(_paths.CoversDirectory, $"{key}_original{ext}");
            Directory.CreateDirectory(_paths.CoversDirectory);
            await WriteAtomicBytesAsync(bytes, target, ct);
            return target;
        }
        finally
        {
            _generate.Release();
        }
    }

    private string? FindCachedOriginalRemoteCover(string key)
    {
        foreach (string ext in new[] { ".jpg", ".png", ".webp", ".gif", ".bmp" })
        {
            string candidate = Path.Combine(_paths.CoversDirectory, $"{key}_original{ext}");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private async Task<string?> GetRemoteCoverAsync(Uri uri, int size, CancellationToken ct)
    {
        string key = Sha1(Encoding.UTF8.GetBytes(uri.AbsoluteUri));
        string target = Path.Combine(_paths.CoversDirectory, $"{key}_{size}.jpg");
        if (File.Exists(target)) return target;

        await _generate.WaitAsync(ct);
        try
        {
            if (File.Exists(target)) return target;

            byte[]? bytes = await DownloadArtworkBytesAsync(uri, ct);
            if (bytes == null || bytes.Length == 0) return null;
            Directory.CreateDirectory(_paths.CoversDirectory);
            await WriteResizedJpegAsync(bytes, size, target, ct);
            return target;
        }
        finally
        {
            _generate.Release();
        }
    }

    private static async Task<byte[]?> DownloadArtworkBytesAsync(Uri uri, CancellationToken ct)
    {
        using var response = await ArtworkClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxRemoteArtworkBytes)
            throw new InvalidDataException("Remote artwork exceeds the 10 MB safety limit.");

        await using var source = await response.Content.ReadAsStreamAsync(ct);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int total = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read == 0) break;
            total += read;
            if (total > MaxRemoteArtworkBytes)
                throw new InvalidDataException("Remote artwork exceeds the 10 MB safety limit.");
            await bytes.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return bytes.Length == 0 ? null : bytes.ToArray();
    }

    private static string SniffImageExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return ".png";
        if (data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
            && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
            return ".webp";
        if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
            return ".gif";
        if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
            return ".bmp";
        return ".jpg";
    }

    private static async Task WriteAtomicBytesAsync(byte[] data, string target, CancellationToken ct)
    {
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temp, data, ct);
        try
        {
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception caught) when (ExpectedFailures.FileSystem(caught)) { /* Best-effort: a leftover temp cover is overwritten next time. */ }
            throw;
        }
    }

    private static HttpClient CreateArtworkClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"AxePower/{UpdateService.FallbackVersion}");
        return client;
    }

    /// <summary>Accent from artwork arrives in Phase 3.</summary>
    public Task<(byte R, byte G, byte B)?> GetDominantColorAsync(Track track, CancellationToken ct) =>
        Task.FromResult<(byte, byte, byte)?>(null);

    /// <summary>
    /// The cover key is the SHA-1 of the embedded image bytes, or of the lower-cased path of the
    /// folder image. Returns a loader for the original image bytes.
    /// </summary>
    private (string? Key, Func<byte[]?> LoadBytes) ResolveSource(Track track)
    {
        if (!string.IsNullOrEmpty(track.CoverKey))
            return (track.CoverKey, () => LoadOriginal(track.Path));

        if (_keyByPath.TryGetValue(track.Path, out var cached))
            return (cached.Length == 0 ? null : cached, () => LoadOriginal(track.Path));

        var embedded = _tags.ReadEmbeddedCover(track.Path);
        if (embedded != null)
        {
            string key = Sha1(embedded);
            _keyByPath[track.Path] = key;
            return (key, () => embedded);
        }

        var folderImage = FindFolderImage(track.Path);
        if (folderImage != null)
        {
            string key = Sha1(Encoding.UTF8.GetBytes(folderImage.ToLowerInvariant()));
            _keyByPath[track.Path] = key;
            return (key, () => File.ReadAllBytes(folderImage));
        }

        _keyByPath[track.Path] = string.Empty;
        return (null, () => null);
    }

    private byte[]? LoadOriginal(string trackPath)
    {
        var embedded = _tags.ReadEmbeddedCover(trackPath);
        if (embedded != null) return embedded;

        var folderImage = FindFolderImage(trackPath);
        return folderImage != null ? File.ReadAllBytes(folderImage) : null;
    }

    /// <summary>First match in name order: cover, folder, front, album (jpg before png).</summary>
    public static string? FindFolderImage(string trackPath)
    {
        string? folder = Path.GetDirectoryName(trackPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;

        var files = new HashSet<string>(
            Directory.EnumerateFiles(folder).Select(Path.GetFileName).Where(n => n != null)!,
            StringComparer.OrdinalIgnoreCase);

        foreach (var name in FolderImageNames)
        {
            foreach (var ext in FolderImageExtensions)
            {
                string candidate = name + ext;
                if (files.Contains(candidate)) return Path.Combine(folder, candidate);
            }
        }
        return null;
    }

    private static string Sha1(byte[] data) => Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant();

    private static async Task WriteResizedJpegAsync(byte[] image, int size, string target, CancellationToken ct)
    {
        using var input = new MemoryStream(image).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(ct);

        double scale = Math.Min(1.0, (double)size / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant
        };

        var pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct);

        using var output = new InMemoryRandomAccessStream();
        var properties = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.85, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, properties).AsTask(ct);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            transform.ScaledWidth, transform.ScaledHeight, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync().AsTask(ct);

        // Write to a temp file first so a half-written cover is never picked up
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        output.Seek(0);
        using (var source = output.AsStreamForRead())
        using (var file = File.Create(temp))
        {
            await source.CopyToAsync(file, ct);
        }

        try
        {
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception caught) when (ExpectedFailures.FileSystem(caught)) { /* Best-effort: a leftover temp cover is overwritten next time. */ }
            throw;
        }
    }
}
