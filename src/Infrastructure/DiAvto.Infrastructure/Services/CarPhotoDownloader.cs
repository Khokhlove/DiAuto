using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Logging;

namespace DiAvto.Infrastructure.Services;

public sealed record DownloadedPhoto(byte[] Bytes, string ContentType, string Extension);

/// <summary>
/// Загружает фотографии объявлений с внешних площадок и упаковывает их в ZIP
/// без буферизации всего архива в памяти.
/// </summary>
public sealed class CarPhotoDownloader
{
    public const string HttpClientName = "car-photos";
    public const int MaxPhotos = 120;
    public const long MaxPhotoBytes = 30L * 1024 * 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<CarPhotoDownloader> _logger;

    public CarPhotoDownloader(IHttpClientFactory httpClientFactory, ILogger<CarPhotoDownloader> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public static IReadOnlyList<string> NormalizeUrls(IEnumerable<string?>? photoUrls, string? fallbackImageUrl = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in photoUrls ?? [])
        {
            if (TryNormalizePhotoUrl(raw, out var normalized) && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        if (result.Count == 0 && TryNormalizePhotoUrl(fallbackImageUrl, out var fallback) && seen.Add(fallback))
        {
            result.Add(fallback);
        }

        return result.Take(MaxPhotos).ToList();
    }

    public static bool TryNormalizePhotoUrl(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var candidate = raw.Trim();
        if (candidate.StartsWith("//", StringComparison.Ordinal))
        {
            candidate = "https:" + candidate;
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || IsBlockedHost(uri.Host))
        {
            return false;
        }

        normalized = uri.AbsoluteUri;
        return true;
    }

    public async Task<DownloadedPhoto?> DownloadAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!TryNormalizePhotoUrl(url, out var safeUrl))
        {
            return null;
        }

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(
                safeUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Фото {Url} не загружено: HTTP {StatusCode}.", safeUrl, (int)response.StatusCode);
                return null;
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            if (mediaType is not null &&
                (mediaType.StartsWith("text/", StringComparison.Ordinal) ||
                 mediaType.Contains("html", StringComparison.Ordinal) ||
                 mediaType.Contains("json", StringComparison.Ordinal)))
            {
                _logger.LogWarning("Фото {Url} пропущено: неожиданный тип {ContentType}.", safeUrl, mediaType);
                return null;
            }

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength is > MaxPhotoBytes)
            {
                _logger.LogWarning("Фото {Url} пропущено: размер {Size} байт больше лимита.", safeUrl, contentLength);
                return null;
            }

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream(contentLength is > 0 and <= int.MaxValue ? (int)contentLength : 65536);

            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(chunk, cancellationToken)) > 0)
            {
                total += read;
                if (total > MaxPhotoBytes)
                {
                    _logger.LogWarning("Фото {Url} пропущено: превышен лимит {Limit} байт.", safeUrl, MaxPhotoBytes);
                    return null;
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            }

            if (total == 0)
            {
                return null;
            }

            var extension = ResolveExtension(mediaType, safeUrl);
            var contentType = ResolveContentType(extension, mediaType);
            return new DownloadedPhoto(buffer.ToArray(), contentType, extension);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось скачать фото {Url}.", safeUrl);
            return null;
        }
    }

    public async Task<int> WriteZipAsync(
        Stream output,
        IReadOnlyList<string> urls,
        CancellationToken cancellationToken = default)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var added = 0;

        foreach (var url in urls.Take(MaxPhotos))
        {
            var photo = await DownloadAsync(url, cancellationToken);
            if (photo is null)
            {
                continue;
            }

            added++;
            var entry = archive.CreateEntry($"{added:00}{photo.Extension}", CompressionLevel.NoCompression);
            await using var entryStream = entry.Open();
            await entryStream.WriteAsync(photo.Bytes, cancellationToken);
            await entryStream.FlushAsync(cancellationToken);
        }

        return added;
    }

    public static string BuildPhotoFileName(string prefix, int index, string extension)
    {
        var safePrefix = string.IsNullOrWhiteSpace(prefix) ? "photo" : prefix;
        return $"{safePrefix}-{index + 1:00}{extension}";
    }

    public static string ResolveExtension(string? mediaType, string url)
    {
        var byType = mediaType?.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" or "image/pjpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/avif" => ".avif",
            "image/bmp" => ".bmp",
            "image/heic" or "image/heif" => ".heic",
            _ => null
        };

        if (byType is not null)
        {
            return byType;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var fromPath = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            if (fromPath is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".avif" or ".bmp" or ".heic" or ".heif")
            {
                return fromPath == ".jpeg" ? ".jpg" : fromPath;
            }
        }

        return ".jpg";
    }

    private static string ResolveContentType(string extension, string? mediaType)
    {
        if (!string.IsNullOrWhiteSpace(mediaType) && mediaType.StartsWith("image/", StringComparison.Ordinal))
        {
            return mediaType;
        }

        return extension switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".avif" => "image/avif",
            ".bmp" => "image/bmp",
            ".heic" or ".heif" => "image/heic",
            _ => "image/jpeg"
        };
    }

    private static bool IsBlockedHost(string host)
    {
        var normalized = host.Trim('[', ']');
        if (normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(normalized, out var address))
        {
            return false;
        }

        if (IPAddress.IsLoopback(address) ||
            address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal ||
            address.IsIPv6Multicast ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   bytes[0] == 0 ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254);
        }

        var v6 = address.GetAddressBytes();
        return (v6[0] & 0xFE) == 0xFC;
    }
}
