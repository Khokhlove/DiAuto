using System.Net;
using System.Text.Json;
using DiAvto.Domain;
using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Translation;

/// <summary>
/// Бесплатный перевод через MyMemory API (zh-CN → ru).
/// Текст режется на части по 450 символов: сервис не принимает запросы длиннее 500.
/// </summary>
public sealed class MyMemoryTranslationService
{
    private const int MaxChunkLength = 450;

    private readonly HttpClient _http;
    private readonly DiAvtoDbContext _db;
    private readonly ILogger<MyMemoryTranslationService> _logger;

    public MyMemoryTranslationService(
        HttpClient http,
        DiAvtoDbContext db,
        ILogger<MyMemoryTranslationService> logger)
    {
        _http = http;
        _db = db;
        _logger = logger;
    }

    public async Task<string?> EnsureTranslatedAsync(
        CarListing listing,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (listing.Id <= 0 || string.IsNullOrWhiteSpace(listing.Description))
        {
            return null;
        }

        var entity = await _db.CarListings
            .FirstOrDefaultAsync(x => x.Id == listing.Id, cancellationToken);

        if (entity is null || string.IsNullOrWhiteSpace(entity.Description))
        {
            return null;
        }

        if (!force && !string.IsNullOrWhiteSpace(entity.DescriptionRu))
        {
            return entity.DescriptionRu;
        }

        if (!ContainsChinese(entity.Description))
        {
            return null;
        }

        var translated = await TranslateTextAsync(entity.Description, cancellationToken);
        if (string.IsNullOrWhiteSpace(translated))
        {
            return null;
        }

        entity.DescriptionRu = translated.Trim();
        await _db.SaveChangesAsync(cancellationToken);
        return entity.DescriptionRu;
    }

    public async Task<string?> TranslateTextAsync(
        string text,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var chunks = Chunk(text, MaxChunkLength).ToList();
        var parts = new List<string>(chunks.Count);

        foreach (var chunk in chunks)
        {
            var translated = await TranslateChunkAsync(chunk, cancellationToken);
            if (string.IsNullOrWhiteSpace(translated))
            {
                return null;
            }

            parts.Add(translated.Trim());
        }

        return string.Join(" ", parts);
    }

    private async Task<string?> TranslateChunkAsync(
        string text,
        CancellationToken cancellationToken)
    {
        var url = "get?q=" + Uri.EscapeDataString(text) + "&langpair=zh-CN%7Cru";

        try
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("MyMemory вернул HTTP {Status}.", (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;

            var status = root.TryGetProperty("responseStatus", out var statusElement)
                ? statusElement.ToString()
                : "";

            if (status != "200")
            {
                var details = root.TryGetProperty("responseDetails", out var detailsElement)
                    ? detailsElement.ToString()
                    : "";
                _logger.LogWarning("MyMemory ({Status}): {Details}", status, details);
                return null;
            }

            if (root.TryGetProperty("quotaFinished", out var quotaElement) &&
                quotaElement.ValueKind == JsonValueKind.True)
            {
                _logger.LogWarning("MyMemory: дневная квота перевода закончилась.");
                return null;
            }

            if (!root.TryGetProperty("responseData", out var data) ||
                data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("translatedText", out var translatedElement))
            {
                return null;
            }

            var translated = translatedElement.GetString();
            if (string.IsNullOrWhiteSpace(translated))
            {
                return null;
            }

            if (translated.StartsWith("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase) ||
                translated.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) ||
                translated.Contains("INVALID LANGUAGE PAIR", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("MyMemory не смог перевести фрагмент: {Message}", translated);
                return null;
            }

            return WebUtility.HtmlDecode(translated);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ошибка перевода через MyMemory.");
            return null;
        }
    }

    private static IEnumerable<string> Chunk(string text, int maxLength)
    {
        var remaining = text.Trim();

        while (remaining.Length > maxLength)
        {
            var window = remaining[..maxLength];
            var cut = window.LastIndexOfAny(['。', '！', '？', '；', '\n', '.', '!', '?', ';']);

            if (cut < maxLength / 2)
            {
                cut = maxLength;
            }
            else
            {
                cut++;
            }

            var chunk = remaining[..cut].Trim();
            if (chunk.Length > 0)
            {
                yield return chunk;
            }

            remaining = remaining[cut..].TrimStart();
        }

        if (remaining.Length > 0)
        {
            yield return remaining;
        }
    }

    private static bool ContainsChinese(string text)
    {
        foreach (var ch in text)
        {
            if ((ch >= '\u4E00' && ch <= '\u9FFF') ||
                (ch >= '\u3400' && ch <= '\u4DBF'))
            {
                return true;
            }
        }

        return false;
    }
}
